using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Noise;

namespace EndlessHorizon
{
    internal sealed class GenerationStacked
    {
        internal readonly CellRect Surface;
        internal readonly int Slot, SurfaceBand, MapWidth, MapHeight;

        internal readonly int LevelsAbove;

        internal IntVec3 Center => Surface.CenterCell;

        internal float RiverWidthCap => Surface.Height * 0.22f;

        internal GenerationStacked(CellRect surface, int slot, int surfaceBand, int mapWidth, int mapHeight, int levelsAbove = 0)
        {
            Surface = surface;
            Slot = slot;
            SurfaceBand = surfaceBand;
            MapWidth = mapWidth;
            MapHeight = mapHeight;
            LevelsAbove = levelsAbove;
        }

        internal int LevelShift(int level) => level * Slot;

        private static bool bound;
        private static Func<Map, bool> banded;
        private static Func<Map, int> groundBand, bandCount;
        private static Func<Map, int, CellRect> bandRect;

        internal static GenerationStacked For(Map map, int width, int height, List<string> unsupported)
        {
            if (map == null || !Bind()) return null;
            try
            {
                if (!banded(map)) return null;
                int band = groundBand(map), count = bandCount(map);
                CellRect surface = bandRect(map, band);
                int slot = count > 1 ? bandRect(map, 1).minZ - bandRect(map, 0).minZ : height;
                if (surface.minX != 0 || surface.Width != width || surface.Height <= 0 || surface.minZ < 0
                    || surface.maxZ >= height || slot < surface.Height || band * slot != surface.minZ)
                {
                    unsupported.Add("stacked map: unexpected band layout " + surface + " slot " + slot + " band " + band + "; the whole map is replayed");
                    return null;
                }
                int above = 0;
                for (int b = band + 1; b < count; b++)
                {
                    CellRect r = bandRect(map, b);
                    if (r.minX != surface.minX || r.Width != surface.Width || r.Height != surface.Height
                        || r.minZ != surface.minZ + (b - band) * slot || r.maxZ >= height) break;
                    above++;
                }
                return new GenerationStacked(surface, slot, band, width, height, above);
            }
            catch (Exception ex)
            {
                unsupported.Add("stacked map: band layout unreadable");
                Log.ErrorOnce(HorizonLog.Prefix + "Reading As above, So below II's band layout failed; the stacked map is replayed as one map. " + ex, 0x4548534B);
                return null;
            }
        }

        internal static bool IsStacked(Map map)
        {
            if (map == null || !Bind()) return false;
            try
            {
                return banded(map);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(HorizonLog.Prefix + "Reading As above, So below II's band layout failed; the map is treated as one map. " + ex, 0x4548534C);
                return false;
            }
        }

        private static bool Bind()
        {
            if (bound) return banded != null;
            bound = true;
            Type bands = AccessTools.TypeByName("AsAboveSoBelow.ABBands");
            if (bands == null) return false;
            try
            {
                banded = AccessTools.MethodDelegate<Func<Map, bool>>(AccessTools.Method(bands, "Banded", new[] { typeof(Map) }));
                groundBand = AccessTools.MethodDelegate<Func<Map, int>>(AccessTools.Method(bands, "SurfaceBand", new[] { typeof(Map) }));
                bandCount = AccessTools.MethodDelegate<Func<Map, int>>(AccessTools.Method(bands, "BandCount", new[] { typeof(Map) }));
                bandRect = AccessTools.MethodDelegate<Func<Map, int, CellRect>>(AccessTools.Method(bands, "RectOfBand", new[] { typeof(Map), typeof(int) }));
                return true;
            }
            catch (Exception ex)
            {
                banded = null;
                Log.Error(HorizonLog.Prefix + "As above, So below II's band layout could not be bound; its stacked maps are replayed as one map. " + ex);
                return false;
            }
        }

