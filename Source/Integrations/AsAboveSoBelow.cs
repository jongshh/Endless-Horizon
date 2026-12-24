using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_AsAboveSoBelow
    {
        private const string Owner = "asabovesobelow", Runtime = "jongsh.endlesshorizon";
        private const float FarSides = 4000f;

        internal static string Detail { get; private set; } = "off: not set up";
        private static bool on, broken;

        private static Func<Map, bool> isStacked;
        private static Func<Map, int> groundBand, bandTotal, bandShown;
        private static Func<Map, int, CellRect> bandRect;
        private static Func<Map, IntVec3, bool> gutterAt;
        private static AccessTools.FieldRef<object, LayerSubMesh> belowMesh;
        private static AccessTools.FieldRef<object, Vector3> belowOffset;
        private static readonly AccessTools.FieldRef<SectionLayer, Section> layerSection = AccessTools.FieldRefAccess<SectionLayer, Section>("section");
        private static readonly AccessTools.FieldRef<MapDrawer, Map> drawerMap = AccessTools.FieldRefAccess<MapDrawer, Map>("map");

        private sealed class Stack
        {
            internal bool Checked, Banded, Managed, Refused;
            internal int CheckedFrame = -1000, Ring = -1;
            internal CellRect? Footprint;
            internal int LastBand = -1;
            internal readonly Dictionary<int, HashSet<IntVec2>> Pending = new Dictionary<int, HashSet<IntVec2>>();
        }

        private static readonly ConditionalWeakTable<Map, Stack> stacks = new ConditionalWeakTable<Map, Stack>();

        private struct CurtainCut
        {
            internal bool Active;
            internal float South, North, SouthEnd, NorthStart;
        }

        private static CurtainCut curtainCut;

        internal static string Enable(Harmony harmony)
        {
            on = false;
            Type bands = AccessTools.TypeByName("AsAboveSoBelow.ABBands"), view = AccessTools.TypeByName("AsAboveSoBelow.ABBandView");
            Type curtain = AccessTools.TypeByName("AsAboveSoBelow.ABBandCurtain");
            if (bands == null || view == null || curtain == null) return "As above, So below II types not found";
            try
            {
                isStacked = Static<Func<Map, bool>>(bands, "Banded");
                groundBand = Static<Func<Map, int>>(bands, "SurfaceBand");
                bandTotal = Static<Func<Map, int>>(bands, "BandCount");
                bandRect = Static<Func<Map, int, CellRect>>(bands, "RectOfBand");
                bandShown = Static<Func<Map, int>>(view, "RenderBand");
            }
            catch (Exception ex)
            {
                return "its band queries are not as expected: " + ex.GetType().Name;
            }
            MethodInfo curtainDraw = AccessTools.Method(curtain, "Draw", new[] { typeof(Map) });
            MethodInfo[] curtainParts = { AccessTools.Method(curtain, "DrawQuad"), AccessTools.Method(curtain, "DrawExteriorStamp") };
            if (curtainDraw == null || !Array.TrueForAll(curtainParts, m => HasParameter(m, "bottom", typeof(float)) && HasParameter(m, "top", typeof(float))))
                return "its curtain is not as expected";
            try
            {
                harmony.Patch(AccessTools.Method(typeof(MapDrawer), nameof(MapDrawer.DrawMapMesh)),
                    prefix: new HarmonyMethod(typeof(Compat_AsAboveSoBelow), nameof(FramePrefix)) { priority = Priority.First });
                harmony.Patch(curtainDraw, prefix: Patch(nameof(CurtainOpen)), finalizer: Patch(nameof(CurtainClose)));
                foreach (MethodInfo part in curtainParts) harmony.Patch(part, prefix: Patch(nameof(CurtainPart)));
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "As above, So below II could not be set up and stays off. " + ex);
                return "setup failed: " + ex.GetType().Name;
            }
            Optional(harmony, bands);
            observed = observed ?? HorizonInfo.Observe(Owner, Changed);
            broken = false;
            on = true;
            Detail = "on: the ring is built around the surface level and drawn around the level in view; nothing underground"
                + (pictures ? "; the levels below are its pictures of each floor (3.0)" : "");
            HorizonInfo.Report(Owner, "levels", Detail);
            return null;
        }

        private static bool pictures;

        private static void Optional(Harmony harmony, Type bands)
        {
            pictures = AccessTools.TypeByName("AsAboveSoBelow.ABStacked") != null;
            if (pictures)
            {
                Log.Message(IntegrationLog.Prefix + "As above, So below II draws the levels below as pictures of each floor (3.0): its older lighting, edge fog and copies of the levels below are not there to follow.");
                Pictures(harmony);
                FleckMirror(harmony);
                Camera(harmony);
                LeaveZoneAndMouse(harmony);
                return;
            }
            try
            {
                Type lighting = AccessTools.TypeByName("AsAboveSoBelow.SectionLayer_ABBelowLighting");
                MethodInfo draw = lighting == null ? null : AccessTools.DeclaredMethod(lighting, "DrawLayer");
                FieldInfo mesh = lighting == null ? null : AccessTools.Field(lighting, "mesh"), offset = lighting == null ? null : AccessTools.Field(lighting, "offset");
                if (draw != null && mesh?.FieldType == typeof(LayerSubMesh) && offset?.FieldType == typeof(Vector3))
                {
                    belowMesh = AccessTools.FieldRefAccess<object, LayerSubMesh>(mesh);
                    belowOffset = AccessTools.FieldRefAccess<object, Vector3>(offset);
                    harmony.Patch(draw, prefix: Patch(nameof(LightingPrefix)));
                }
                else Log.Message(IntegrationLog.Prefix + "As above, So below II: its lighting of lower levels changed; it is drawn as it is at the level's edge.");
            }
            catch (Exception ex)
            {
                belowMesh = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: following its lighting of lower levels could not be set up; it is drawn as it is. " + ex);
            }
            try
            {
                gutterAt = Static<Func<Map, IntVec3, bool>>(bands, "InGutter");
                Type belowLayer = AccessTools.TypeByName("AsAboveSoBelow.SectionLayer_ABBelowV2");
                MethodInfo edgeFog = belowLayer == null ? null : AccessTools.Method(belowLayer, "FoggedForView");
                if (edgeFog?.ReturnType == typeof(bool) && HasParameter(edgeFog, "map", typeof(Map)) && HasParameter(edgeFog, "b", typeof(IntVec3)))
                    harmony.Patch(edgeFog, postfix: Patch(nameof(EdgeFogPostfix)));
                else Log.Message(IntegrationLog.Prefix + "As above, So below II: its fog at the map's edge changed; it stays next to the ring.");
            }
            catch (Exception ex)
            {
                gutterAt = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: leaving out its fog at the map's edge could not be set up; it stays next to the ring. " + ex);
            }
            FleckMirror(harmony);
            DirtyUp(harmony);
            Camera(harmony);
            LeaveZoneAndMouse(harmony);
        }

        private static void DirtyUp(Harmony harmony)
        {
            try
            {
                Type up = AccessTools.TypeByName("AsAboveSoBelow.Patch_MapDrawer_ABMirrorDirtyUp");
                MethodInfo postfix = up == null ? null : AccessTools.DeclaredMethod(up, "Postfix");
                if (postfix != null && postfix.IsStatic && postfix.ReturnType == typeof(void))
                    harmony.Patch(postfix, prefix: new HarmonyMethod(typeof(Compat_AsAboveSoBelow), nameof(DirtyUpPrefix)));
                else Log.Message(IntegrationLog.Prefix + "As above, So below II: its passing of redraws to the levels above changed; a level above may make its edge again at once when first looked at.");
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping its copies of the surface's edge from being passed up could not be set up; a level above may make its edge again at once when first looked at. " + ex);
            }
        }

        private static int marking;

        public static bool DirtyUpPrefix() => marking <= 0;

        private static void FleckMirror(Harmony harmony)
        {
            try
            {
                Type mirror = AccessTools.TypeByName("AsAboveSoBelow.ABFleckMirror");
                MethodInfo core = mirror == null ? null : AccessTools.Method(mirror, "MirrorCore", new[] { typeof(Map), typeof(FleckCreationData) });
                if (core != null && core.IsStatic && core.ReturnType == typeof(void))
                    harmony.Patch(core, prefix: new HarmonyMethod(typeof(Compat_AsAboveSoBelow), nameof(MirrorPrefix)));
                else Log.Message(IntegrationLog.Prefix + "As above, So below II: its copying of flecks between levels changed; a level may show copies of the flecks EH shows outside.");
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the flecks EH shows outside off its levels could not be set up; a level may show copies of them. " + ex);
            }
        }

        public static bool MirrorPrefix() => IntegrationFlecks.Outside <= 0;

        private static AccessTools.FieldRef<CameraDriver, Vector3> cameraPos;
        private static AccessTools.FieldRef<CameraDriver, float> cameraSize;
        private static Action<CameraDriver> cameraApply;
        private static Func<bool> calibrating;

        private static void Camera(Harmony harmony)
        {
            try
            {
                Type clamp = AccessTools.TypeByName("AsAboveSoBelow.Patch_CameraDriver_ABClampToBand");
                Type limits = AccessTools.TypeByName("AsAboveSoBelow.ABCameraBounds");
                MethodInfo postfix = clamp == null ? null : AccessTools.DeclaredMethod(clamp, "Postfix");
                FieldInfo unlocked = limits == null ? null : AccessTools.Field(limits, "CalibrationUnlocked");
                MethodInfo apply = AccessTools.Method(typeof(CameraDriver), "ApplyPositionToGameObject");
                ParameterInfo[] taken = postfix?.GetParameters();
                if (postfix == null || !postfix.IsStatic || taken.Length == 0 || taken[0].ParameterType != typeof(CameraDriver)
                    || unlocked == null || !unlocked.IsStatic || unlocked.FieldType != typeof(bool) || apply == null)
                {
                    Log.Message(IntegrationLog.Prefix + "As above, So below II: its camera limits changed; the camera may see past the ring north and south of a level.");
                    return;
                }
                calibrating = System.Linq.Expressions.Expression.Lambda<Func<bool>>(System.Linq.Expressions.Expression.Field(null, unlocked)).Compile();
                cameraPos = AccessTools.FieldRefAccess<CameraDriver, Vector3>("rootPos");
                cameraSize = AccessTools.FieldRefAccess<CameraDriver, float>("rootSize");
                cameraApply = AccessTools.MethodDelegate<Action<CameraDriver>>(apply);
                harmony.Patch(postfix, postfix: Patch(nameof(CameraPostfix)));
            }
            catch (Exception ex)
            {
                cameraPos = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the camera within the ring could not be set up; it may see past the ring north and south of a level. " + ex);
            }
        }

        public static void CameraPostfix(CameraDriver __0)
        {
            CameraDriver driver = __0;
            if (cameraPos == null || !on || broken || driver == null) return;
            try
            {
                if (Current.ProgramState != ProgramState.Playing || Scribe.mode != LoadSaveMode.Inactive || calibrating()) return;
                Map map = Find.CurrentMap;
                if (map == null || !Banded(map, out Stack s) || !s.Managed || !Presenting() || !HorizonInfo.IsActive(map)) return;
                int band = bandShown(map), ring = HorizonInfo.RingWidth(map);
                if (band < groundBand(map) || ring <= 0) return;
                CellRect rows = bandRect(map, band);
                Vector3 pos = cameraPos(driver);
                float z = KeepWithin(cameraSize(driver), pos.z, rows.minZ - ring, rows.maxZ + 1 + ring);
                if (z == pos.z) return;
                pos.z = z;
                cameraPos(driver) = pos;
                cameraApply(driver);
            }
            catch (Exception ex)
            {
                cameraPos = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the camera within the ring failed; for this session it may see past the ring north and south of a level. " + ex);
            }
        }

        internal static float KeepWithin(float size, float z, float south, float north)
        {
            float lo = south + size, hi = north - size;
            if (lo > hi) return z;
            return z < lo ? lo : z > hi ? hi : z;
        }

        private static T Static<T>(Type owner, string name) where T : Delegate
        {
            ParameterInfo[] wanted = typeof(T).GetMethod("Invoke").GetParameters();
            MethodInfo method = AccessTools.Method(owner, name, Array.ConvertAll(wanted, p => p.ParameterType));
            if (method == null || !method.IsStatic) throw new MissingMethodException(owner.FullName, name);
            return (T)method.CreateDelegate(typeof(T));
        }

        private static bool HasParameter(MethodInfo method, string name, Type type)
        {
            if (method == null) return false;
            foreach (ParameterInfo parameter in method.GetParameters())
                if (parameter.Name == name && parameter.ParameterType == type) return true;
            return false;
        }

        private static HarmonyMethod Patch(string method) => new HarmonyMethod(typeof(Compat_AsAboveSoBelow), method);

        private static bool Presenting() => on && !broken && HorizonExtensions.StateOf(Owner) == "active";

        private static bool Banded(Map map, out Stack s)
        {
            s = stacks.GetValue(map, _ => new Stack());
            int frame = Time.frameCount;
            if (s.Banded || frame - s.CheckedFrame < 120) return s.Banded;
            s.CheckedFrame = frame;
            s.Banded = isStacked(map);
            return s.Banded;
        }

        internal static bool Stacked(Map map) => on && !broken && map != null && Banded(map, out _);

        internal static bool LevelInView(Map map, out CellRect band, out int shift)
        {
            band = CellRect.Empty;
            shift = 0;
            if (!RingShown(map) || !Banded(map, out Stack s) || !s.Managed) return false;
            int shown = bandShown(map), surface = groundBand(map);
            if (shown < surface) return false;
            band = bandRect(map, shown);
            shift = band.minZ - bandRect(map, surface).minZ;
            return true;
        }

        internal static List<int> LevelShifts(Map map)
        {
            var shifts = new List<int>();
            if (!on || broken || map == null || !Banded(map, out Stack s) || !s.Managed) return shifts;
            int surface = groundBand(map), total = bandTotal(map);
            int ground = bandRect(map, surface).minZ;
            for (int b = surface; b < total; b++) shifts.Add(bandRect(map, b).minZ - ground);
            return shifts;
        }

        internal static bool LevelShiftAt(Map map, IntVec3 cell, out int shift)
        {
            shift = 0;
            if (!on || broken || map == null || !Banded(map, out Stack s) || !s.Managed) return false;
            int surface = groundBand(map), total = bandTotal(map);
            CellRect ground = bandRect(map, surface);
            for (int b = surface; b < total; b++)
            {
                CellRect r = bandRect(map, b);
                if (cell.z < r.minZ || cell.z > r.maxZ) continue;
                shift = r.minZ - ground.minZ;
                return true;
            }
            return false;
        }

        private static void Manage(Map map, Stack s)
        {
            int ring = HorizonInfo.RingWidth(map);
            if (s.Refused || s.Managed && s.Ring == ring) return;
            CellRect surface = bandRect(map, groundBand(map));
            float x0 = surface.minX - FarSides, x1 = surface.maxX + 1 + FarSides, z0 = surface.minZ - ring, z1 = surface.maxZ + 1 + ring;
            var area = new List<Vector2> { new Vector2(x0, z0), new Vector2(x1, z0), new Vector2(x1, z1), new Vector2(x0, z1) };
            if (!HorizonSpace.SetRegion(map, Runtime, c => surface.Contains(c), area) || !HorizonView.SetExternalDrawing(map, Runtime, true))
            {
                s.Refused = true;
                Log.Message(IntegrationLog.Prefix + "As above, So below II: another mod already shapes or draws map " + map.uniqueID + "; Endless Horizon leaves it as that mod has it.");
                HorizonView.SetExternalDrawing(map, Runtime, false);
                return;
            }
            s.Managed = true;
            s.Ring = ring;
            HorizonInfo.Report(Owner, "map " + map.uniqueID, $"surface level z {surface.minZ}-{surface.maxZ}, {bandTotal(map) - 1 - groundBand(map)} levels above, {groundBand(map)} below");
        }

        private static void Release(Map map, Stack s)
        {
            if (!s.Managed) return;
            HorizonView.SetExternalDrawing(map, Runtime, false);
            HorizonSpace.ClearRegion(map, Runtime);
            s.Managed = false;
        }

        private static void FramePrefix(MapDrawer __instance)
        {
            if (!on || broken) return;
            try
            {
                Map map = drawerMap(__instance);
                if (map == null || !Banded(map, out Stack s)) return;
                if (!Presenting())
                {
                    Release(map, s);
                    return;
                }
                Manage(map, s);
                if (!s.Managed) return;
                int band = bandShown(map), surface = groundBand(map);
                bool settled = band == s.LastBand;
                s.LastBand = band;
                CellRect level = bandRect(map, band);
                int from = DrawsFrom();
                try
                {
                    if (band < surface)
                    {
                        IntegrationClippers.Draw(map, level, 0);
                        return;
                    }
                    int shift = level.minZ - bandRect(map, surface).minZ, above = band - surface;
                    HorizonView.DrawLevel(map, IntegrationCamera.View(), above <= HorizonInfo.LevelCount(map) ? above : 0, shift);
                    if (!HorizonInfo.FogShown(map)) IntegrationClippers.Draw(map, level, HorizonInfo.RingWidth(map));
                    if (above > 0 && settled) MarkPending(map, s, band);
                }
                finally
                {
                    ViewOnlyFrom(from);
                }
            }
            catch (Exception ex)
            {
                Break("drawing the ring around the level in view failed", ex);
            }
        }

        private static Func<int> drawsQueued;
        private static Func<int, Waylith.Graphics.Meshes.Mesh> drawnMesh;
        private static System.Threading.Lock drawsLock;
        private static HashSet<Waylith.Graphics.Meshes.Mesh> viewOnly, shared;
        private static Func<bool> picturesInstalled, picturesOn;
        private static bool viewOnlyBroken;

        internal static Action<Map, CellRect> FloorDrawn;

        private static void Pictures(Harmony harmony)
        {
            try
            {
                Type waylith = AccessTools.TypeByName("AsAboveSoBelow.ABStackedWaylith"), stacked = AccessTools.TypeByName("AsAboveSoBelow.ABStacked");
                Type state = waylith == null ? null : AccessTools.Inner(waylith, "State");
                var meshes = (state == null ? null : AccessTools.Field(state, "viewOnlyMeshes"))?.GetValue(null) as HashSet<Waylith.Graphics.Meshes.Mesh>;
                MethodInfo installed = waylith == null ? null : AccessTools.PropertyGetter(waylith, "Installed");
                MethodInfo shown = stacked == null ? null : AccessTools.PropertyGetter(stacked, "On");
                Type submission = typeof(Waylith.Rendering.MeshDrawSubmission);
                FieldInfo commands = AccessTools.Field(submission, "Commands"), sync = AccessTools.Field(submission, "SyncRoot");
                if (meshes == null || installed?.ReturnType != typeof(bool) || !installed.IsStatic || shown?.ReturnType != typeof(bool) || !shown.IsStatic
                    || commands == null || !commands.IsStatic || sync?.FieldType != typeof(System.Threading.Lock) || !sync.IsStatic)
                    Log.Message(IntegrationLog.Prefix + "As above, So below II: its pictures of the levels below, or the game's list of draws, are not as expected; the ring of the level in view may show in them.");
                else
                {
                    picturesInstalled = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), installed);
                    picturesOn = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), shown);
                    MemberExpression list = Expression.Field(null, commands);
                    drawsQueued = Expression.Lambda<Func<int>>(Expression.Property(list, "Count")).Compile();
                    ParameterExpression i = Expression.Parameter(typeof(int), "i");
                    Expression mesh = Expression.Property(Expression.Property(Expression.Property(list, "Item", i), "Command"), "Mesh");
                    drawnMesh = Expression.Lambda<Func<int, Waylith.Graphics.Meshes.Mesh>>(mesh, i).Compile();
                    drawsLock = (System.Threading.Lock)sync.GetValue(null);
                    shared = SharedMeshes();
                    viewOnly = meshes;
                }
            }
            catch (Exception ex)
            {
                viewOnly = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the ring of the level in view out of its pictures of the levels below could not be set up; it may show in them. " + ex);
            }
            try
            {
                Type cull = AccessTools.TypeByName("AsAboveSoBelow.ABStackedCull");
                MethodInfo things = cull == null ? null : AccessTools.DeclaredMethod(cull, "DrawThings", new[] { typeof(Map), typeof(int) });
                if (things != null && things.IsStatic && HasParameter(things, "map", typeof(Map)) && HasParameter(things, "band", typeof(int)))
                    harmony.Patch(things, postfix: Patch(nameof(FloorThingsPostfix)));
                else Log.Message(IntegrationLog.Prefix + "As above, So below II: its drawing of a level below changed; what EH cuts to the level in view (Surveillance Shift's fog) is not drawn over the levels below.");
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "As above, So below II: drawing over its pictures of the levels below could not be set up; what EH cuts to the level in view (Surveillance Shift's fog) is not drawn there. " + ex);
            }
        }

        private static HashSet<Waylith.Graphics.Meshes.Mesh> SharedMeshes()
        {
            var meshes = new HashSet<Waylith.Graphics.Meshes.Mesh>();
            void Add(object value)
            {
                if (value is Mesh m && m.EngineMesh != null) meshes.Add(m.EngineMesh);
            }
            foreach (FieldInfo f in typeof(MeshPool).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                object value = f.GetValue(null);
                if (value is Mesh[] array) foreach (Mesh m in array) Add(m);
                else if (value is System.Collections.IDictionary pool) foreach (object m in pool.Values) Add(m);
                else Add(value);
            }
            return meshes;
        }

        private static int DrawsFrom()
        {
            if (viewOnly == null || viewOnlyBroken) return -1;
            try
            {
                if (!picturesInstalled() || !picturesOn() || Waylith.Rendering.MeshDrawSubmission.IsCapturing) return -1;
                using (drawsLock.EnterScope()) return drawsQueued();
            }
            catch (Exception ex)
            {
                ViewOnlyFailed(ex);
                return -1;
            }
        }

        private static void ViewOnlyFrom(int from)
        {
            if (from < 0 || viewOnlyBroken) return;
            try
            {
                using (drawsLock.EnterScope())
                {
                    int to = drawsQueued();
                    for (int i = from; i < to; i++)
                    {
                        Waylith.Graphics.Meshes.Mesh mesh = drawnMesh(i);
                        if (mesh == null || shared.Contains(mesh)) continue;
                        viewOnly.Add(mesh);
                    }
                }
            }
            catch (Exception ex)
            {
                ViewOnlyFailed(ex);
            }
        }

        private static void ViewOnlyFailed(Exception ex)
        {
            viewOnlyBroken = true;
            Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the ring of the level in view out of its pictures of the levels below failed; it may show in them. " + ex);
        }

        private static void FloorThingsPostfix(Map map, int band)
        {
            Action<Map, CellRect> drawn = FloorDrawn;
            if (drawn == null || !on || broken || map == null || !pictures) return;
            try
            {
                if (!Banded(map, out Stack s) || !s.Managed || !Presenting()) return;
                drawn(map, bandRect(map, band));
            }
            catch (Exception ex)
            {
                FloorDrawn = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: drawing over its picture of a level below failed; nothing more is drawn there. " + ex);
            }
        }

        private static bool RingShown(Map map) => on && !broken && map != null && Banded(map, out _) && Presenting() && HorizonInfo.IsActive(map);

        private static bool LightingPrefix(SectionLayer __instance)
        {
            try
            {
                Section section = layerSection(__instance);
                Map map = section?.map;
                if (!RingShown(map) || !__instance.Visible) return true;
                int band = bandShown(map);
                if (band < groundBand(map)) return true;
                CellRect rows = bandRect(map, band), cells = section.CellRect;
                if (cells.minZ >= rows.minZ && cells.maxZ <= rows.maxZ) return true;
                if (cells.maxZ < rows.minZ || cells.minZ > rows.maxZ) return false;
                LayerSubMesh lit = belowMesh(__instance);
                if (lit?.mesh == null || lit.disabled) return true;
                Vector3 at = belowOffset(__instance);
                LightRows kept = KeptRows(__instance, lit.mesh, at.z, rows.minZ, rows.maxZ + 1);
                if (kept != LightRows.None)
                    Graphics.DrawMesh(lit.mesh, Matrix4x4.Translate(at), lit.material, lit.renderLayer, null, kept == LightRows.All ? 0 : 1);
                return false;
            }
            catch (Exception ex)
            {
                Break("drawing its lighting of lower levels for the level in view failed", ex);
                return true;
            }
        }

        private static void EdgeFogPostfix(Map map, IntVec3 b, ref bool __result)
        {
            if (!__result || gutterAt == null) return;
            try
            {
                if (!RingShown(map) || !stacks.TryGetValue(map, out Stack s)) return;
                if (s.Footprint == null)
                    s.Footprint = CellRect.FromLimits(bandRect(map, 0).minX, bandRect(map, 0).minZ, bandRect(map, 0).maxX, bandRect(map, bandTotal(map) - 1).maxZ);
                if (!s.Footprint.Value.Contains(b) || gutterAt(map, b)) __result = false;
            }
            catch (Exception ex)
            {
                gutterAt = null;
                Log.Error(IntegrationLog.Prefix + "As above, So below II: reading its gutters failed; its fog at the map's edge stays. " + ex);
            }
        }

        private enum LightRows { None, All, Part }

        private sealed class LightCut
        {
            internal Mesh Mesh;
            internal int Vertices, From, To;
            internal uint Indices;
            internal float Shift;
            internal LightRows Rows;
        }

        private static readonly ConditionalWeakTable<SectionLayer, LightCut> lightCuts = new ConditionalWeakTable<SectionLayer, LightCut>();
        private static readonly List<Vector3> lightVertices = new List<Vector3>();
        private static readonly List<int> lightIndices = new List<int>(), lightKept = new List<int>();

        private static LightRows KeptRows(SectionLayer layer, Mesh mesh, float shift, int from, int to)
        {
            LightCut cut = lightCuts.GetValue(layer, _ => new LightCut());
            int vertices = mesh.vertexCount;
            uint indices = mesh.GetIndexCount(0);
            bool known = cut.Mesh == mesh && cut.Vertices == vertices && cut.Indices == indices && cut.From == from && cut.To == to && cut.Shift == shift;
            if (known && (cut.Rows != LightRows.Part || mesh.subMeshCount > 1)) return cut.Rows;
            cut.Mesh = mesh;
            cut.Vertices = vertices;
            cut.Indices = indices;
            cut.From = from;
            cut.To = to;
            cut.Shift = shift;
            mesh.GetVertices(lightVertices);
            mesh.GetTriangles(lightIndices, 0);
            lightKept.Clear();
            int triangles = lightIndices.Count / 3;
            for (int t = 0; t < triangles; t++)
            {
                int a = lightIndices[3 * t], b = lightIndices[3 * t + 1], c = lightIndices[3 * t + 2];
                if (a >= vertices || b >= vertices || c >= vertices) continue;
                float centreZ = (lightVertices[a].z + lightVertices[b].z + lightVertices[c].z) / 3f + shift;
                int row = Mathf.FloorToInt(centreZ);
                if (row < from || row >= to) continue;
                lightKept.Add(a);
                lightKept.Add(b);
                lightKept.Add(c);
            }
            if (lightKept.Count == 0) cut.Rows = LightRows.None;
            else if (lightKept.Count == 3 * triangles) cut.Rows = LightRows.All;
            else
            {
                if (mesh.subMeshCount == 1) mesh.subMeshCount = 2;
                mesh.SetTriangles(lightKept, 1, false);
                cut.Rows = LightRows.Part;
            }
            lightVertices.Clear();
            lightIndices.Clear();
            lightKept.Clear();
            return cut.Rows;
        }

        private const int EdgeBand = 24;
        private static readonly string[] EhWords = { "terrain", "space", "surface", "weather", "light", "fog", "water", "river" };
        private static IDisposable observed;
        private static MapMeshFlagDef belowThings;
        private static bool belowThingsAsked;

        private static void Changed(Map map, string id, CellRect area)
        {
            if (!on || broken || map == null || id == null || id == "disposed" || id == "settings") return;
            bool whole = id == "built";
            if (!whole && Array.IndexOf(EhWords, id.Split('.')[0]) >= 0) return;
            try
            {
                if (!stacks.TryGetValue(map, out Stack s) || !s.Managed || !Presenting() || !HorizonInfo.IsActive(map)) return;
                ulong flag = BelowThings();
                if (flag == 0) return;
                int surface = groundBand(map), count = bandTotal(map);
                if (surface + 1 >= count) return;
                CellRect r = bandRect(map, surface);
                CellRect near = area.ExpandedBy(EdgeBand + Section.Size);
                foreach (CellRect strip in EdgeStrips(r))
                {
                    CellRect part = whole ? strip : CellRect.FromLimits(Math.Max(strip.minX, near.minX), Math.Max(strip.minZ, near.minZ),
                        Math.Min(strip.maxX, near.maxX), Math.Min(strip.maxZ, near.maxZ));
                    if (part.maxX < part.minX || part.maxZ < part.minZ) continue;
                    for (int upper = surface + 1; upper < count; upper++)
                    {
                        int shift = bandRect(map, upper).minZ - r.minZ;
                        Queue(s, upper, CellRect.FromLimits(part.minX, part.minZ + shift, part.maxX, part.maxZ + shift));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "As above, So below II: marking its copies of the surface's edge on the levels above failed; they show the edge as they had it. " + ex, 0x45484143);
            }
        }

        private static void Queue(Stack s, int band, CellRect rect)
        {
            if (!s.Pending.TryGetValue(band, out HashSet<IntVec2> pending)) s.Pending[band] = pending = new HashSet<IntVec2>();
            int size = Section.Size;
            for (int x = rect.minX - rect.minX % size; x <= rect.maxX; x += size)
                for (int z = rect.minZ - rect.minZ % size; z <= rect.maxZ; z += size)
                    pending.Add(new IntVec2(x, z));
        }

        private static void MarkPending(Map map, Stack s, int band)
        {
            if (!s.Pending.TryGetValue(band, out HashSet<IntVec2> pending) || pending.Count == 0) return;
            try { MarkOne(map, pending); }
            catch (Exception ex)
            {
                pending.Clear();
                Log.ErrorOnce(IntegrationLog.Prefix + "As above, So below II: marking its copies of the surface's edge on a level above failed; that level shows the edge as it had it. " + ex, 0x45484144);
            }
        }

        private static void MarkOne(Map map, HashSet<IntVec2> pending)
        {
            ulong flag = BelowThings();
            if (flag == 0)
            {
                pending.Clear();
                return;
            }
            CellRect view = IntegrationCamera.View().ExpandedBy(1);
            int size = Section.Size;
            IntVec2 next = default;
            bool found = false;
            foreach (IntVec2 corner in pending)
            {
                if (!new CellRect(corner.x, corner.z, size, size).Overlaps(view)) continue;
                next = corner;
                found = true;
                break;
            }
            if (!found) return;
            pending.Remove(next);
            marking++;
            try { HorizonInfo.RedrawMap(map, CellRect.SingleCell(new IntVec3(next.x, 0, next.z)), flag); }
            finally { marking--; }
        }

        private static IEnumerable<CellRect> EdgeStrips(CellRect r)
        {
            int d = EdgeBand - 1;
            yield return CellRect.FromLimits(r.minX, r.minZ, Math.Min(r.minX + d, r.maxX), r.maxZ);
            yield return CellRect.FromLimits(Math.Max(r.maxX - d, r.minX), r.minZ, r.maxX, r.maxZ);
            yield return CellRect.FromLimits(r.minX, r.minZ, r.maxX, Math.Min(r.minZ + d, r.maxZ));
            yield return CellRect.FromLimits(r.minX, Math.Max(r.maxZ - d, r.minZ), r.maxX, r.maxZ);
        }

        private static ulong BelowThings()
        {
            if (pictures) return 0UL;
            if (!belowThingsAsked)
            {
                belowThingsAsked = true;
                belowThings = DefDatabase<MapMeshFlagDef>.GetNamedSilentFail("AB_BelowThings");
                if (belowThings == null) Log.Message(IntegrationLog.Prefix + "As above, So below II: its flag for the levels below (AB_BelowThings) is gone; its copies of the surface's edge on the levels above are not made again.");
            }
            return belowThings == null ? 0UL : (ulong)belowThings;
        }

        private static void CurtainOpen(Map map)
        {
            curtainCut = default;
            if (!on || broken || map == null) return;
            try
            {
                if (!Banded(map, out Stack s) || !s.Managed || !Presenting() || !HorizonInfo.IsActive(map)) return;
                int band = bandShown(map), ring = HorizonInfo.RingWidth(map);
                if (band < groundBand(map) || ring <= 0) return;
                CellRect rows = bandRect(map, band);
                curtainCut = new CurtainCut
                {
                    Active = true,
                    South = rows.minZ,
                    North = rows.maxZ + 1,
                    SouthEnd = rows.minZ - ring,
                    NorthStart = rows.maxZ + 1 + ring,
                };
            }
            catch (Exception ex)
            {
                Break("reading the level in view for the curtain failed", ex);
            }
        }

        private static Exception CurtainClose(Exception __exception)
        {
            curtainCut = default;
            return __exception;
        }

        private static bool CurtainPart(ref float bottom, ref float top)
        {
            CurtainCut cut = curtainCut;
            if (!cut.Active) return true;
            bool below = top <= cut.South + 0.01f, above = !below && bottom >= cut.North - 0.01f;
            if (below && top > cut.SouthEnd) top = cut.SouthEnd;
            if (above && bottom < cut.NorthStart) bottom = cut.NorthStart;
            return bottom < top;
        }

        private struct ViewRows
        {
            internal int Frame, MapId;
            internal bool Ring, Above;
            internal int MinZ, MaxZ;
        }

        private static ViewRows viewRows = new ViewRows { Frame = -1 };

        private static bool RowsInView(Map map, out ViewRows rows)
        {
            int frame = Time.frameCount;
            if (viewRows.Frame != frame || viewRows.MapId != map.uniqueID)
            {
                var next = new ViewRows { Frame = frame, MapId = map.uniqueID };
                if (LevelInView(map, out CellRect level, out int shift))
                {
                    next.Ring = true;
                    next.Above = shift > 0;
                    next.MinZ = level.minZ;
                    next.MaxZ = level.maxZ;
                }
                viewRows = next;
            }
            rows = viewRows;
            return rows.Ring;
        }

        private static readonly AccessTools.FieldRef<ExitMapGrid, Map> exitGridMap = AccessTools.FieldRefAccess<ExitMapGrid, Map>("map");

        private static void LeaveZoneAndMouse(Harmony harmony)
        {
            try
            {
                harmony.Patch(AccessTools.Method(typeof(ExitMapGrid), nameof(ExitMapGrid.ExitMapGridUpdate)), prefix: Patch(nameof(LeaveZonePrefix)));
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the surface's leave zone off the levels above could not be set up; it can show on the ring of the level above the surface. " + ex);
            }
            try
            {
                Type descend = AccessTools.TypeByName("AsAboveSoBelow.ABMouseDescend");
                MethodInfo drop = descend == null ? null : AccessTools.Method(descend, "TryDrop", new[] { typeof(IntVec3), typeof(int).MakeByRefType() });
                if (drop != null && drop.IsStatic && drop.ReturnType == typeof(bool))
                    harmony.Patch(drop, prefix: Patch(nameof(DropPrefix)));
                else Log.Message(IntegrationLog.Prefix + "As above, So below II: its seeing through to lower levels with the mouse changed; over the ring the mouse may pick a cell of the level below.");
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "As above, So below II: keeping the mouse over the ring on its own cell could not be set up; it may pick a cell of the level below. " + ex);
            }
        }

        public static bool LeaveZonePrefix(ExitMapGrid __instance)
        {
            if (!on || broken) return true;
            try
            {
                Map map = exitGridMap(__instance);
                return map == null || !RowsInView(map, out ViewRows rows) || !rows.Above;
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "As above, So below II: keeping the surface's leave zone off the levels above failed; it is drawn as vanilla has it. " + ex, 0x45484158);
                return true;
            }
        }

        public static bool DropPrefix(IntVec3 __0, ref int __1, ref bool __result)
        {
            if (!on || broken) return true;
            try
            {
                Map map = Find.CurrentMap;
                if (map == null || !RowsInView(map, out ViewRows rows) || (__0.z >= rows.MinZ && __0.z <= rows.MaxZ)) return true;
                __1 = 0;
                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "As above, So below II: keeping the mouse over the ring on its own cell failed; it is left to As above, So below II. " + ex, 0x4548414D);
                return true;
            }
        }

        private static void Break(string what, Exception ex)
        {
            if (!broken) Log.Error(IntegrationLog.Prefix + "As above, So below II: " + what + "; stacked maps go back to how As above, So below II draws them for this session. " + ex);
            broken = true;
            Detail = "off: " + what + " (see the log)";
            HorizonInfo.Report(Owner, "levels", Detail);
            if (Current.Game == null) return;
            foreach (Map map in Find.Maps)
            {
                try
                {
                    if (map != null && stacks.TryGetValue(map, out Stack s)) Release(map, s);
                }
                catch (Exception again)
                {
                    Log.ErrorOnce(IntegrationLog.Prefix + "As above, So below II: handing a stacked map back failed. " + again, 0x45484142);
                }
            }
        }
    }
}
