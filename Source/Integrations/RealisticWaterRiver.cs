using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class RealisticWaterRiver
    {
        private const string Owner = RealisticWaterBank.Owner;

        internal static string Detail { get; private set; } = "off: not set up";
        private static bool on, broken;

        private static AccessTools.FieldRef<TerrainGrid, Dictionary<(TerrainDef, bool, ColorDef), Material>> cacheRef;
        private static AccessTools.FieldRef<object, Texture2D> fieldRef, flowRef, bedRef, plumeRef, seaRef, toxRef, tintRef, shoreRef;
        private static AccessTools.FieldRef<object, Color32[]> tideRef;
        private static int[] ids;
        private static int sizeId, cellsId, decorId, bandId;
        private const float SheetCode = 0.97f;
        private static List<TerrainDef> riverDefs;
        private static readonly object FallbackMark = new object();
        private static readonly Texture[] scratch = new Texture[8];

        internal sealed class Rivers
        {
            internal int W, H, Sx, Sz;
            internal Texture2D[] Textures = new Texture2D[8];
            internal int Made;
            internal bool Region;
            internal int Lift, PlayMinZ;
            internal readonly List<(CellRect rect, Mesh mesh, Material material)> Overlay = new List<(CellRect, Mesh, Material)>();
            internal readonly List<Material> OverlayMaterials = new List<Material>();
            internal int OverlayQuads, OverlayFans;
            internal Vector4 Band = new Vector4(float.NaN, 0f, 0f, 0f);

            internal void Destroy()
            {
                for (int i = 0; i < Textures.Length; i++)
                {
                    if (Textures[i] != null) UnityEngine.Object.Destroy(Textures[i]);
                    Textures[i] = null;
                }
                foreach ((CellRect _, Mesh mesh, Material _) in Overlay) if (mesh != null) UnityEngine.Object.Destroy(mesh);
                Overlay.Clear();
                foreach (Material m in OverlayMaterials) if (m != null) UnityEngine.Object.Destroy(m);
                OverlayMaterials.Clear();
            }
        }

        internal sealed class OverlayPart
        {
            internal TerrainDef Def;
            internal int MinX = int.MaxValue, MinZ = int.MaxValue, MaxX = int.MinValue, MaxZ = int.MinValue;
            internal int Quads, Fans;
            internal readonly List<Vector3> Verts = new List<Vector3>();
            internal readonly List<Color32> Colors = new List<Color32>();
            internal readonly List<int> Tris = new List<int>();
            internal CellRect Rect => CellRect.FromLimits(MinX, MinZ, MaxX, MaxZ);

            internal void Cover(int x, int z, int x1)
            {
                MinX = Math.Min(MinX, x);
                MaxX = Math.Max(MaxX, x1);
                MinZ = Math.Min(MinZ, z);
                MaxZ = Math.Max(MaxZ, z);
            }
        }

        private static readonly Color32 Opaque = new Color32(255, 255, 255, 255), Transparent = new Color32(255, 255, 255, 0);

        internal const int OverlayBlock = 32;

        internal static readonly StepResult<Rivers> Results = new StepResult<Rivers>(r => r.Destroy());

        private sealed class Copies
        {
            internal int W, H;
            internal readonly List<Material> Materials = new List<Material>();
            internal readonly List<Color> Colours = new List<Color>();
            internal object Applied;
            internal readonly Texture[] Fallback = new Texture[8];
            internal Vector4 FallbackSize;
        }

        private static readonly ConditionalWeakTable<Map, Copies> copies = new ConditionalWeakTable<Map, Copies>();

        internal static string Enable(Type compType)
        {
            on = false;
            try
            {
                string problem = Shape(compType);
                if (problem != null)
                {
                    Detail = "off: " + problem;
                    return problem;
                }
                ids = Array.ConvertAll(new[] { "_RRiv_Field", "_RRiv_Flow", "_RRiv_Plume", "_RRiv_Sea", "_RRiv_StoneTint", "_RRiv_Bed", "_RRiv_Tox", "_RRiv_Shore" },
                    Shader.PropertyToID);
                sizeId = Shader.PropertyToID("_RRiv_MapSize");
                cellsId = Shader.PropertyToID("_RRiv_Cells");
                decorId = Shader.PropertyToID("_RRiv_Decor");
                bandId = Shader.PropertyToID("_RRiv_BandInfo");
                if (!HorizonExtensions.RegisterDraw(Owner, "before", Before))
                {
                    Detail = "off: registration refused";
                    return "registration refused";
                }
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Realistic Water's river data outside the map could not be set up and stays off. " + ex);
                Detail = "off: setup failed";
                return "setup failed: " + ex.GetType().Name;
            }
            on = true;
            Detail = "on: its river past the map edge reads the ring's own data";
            return null;
        }

        internal static string Shape(Type compType)
        {
            if (compType == null) return "Realistic Water's map component not found";
            var cache = AccessTools.Field(typeof(TerrainGrid), "terrainMatCache");
            if (cache == null || cache.FieldType != typeof(Dictionary<(TerrainDef, bool, ColorDef), Material>)) return "the game's terrain material cache not as read";
            cacheRef = AccessTools.FieldRefAccess<TerrainGrid, Dictionary<(TerrainDef, bool, ColorDef), Material>>(cache);
            AccessTools.FieldRef<object, Texture2D> Tex(string name)
            {
                var f = AccessTools.Field(compType, name);
                return f == null || f.FieldType != typeof(Texture2D) ? null : AccessTools.FieldRefAccess<object, Texture2D>(f);
            }
            fieldRef = Tex("field");
            flowRef = Tex("flow");
            bedRef = Tex("bed");
            plumeRef = Tex("plumeTex");
            seaRef = Tex("sea");
            toxRef = Tex("toxTex");
            tintRef = Tex("stoneTint");
            shoreRef = Tex("shoreTex");
            var tide = AccessTools.Field(compType, "tidePx");
            if (fieldRef == null || flowRef == null || bedRef == null || plumeRef == null || seaRef == null || toxRef == null || tintRef == null
                || shoreRef == null || tide == null || tide.FieldType != typeof(Color32[]))
                return "its map textures not as read";
            tideRef = AccessTools.FieldRefAccess<object, Color32[]>(tide);
            return null;
        }

        private static List<TerrainDef> RiverDefs()
        {
            if (riverDefs != null) return riverDefs;
            riverDefs = new List<TerrainDef>();
            foreach (TerrainDef d in DefDatabase<TerrainDef>.AllDefsListForReading)
                if (d.IsWater && d.graphic?.MatSingle?.shader != null && d.graphic.MatSingle.shader.name == "RRiv_River") riverDefs.Add(d);
            return riverDefs;
        }

        internal static HashSet<TerrainDef> RiverDefSet() => new HashSet<TerrainDef>(RiverDefs());

        internal static bool On => on && !broken;

        internal static void Adopt(Map map)
        {
            if (!On || map?.terrainGrid == null || copies.TryGetValue(map, out _)) return;
            try
            {
                FieldShape shape = FieldShape.Of(map);
                if (shape.W <= 0 || shape.H <= 0) return;
                Dictionary<(TerrainDef, bool, ColorDef), Material> cache = cacheRef(map.terrainGrid);
                var made = new Copies { W = shape.W, H = shape.H };
                foreach (TerrainDef d in RiverDefs())
                {
                    Material shared = d.DrawMatSingle;
                    if (shared == null) continue;
                    var key = (d, false, (ColorDef)null);
                    if (cache.TryGetValue(key, out Material had) && had != shared) continue;
                    var copy = new Material(shared) { name = shared.name };
                    copy.renderQueue = shared.renderQueue;
                    cache[key] = copy;
                    made.Materials.Add(copy);
                    made.Colours.Add(copy.color);
                }
                copies.Add(map, made);
                HorizonInfo.Report(Owner, "river data outside, map " + map.uniqueID, made.Materials.Count + " river materials of its own, RW's data until the ring's is ready");
            }
            catch (Exception ex)
            {
                Fail("taking its river materials for map " + map.uniqueID, ex);
            }
        }

        internal static void Shown(Map map)
        {
            Apply(map, Results.Next(map));
            Results.Shown(map);
        }

        internal static void Disposed(Map map)
        {
            Apply(map, null);
            Results.Disposed(map);
        }

        private static void Before(Map map, CellRect view)
        {
            if (map == null || !copies.TryGetValue(map, out _)) return;
            Apply(map, Results.Current(map));
        }

        private static void Apply(Map map, Rivers r)
        {
            if (map == null || !copies.TryGetValue(map, out Copies c)) return;
            try
            {
                bool use = r != null && On && Compat_RealisticWater.Presenting() && r.W == c.W && r.H == c.H;
#if EH_DEV
                use &= !Compat_RealisticWater.Off && !Hidden;
#endif
                if (use && r.Region)
                {
                    MapComponent comp = Compat_RealisticWater.CompOf(map);
                    use = map == Find.CurrentMap && Compat_RealisticWater.Built(comp) && Compat_RealisticWater.HasWater(comp);
                }
                if (use)
                {
                    if (c.Applied == r) return;
                    if (r.Region)
                    {
                        for (int k = 0; k < c.Materials.Count; k++)
                        {
                            Material m = c.Materials[k];
                            m.SetVector(sizeId, Vector4.zero);
                            Color own = c.Colours[k];
                            m.color = new Color(own.r, own.g, own.b, SheetCode);
                        }
                        c.Applied = r;
                        return;
                    }
                    var size = new Vector4(r.W, r.H, 1f / r.Sx, 1f / r.Sz);
                    for (int k = 0; k < c.Materials.Count; k++)
                    {
                        Material m = c.Materials[k];
                        if (c.Applied is Rivers was && was.Region) m.color = c.Colours[k];
                        m.SetVector(sizeId, size);
                        for (int i = 0; i < ids.Length; i++)
                            m.SetTexture(ids[i], r.Textures[i] ?? FallbackTexture(map, i));
                    }
                    c.Applied = r;
                    return;
                }
                if (c.Applied == null) return;
                Fallback(map, c);
            }
            catch (Exception ex)
            {
                Fail("setting its river data for map " + map.uniqueID, ex);
                try
                {
                    Fallback(map, c);
                }
                catch (Exception again)
                {
                    Log.ErrorOnce(IntegrationLog.Prefix + "Realistic Water: its own textures could not be set back on its river materials. " + again, 0x45485257 ^ 0x0202);
                }
            }
        }

        private static void Fallback(Map map, Copies c)
        {
            MapComponent comp = Compat_RealisticWater.CompOf(map);
            bool built = Compat_RealisticWater.Built(comp);
            var size = built ? new Vector4(c.W, c.H, 1f / c.W, 1f / c.H) : Vector4.zero;
            bool changed = c.Applied != FallbackMark || c.FallbackSize != size;
            if (c.Applied is Rivers was && was.Region)
                for (int k = 0; k < c.Materials.Count; k++) c.Materials[k].color = c.Colours[k];
            Texture[] tex = scratch;
            for (int i = 0; i < ids.Length; i++)
            {
                tex[i] = FallbackTexture(map, i);
                changed |= c.Fallback[i] != tex[i];
            }
            if (!changed) return;
            foreach (Material m in c.Materials)
            {
                m.SetVector(sizeId, size);
                for (int i = 0; i < ids.Length; i++) m.SetTexture(ids[i], tex[i]);
            }
            Array.Copy(tex, c.Fallback, tex.Length);
            c.FallbackSize = size;
            c.Applied = FallbackMark;
        }

        private static Texture FallbackTexture(Map map, int i)
        {
            object comp = Compat_RealisticWater.CompOf(map);
            Texture2D t = null;
            if (comp != null)
                switch (i)
                {
                    case 0: t = fieldRef(comp); break;
                    case 1: t = flowRef(comp); break;
                    case 2: t = plumeRef(comp); break;
                    case 3: t = seaRef(comp); break;
                    case 4: t = tintRef(comp); break;
                    case 5: t = bedRef(comp); break;
                    case 6: t = toxRef(comp); break;
                    case 7: t = tideRef(comp) != null ? shoreRef(comp) : null; break;
                }
            if (t != null) return t;
            return i == 4 ? Texture2D.whiteTexture : Compat_RealisticWater.Clear();
        }

        internal static (int quads, int fans) OverlayParts(TerrainDef[] top, bool[] shown, HashSet<TerrainDef> defs, int sx, int sz, int minX, int minZ,
            int lift, List<OverlayPart> into)
        {
            var parts = new Dictionary<(int, int, TerrainDef), OverlayPart>();
            OverlayPart PartFor(int x, int z, TerrainDef def)
            {
                var key = (x / OverlayBlock, z / OverlayBlock, def);
                if (!parts.TryGetValue(key, out OverlayPart p))
                {
                    p = new OverlayPart { Def = def };
                    parts[key] = p;
                    into.Add(p);
                }
                return p;
            }
            int quads = 0, fans = 0;
            for (int z = 0; z < sz; z++)
            {
                int run = -1;
                TerrainDef runDef = null;
                for (int x = 0; x <= sx; x++)
                {
                    TerrainDef d = null;
                    if (x < sx)
                    {
                        int i = z * sx + x;
                        if (shown[i] && top[i] != null && defs.Contains(top[i])) d = top[i];
                    }
                    if (run >= 0 && (d != runDef || x % OverlayBlock == 0))
                    {
                        OverlayPart p = PartFor(run, z, runDef);
                        int v = p.Verts.Count;
                        float x0 = run + minX, x1 = x + minX, z0 = z + minZ + lift;
                        p.Verts.Add(new Vector3(x0, 0f, z0));
                        p.Verts.Add(new Vector3(x0, 0f, z0 + 1));
                        p.Verts.Add(new Vector3(x1, 0f, z0 + 1));
                        p.Verts.Add(new Vector3(x1, 0f, z0));
                        for (int k = 0; k < 4; k++) p.Colors.Add(Opaque);
                        p.Tris.Add(v);
                        p.Tris.Add(v + 1);
                        p.Tris.Add(v + 2);
                        p.Tris.Add(v);
                        p.Tris.Add(v + 2);
                        p.Tris.Add(v + 3);
                        p.Cover(run + minX, z + minZ, x - 1 + minX);
                        p.Quads++;
                        quads++;
                        run = -1;
                    }
                    if (d != null && run < 0)
                    {
                        run = x;
                        runDef = d;
                    }
                }
            }
            var around = new TerrainDef[8];
            var blends = new List<TerrainDef>(2);
            var on = new bool[8];
            for (int z = 0; z < sz; z++)
                for (int x = 0; x < sx; x++)
                {
                    int i = z * sx + x;
                    TerrainDef self = top[i];
                    if (!shown[i] || self == null) continue;
                    blends.Clear();
                    for (int k = 0; k < 8; k++)
                    {
                        IntVec3 a = GenAdj.AdjacentCellsAroundBottom[k];
                        int nx = x + a.x, nz = z + a.z;
                        TerrainDef other = nx < 0 || nz < 0 || nx >= sx || nz >= sz ? null : top[nz * sx + nx];
                        around[k] = other ?? self;
                        if (other != null && other != self && defs.Contains(other) && other.edgeType != TerrainDef.TerrainEdgeType.Hard
                            && other.renderPrecedence >= self.renderPrecedence && !blends.Contains(other))
                            blends.Add(other);
                    }
                    foreach (TerrainDef blend in blends)
                    {
                        OverlayPart p = PartFor(x, z, blend);
                        int v = p.Verts.Count;
                        float cx = x + minX, cz = z + minZ + lift;
                        p.Verts.Add(new Vector3(cx + 0.5f, 0f, cz));
                        p.Verts.Add(new Vector3(cx, 0f, cz));
                        p.Verts.Add(new Vector3(cx, 0f, cz + 0.5f));
                        p.Verts.Add(new Vector3(cx, 0f, cz + 1));
                        p.Verts.Add(new Vector3(cx + 0.5f, 0f, cz + 1));
                        p.Verts.Add(new Vector3(cx + 1, 0f, cz + 1));
                        p.Verts.Add(new Vector3(cx + 1, 0f, cz + 0.5f));
                        p.Verts.Add(new Vector3(cx + 1, 0f, cz));
                        p.Verts.Add(new Vector3(cx + 0.5f, 0f, cz + 0.5f));
                        for (int k = 0; k < 8; k++) on[k] = false;
                        for (int k = 0; k < 8; k++)
                        {
                            if (around[k] != blend) continue;
                            if (k % 2 == 0)
                            {
                                on[(k + 7) % 8] = true;
                                on[k] = true;
                                on[(k + 1) % 8] = true;
                            }
                            else on[k] = true;
                        }
                        for (int k = 0; k < 8; k++) p.Colors.Add(on[k] ? Opaque : Transparent);
                        p.Colors.Add(Transparent);
                        for (int t = 0; t < 8; t++)
                        {
                            p.Tris.Add(v + t);
                            p.Tris.Add(v + (t + 1) % 8);
                            p.Tris.Add(v + 8);
                        }
                        p.Cover(x + minX, z + minZ, x + minX);
                        p.Fans++;
                        fans++;
                    }
                }
            return (quads, fans);
        }

        internal static IEnumerable<double> MakeOverlay(Rivers r, List<OverlayPart> parts)
        {
            if (parts.Count == 0) yield break;
            var clock = Stopwatch.StartNew();
            var materials = new Dictionary<TerrainDef, Material>();
            var size = new Vector4(1f, 1f, 1f / r.Sx, 1f / r.Sz);
            foreach (OverlayPart p in parts)
            {
                if (materials.ContainsKey(p.Def)) continue;
                Material shared = p.Def.DrawMatSingle;
                Material m = shared == null ? null : new Material(shared) { name = "EndlessHorizon_RW_RiverOutside", renderQueue = shared.renderQueue };
                materials[p.Def] = m;
                if (m == null) continue;
                r.OverlayMaterials.Add(m);
                m.SetVector(sizeId, size);
                for (int i = 0; i < ids.Length; i++)
                    m.SetTexture(ids[i], r.Textures[i] != null ? r.Textures[i] : i == 4 ? Texture2D.whiteTexture : Compat_RealisticWater.Clear());
                m.SetTexture(cellsId, Compat_RealisticWater.Clear());
                m.SetTexture(decorId, Compat_RealisticWater.Clear());
            }
            yield return clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            int made = 0;
            foreach (OverlayPart p in parts)
            {
                if (!materials.TryGetValue(p.Def, out Material m) || m == null) continue;
                var mesh = new Mesh { name = "EndlessHorizon_RW_RiverOutside" };
                mesh.SetVertices(p.Verts);
                mesh.SetColors(p.Colors);
                mesh.SetIndices(p.Tris.ToArray(), MeshTopology.Triangles, 0);
                mesh.RecalculateBounds();
                r.Overlay.Add((p.Rect, mesh, m));
                r.OverlayQuads += p.Quads;
                r.OverlayFans += p.Fans;
                if (++made % 16 == 0)
                {
                    yield return clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                }
            }
            yield return clock.Elapsed.TotalMilliseconds;
        }

        internal static bool Overlaying(Map map) =>
            map != null && copies.TryGetValue(map, out Copies c) && c.Applied is Rivers r && r.Region && r.Overlay.Count > 0;

        internal static void DrawOverlay(Map map, CellRect view, MapComponent comp)
        {
            if (!copies.TryGetValue(map, out Copies c) || !(c.Applied is Rivers r) || !r.Region) return;
            try
            {
                IntVec3 shift = HorizonView.DrawingShift;
                Vector4 band = Compat_RealisticWater.LiftedBand(comp, r.PlayMinZ + shift.z);
                if (band != r.Band)
                {
                    foreach (Material m in r.OverlayMaterials) m.SetVector(bandId, band);
                    r.Band = band;
                }
                CellRect seen = view.ExpandedBy(2);
                Matrix4x4 at = Matrix4x4.Translate(new Vector3(shift.x, 0f, shift.z - r.Lift));
                for (int i = 0; i < r.Overlay.Count; i++)
                    if (r.Overlay[i].rect.Overlaps(seen)) Graphics.DrawMesh(r.Overlay[i].mesh, at, r.Overlay[i].material, 0);
            }
            catch (Exception ex)
            {
                Fail("drawing its river over a level band's ring", ex);
            }
        }

        internal static bool Tide(MapComponent comp) => comp != null && tideRef(comp) != null;

        private static void Fail(string step, Exception error)
        {
            if (broken) return;
            broken = true;
            Detail = "off: failed (" + step + ")";
            Log.Error(IntegrationLog.Prefix + "Realistic Water: " + step + " failed; its river outside the map reads the map's edge again for this session. " + error);
        }

#if EH_DEV
        internal static bool Hidden;

        internal static string Summary(Map map)
        {
            string head = $"on={on} broken={broken} detail=\"{Detail}\" riverDefs={(riverDefs == null ? -1 : riverDefs.Count)}";
            if (map == null || !copies.TryGetValue(map, out Copies c)) return head + " copies=none";
            Rivers r = Results.Current(map);
            string state = c.Applied == null ? "rw-globals" : c.Applied == FallbackMark ? "rw-own" : "ring";
            int inCache = 0;
            Dictionary<(TerrainDef, bool, ColorDef), Material> cache = cacheRef(map.terrainGrid);
            foreach (Material m in c.Materials)
                foreach (Material v in cache.Values)
                    if (v == m) { inCache++; break; }
            int textures = 0;
            if (r != null) foreach (Texture2D t in r.Textures) if (t != null) textures++;
            string overlay = r == null || !r.Region ? "" : $" region=lift{r.Lift} overlayPieces={r.Overlay.Count} overlayQuads={r.OverlayQuads} overlayFans={r.OverlayFans} overlayMaterials={r.OverlayMaterials.Count} band={r.Band.y}";
            if (c.Applied is Rivers a && a.Region) state = "ring-overlay";
            return head + $" copies={c.Materials.Count} inCache={inCache} state={state} ring={(r == null ? "none" : r.Sx + "x" + r.Sz)} textures={textures} hidden={Hidden}" + overlay;
        }
#endif
    }
}
