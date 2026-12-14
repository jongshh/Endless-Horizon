using System.Collections.Generic;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class IsoRimWater
    {
        internal const string ShaderName = "EH_IsoWater";

        private static readonly Color[] Bands =
        {
            new Color(0.272f, 0.385f, 0.400f),
            new Color(0.240f, 0.345f, 0.362f),
            new Color(0.212f, 0.308f, 0.325f),
            new Color(0.194f, 0.286f, 0.305f),
            new Color(0.178f, 0.266f, 0.288f),
            new Color(0.162f, 0.246f, 0.272f),
        };

        private const byte Ripples = 255, Streaks = 128, NoWaves = 0;

        private static bool tried;
        private static Material material;
        private static bool waves;
        private static int preparedFrame = -1;
        private static Map preparedMap;
        private static readonly int wavesId = Shader.PropertyToID("_EHWaves");
        private static readonly int paramsId = Shader.PropertyToID("_EHParams");
        private static readonly int flowId = Shader.PropertyToID("_EHFlowTex");
        private static readonly IsoRimWaterShape shape = new IsoRimWaterShape();
        private static readonly Dictionary<TerrainDef, int> kinds = new Dictionary<TerrainDef, int>();

        internal static bool Ready
        {
            get
            {
                if (!tried)
                {
                    tried = true;
                    Shader shader = DefDatabase<ShaderDef>.GetNamedSilentFail(ShaderName)?.Shader;
                    if (shader == null)
                    {
                        Log.ErrorOnce("[Endless Horizon] IsoRim: the shader " + ShaderName + " did not load; the water outside stays EH's.", 0x45484957);
                        return false;
                    }
                    Texture2D ripples = Texture("IsoRim/Water/Ripples"), flow = Texture("IsoRim/Water/Flow");
                    waves = ripples != null && flow != null;
                    material = new Material(shader) { name = "EH_IsoRim_Water", mainTexture = ripples != null ? ripples : BaseContent.WhiteTex };
                    material.SetTexture(flowId, flow != null ? flow : BaseContent.WhiteTex);
                }
                return material != null;
            }
        }

        private static Texture2D Texture(string path)
        {
            Texture2D tex = ContentFinder<Texture2D>.Get(path, false);
            if (tex == null) Log.Error("[Endless Horizon] IsoRim: its texture " + path + " is gone; the water outside has no waves.");
            return tex;
        }

        internal static bool Is(Material m) => m != null && m == material;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal static int Build(SectionLayer layer, Map map, CellRect rect)
        {
            if (!Ready || !AnyWater(map, rect)) return -1;
            shape.Measure(rect.minX, rect.minZ, rect.maxX, rect.maxZ, (x, z) => Cell(map, x, z));
            float y = AltitudeLayer.Terrain.AltitudeFor() + 0.012f;
            LayerSubMesh sm = null;
            int quads = 0;
            for (int z = rect.minZ; z <= rect.maxZ; z++)
                for (int x = rect.minX; x <= rect.maxX; x++)
                    quads += AddCell(layer, ref sm, map, x, z, y);
            return quads;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private static bool AnyWater(Map map, CellRect rect)
        {
            for (int z = rect.minZ - 1; z <= rect.maxZ + 1; z++)
                for (int x = rect.minX - 1; x <= rect.maxX + 1; x++)
                    if (Kind(HorizonWorld.TerrainAt(map, new IntVec3(x, 0, z))) != 0) return true;
            return false;
        }

        private static int AddCell(SectionLayer layer, ref LayerSubMesh sm, Map map, int x, int z, float y)
        {
            int k = shape.CellAt(x, z);
            if ((k & IsoRimWaterShape.Drawn) == 0) return 0;
            if ((k & IsoRimWaterShape.Shore) != 0)
            {
                RoundIf(layer, ref sm, x, z, -1, -1, y);
                RoundIf(layer, ref sm, x, z, -1, 1, y);
                RoundIf(layer, ref sm, x, z, 1, -1, y);
                RoundIf(layer, ref sm, x, z, 1, 1, y);
                return 0;
            }
            if ((k & IsoRimWaterShape.Water) == 0) return 0;
            sm ??= layer.GetSubMesh(material);
            Vector3 along = Vector3.forward, across = Vector3.right;
            float scale = 0.28f;
            byte wave = Ripples;
            if ((k & IsoRimWaterShape.Moving) != 0)
            {
                Vector3 dir = HorizonWorld.WaterFlowAt(map, new IntVec3(x, 0, z));
                dir.y = 0f;
                if (dir.sqrMagnitude < 1e-6f) dir = Vector3.forward;
                float angle = Mathf.Round(Mathf.Atan2(dir.x, dir.z) / (Mathf.PI / 8f)) * (Mathf.PI / 8f);
                along = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
                across = new Vector3(along.z, 0f, -along.x);
                scale = 0.30f;
                wave = Streaks;
            }
            int at = sm.verts.Count;
            Corner(sm, x, z, y, wave, along, across, scale);
            Corner(sm, x, z + 1, y, wave, along, across, scale);
            Corner(sm, x + 1, z + 1, y, wave, along, across, scale);
            Corner(sm, x + 1, z, y, wave, along, across, scale);
            sm.tris.Add(at); sm.tris.Add(at + 1); sm.tris.Add(at + 2);
            sm.tris.Add(at); sm.tris.Add(at + 2); sm.tris.Add(at + 3);
            return 1;
        }

        private static void Corner(LayerSubMesh sm, int cx, int cz, float y, byte wave, Vector3 along, Vector3 across, float scale)
        {
            sm.verts.Add(new Vector3(cx, y, cz));
            sm.colors.Add(Shade(Colour(shape.CornerIndex(cx, cz)), wave));
            sm.uvs.Add(new Vector3((cx * across.x + cz * across.z) * scale, (cx * along.x + cz * along.z) * scale, 0f));
        }

        private static void RoundIf(SectionLayer layer, ref LayerSubMesh sm, int x, int z, int sx, int sz, float y)
        {
            if (shape.Rounds(x, z, sx, sz)) Round(sm ??= layer.GetSubMesh(material), x, z, sx, sz, y);
        }

        private static void Round(LayerSubMesh sm, int x, int z, int sx, int sz, float y)
        {
            int kx = x + (sx > 0 ? 1 : 0);
            int kz = z + (sz > 0 ? 1 : 0);
            float reach = 0.34f + 0.12f * Unit(kx, kz);
            Color ck = Colour(shape.CornerIndex(kx, kz));
            Color ca = Color.Lerp(ck, Colour(shape.CornerIndex(kx - sx, kz)), reach);
            Color cb = Color.Lerp(ck, Colour(shape.CornerIndex(kx, kz - sz)), reach);
            int at = sm.verts.Count;
            sm.verts.Add(new Vector3(kx, y, kz));
            sm.verts.Add(new Vector3(kx - sx * reach, y, kz));
            sm.verts.Add(new Vector3(kx, y, kz - sz * reach));
            sm.colors.Add(Shade(ck, NoWaves));
            sm.colors.Add(Shade(ca, NoWaves));
            sm.colors.Add(Shade(cb, NoWaves));
            sm.uvs.Add(Vector3.zero);
            sm.uvs.Add(Vector3.zero);
            sm.uvs.Add(Vector3.zero);
            sm.tris.Add(at); sm.tris.Add(at + 1); sm.tris.Add(at + 2);
        }

        internal static void Prepare(Map map)
        {
            int frame = Time.frameCount;
            if (frame == preparedFrame && map == preparedMap) return;
            preparedFrame = frame;
            preparedMap = map;
            float glow = map?.skyManager != null ? Mathf.Lerp(0.25f, 1f, map.skyManager.CurSkyGlow) : 1f;
            float t = Find.TickManager != null ? Find.TickManager.TicksGame / 60f : Time.time;
            float ax = t * 0.012f + 0.035f * Mathf.Sin(t * 0.45f), az = t * 0.008f + 0.025f * Mathf.Sin(t * 0.31f + 1.3f);
            float bx = 0.02f * Mathf.Sin(t * 0.7f), bz = -t * 0.22f;
            material.SetVector(wavesId, new Vector4(Frac(ax), Frac(az), Frac(bx), Frac(bz)));
            material.color = new Color(glow, glow, glow, 1f);
            material.SetVector(paramsId, new Vector4(waves && Compat_IsoRim.Effects ? 1f : 0f, 0f, 0f, 0f));
        }

        private static float Frac(float v) => v - Mathf.Floor(v);

        private static int Cell(Map map, int x, int z)
        {
            var c = new IntVec3(x, 0, z);
            if (HorizonSpace.IsPlayable(map, c)) return MapCell(map, c) | IsoRimWaterShape.Playable;
            TerrainDef top = HorizonWorld.TerrainAt(map, c);
            if (top == null) return 0;
            int drawn = HorizonSpace.IsOutside(map, c) ? IsoRimWaterShape.Drawn : 0;
            int k = Kind(top);
            if (k != 0) return k | drawn;
            return Kind(HorizonWorld.BaseTerrainAt(map, c)) != 0 ? drawn : IsoRimWaterShape.Shore | drawn;
        }

        private static int MapCell(Map map, IntVec3 c)
        {
            TerrainGrid grid = map.terrainGrid;
            int k = Kind(grid.TerrainAt(c));
            if (k != 0) return k;
            if (Compat_IsoRim.Bridges3D)
            {
                TerrainDef deck = grid.FoundationAt(c);
                if (deck != null && deck.bridge)
                {
                    k = Kind(grid.UnderTerrainAt(c) ?? grid.TopTerrainAt(c));
                    if (k != 0) return k;
                }
            }
            return Kind(grid.UnderTerrainAt(c)) != 0 ? 0 : IsoRimWaterShape.Shore;
        }

        private static int Kind(TerrainDef t)
        {
            if (t == null) return 0;
            if (kinds.TryGetValue(t, out int k)) return k;
            k = 0;
            if (Compat_IsoRim.DrawnWater(t))
            {
                string n = t.defName ?? "";
                int depth = n.IndexOf("ChestDeep", System.StringComparison.OrdinalIgnoreCase) >= 0 ? 1
                    : n.IndexOf("Deep", System.StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0;
                bool moving = n.IndexOf("Moving", System.StringComparison.OrdinalIgnoreCase) >= 0;
                k = IsoRimWaterShape.Water | (depth << IsoRimWaterShape.DepthShift) | (moving ? IsoRimWaterShape.Moving : 0);
            }
            kinds[t] = k;
            return k;
        }

        private static Color Colour(float index)
        {
            int i = Mathf.FloorToInt(index);
            return Color.Lerp(Bands[i], Bands[i + 1], index - i);
        }

        private static Color32 Shade(Color c, byte wave) => new Color32(
            (byte)Mathf.Clamp(c.r * 1f * 255f, 0f, 255f),
            (byte)Mathf.Clamp(c.g * 1f * 255f, 0f, 255f),
            (byte)Mathf.Clamp(c.b * 1f * 255f, 0f, 255f),
            wave);

        private static float Unit(int x, int z)
        {
            uint h = unchecked((uint)(x * 73856093) ^ (uint)(z * 19349663) ^ 0x9E3779B9u);
            h ^= h >> 13;
            h = unchecked(h * 0x5BD1E995u);
            h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }
}
