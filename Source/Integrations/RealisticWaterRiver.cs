using System;
using System.Collections.Generic;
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
        private static int sizeId;
        private static List<TerrainDef> riverDefs;
        private static readonly object FallbackMark = new object();
        private static readonly Texture[] scratch = new Texture[8];

        internal sealed class Rivers
        {
            internal int W, H, Sx, Sz;
            internal Texture2D[] Textures = new Texture2D[8];
            internal int Made;

            internal void Destroy()
            {
                for (int i = 0; i < Textures.Length; i++)
                {
                    if (Textures[i] != null) UnityEngine.Object.Destroy(Textures[i]);
                    Textures[i] = null;
                }
            }
        }

        internal static readonly StepResult<Rivers> Results = new StepResult<Rivers>(r => r.Destroy());

        private sealed class Copies
        {
            internal int W, H;
            internal readonly List<Material> Materials = new List<Material>();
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
                if (use)
                {
                    if (c.Applied == r) return;
                    var size = new Vector4(r.W, r.H, 1f / r.Sx, 1f / r.Sz);
                    foreach (Material m in c.Materials)
                    {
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
            return head + $" copies={c.Materials.Count} inCache={inCache} state={state} ring={(r == null ? "none" : r.Sx + "x" + r.Sz)} textures={textures} hidden={Hidden}";
        }
#endif
    }
}