        internal IntVec3 IntoSurface(IntVec3 c)
        {
            if (c.z >= Surface.minZ && c.z <= Surface.maxZ) return c;
            int h = Mathf.Max(1, Surface.Height);
            float share = MapHeight <= 0 ? 0.5f : Mathf.Clamp01(c.z / (float)MapHeight);
            return new IntVec3(c.x, c.y, Surface.minZ + Mathf.Clamp(Mathf.RoundToInt(share * (h - 1)), 0, h - 1));
        }

        internal void Redirect(Translate t, IntVec3 lakeCenter)
        {
            double half = MapHeight / 2.0;
            if (Math.Abs(t.Z + half) > 0.5 || Math.Abs(t.X + MapWidth / 2.0) > 0.5) return;
            if (lakeCenter.IsValid && Math.Abs(t.X + lakeCenter.x) <= 0.5 && Math.Abs(t.Z + lakeCenter.z) <= 0.5) return;
            t.Z += half - (Surface.minZ + Surface.Height / 2.0);
        }

        internal IntVec3 RiverCenter() =>
            IntoSurface(new IntVec3((int)(Rand.Range(0.3f, 0.7f) * MapWidth), 0, (int)(Rand.Range(0.3f, 0.7f) * MapHeight)));

        internal IntVec3 LakeCenter(Map map)
        {
            if (Find.World.landmarks.landmarks.TryGetValue(map.Tile, out Landmark landmark) && landmark.isComboLandmark) return Center;
            Rand.PushState(map.Tile.tileId);
            try
            {
                int x = Center.x + Mathf.RoundToInt(MapWidth * Rand.Range(-0.4f, 0.4f));
                int z = Center.z + Mathf.RoundToInt(MapHeight * Rand.Range(-0.4f, 0.4f));
                return IntoSurface(new IntVec3(x, 0, z));
            }
            finally { Rand.PopState(); }
        }

        internal IntVec3 NotEdgeCell(int minEdge)
        {
            if (minEdge > MapWidth / 2 || minEdge > MapHeight / 2) return IntVec3.Invalid;
            int x = Rand.Range(minEdge, MapWidth - minEdge);
            int z = Rand.Range(minEdge, MapHeight - minEdge);
            return new IntVec3(x, 0, z);
        }

        internal bool InSkyBand(int z) => (z < Surface.minZ || z > Surface.maxZ) && z / Slot > Surface.minZ / Slot;

        private static readonly AccessTools.FieldRef<ModuleBase, ModuleBase[]> modules = AccessTools.FieldRefAccess<ModuleBase, ModuleBase[]>("modules");

        internal static List<(FieldInfo field, ModuleBase value)> Noises(object worker)
        {
            var found = new List<(FieldInfo, ModuleBase)>();
            for (Type t = worker.GetType(); t != null && t != typeof(object); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (typeof(ModuleBase).IsAssignableFrom(f.FieldType)) found.Add((f, (ModuleBase)f.GetValue(worker)));
            return found;
        }

        internal void RedirectNew(object worker, List<(FieldInfo field, ModuleBase value)> before, IntVec3 lakeCenter)
        {
            var seen = new HashSet<ModuleBase>(ReferenceEqualityComparer.Instance);
            foreach ((FieldInfo _, ModuleBase old) in before) Mark(old, seen);
            foreach ((FieldInfo field, ModuleBase old) in before)
                if (field.GetValue(worker) is ModuleBase now && !ReferenceEquals(now, old)) Walk(now, seen, lakeCenter);
        }

        private static void Mark(ModuleBase m, HashSet<ModuleBase> seen)
        {
            if (m == null || !seen.Add(m)) return;
            ModuleBase[] subs = modules(m);
            if (subs != null) foreach (ModuleBase s in subs) Mark(s, seen);
        }

        private void Walk(ModuleBase m, HashSet<ModuleBase> seen, IntVec3 lakeCenter)
        {
            if (m == null || !seen.Add(m)) return;
            if (m is Translate t) Redirect(t, lakeCenter);
            ModuleBase[] subs = modules(m);
            if (subs != null) foreach (ModuleBase s in subs) Walk(s, seen, lakeCenter);
        }
    }
}
