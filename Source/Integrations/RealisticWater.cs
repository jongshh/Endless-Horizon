using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_RealisticWater
    {
        private const string Owner = "realisticwater";
        internal static string Detail = "";
        private static Type compType;
        private static AccessTools.FieldRef<object, bool> builtRef, waterRef;
        private static MethodInfo clearGlobals;
        private static bool broken;
        private static Map boundFor;
#if EH_DEV
        internal static bool Off;
#endif

        private static readonly string[] TextureNames = { "_RRiv_Field", "_RRiv_Flow", "_RRiv_Cells", "_RRiv_Bed", "_RRiv_Decor",
            "_RRiv_Plume", "_RRiv_Tox", "_RRiv_Sea", "_RRiv_SeaRock", "_RRiv_Hot", "_RRiv_Tide", "_RRiv_Shore", "_RRiv_Bank",
            "_RRiv_Bank2", "_RRiv_Stone", "_RRiv_Gravel", "_RRiv_StoneTint" };
        private const int Field = 0, Flow = 1, Cells = 2, Plume = 5, Tox = 6, Sea = 7, Bank = 12, Bank2 = 13, Stone = 14, Gravel = 15, StoneTint = 16;
        private static int[] textureIds;
        private static int mapSizeId;
        private static Texture2D clear;

        private sealed class MapState
        {
            internal MapComponent Comp;
            internal bool Looked;
            internal Texture2D[] Edge;
            internal int EdgeKey = int.MinValue;
            internal string Mode = "";
            internal int OutsideWater = -1;
            internal IntVec3 Spot = IntVec3.Invalid;
            internal int SpotSteps;
        }

        private static readonly ConditionalWeakTable<Map, MapState> States = new ConditionalWeakTable<Map, MapState>();

        internal static string Enable()
        {
            compType = AccessTools.TypeByName("RealisticRivers.MapComponent_Rivers");
            if (compType == null || !typeof(MapComponent).IsAssignableFrom(compType)) return "Realistic Water's map component not found";
            var built = AccessTools.Field(compType, "hasBuiltOnce");
            var water = AccessTools.Field(compType, "anyWater");
            clearGlobals = AccessTools.Method(compType, "ClearGlobalWaterState", Type.EmptyTypes);
            if (built?.FieldType != typeof(bool) || water?.FieldType != typeof(bool) || clearGlobals == null || !clearGlobals.IsStatic)
                return "its map data is not as expected";
            try
            {
                builtRef = AccessTools.FieldRefAccess<object, bool>(built);
                waterRef = AccessTools.FieldRefAccess<object, bool>(water);
                var bands = AccessTools.Field(compType, "aasbBands");
                bandsRef = bands?.FieldType == typeof(ValueTuple<int, int>[]) ? AccessTools.FieldRefAccess<object, ValueTuple<int, int>[]>(bands) : null;
                textureIds = Array.ConvertAll(TextureNames, Shader.PropertyToID);
                mapSizeId = Shader.PropertyToID("_RRiv_MapSize");
                if (!HorizonExtensions.RegisterDraw(Owner, "before", Before)) return "registration refused";
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Realistic Water could not be set up and stays off. " + ex);
                return "setup failed: " + ex.GetType().Name;
            }
            Detail = "on: the water outside keeps Realistic Water's look also on maps with no water of their own";
            HorizonInfo.Report(Owner, "water", Detail);
            string bank = RealisticWaterBank.Enable(compType);
            Detail += bank == null ? "; its bank continues outside" : "; its bank outside is off (" + bank + ")";
            HorizonInfo.Report(Owner, "bank outside", RealisticWaterBank.Detail);
            string river = bank == null ? RealisticWaterRiver.Enable(compType) : "its bank outside is off";
            Detail += river == null ? "; its river outside reads the ring's data" : "; its river outside reads the map's edge (" + river + ")";
            HorizonInfo.Report(Owner, "river data outside", river == null ? RealisticWaterRiver.Detail : "off: " + river);
            string sheets = bank == null ? RealisticWaterSheets.Enable(compType) : "its bank outside is off";
            Detail += sheets == null ? "; its sheets continue outside" : "; its sheets outside are off (" + sheets + ")";
            HorizonInfo.Report(Owner, "sheets outside", sheets == null ? RealisticWaterSheets.Detail : "off: " + sheets);
            return null;
        }

        internal static bool Presenting() => !broken && HorizonExtensions.StateOf(Owner) == "active";

        internal static MapComponent CompOf(Map map) => map == null ? null : StateOf(map).Comp;

        internal static bool Built(MapComponent comp) => comp != null && builtRef(comp);

        internal static bool HasWater(MapComponent comp) => comp != null && waterRef(comp);

        private static MapState StateOf(Map map)
        {
            MapState s = States.GetValue(map, _ => new MapState());
            if (!s.Looked)
            {
                s.Looked = true;
                foreach (MapComponent c in map.components)
                    if (compType.IsInstanceOfType(c)) { s.Comp = c; break; }
            }
            return s;
        }

        private static void Before(Map map, CellRect view)
        {
            try
            {
                bool on = Presenting();
#if EH_DEV
                on &= !Off;
#endif
                if (!on)
                {
                    Unbind();
                    return;
                }
                if (map != Find.CurrentMap) return;
                MapState s = StateOf(map);
                if (s.Comp == null || !builtRef(s.Comp)) return;
                if (waterRef(s.Comp))
                {
                    boundFor = null;
                    Note(map, s, "its own (Realistic Water)");
                    return;
                }
                FieldShape shape = FieldShape.Of(map);
                if (shape.W <= 0 || shape.H <= 0 || shape.Ring <= 0 || !RectangleArea(map, shape))
                {
                    Note(map, s, "left as Realistic Water has it (not a plain rectangle)");
                    return;
                }
                Texture2D[] edge = EdgeTextures(map, s, shape);
                boundFor = map;
                Texture white = Texture2D.whiteTexture;
                for (int i = 0; i < textureIds.Length; i++)
                    Shader.SetGlobalTexture(textureIds[i], i == Bank || i == Bank2 || i == Stone || i == Gravel || i == StoneTint ? white : Clear());
                Shader.SetGlobalTexture(textureIds[Field], edge[0]);
                Shader.SetGlobalTexture(textureIds[Flow], edge[1]);
                Shader.SetGlobalTexture(textureIds[Cells], edge[2]);
                Shader.SetGlobalTexture(textureIds[Plume], edge[3]);
                Shader.SetGlobalTexture(textureIds[Tox], edge[4]);
                Shader.SetGlobalTexture(textureIds[Sea], edge[5]);
                Shader.SetGlobalVector(mapSizeId, new Vector4(shape.W, shape.H, 1f / shape.W, 1f / shape.H));
                Note(map, s, "the water outward from its edge (Endless Horizon)");
            }
            catch (Exception ex)
            {
                Fail("binding its water data for map " + map?.uniqueID, ex);
            }
        }

        private static void Unbind()
        {
            if (boundFor == null) return;
            boundFor = null;
            try
            {
                clearGlobals.Invoke(null, null);
            }
            catch (Exception ex)
            {
                Fail("handing its water data back", ex);
            }
        }

        internal static bool RectangleArea(Map map, FieldShape shape) =>
            HorizonSpace.IsPlayable(map, new IntVec3(0, 0, 0)) && HorizonSpace.IsPlayable(map, new IntVec3(shape.W - 1, 0, 0))
            && HorizonSpace.IsPlayable(map, new IntVec3(0, 0, shape.H - 1)) && HorizonSpace.IsPlayable(map, new IntVec3(shape.W - 1, 0, shape.H - 1));

        private static AccessTools.FieldRef<object, ValueTuple<int, int>[]> bandsRef;

        internal static bool RegionBox(Map map, FieldShape shape, out CellRect box, out CellRect playable)
        {
            box = playable = CellRect.Empty;
            IReadOnlyList<IntVec3> edge = HorizonSpace.BoundaryCells(map);
            if (edge == null || edge.Count == 0) return false;
            int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
            foreach (IntVec3 c in edge)
            {
                minX = Math.Min(minX, c.x);
                minZ = Math.Min(minZ, c.z);
                maxX = Math.Max(maxX, c.x);
                maxZ = Math.Max(maxZ, c.z);
            }
            playable = CellRect.FromLimits(minX, minZ, maxX, maxZ);
            box = playable.ExpandedBy(shape.Ring).ClipInsideRect(shape.Bounds);
            return box.Width > 0 && box.Height > 0;
        }

        internal static int LiftFor(int mapHeight, int ring, int sz) => sz <= 0 ? 0 : sz * ((mapHeight + ring + 2 + sz - 1) / sz);

        internal static Vector4 LiftedBand(MapComponent comp, int z)
        {
            ValueTuple<int, int>[] bands = comp == null || bandsRef == null ? null : bandsRef(comp);
            if (bands == null || bands.Length <= 1) return Vector4.zero;
            int height = bands[0].Item2 - bands[0].Item1 + 1, stride = bands[1].Item1 - bands[0].Item1;
            if (height <= 0 || stride < height) return Vector4.zero;
            int start = Mathf.Clamp(Mathf.FloorToInt(z / (float)stride), 0, bands.Length - 1) * stride;
            return start > 0 ? new Vector4(1e6f, start, 2f, 0f) : Vector4.zero;
        }

        internal static Texture2D Clear()
        {
            if (clear == null)
            {
                clear = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { name = "EndlessHorizon_RW_Clear", hideFlags = HideFlags.DontSave };
                clear.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
                clear.Apply(false, true);
            }
            return clear;
        }

        private static Texture2D[] EdgeTextures(Map map, MapState s, FieldShape shape)
        {
            int w = shape.W, h = shape.H;
            int key = HorizonInfo.IsBuilt(map)
                ? HorizonInfo.Revision(map, "terrain.base") * 7 + HorizonInfo.Revision(map, "surface.frozen") * 3 + HorizonInfo.Revision(map, "surface.polluted")
                : int.MinValue + 1;
            if (s.Edge != null && s.EdgeKey == key && s.Edge[0] != null && s.Edge[0].width == w && s.Edge[0].height == h) return s.Edge;
            if (s.Edge == null || s.Edge[0] == null || s.Edge[0].width != w || s.Edge[0].height != h)
            {
                Free(s);
                s.Edge = new Texture2D[6];
                for (int i = 0; i < 6; i++)
                    s.Edge[i] = new Texture2D(w, h, TextureFormat.RGBA32, false, true)
                    {
                        name = "EndlessHorizon_RW_Edge" + i,
                        hideFlags = HideFlags.DontSave,
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = i == 2 ? FilterMode.Point : FilterMode.Bilinear,
                    };
            }
            s.EdgeKey = key;
            CellRect b = shape.Bounds;
            var kind = new float[b.Area];
            HorizonWorld.Copy(map, "water.kind", b, kind);
            int At(int x, int z) => x < b.minX || z < b.minZ || x > b.maxX || z > b.maxZ ? -1 : (z - b.minZ) * b.Width + (x - b.minX);

            var field = new Color32[w * h];
            var flow = new Color32[w * h];
            var cells = new Color32[w * h];
            var plume = new Color32[w * h];
            var tox = new Color32[w * h];
            var sea = new Color32[w * h];
            for (int i = 0; i < flow.Length; i++) flow[i] = new Color32(128, 128, 0, 0);
            int water = 0;
            s.Spot = IntVec3.Invalid;
            for (int z = 0; z < h; z++)
            {
                bool rowEdge = z == 0 || z == h - 1;
                for (int x = 0; x < w; x += rowEdge || x == w - 1 ? 1 : w - 1)
                {
                    int dx = x == 0 ? -1 : x == w - 1 ? 1 : 0, dz = z == 0 ? -1 : z == h - 1 ? 1 : 0;
                    int first = -1, firstStep = 0;
                    for (int k = 1; k <= shape.Ring; k++)
                    {
                        int i = At(x + dx * k, z + dz * k);
                        if (i < 0) break;
                        if (kind[i] >= 0.5f) { first = i; firstStep = k; break; }
                    }
                    if (first < 0) continue;
                    var o = new IntVec3(x + dx * firstStep, 0, z + dz * firstStep);
                    int kd = (int)(kind[first] + 0.5f);
                    float sd = kd == 3 ? 8f : kd == 4 ? 1.5f : 3f;
                    water++;
                    if (!s.Spot.IsValid || firstStep < s.SpotSteps)
                    {
                        s.Spot = new IntVec3(x, 0, z);
                        s.SpotSteps = firstStep;
                    }
                    float depth = kd == 3 ? 0.7f : kd == 4 ? 0.15f : 0.35f;
                    int index = z * w + x;
                    byte sb = B((Mathf.Clamp(sd, -4f, 12f) + 4f) / 16f);
                    field[index] = new Color32(sb, (byte)(kd == 2 ? 255 : 0), B(depth), sb);
                    Vector3 v = HorizonWorld.WaterFlowAt(map, o);
                    float speed = new Vector2(v.x, v.z).magnitude;
                    Vector2 dir = speed > 1e-4f ? new Vector2(v.x, v.z) / speed : Vector2.zero;
                    flow[index] = new Color32(B(dir.x * 0.5f + 0.5f), B(dir.y * 0.5f + 0.5f), B(Mathf.Clamp01(speed)), 0);
                    cells[index] = new Color32(0, 0, (byte)(kd == 4 ? 85 : kd == 2 ? 254 : 127), 0);
                    plume[index] = new Color32(0, (byte)(HorizonWorld.Value(map, "surface.frozen", o) >= 0.5f ? 255 : 0), 0, 0);
                    tox[index] = new Color32((byte)(HorizonWorld.Value(map, "surface.polluted", o) >= 0.5f ? 255 : 0), 0, 0, (byte)(kd == 4 ? 255 : 0));
                    sea[index] = new Color32(B((Mathf.Clamp(sd, -4f, 32f) + 4f) / 36f), B(depth), (byte)(kd == 3 ? 150 : 0), (byte)(kd == 3 ? 255 : 0));
                }
            }
            s.OutsideWater = water;
            Upload(s.Edge[0], field);
            Upload(s.Edge[1], flow);
            Upload(s.Edge[2], cells);
            Upload(s.Edge[3], plume);
            Upload(s.Edge[4], tox);
            Upload(s.Edge[5], sea);
            return s.Edge;
        }

        private static void Upload(Texture2D t, Color32[] px)
        {
            t.SetPixels32(px);
            t.Apply(false, false);
        }

        private static byte B(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        private static void Free(MapState s)
        {
            if (s.Edge == null) return;
            foreach (Texture2D t in s.Edge) if (t != null) UnityEngine.Object.Destroy(t);
            s.Edge = null;
        }

        private static void Note(Map map, MapState s, string mode)
        {
            if (s.Mode == mode) return;
            s.Mode = mode;
            HorizonInfo.Report(Owner, "map " + map.uniqueID, mode + (s.OutsideWater >= 0 ? ", " + s.OutsideWater + " edge cells with water outward" : ""));
        }

        private static void Fail(string step, Exception error)
        {
            if (broken) return;
            broken = true;
            boundFor = null;
            Log.Error(IntegrationLog.Prefix + "Realistic Water: " + step + " failed; the water outside is drawn as without this integration for this session. " + error);
        }

#if EH_DEV
        internal static string Report(Map map)
        {
            MapState s = StateOf(map);
            FieldShape shape = FieldShape.Of(map);
            if (s.EdgeKey == int.MinValue && shape.W > 0 && shape.Ring > 0) EdgeTextures(map, s, shape);
            string spot = s.Spot.IsValid ? s.Spot.x + "," + s.Spot.z + "," + s.SpotSteps : "none";
            return $"comp={s.Comp != null} built={(s.Comp != null && builtRef(s.Comp))} anyWater={(s.Comp != null && waterRef(s.Comp))} current={map == Find.CurrentMap} "
                + $"mode={s.Mode.Replace(' ', '_')} outsideWater={s.OutsideWater} spot={spot} off={Off} broken={broken}";
        }

        internal static string SimulateDry(Map map)
        {
            MapState s = StateOf(map);
            if (s.Comp == null) return "no Realistic Water";
            bool dry = waterRef(s.Comp);
            waterRef(s.Comp) = !dry;
            if (dry) clearGlobals.Invoke(null, null);
            return "dry=" + dry;
        }
#endif
    }
}
