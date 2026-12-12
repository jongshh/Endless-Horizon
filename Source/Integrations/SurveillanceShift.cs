using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_SurveillanceShift
    {
        private const string Owner = "surveillanceshift", Runtime = "jongsh.endlesshorizon.surveillanceshift";
        private const int SeedDepth = 8;
        private const int BucketShift = 3;
        private const int Band = 6;
        private const int GradeQueue = 4300, UndiscoveredQueue = 4302;

        internal static string Detail { get; private set; } = "off: not set up";
        private static bool on, broken, coverBroken;
        private static Func<bool> limited, limitedNow;
        private static Func<Map, IntVec3, bool> visible;
        private static Type fogType;
        private static FieldInfo discoveredField;
        private static FieldInfo viewField, mergedField;
        private static int planesQueue = -1;
        private static float altitude;

        private static Func<string, Texture, int, Material> createGrade;
        private static Action<Material, float> applyGrade;
        private static Func<float> gradeBlur, hardcoreLevel;
        private static Func<bool> usesGrade, usesUndiscovered;
        private static Func<bool> planningActive, planKeepsUndiscovered;
        private static FieldInfo styleVersion, blurRadius, blurPasses, edgeWidth, edgeCenter, drawLayer;
        private static FieldInfo fadeIn, fadeOut;

        private static AccessTools.FieldRef<object, Map> quadMap;
        private static AccessTools.FieldRef<object, Mesh> quadMesh;
        private static AccessTools.FieldRef<object, int> quadX, quadZ;
        private static AccessTools.FieldRef<object, float> quadAltitude;

        private static Map recording;
        private static readonly List<Sight> recorded = new List<Sight>();

        internal enum Way { Cover, Aside }
        internal static Way Use = Way.Cover;

        private struct Sight
        {
            internal IntVec3 Origin;
            internal int Radius;
            internal bool Cone, OverRock;
            internal float Facing, Half;
            internal int Shift;
        }

        private sealed class MapState
        {
            internal bool Aside;
            internal bool Refused;
            internal bool Covered;
            internal bool Stacked;
            internal bool Stale;
            internal Cover Cover;
            internal Material Planes;
            internal Sight[] Sights = new Sight[0];
            internal int Recalculated;
            internal MapComponent Fog;
            internal IReadOnlyList<IntVec3> Boundary;
            internal CellRect Edge = CellRect.Empty;
            internal int ViewShift;
            internal readonly Dictionary<int, Mesh> BandQuads = new Dictionary<int, Mesh>();
        }

        private sealed class Cover
        {
            internal CellRect Bounds;
            internal int W, H;
            internal bool[] Playable, Outside, Rock, Near;
            internal float[] Distance;
            internal byte[] Seen;
            internal int[] Mark;
            internal int Serial;
            internal List<int> Now = new List<int>(), Before = new List<int>();
            internal HashSet<long> Edges;
            internal float[] Raw, Scratch;
            internal List<Box> Boxes = new List<Box>();
            internal bool Hole;
            internal Mesh Mesh;
            internal Dictionary<int, Level> PerLevel = new Dictionary<int, Level>();
            internal int Looked = -1, Style = -1;
            internal bool AllVisible;
            internal int Seeded, Updates, Uploads, Rays, Blurred, Steps;
            internal double LastMs, LookMs, UploadMs, StepMs, FadeMaxMs;
        }

        private sealed class Level
        {
            internal int Shift;
            internal bool Full = true;
            internal List<Box> Pending = new List<Box>();
            internal bool Dirty, UndiscoveredDirty;
            internal byte[] Fog, Undiscovered;
            internal float[] Shown, Target;
            internal bool[] Unknown;
            internal Box Fading = Box.None;
            internal float Clock = -1f;
            internal Texture2D FogTexture, UndiscoveredTexture;
            internal Material Grade, Hardcore, UndiscoveredMaterial;
        }

        private struct Box : IEquatable<Box>
        {
            internal int X0, Z0, X1, Z1;
            internal Box(int x0, int z0, int x1, int z1) { X0 = x0; Z0 = z0; X1 = x1; Z1 = z1; }
            internal static readonly Box None = new Box(0, 0, -1, -1);
            internal bool Empty => X1 < X0 || Z1 < Z0;
            internal int Area => Empty ? 0 : (X1 - X0 + 1) * (Z1 - Z0 + 1);
            internal bool Has(int x, int z) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1;
            internal bool Meets(Box o) => !Empty && !o.Empty && X0 <= o.X1 && o.X0 <= X1 && Z0 <= o.Z1 && o.Z0 <= Z1;
            internal Box Union(Box o) => new Box(Math.Min(X0, o.X0), Math.Min(Z0, o.Z0), Math.Max(X1, o.X1), Math.Max(Z1, o.Z1));
            internal Box Grown(int by, int w, int h) => new Box(Math.Max(0, X0 - by), Math.Max(0, Z0 - by), Math.Min(w - 1, X1 + by), Math.Min(h - 1, Z1 + by));
            public bool Equals(Box o) => X0 == o.X0 && Z0 == o.Z0 && X1 == o.X1 && Z1 == o.Z1;
        }

        private static readonly ConditionalWeakTable<Map, MapState> maps = new ConditionalWeakTable<Map, MapState>();

#if EH_DEV
        internal static int PlanesDrawn, CoverDrawn, QuadsCut, PlanDrawn;
        internal static bool IsAside(Map map) => map != null && maps.TryGetValue(map, out MapState s) && s.Aside;

        internal static string CoverSummary(Map map)
        {
            if (map == null || !maps.TryGetValue(map, out MapState s)) return "covered=False grid=none";
            int cones = 0, over = 0, maxRadius = 0;
            foreach (Sight v in s.Sights)
            {
                if (v.Cone) cones++;
                if (v.OverRock) over++;
                maxRadius = Math.Max(maxRadius, v.Radius);
            }
            string head = $"covered={s.Covered} stacked={s.Stacked} sights={s.Sights.Length} cones={cones} overRock={over} maxRadius={maxRadius} recalculated={s.Recalculated} "
                + $"viewShift={s.ViewShift} quadsCut={QuadsCut} quadBinding={quadMesh != null}";
            Cover c = s.Cover;
            if (c == null) return head + " grid=none";
            int seen = 0;
            for (int i = 0; i < c.Seen.Length; i++) if (c.Seen[i] == 1) seen++;
            string look = createGrade == null ? "hardcore(no binding)" : usesGrade() ? "grade" : "hardcore";
            return head + $" grid={c.W}x{c.H} levels={c.PerLevel.Count} hole={c.Hole} boxes={c.Boxes.Count} now={c.Now.Count} seen={seen} seeded={c.Seeded} merged={MergedView(s) != null} "
                + $"allVisible={c.AllVisible} updates={c.Updates} uploads={c.Uploads} rays={c.Rays} blurred={c.Blurred} lastMs={c.LastMs:F2} lookMs={c.LookMs:F2} "
                + $"uploadMs={c.UploadMs:F2} look={look} undiscovered={usesUndiscovered?.Invoke() ?? false} coverBroken={coverBroken} way={Use} "
                + $"fadeBinding={fadeIn != null} fading={c.PerLevel.TryGetValue(s.ViewShift, out Level l) && !l.Fading.Empty} steps={c.Steps} stepMs={c.StepMs:F3} fadeMaxMs={c.FadeMaxMs:F3}";
        }

        internal static void LookAgain(Map map)
        {
            if (map != null && maps.TryGetValue(map, out MapState s) && s.Cover != null) s.Cover.Looked = -1;
        }

        internal static bool WholeBandQuad;

        internal static void ForgetBandQuads(Map map)
        {
            if (map == null || !maps.TryGetValue(map, out MapState s)) return;
            foreach (Mesh m in s.BandQuads.Values) if (m != null) UnityEngine.Object.Destroy(m);
            s.BandQuads.Clear();
        }
#endif

        internal static string Enable(Harmony harmony)
        {
            on = false;
            Type state = AccessTools.TypeByName("SurveillanceShift.State");
            fogType = AccessTools.TypeByName("SurveillanceShift.MapComponent_FogOfWar");
            if (state == null || fogType == null) return "Surveillance Shift types not found";
            MethodInfo raw = AccessTools.Property(state, "RawLimitedAwareness")?.GetGetMethod();
            if (raw == null || !raw.IsStatic || raw.ReturnType != typeof(bool)) return "its awareness mode is not as expected";
            MethodInfo init = AccessTools.DeclaredMethod(fogType, "FinalizeInit", Type.EmptyTypes), update = AccessTools.DeclaredMethod(fogType, "MapComponentUpdate", Type.EmptyTypes);
            if (!typeof(MapComponent).IsAssignableFrom(fogType) || init == null || update == null) return "its fog of war is not as expected";
            try
            {
                limited = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), raw);
                harmony.Patch(init, postfix: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(AfterInit)));
                harmony.Patch(update, postfix: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(AfterUpdate)));
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Surveillance Shift could not be set up and stays off. " + ex);
                return "setup failed: " + ex.GetType().Name;
            }
            broken = false;
            on = true;
            string cover = SetUpCover(harmony, state);
            if (cover != null)
            {
                coverBroken = true;
                Detail = "on: while its limited awareness is on, the land outside is not drawn and the map's edge is as Surveillance Shift has it (no cover: " + cover + ")";
            }
            else Detail = "on: while its limited awareness is on, the land outside is fogged as Surveillance Shift fogs the map, except where it sees"
                + (createGrade == null ? " (its fog shader was not found: its hardcore look)" : "")
                + (quadMesh == null ? " (its fog quad cannot be cut: on stacked maps the other levels' fog lies on the ring north and south)" : "");
            HorizonInfo.Report(Owner, "fog", Detail);
            return null;
        }

        private static string SetUpCover(Harmony harmony, Type state)
        {
            try
            {
                MethodInfo now = AccessTools.Property(state, "IsLimitedAwareness")?.GetGetMethod();
                MethodInfo isVisible = AccessTools.Method(state, "IsVisible", new[] { typeof(Map), typeof(IntVec3) });
                Type caster = AccessTools.TypeByName("SurveillanceShift.ShadowCaster");
                MethodInfo round = caster == null ? null : AccessTools.Method(caster, "ComputeFieldOfView");
                MethodInfo cone = caster == null ? null : AccessTools.Method(caster, "ComputeConeFieldOfView");
                MethodInfo recalculate = AccessTools.Method(fogType, "RecalculateVisibility");
                if (now == null || !now.IsStatic || now.ReturnType != typeof(bool) || isVisible == null || !isVisible.IsStatic || isVisible.ReturnType != typeof(bool))
                    return "its sight queries are not as expected";
                if (round == null || cone == null || recalculate == null || !Takes(round, "origin", "radius", "map", "seeOverMountains")
                    || !Takes(cone, "origin", "radius", "rot", "maxSlope", "map", "seeOverMountains"))
                    return "its sight calculation is not as expected";
                limitedNow = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), now);
                visible = (Func<Map, IntVec3, bool>)Delegate.CreateDelegate(typeof(Func<Map, IntVec3, bool>), isVisible);
                discoveredField = AccessTools.Field(fogType, "discovered");
                if (discoveredField != null && discoveredField.FieldType != typeof(bool[])) discoveredField = null;
                viewField = AccessTools.Field(fogType, "viewCells");
                mergedField = AccessTools.Field(fogType, "lastMerged");
                if (viewField?.FieldType != typeof(bool[]) || mergedField?.FieldType != typeof(bool)) viewField = mergedField = null;
                BindLook();
                altitude = AltitudeLayer.MapDataOverlay.AltitudeFor() + 0.05f;
                if (!HorizonExtensions.RegisterDraw(Owner, "after", DrawCover)) return "registration refused";
                harmony.Patch(recalculate, prefix: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(BeforeRecalculate)),
                    finalizer: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(AfterRecalculate)));
                harmony.Patch(round, prefix: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(OnRound)));
                harmony.Patch(cone, prefix: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(OnCone)));
                BindQuad(harmony);
                HorizonInfo.Observe(Owner, Changed);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Surveillance Shift: the cover over the land outside could not be set up; Endless Horizon steps aside instead. " + ex);
                return "setup failed: " + ex.GetType().Name;
            }
        }

        private static bool Takes(MethodInfo method, params string[] names)
        {
            var have = new HashSet<string>();
            foreach (ParameterInfo p in method.GetParameters()) have.Add(p.Name);
            foreach (string n in names) if (!have.Contains(n)) return false;
            return true;
        }

        private static void BindLook()
        {
            try
            {
                Type shader = AccessTools.TypeByName("SurveillanceShift.FogShader"), style = AccessTools.TypeByName("SurveillanceShift.FogStyle");
                Type renderer = AccessTools.TypeByName("SurveillanceShift.SoftFogRenderer");
                if (renderer != null)
                {
                    fadeIn = AccessTools.Field(renderer, "FadeInSeconds");
                    fadeOut = AccessTools.Field(renderer, "FadeOutSeconds");
                    if (fadeIn?.FieldType != typeof(float) || !fadeIn.IsStatic || fadeOut?.FieldType != typeof(float) || !fadeOut.IsStatic) fadeIn = fadeOut = null;
                }
                if (shader == null || style == null || renderer == null) return;
                MethodInfo create = AccessTools.Method(shader, "CreateMaterial", new[] { typeof(string), typeof(Texture), typeof(int) });
                MethodInfo apply = AccessTools.Method(shader, "Apply", new[] { typeof(Material), typeof(float) });
                MethodInfo blur = AccessTools.Method(shader, "CurrentBlurRadius", Type.EmptyTypes);
                MethodInfo grade = AccessTools.Property(style, "UsesGrade")?.GetGetMethod(), undiscovered = AccessTools.Property(style, "UsesUndiscoveredFog")?.GetGetMethod();
                MethodInfo level = AccessTools.Property(style, "HardcoreLevel")?.GetGetMethod();
                FieldInfo version = AccessTools.Field(style, "Version");
                FieldInfo radius = AccessTools.Field(renderer, "BlurRadius"), passes = AccessTools.Field(renderer, "BlurPasses");
                FieldInfo width = AccessTools.Field(renderer, "EdgeWidth"), centre = AccessTools.Field(renderer, "EdgeCenter"), layer = AccessTools.Field(renderer, "DrawLayer");
                if (create == null || apply == null || blur == null || grade == null || undiscovered == null || level == null || version?.FieldType != typeof(int)
                    || radius?.FieldType != typeof(int) || passes?.FieldType != typeof(int) || width?.FieldType != typeof(float) || centre?.FieldType != typeof(float)
                    || layer?.FieldType != typeof(int)) return;
                applyGrade = (Action<Material, float>)Delegate.CreateDelegate(typeof(Action<Material, float>), apply);
                gradeBlur = (Func<float>)Delegate.CreateDelegate(typeof(Func<float>), blur);
                usesGrade = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), grade);
                usesUndiscovered = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), undiscovered);
                MethodInfo planning = AccessTools.Property(AccessTools.TypeByName("SurveillanceShift.PlanningMode"), "Active")?.GetGetMethod();
                MethodInfo keeps = AccessTools.Property(style, "PlanModeKeepsUndiscoveredFogged")?.GetGetMethod();
                if (planning != null && keeps != null && planning.IsStatic && keeps.IsStatic && planning.ReturnType == typeof(bool) && keeps.ReturnType == typeof(bool))
                {
                    planningActive = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), planning);
                    planKeepsUndiscovered = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), keeps);
                }
                hardcoreLevel = (Func<float>)Delegate.CreateDelegate(typeof(Func<float>), level);
                styleVersion = version;
                blurRadius = radius;
                blurPasses = passes;
                edgeWidth = width;
                edgeCenter = centre;
                drawLayer = layer;
                createGrade = (Func<string, Texture, int, Material>)Delegate.CreateDelegate(typeof(Func<string, Texture, int, Material>), create);
            }
            catch (Exception ex)
            {
                createGrade = null;
                Log.Error(IntegrationLog.Prefix + "Surveillance Shift: its fog look could not be read; the land outside gets its hardcore look. " + ex);
            }
        }

        private static void BindQuad(Harmony harmony)
        {
            try
            {
                Type renderer = AccessTools.TypeByName("SurveillanceShift.SoftFogRenderer");
                MethodInfo draw = renderer == null ? null : AccessTools.DeclaredMethod(renderer, "Draw", Type.EmptyTypes);
                FieldInfo map = renderer == null ? null : AccessTools.Field(renderer, "map"), mesh = renderer == null ? null : AccessTools.Field(renderer, "mesh");
                FieldInfo x = renderer == null ? null : AccessTools.Field(renderer, "mapX"), z = renderer == null ? null : AccessTools.Field(renderer, "mapZ");
                FieldInfo y = renderer == null ? null : AccessTools.Field(renderer, "altitude");
                if (draw == null || map?.FieldType != typeof(Map) || mesh?.FieldType != typeof(Mesh) || x?.FieldType != typeof(int) || z?.FieldType != typeof(int)
                    || y?.FieldType != typeof(float)) return;
                quadMap = AccessTools.FieldRefAccess<Map>(renderer, "map");
                quadX = AccessTools.FieldRefAccess<int>(renderer, "mapX");
                quadZ = AccessTools.FieldRefAccess<int>(renderer, "mapZ");
                quadAltitude = AccessTools.FieldRefAccess<float>(renderer, "altitude");
                quadMesh = AccessTools.FieldRefAccess<Mesh>(renderer, "mesh");
                harmony.Patch(draw, prefix: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(BeforeQuad)),
                    finalizer: new HarmonyMethod(typeof(Compat_SurveillanceShift), nameof(AfterQuad)));
            }
            catch (Exception ex)
            {
                quadMesh = null;
                Log.Error(IntegrationLog.Prefix + "Surveillance Shift: its fog quad could not be followed; on stacked maps the other levels' fog lies on the ring. " + ex);
            }
        }

        private static bool Presenting() => on && !broken && HorizonExtensions.StateOf(Owner) == "active";

        private static void BeforeRecalculate(MapComponent __instance)
        {
            recording = __instance?.map;
            recorded.Clear();
        }

        private static Exception AfterRecalculate(MapComponent __instance, Exception __exception)
        {
            Map map = recording;
            recording = null;
            if (__exception != null || map == null || coverBroken) return __exception;
            try
            {
                MapState s = maps.GetValue(map, _ => new MapState());
                s.Sights = recorded.ToArray();
                s.Recalculated++;
            }
            catch (Exception ex)
            {
                FailCover("following its sight failed", ex);
            }
            return __exception;
        }

        private static void OnRound(IntVec3 origin, int radius, Map map, bool seeOverMountains)
        {
            if (recording != null && map == recording && radius > 0)
                recorded.Add(new Sight { Origin = origin, Radius = radius, OverRock = seeOverMountains });
        }

        private static void OnCone(IntVec3 origin, int radius, Rot4 rot, float maxSlope, Map map, bool seeOverMountains)
        {
            if (recording == null || map != recording || radius <= 0) return;
            IntVec3 facing = rot.FacingCell;
            recorded.Add(new Sight { Origin = origin, Radius = radius, OverRock = seeOverMountains, Cone = true, Facing = Mathf.Atan2(facing.z, facing.x),
                Half = Mathf.Atan(Mathf.Max(0f, maxSlope)) });
        }

        private static void BeforeQuad(object __instance, ref Mesh __state)
        {
            __state = null;
            if (!on || broken || coverBroken || quadMesh == null || __instance == null) return;
            try
            {
                Map map = quadMap(__instance);
                if (map == null || !maps.TryGetValue(map, out MapState s) || !s.Covered || !s.Stacked) return;
                if (!Compat_AsAboveSoBelow.LevelInView(map, out CellRect band, out _)) return;
                Mesh whole = quadMesh(__instance);
                if (whole == null) return;
                if (!s.BandQuads.TryGetValue(band.minZ, out Mesh cut) || cut == null)
                    s.BandQuads[band.minZ] = cut = BandQuad(quadX(__instance), quadZ(__instance), quadAltitude(__instance), band);
                __state = whole;
                quadMesh(__instance) = cut;
#if EH_DEV
                QuadsCut++;
#endif
            }
            catch (Exception ex)
            {
                FailCover("cutting its fog to the level in view failed", ex);
            }
        }

        private static Exception AfterQuad(object __instance, Mesh __state, Exception __exception)
        {
            if (__state != null && __instance != null) quadMesh(__instance) = __state;
            return __exception;
        }

        private static Mesh BandQuad(int mapX, int mapZ, float y, CellRect band)
        {
            float z0 = band.minZ, z1 = band.maxZ + 1, c0 = z0 + 0.5f, c1 = z1 - 0.5f;
            float[] rows = { z0, c0, c1, z1 }, at = { c0, c0, c1, c1 };
#if EH_DEV
            if (WholeBandQuad) at = rows;
#endif
            var verts = new Vector3[8];
            var uvs = new Vector2[8];
            for (int r = 0; r < 4; r++)
            {
                verts[r * 2] = new Vector3(0f, y, rows[r]);
                verts[r * 2 + 1] = new Vector3(mapX, y, rows[r]);
                uvs[r * 2] = new Vector2(0f, at[r] / mapZ);
                uvs[r * 2 + 1] = new Vector2(1f, at[r] / mapZ);
            }
            var tris = new List<int>();
            for (int r = 0; r < 3; r++)
            {
                int v = r * 2;
                tris.AddRange(new[] { v, v + 2, v + 3, v, v + 3, v + 1 });
            }
            var mesh = new Mesh { name = "EH.SurveillanceShift.band" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetIndices(tris.ToArray(), MeshTopology.Triangles, 0);
            mesh.bounds = new Bounds(new Vector3(mapX * 0.5f, y, (z0 + z1) * 0.5f), new Vector3(mapX, 1f, z1 - z0));
            return mesh;
        }

        private static void AfterInit(MapComponent __instance) => Follow(__instance, false);

        private static void AfterUpdate(MapComponent __instance) => Follow(__instance, true);

        private static void Follow(MapComponent fog, bool frame)
        {
            Map map = fog?.map;
            if (!on || broken || map == null) return;
            MapState s;
            try
            {
                s = maps.GetValue(map, _ => new MapState());
                s.Fog = fog;
                s.Stacked = Compat_AsAboveSoBelow.Stacked(map);
                bool hide = Presenting() && limited();
                bool cover = hide && (Use == Way.Cover || s.Stacked) && !coverBroken && PlainEdge(map);
                bool aside = hide && !cover && !s.Stacked;
                if (aside != s.Aside && !s.Refused)
                {
                    if (HorizonView.SetExternalDrawing(map, Runtime, aside)) s.Aside = aside;
                    else
                    {
                        s.Refused = true;
                        Log.Message(IntegrationLog.Prefix + "Surveillance Shift: another mod already draws map " + map.uniqueID + "; Endless Horizon leaves it as that mod has it.");
                    }
                }
                s.Covered = cover && !s.Aside;
                if (frame && s.Aside && map == Find.CurrentMap && WorldRendererUtility.DrawingMap && HorizonInfo.IsActive(map))
                {
                    CellRect edge = Edge(map, s);
                    if (edge.Area > 0) IntegrationClippers.Draw(map, edge, 0);
#if EH_DEV
                    PlanesDrawn++;
#endif
                }
            }
            catch (Exception ex)
            {
                Break("following its fog of war failed", ex);
                return;
            }
            if (!frame || !s.Covered || map != Find.CurrentMap) return;
            try
            {
                Track(map, s);
            }
            catch (Exception ex)
            {
                FailCover("updating the cover failed", ex);
            }
        }

        private static bool PlainEdge(Map map)
        {
            Material edge = map.MapEdgeMaterial;
            return edge != null && edge.mainTexture == null;
        }

        private static void Changed(Map map, string id, CellRect area)
        {
            if (map == null || !maps.TryGetValue(map, out MapState s)) return;
            if (id == "built") s.Stale = true;
            else if (id == "disposed") Free(s);
        }

        private static void Track(Map map, MapState s)
        {
            if (!HorizonInfo.IsBuilt(map)) return;
            Cover c = s.Cover;
            if (c == null || s.Stale)
            {
                s.Stale = false;
                c = s.Cover = Make(map, s, s.Cover);
                if (c == null) return;
            }
            int style = styleVersion != null ? (int)styleVersion.GetValue(null) : 0;
            if (style != c.Style)
            {
                c.Style = style;
                foreach (Level l in c.PerLevel.Values)
                {
                    Tint(l);
                    l.Full = true;
                }
            }
            if (c.Looked == s.Recalculated) return;
            var watch = Stopwatch.StartNew();
            c.Looked = s.Recalculated;
            Look(map, s, c);
            c.LookMs = c.LastMs = watch.Elapsed.TotalMilliseconds;
            c.Updates++;
        }

        private static Cover Make(Map map, MapState s, Cover old)
        {
            CellRect edge = Edge(map, s);
            if (edge.Area <= 0) return old;
            CellRect b = HorizonSpace.Bounds(map);
            if (s.Stacked) b = edge.ExpandedBy(HorizonInfo.RingWidth(map)).ClipInsideRect(b);
            int n = b.Area;
            if (n <= 0) return old;
            var outside = new float[n];
            var distance = new float[n];
            var rock = new float[n];
            if (!HorizonWorld.Copy(map, "space.outside", b, outside) || !HorizonWorld.Copy(map, "space.distance", b, distance)
                || !HorizonWorld.Copy(map, "surface.rock", b, rock)) return old;
            var c = new Cover { Bounds = b, W = b.Width, H = b.Height, Playable = new bool[n], Outside = new bool[n], Rock = new bool[n], Distance = distance,
                Mark = new int[n], Raw = new float[n], Scratch = new float[n] };
            int playable = 0;
            for (int i = 0; i < n; i++)
            {
                c.Outside[i] = outside[i] >= 0.5f;
                c.Playable[i] = !c.Outside[i] && distance[i] == 0f;
                c.Rock[i] = rock[i] >= 0.5f;
                if (c.Playable[i]) playable++;
            }
            if (old != null && old.Bounds == b)
            {
                c.Seen = old.Seen;
                for (int i = 0; i < n; i++) if (c.Seen[i] == 2) c.Seen[i] = 1;
                c.Seeded = old.Seeded;
            }
            else
            {
                c.Seen = new byte[n];
                c.Seeded = Seed(map, s, c, Discovered(s));
            }
            c.Near = NearOutside(c);
            c.Edges = new HashSet<long>();
            foreach (IntVec3 e in HorizonSpace.BoundaryCells(map)) c.Edges.Add(Bucket(e.x >> BucketShift, e.z >> BucketShift));
            c.Style = styleVersion != null ? (int)styleVersion.GetValue(null) : 0;
            c.Hole = playable == edge.Area;
            c.Mesh = Frame(b, c.Hole ? edge : CellRect.Empty);
            if (old != null && old.Bounds == b)
            {
                foreach (Level l in old.PerLevel.Values) Reset(c, l);
                c.PerLevel = old.PerLevel;
                old.PerLevel = new Dictionary<int, Level>();
            }
            Release(old);
            return c;
        }

        private static Level LevelOf(Cover c, int shift)
        {
            if (c.PerLevel.TryGetValue(shift, out Level l)) return l;
            int n = c.W * c.H;
            l = new Level { Shift = shift, Fog = new byte[n * 4], Undiscovered = new byte[n * 4], Shown = new float[n], Target = new float[n], Unknown = new bool[n] };
            Reset(c, l);
            c.PerLevel[shift] = l;
            return l;
        }

        private static void Reset(Cover c, Level l)
        {
            for (int i = 0; i < c.Playable.Length; i++)
            {
                l.Shown[i] = l.Target[i] = c.Playable[i] ? 0f : 1f;
                l.Unknown[i] = !(c.Playable[i] || c.Outside[i] && c.Seen[i] != 0);
                l.Fog[i * 4 + 3] = c.Playable[i] ? (byte)0 : (byte)255;
                l.Undiscovered[i * 4 + 3] = l.Unknown[i] ? (byte)255 : (byte)0;
            }
            Tint(l);
            l.Full = true;
            l.Pending.Clear();
            l.Fading = Box.None;
        }

        private static void Tint(Level l)
        {
            byte grey = (byte)Mathf.Clamp(Mathf.RoundToInt((hardcoreLevel?.Invoke() ?? 0.1f) * 255f), 0, 255);
            for (int i = 0; i < l.Fog.Length; i += 4)
            {
                l.Fog[i] = l.Fog[i + 1] = l.Fog[i + 2] = grey;
                l.Undiscovered[i] = l.Undiscovered[i + 1] = l.Undiscovered[i + 2] = grey;
            }
            l.Dirty = l.UndiscoveredDirty = true;
        }

        private static bool[] NearOutside(Cover c)
        {
            int n = c.W * c.H;
            var rows = new bool[n];
            var near = new bool[n];
            for (int z = 0; z < c.H; z++)
            {
                int count = 0, row = z * c.W;
                for (int x = 0; x < Mathf.Min(Band, c.W); x++) if (c.Outside[row + x]) count++;
                for (int x = 0; x < c.W; x++)
                {
                    if (x + Band < c.W && c.Outside[row + x + Band]) count++;
                    if (x - Band - 1 >= 0 && c.Outside[row + x - Band - 1]) count--;
                    rows[row + x] = count > 0;
                }
            }
            for (int x = 0; x < c.W; x++)
            {
                int count = 0;
                for (int z = 0; z < Mathf.Min(Band, c.H); z++) if (rows[z * c.W + x]) count++;
                for (int z = 0; z < c.H; z++)
                {
                    if (z + Band < c.H && rows[(z + Band) * c.W + x]) count++;
                    if (z - Band - 1 >= 0 && rows[(z - Band - 1) * c.W + x]) count--;
                    near[z * c.W + x] = count > 0 && c.Playable[z * c.W + x];
                }
            }
            return near;
        }

        private static Mesh Frame(CellRect bounds, CellRect hole)
        {
            var rects = new List<Rect>();
            float x0 = bounds.minX, z0 = bounds.minZ, x1 = bounds.maxX + 1, z1 = bounds.maxZ + 1;
            if (hole.Area <= 0) rects.Add(Rect.MinMaxRect(x0, z0, x1, z1));
            else
            {
                float hx0 = hole.minX, hz0 = hole.minZ, hx1 = hole.maxX + 1, hz1 = hole.maxZ + 1;
                rects.Add(Rect.MinMaxRect(x0, z0, x1, hz0));
                rects.Add(Rect.MinMaxRect(x0, hz1, x1, z1));
                rects.Add(Rect.MinMaxRect(x0, hz0, hx0, hz1));
                rects.Add(Rect.MinMaxRect(hx1, hz0, x1, hz1));
            }
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            foreach (Rect r in rects)
            {
                if (r.width <= 0f || r.height <= 0f) continue;
                int v = verts.Count;
                foreach (Vector2 p in new[] { new Vector2(r.xMin, r.yMin), new Vector2(r.xMin, r.yMax), new Vector2(r.xMax, r.yMax), new Vector2(r.xMax, r.yMin) })
                {
                    verts.Add(new Vector3(p.x, 0f, p.y));
                    uvs.Add(new Vector2((p.x - x0) / (x1 - x0), (p.y - z0) / (z1 - z0)));
                }
                tris.AddRange(new[] { v, v + 1, v + 2, v, v + 2, v + 3 });
            }
            var mesh = new Mesh { name = "EH.SurveillanceShift.cover" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static bool[] Discovered(MapState s)
        {
            if (discoveredField == null || s.Fog == null) return null;
            return discoveredField.GetValue(s.Fog) as bool[];
        }

        private static bool[] MergedView(MapState s)
        {
            if (!s.Stacked || viewField == null || s.Fog == null || !(bool)mergedField.GetValue(s.Fog)) return null;
            return viewField.GetValue(s.Fog) as bool[];
        }

        private static IntVec3 MapCell(Cover c, int shift, int x, int z) => new IntVec3(c.Bounds.minX + x, 0, c.Bounds.minZ + z + shift);

        private static int Seed(Map map, MapState s, Cover c, bool[] discovered)
        {
            if (discovered == null) return 0;
            List<int> shifts = s.Stacked ? Compat_AsAboveSoBelow.LevelShifts(map) : null;
            if (shifts == null || shifts.Count == 0) shifts = new List<int> { 0 };
            int seeded = 0;
            for (int i = 0; i < c.Seen.Length; i++)
            {
                if (!c.Outside[i] || !(c.Distance[i] > 0f && c.Distance[i] <= SeedDepth) || c.Seen[i] != 0) continue;
                var cell = new IntVec3(c.Bounds.minX + i % c.W, 0, c.Bounds.minZ + i / c.W);
                IntVec3 near = HorizonSpace.NearestPlayable(map, cell);
                if (!near.IsValid) continue;
                foreach (int shift in shifts)
                {
                    int at = map.cellIndices.CellToIndex(new IntVec3(near.x, 0, near.z + shift));
                    if (at < 0 || at >= discovered.Length || !discovered[at]) continue;
                    c.Seen[i] = 1;
                    seeded++;
                    break;
                }
            }
            return seeded;
        }

        private static void Look(Map map, MapState s, Cover c)
        {
            Sight[] sights = s.Sights;
            IReadOnlyList<IntVec3> boundary = HorizonSpace.BoundaryCells(map);
            if (sights.Length == 0 && boundary.Count > 0 && visible(map, boundary[0]) && visible(map, boundary[boundary.Count / 2]))
            {
                c.AllVisible = true;
                return;
            }
            bool full = c.AllVisible;
            c.AllVisible = false;
            c.Rays = 0;
            c.Serial++;
            (c.Before, c.Now) = (c.Now, c.Before);
            c.Now.Clear();
            CellRect edge = s.Stacked ? Edge(map, s) : CellRect.Empty;
            var boxes = new List<Box>();
            var dirty = new List<Box>();
            foreach (Sight sight in sights)
            {
                Sight v = sight;
                if (s.Stacked)
                {
                    if (!Compat_AsAboveSoBelow.LevelShiftAt(map, v.Origin, out v.Shift)) continue;
                    v.Origin.z -= v.Shift;
                    if (!edge.Contains(v.Origin)) continue;
                }
                if (!NearEdge(c, v.Origin, v.Radius + Band)) continue;
                var box = new Box(v.Origin.x - c.Bounds.minX - v.Radius, v.Origin.z - c.Bounds.minZ - v.Radius,
                    v.Origin.x - c.Bounds.minX + v.Radius, v.Origin.z - c.Bounds.minZ + v.Radius).Grown(0, c.W, c.H);
                if (box.Empty) continue;
                boxes.Add(box);
                if (Cast(map, c, v) || !c.Boxes.Contains(box)) dirty.Add(box);
            }
            var lostIn = new bool[c.Boxes.Count];
            foreach (int i in c.Before)
            {
                if (c.Mark[i] == c.Serial) continue;
                c.Seen[i] = 1;
                int x = i % c.W, z = i / c.W;
                for (int k = 0; k < c.Boxes.Count; k++)
                {
                    if (!c.Boxes[k].Has(x, z)) continue;
                    lostIn[k] = true;
                    break;
                }
            }
            for (int k = 0; k < c.Boxes.Count; k++)
            {
                if (lostIn[k] || !boxes.Contains(c.Boxes[k])) dirty.Add(c.Boxes[k]);
            }
            c.Boxes = boxes;
            LevelOf(c, s.ViewShift);
            foreach (Level l in c.PerLevel.Values)
            {
                if (full) l.Full = true;
                else if (!l.Full)
                {
                    l.Pending.AddRange(dirty);
                    if (l.Pending.Count > 64) l.Full = true;
                }
            }
            Flush(map, s, c, c.PerLevel[s.ViewShift], true);
        }

        private static void Flush(Map map, MapState s, Cover c, Level l, bool fade)
        {
            if (!l.Full && l.Pending.Count == 0) return;
            bool[] discovered = c.Hole ? Discovered(s) : null;
            bool[] view = c.Hole ? MergedView(s) : null;
            if (l.Full)
            {
                l.Full = false;
                l.Pending.Clear();
                Blend(map, c, l, new Box(0, 0, c.W - 1, c.H - 1), discovered, view, false);
                return;
            }
            foreach (Box b in Merge(l.Pending)) Blend(map, c, l, b, discovered, view, fade);
            l.Pending.Clear();
        }

        private static List<Box> Merge(List<Box> boxes)
        {
            var result = new List<Box>();
            foreach (Box box in boxes)
            {
                Box b = box;
                for (bool merged = true; merged;)
                {
                    merged = false;
                    for (int k = 0; k < result.Count; k++)
                    {
                        Box u = b.Union(result[k]);
                        if (!b.Meets(result[k]) || u.Area > (b.Area + result[k].Area) * 5 / 4) continue;
                        b = u;
                        result.RemoveAt(k);
                        merged = true;
                        break;
                    }
                }
                result.Add(b);
            }
            return result;
        }

        private static void Blend(Map map, Cover c, Level l, Box changed, bool[] discovered, bool[] view, bool fade)
        {
            int radius = blurRadius != null ? Mathf.Max(0, (int)blurRadius.GetValue(null)) : 2, passes = blurPasses != null ? Mathf.Max(1, (int)blurPasses.GetValue(null)) : 2;
            int reach = radius * passes + 1;
            Box write = changed.Grown(reach, c.W, c.H), read = write.Grown(reach, c.W, c.H);
            float[] raw = c.Raw, scratch = c.Scratch;
            for (int z = read.Z0; z <= read.Z1; z++)
            {
                for (int x = read.X0; x <= read.X1; x++)
                {
                    int i = z * c.W + x;
                    raw[i] = c.Outside[i] ? (c.Seen[i] == 2 ? 0f : 1f) : c.Near[i] ? (Shown(map, c, l, x, z, view) ? 0f : 1f) : 1f;
                }
            }
            if (radius > 0)
            {
                float inv = 1f / (radius * 2 + 1);
                for (int p = 0; p < passes; p++)
                {
                    for (int z = read.Z0; z <= read.Z1; z++) BlurSpan(raw, scratch, z * c.W, 1, read.X0, read.X1, radius, inv);
                    for (int x = read.X0; x <= read.X1; x++) BlurSpan(scratch, raw, x, c.W, read.Z0, read.Z1, radius, inv);
                }
            }
            float half = Mathf.Max(0.001f, edgeWidth != null ? (float)edgeWidth.GetValue(null) : 0.22f) * 0.5f;
            float from = (edgeCenter != null ? (float)edgeCenter.GetValue(null) : 0.52f) - half, scale = 1f / (half * 2f);
            for (int z = write.Z0; z <= write.Z1; z++)
            {
                for (int x = write.X0; x <= write.X1; x++)
                {
                    int i = z * c.W + x;
                    bool inner = c.Hole && c.Near[i];
                    if (!c.Outside[i] && !inner) continue;
                    float t = (raw[i] - from) * scale;
                    float v = t <= 0f ? 0f : t >= 1f ? 1f : t * t * (3f - 2f * t);
                    bool known;
                    if (c.Outside[i]) known = c.Seen[i] != 0;
                    else
                    {
                        int at = map.cellIndices.CellToIndex(MapCell(c, l.Shift, x, z));
                        known = discovered == null || at < 0 || at >= discovered.Length || discovered[at];
                    }
                    l.Target[i] = v;
                    l.Unknown[i] = !known;
                    if (fade) continue;
                    l.Shown[i] = v;
                    byte a = (byte)(v * 255f);
                    l.Fog[i * 4 + 3] = a;
                    l.Undiscovered[i * 4 + 3] = known ? (byte)0 : a;
                }
            }
            c.Blurred += read.Area;
            if (fade) l.Fading = l.Fading.Empty ? write : l.Fading.Union(write);
            else l.Dirty = l.UndiscoveredDirty = true;
        }

        private static void Step(Cover c, Level l)
        {
            float now = Time.realtimeSinceStartup;
            float dt = l.Clock < 0f ? 0f : Mathf.Clamp(now - l.Clock, 0f, 0.25f);
            l.Clock = now;
            if (l.Fading.Empty) return;
            var watch = Stopwatch.StartNew();
            float up = dt / Mathf.Max(0.0001f, fadeIn != null ? (float)fadeIn.GetValue(null) : 0.45f);
            float down = dt / Mathf.Max(0.0001f, fadeOut != null ? (float)fadeOut.GetValue(null) : 0.25f);
            Box b = l.Fading;
            bool moving = false;
            for (int z = b.Z0; z <= b.Z1; z++)
            {
                for (int x = b.X0; x <= b.X1; x++)
                {
                    int i = z * c.W + x;
                    float shown = l.Shown[i], target = l.Target[i], d = target - shown;
                    if (d > 0.0005f) shown = Mathf.Min(target, shown + up);
                    else if (d < -0.0005f) shown = Mathf.Max(target, shown - down);
                    else shown = target;
                    l.Shown[i] = shown;
                    if (shown != target) moving = true;
                    byte a = (byte)(shown * 255f), u = l.Unknown[i] ? a : (byte)0;
                    if (l.Fog[i * 4 + 3] != a)
                    {
                        l.Fog[i * 4 + 3] = a;
                        l.Dirty = true;
                    }
                    if (l.Undiscovered[i * 4 + 3] != u)
                    {
                        l.Undiscovered[i * 4 + 3] = u;
                        l.UndiscoveredDirty = true;
                    }
                }
            }
            if (!moving) l.Fading = Box.None;
            c.Steps++;
            c.StepMs = watch.Elapsed.TotalMilliseconds;
        }

        private static bool Shown(Map map, Cover c, Level l, int x, int z, bool[] view)
        {
            IntVec3 cell = MapCell(c, l.Shift, x, z);
            if (view == null) return visible(map, cell);
            int at = map.cellIndices.CellToIndex(cell);
            return at >= 0 && at < view.Length && view[at];
        }

        private static void BlurSpan(float[] src, float[] dst, int origin, int stride, int s0, int e0, int radius, float inv)
        {
            float sum = src[origin + s0 * stride] * (radius + 1);
            for (int k = 1; k <= radius; k++) sum += src[origin + Mathf.Min(s0 + k, e0) * stride];
            for (int j = s0; j <= e0; j++)
            {
                dst[origin + j * stride] = sum * inv;
                sum += src[origin + Mathf.Min(j + radius + 1, e0) * stride] - src[origin + Mathf.Max(j - radius, s0) * stride];
            }
        }

        private static bool NearEdge(Cover c, IntVec3 p, int r)
        {
            int x0 = (p.x - r) >> BucketShift, x1 = (p.x + r) >> BucketShift, z0 = (p.z - r) >> BucketShift, z1 = (p.z + r) >> BucketShift;
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    if (c.Edges.Contains(Bucket(x, z))) return true;
                }
            }
            return false;
        }

        private static long Bucket(int x, int z) => ((long)x << 32) ^ (uint)z;

        private static bool Cast(Map map, Cover c, Sight v)
        {
            bool fresh = false;
            int r = v.Radius, rays = Mathf.Max(16, Mathf.CeilToInt(3f * Mathf.PI * r));
            float ox = v.Origin.x + 0.5f, oz = v.Origin.z + 0.5f;
            for (int k = 0; k < rays; k++)
            {
                float a = k * 2f * Mathf.PI / rays;
                if (v.Cone && Mathf.Abs(Mathf.DeltaAngle(a * Mathf.Rad2Deg, v.Facing * Mathf.Rad2Deg)) > v.Half * Mathf.Rad2Deg) continue;
                float dx = Mathf.Cos(a), dz = Mathf.Sin(a);
                int ex = Mathf.FloorToInt(ox + dx * r) - c.Bounds.minX, ez = Mathf.FloorToInt(oz + dz * r) - c.Bounds.minZ;
                if (ex >= 0 && ez >= 0 && ex < c.W && ez < c.H && c.Playable[ez * c.W + ex]) continue;
                c.Rays++;
                int last = -1;
                for (float t = 0.5f; t <= r; t += 0.5f)
                {
                    int lx = Mathf.FloorToInt(ox + dx * t) - c.Bounds.minX, lz = Mathf.FloorToInt(oz + dz * t) - c.Bounds.minZ;
                    if (lx < 0 || lz < 0 || lx >= c.W || lz >= c.H) break;
                    int i = lz * c.W + lx;
                    if (i == last) continue;
                    last = i;
                    if (c.Playable[i])
                    {
                        if (!visible(map, MapCell(c, v.Shift, lx, lz))) break;
                        continue;
                    }
                    if (!c.Outside[i]) break;
                    if (c.Mark[i] != c.Serial)
                    {
                        c.Mark[i] = c.Serial;
                        c.Now.Add(i);
                        if (c.Seen[i] != 2) fresh = true;
                        c.Seen[i] = 2;
                    }
                    if (c.Rock[i] && !v.OverRock) break;
                }
            }
            return fresh;
        }

        private static int PlanesQueue()
        {
            if (planesQueue < 0)
            {
                int q = Mathf.Max(MatBases.FogOfWar.renderQueue, MatBases.LightOverlay.renderQueue);
                q = Mathf.Max(q, Mathf.Max(MatBases.EdgeShadow.renderQueue, Mathf.Max(MatBases.SunShadow.renderQueue, MatBases.SunShadowFade.renderQueue)));
                if (MatBases.Darkness != null) q = Mathf.Max(q, MatBases.Darkness.renderQueue);
                planesQueue = q + 10;
            }
            return planesQueue;
        }

        private static Material PlanesOf(Map map, MapState s)
        {
            if (s.Planes == null) s.Planes = new Material(map.MapEdgeMaterial) { renderQueue = PlanesQueue(), name = "EH.SurveillanceShift.planes" };
            return s.Planes;
        }

        private static void Upload(Cover c, Level l)
        {
            if (l.FogTexture == null)
            {
                l.FogTexture = new Texture2D(c.W, c.H, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "EH.SurveillanceShift.fog" };
                l.UndiscoveredTexture = new Texture2D(c.W, c.H, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "EH.SurveillanceShift.undiscovered" };
                l.UndiscoveredMaterial = new Material(ShaderDatabase.Transparent) { name = "EH.SurveillanceShift.undiscovered", mainTexture = l.UndiscoveredTexture, color = Color.white, renderQueue = UndiscoveredQueue };
                l.Dirty = l.UndiscoveredDirty = true;
            }
            if (!l.Dirty && !l.UndiscoveredDirty) return;
            var watch = Stopwatch.StartNew();
            if (l.Dirty)
            {
                l.FogTexture.SetPixelData(l.Fog, 0);
                l.FogTexture.Apply(false);
            }
            if (l.UndiscoveredDirty)
            {
                l.UndiscoveredTexture.SetPixelData(l.Undiscovered, 0);
                l.UndiscoveredTexture.Apply(false);
            }
            l.Dirty = l.UndiscoveredDirty = false;
            c.Uploads++;
            c.UploadMs = watch.Elapsed.TotalMilliseconds;
        }

        private static void DrawCover(Map map, CellRect view)
        {
            if (!on || broken || coverBroken || map == null) return;
            try
            {
                if (!maps.TryGetValue(map, out MapState s) || !s.Covered) return;
                bool planning = !limitedNow();
                if (planning && (planningActive == null || !planningActive() || !planKeepsUndiscovered())) return;
                Cover c = s.Cover;
                IntVec3 shift = HorizonView.DrawingShift;
                s.ViewShift = shift.z;
                int layer = drawLayer != null ? (int)drawLayer.GetValue(null) : 0;
                if (c == null || s.Stale)
                {
                    CellRect edge = Edge(map, s);
                    if (edge.Area > 0) IntegrationClippers.Draw(map, edge.MovedBy(shift.ToIntVec2), 0, PlanesOf(map, s));
                }
                else
                {
                    if (c.AllVisible && !planning) return;
                    Level l = LevelOf(c, shift.z);
                    Flush(map, s, c, l, false);
                    bool fading = !l.Fading.Empty;
                    Step(c, l);
                    int uploads = c.Uploads;
                    Upload(c, l);
                    if (fading) c.FadeMaxMs = Math.Max(c.FadeMaxMs, c.StepMs + (c.Uploads != uploads ? c.UploadMs : 0.0));
                    if (planning)
                    {
                        Graphics.DrawMesh(c.Mesh, new Vector3(shift.x, altitude + 0.002f, shift.z), Quaternion.identity, l.UndiscoveredMaterial, layer);
                        IntegrationClippers.Draw(map, c.Bounds.MovedBy(shift.ToIntVec2), 0, PlanesOf(map, s));
#if EH_DEV
                        PlanDrawn++;
#endif
                        return;
                    }
                    Material fog;
                    if (createGrade != null && usesGrade())
                    {
                        fog = l.Grade ?? (l.Grade = createGrade("EH.SurveillanceShift.grade", l.FogTexture, GradeQueue));
                        applyGrade(fog, gradeBlur());
                    }
                    else fog = l.Hardcore ?? (l.Hardcore = new Material(ShaderDatabase.Transparent) { name = "EH.SurveillanceShift.hardcore", mainTexture = l.FogTexture, color = Color.white, renderQueue = GradeQueue });
                    Graphics.DrawMesh(c.Mesh, new Vector3(shift.x, altitude, shift.z), Quaternion.identity, fog, layer);
                    if (createGrade == null || usesUndiscovered())
                        Graphics.DrawMesh(c.Mesh, new Vector3(shift.x, altitude + 0.002f, shift.z), Quaternion.identity, l.UndiscoveredMaterial, layer);
                    IntegrationClippers.Draw(map, c.Bounds.MovedBy(shift.ToIntVec2), 0, PlanesOf(map, s));
                }
#if EH_DEV
                CoverDrawn++;
#endif
            }
            catch (Exception ex)
            {
                FailCover("drawing the cover failed", ex);
            }
        }

        private static void FailCover(string what, Exception ex)
        {
            if (!coverBroken) Log.Error(IntegrationLog.Prefix + "Surveillance Shift: " + what + "; Endless Horizon steps aside from maps in its limited awareness for this session. " + ex);
            coverBroken = true;
            Detail = "on: the land outside is not drawn while its limited awareness is on (" + what + ", see the log)";
            HorizonInfo.Report(Owner, "fog", Detail);
        }

        private static void Free(MapState s)
        {
            Release(s.Cover);
            s.Cover = null;
            if (s.Planes != null) UnityEngine.Object.Destroy(s.Planes);
            s.Planes = null;
            foreach (Mesh m in s.BandQuads.Values) if (m != null) UnityEngine.Object.Destroy(m);
            s.BandQuads.Clear();
        }

        private static void Release(Cover c)
        {
            if (c == null) return;
            if (c.Mesh != null) UnityEngine.Object.Destroy(c.Mesh);
            c.Mesh = null;
            foreach (Level l in c.PerLevel.Values)
            {
                foreach (UnityEngine.Object o in new UnityEngine.Object[] { l.Grade, l.Hardcore, l.UndiscoveredMaterial, l.FogTexture, l.UndiscoveredTexture })
                {
                    if (o != null) UnityEngine.Object.Destroy(o);
                }
                l.Grade = l.Hardcore = l.UndiscoveredMaterial = null;
                l.FogTexture = l.UndiscoveredTexture = null;
            }
            c.PerLevel.Clear();
        }

        private static CellRect Edge(Map map, MapState s)
        {
            IReadOnlyList<IntVec3> boundary = HorizonSpace.BoundaryCells(map);
            if (ReferenceEquals(boundary, s.Boundary)) return s.Edge;
            s.Boundary = boundary;
            if (boundary == null || boundary.Count == 0) return s.Edge = CellRect.Empty;
            int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
            foreach (IntVec3 c in boundary)
            {
                if (c.x < minX) minX = c.x;
                if (c.x > maxX) maxX = c.x;
                if (c.z < minZ) minZ = c.z;
                if (c.z > maxZ) maxZ = c.z;
            }
            return s.Edge = CellRect.FromLimits(minX, minZ, maxX, maxZ);
        }

        private static void Break(string what, Exception ex)
        {
            if (!broken) Log.Error(IntegrationLog.Prefix + "Surveillance Shift: " + what + "; the land outside is drawn as without it for this session. " + ex);
            broken = true;
            Detail = "off: " + what + " (see the log)";
            HorizonInfo.Report(Owner, "fog", Detail);
            if (Current.Game == null) return;
            foreach (Map map in Find.Maps)
            {
                try
                {
                    if (map == null || !maps.TryGetValue(map, out MapState s)) continue;
                    s.Covered = false;
                    if (!s.Aside) continue;
                    HorizonView.SetExternalDrawing(map, Runtime, false);
                    s.Aside = false;
                }
                catch (Exception inner)
                {
                    Log.Error(IntegrationLog.Prefix + "Surveillance Shift: handing map " + map?.uniqueID + " back failed. " + inner);
                }
            }
        }
    }
}
