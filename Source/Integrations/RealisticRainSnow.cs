using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static partial class Compat_RealisticRainOutside
    {
        internal const string SnowId = "terrain.snow";

        internal static bool Snow { get; private set; }

        private static Type snowLayerType;
        private static FieldInfo snowMatField, snowMapField, snowPixelsField, settingsField, snowPatchesField;

        private static string EnableSnow(Harmony harmony, string modRoot)
        {
            Snow = false;
            snowLayerType = AccessTools.TypeByName("RealisticRain.SectionLayer_RRSnow");
            Type render = AccessTools.TypeByName("RealisticRain.PuddleRender"), mod = AccessTools.TypeByName("RealisticRain.RealisticRainMod");
            if (snowLayerType == null || render == null || mod == null) return "its snow types not found";
            if (!layerType.IsAssignableFrom(snowLayerType) || snowLayerType.GetConstructor(new[] { typeof(Section) }) == null)
                return "SectionLayer_RRSnow changed";
            if (AccessTools.DeclaredMethod(snowLayerType, "Regenerate", Type.EmptyTypes) != null) return "SectionLayer_RRSnow regenerates by itself";
            MethodInfo material = AccessTools.DeclaredPropertyGetter(snowLayerType, "Material");
            if (material == null || material.ReturnType != typeof(Material)) return "SectionLayer_RRSnow.Material missing";
            snowMatField = AccessTools.Field(render, "SnowMat");
            snowMapField = AccessTools.Field(render, "SnowMap");
            snowPixelsField = AccessTools.Field(compType, "snowPixels");
            settingsField = AccessTools.Field(mod, "Settings");
            snowPatchesField = settingsField == null ? null : AccessTools.Field(settingsField.FieldType, "snowPatches");
            if (snowMatField?.FieldType != typeof(Material) || !snowMatField.IsStatic || snowMapField?.FieldType != typeof(Map) || !snowMapField.IsStatic)
                return "PuddleRender.SnowMat/SnowMap missing";
            if (snowPixelsField?.FieldType != typeof(Color32[])) return "MapComponent_Puddles.snowPixels missing";
            if (settingsField == null || !settingsField.IsStatic || snowPatchesField?.FieldType != typeof(bool)) return "its snow patches setting not found";
            string bad = RealisticRainRules.SnowFragmentProblem(ShaderText(modRoot, "RR_Snow.frag.glsl"));
            if (bad != null) return bad;
            harmony.Patch(material, prefix: new HarmonyMethod(typeof(Compat_RealisticRainOutside), nameof(SnowMaterialPrefix)));
            if (!HorizonExtensions.RegisterLayer(Owner, snowLayerType, null, WantedSnow, joinMapEdge: false, callDrawLayer: false))
                return "its snow layer was refused";
            Snow = true;
            if (!HorizonExtensions.ReplaceWithLayer(Owner, SnowId, snowLayerType))
            {
                Snow = false;
                return SnowId + " is taken by " + HorizonExtensions.StateOf(SnowId);
            }
            return null;
        }

        private static bool SnowPatchesOn()
        {
            object settings = settingsField.GetValue(null);
            return settings != null && (bool)snowPatchesField.GetValue(settings);
        }

        private const int SpanGap = 8;

        private static void SnowCells(RainGrid g, List<int> cells)
        {
            g.SnowCount = cells.Count;
            g.SnowCell = cells.ToArray();
            g.SnowTexel = new int[g.SnowCount];
            g.SnowQuadrant = new byte[g.SnowCount];
            var spans = new List<int>();
            for (int i = 0; i < g.SnowCount; i++)
            {
                int x = g.SnowCell[i] % g.GW - g.West, z = g.SnowCell[i] / g.GW - g.South;
                int q = RealisticRainRules.QuadrantOf(x, z);
                RealisticRainRules.TextureSize(q, g.West, g.South, g.East, g.North, out int tw, out int _);
                g.SnowQuadrant[i] = (byte)q;
                g.SnowTexel[i] = RealisticRainRules.TexelOf(x, z, tw);
                int n = spans.Count;
                if (n > 0 && spans[n - 2] == z && x - (spans[n - 3] + spans[n - 1] - 1) <= SpanGap) spans[n - 1] = x - spans[n - 3] + 1;
                else spans.AddRange(new[] { i, x, z, 1 });
            }
            g.SnowSpans = spans.ToArray();
            bool Shows(int x, int z) => g.SnowKind[g.Index(x, z)] == RainGrid.SnowLand;
            g.SnowAnchorRows = new bool[g.North];
            for (int z = 0; z < g.North; z++)
                for (int x = -g.West; x < 0 && !g.SnowAnchorRows[z]; x++) g.SnowAnchorRows[z] = Shows(x, z);
            g.SnowAnchorColumns = new bool[g.East];
            for (int x = 0; x < g.East; x++)
                for (int z = -g.South; z < 0 && !g.SnowAnchorColumns[x]; z++) g.SnowAnchorColumns[x] = Shows(x, z);
            for (int z = -g.South; z < 0 && !g.SnowAnchorCorner; z++)
                for (int x = -g.West; x < 0 && !g.SnowAnchorCorner; x++) g.SnowAnchorCorner = Shows(x, z);
        }

        private static bool WantedSnow(Map map, CellRect rect)
        {
            if (!On || !Snow) return false;
            RainGrid g = grids.Building(map);
            if (g?.SnowKind == null || !RealisticRainRules.OneQuadrant(rect) || !g.Covers(rect) || snowMatField.GetValue(null) == null) return false;
            bool any = false;
            for (int z = rect.minZ; z <= rect.maxZ; z++)
                for (int x = rect.minX; x <= rect.maxX; x++)
                {
                    int cell = g.Index(x, z);
                    if (g.Kind[cell] == RainGrid.Inside) return false;
                    any |= g.SnowKind[cell] == RainGrid.SnowLand;
                }
            if (any) g.SnowStrips.Add(rect);
            return any;
        }

        public static bool SnowMaterialPrefix(SectionLayer __instance, ref Material __result)
        {
            Regen r = regenerating;
            if (r == null || r.Layer != __instance || !r.Snow) return true;
            try
            {
                Material m = r.State.SnowMaterialFor(r.Quadrant);
                if (m != null)
                {
                    __result = m;
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "Realistic Rain outside: its snow material could not be copied; the strip stays empty. " + ex, 0x45485255);
            }
            regenerating = null;
            return true;
        }

        internal sealed partial class RainMap
        {
            internal readonly Material[] SnowMats = new Material[4];
            internal readonly Texture2D[] SnowTex = new Texture2D[4];
            internal readonly Color32[][] SnowPx = new Color32[4][];
            internal RainGrid SnowGrid;
            internal bool SnowDirty = true, SnowFailed;
            internal int SnowRevision = int.MinValue, PollutedRevision = int.MinValue, SnowEdgeCheck;
            internal float[] SnowRow = new float[0], PollutedRow = new float[0];
            internal double SnowMs, SnowLongestMs, SnowFrameMs;
            internal int SnowRefreshes, SnowEdgeUploads;
            internal int SnowSpan = -1, SnowUpload = -1;
            internal bool ShoreNow;
            internal double SnowRunMs, SnowUploadMs, SnowRunFrameMs;

            internal Material SnowMaterialFor(int q)
            {
                if (SnowMats[q] != null) return SnowMats[q];
                if (!(snowMatField.GetValue(null) is Material rr)) return null;
                Ids();
                SnowMats[q] = new Material(rr) { name = "EndlessHorizon_RealisticRainSnow_" + RealisticRainRules.QuadrantNames[q] };
                BindSnow(this, q);
                return SnowMats[q];
            }

            internal void FreeSnow()
            {
                for (int q = 0; q < 4; q++)
                {
                    if (SnowTex[q] != null) UnityEngine.Object.Destroy(SnowTex[q]);
                    if (SnowMats[q] != null) UnityEngine.Object.Destroy(SnowMats[q]);
                    SnowTex[q] = null;
                    SnowMats[q] = null;
                    SnowPx[q] = null;
                }
                SnowGrid = null;
            }
        }

        private static void BindSnow(RainMap st, int q)
        {
            Material m = st.SnowMats[q];
            if (m == null) return;
            Texture2D tex = st.SnowFailed ? null : st.SnowTex[q];
            m.SetTexture(dataTexId, tex != null ? tex : Empty());
            m.SetVector(mapSizeId, tex != null ? RealisticRainRules.MapSizeOf(q, tex.width, tex.height) : RealisticRainRules.MapSizeOf(q, 1, 1));
        }

        private static readonly byte LandShore = (byte)(Mathf.Clamp01((-0.85f + 3f) / 6f) * 255f + 0.5f);
        private static readonly byte WaterShore = (byte)(Mathf.Clamp01((0.85f + 3f) / 6f) * 255f + 0.5f);

        private static void AttachSnow(RainMap st, RainGrid g)
        {
            Ids();
            for (int q = 0; q < 4; q++)
            {
                RealisticRainRules.TextureSize(q, g.West, g.South, g.East, g.North, out int w, out int h);
                if (st.SnowTex[q] == null || st.SnowTex[q].width != w || st.SnowTex[q].height != h)
                {
                    if (st.SnowTex[q] != null) UnityEngine.Object.Destroy(st.SnowTex[q]);
                    st.SnowTex[q] = NewTexture(w, h, "EndlessHorizon_RealisticRainSnow_" + RealisticRainRules.QuadrantNames[q], FilterMode.Bilinear);
                    st.SnowPx[q] = new Color32[w * h];
                }
                else Array.Clear(st.SnowPx[q], 0, st.SnowPx[q].Length);
            }
            var water = new Color32(0, 0, 255, WaterShore);
            var closedLand = new Color32(0, 0, 0, LandShore);
            var closedWater = new Color32(0, 0, 0, WaterShore);
            for (int z = -g.South; z < g.North; z++)
                for (int x = -g.West; x < g.East; x++)
                {
                    byte kind = g.SnowKind[g.Index(x, z)];
                    if (kind != RainGrid.SnowWater && kind < RainGrid.SnowClosedLand) continue;
                    int q = RealisticRainRules.QuadrantOf(x, z);
                    RealisticRainRules.TextureSize(q, g.West, g.South, g.East, g.North, out int w, out int _);
                    st.SnowPx[q][RealisticRainRules.TexelOf(x, z, w)] = kind == RainGrid.SnowWater ? water : kind == RainGrid.SnowClosedWater ? closedWater : closedLand;
                }
            for (int i = 0; i < g.SnowCount; i++) st.SnowPx[g.SnowQuadrant[i]][g.SnowTexel[i]] = new Color32(0, 0, 255, LandShore);
            for (int z = 0; z < g.North; z++)
                if (g.SnowAnchorRows[z]) st.SnowPx[RealisticRainRules.West][RealisticRainRules.TexelOf(-1, z, g.West)].b = 255;
            for (int x = 0; x < g.East; x++)
                if (g.SnowAnchorColumns[x]) st.SnowPx[RealisticRainRules.South][RealisticRainRules.TexelOf(x, -1, g.East)].b = 255;
            if (g.SnowAnchorCorner) st.SnowPx[RealisticRainRules.SouthWest][0].b = 255;
            if (st.SnowRow.Length < g.GW)
            {
                st.SnowRow = new float[g.GW];
                st.PollutedRow = new float[g.GW];
            }
            st.SnowGrid = g;
            st.SnowDirty = true;
            st.SnowSpan = st.SnowUpload = -1;
            st.ShoreWritten = false;
            st.EdgeRead = false;
            for (int q = 0; q < 4; q++) BindSnow(st, q);
        }

        private static void SnowBeforeDraw(Map map, CellRect view, RainGrid g, RainMap st)
        {
            if (st.SnowFailed || g.SnowKind == null || g.SnowStrips.Count == 0) return;
            if (!(snowMapField.GetValue(null) is Map shown) || shown != map || !SnowPatchesOn()) return;
            try
            {
                if (st.SnowGrid != g) AttachSnow(st, g);
                int snow = HorizonInfo.Revision(map, "surface.snow"), polluted = HorizonInfo.Revision(map, "surface.polluted");
                if (snow != st.SnowRevision || polluted != st.PollutedRevision) st.SnowDirty = true;
                if (!SnowSeen(g, view)) return;
                if (st.SnowDirty && st.SnowSpan < 0 && st.SnowUpload < 0)
                {
                    st.SnowRevision = snow;
                    st.PollutedRevision = polluted;
                    st.SnowDirty = false;
                    st.SnowSpan = 0;
                    st.SnowRunMs = st.SnowRunFrameMs = 0;
                    st.ShoreNow = ShoreOn(map, st, g);
                }
                if (st.SnowSpan >= 0 || st.SnowUpload >= 0) RefreshSnow(map, st);
                else if (Time.frameCount >= st.SnowEdgeCheck)
                {
                    st.SnowEdgeCheck = Time.frameCount + 30;
                    if (ShoreOn(map, st, g) != st.ShoreNow)
                    {
                        st.SnowDirty = true;
                        st.ShoreModeChanges++;
                    }
                    else if (CopySnowEdge(map, st)) ShoreEdgeChanged(st, g);
                }
            }
            catch (Exception ex)
            {
                st.SnowFailed = true;
                for (int q = 0; q < 4; q++) BindSnow(st, q);
                HorizonInfo.Report(Owner, "snow outside", "off: drawing failed (see the log)");
                Log.Error(IntegrationLog.Prefix + "Realistic Rain's snow patches outside failed and are off for this map. " + ex);
            }
        }

        private static bool SnowSeen(RainGrid g, CellRect view)
        {
            if (view.Width <= 0 || view.Height <= 0) return true;
            CellRect r = view.ExpandedBy(2);
            foreach (CellRect strip in g.SnowStrips)
                if (strip.Overlaps(r)) return true;
            return false;
        }

        private static readonly long SnowBudget = Stopwatch.Frequency / 1000;

        private static void RefreshSnow(Map map, RainMap st)
        {
            long started = Stopwatch.GetTimestamp();
            RainGrid g = st.SnowGrid;
            int[] spans = g.SnowSpans;
            bool shore = st.ShoreNow && g.ShoreLand != null;
            if (st.SnowSpan >= 0)
            {
                int s = st.SnowSpan;
                for (; s < spans.Length; s += 4)
                {
                    int si = spans[s], x0 = spans[s + 1], z = spans[s + 2], width = spans[s + 3];
                    int end = s + 4 < spans.Length ? spans[s + 4] : g.SnowCount;
                    var run = new CellRect(x0, z, width, 1);
                    if (!HorizonWorld.Copy(map, "surface.snow", run, st.SnowRow))
                    {
                        st.SnowSpan = -1;
                        st.SnowRevision = int.MinValue;
                        return;
                    }
                    bool pollution = HorizonWorld.Copy(map, "surface.polluted", run, st.PollutedRow);
                    int first = (z + g.South) * g.GW + x0 + g.West;
                    for (; si < end; si++)
                    {
                        int i = g.SnowCell[si] - first;
                        float depth = st.SnowRow[i];
                        byte r = depth > 0f ? (byte)(Mathf.Clamp01(depth) * 255f + 0.5f) : (byte)0;
                        byte dirt = pollution && r > 0 && st.PollutedRow[i] >= 0.5f ? (byte)255 : (byte)0;
                        st.SnowPx[g.SnowQuadrant[si]][g.SnowTexel[si]] = new Color32(r, dirt, 255, shore ? g.ShoreLand[si] : LandShore);
                    }
                    if (Stopwatch.GetTimestamp() - started >= SnowBudget && s + 4 < spans.Length)
                    {
                        st.SnowSpan = s + 4;
                        SnowSpent(st, started);
                        return;
                    }
                }
                if (shore && s != spans.Length + 4 && Stopwatch.GetTimestamp() - started >= SnowBudget)
                {
                    st.SnowSpan = spans.Length + 4;
                    SnowSpent(st, started);
                    return;
                }
                st.SnowSpan = -1;
                CopySnowEdge(map, st);
                ApplyShore(st, g, shore);
                st.SnowUpload = 0;
            }
            int uploads = 0;
            while (st.SnowUpload >= 0 && st.SnowUpload < 4)
            {
                if (uploads > 0 && Stopwatch.GetTimestamp() - started >= SnowBudget) break;
                long before = Stopwatch.GetTimestamp();
                Upload(st.SnowTex[st.SnowUpload], st.SnowPx[st.SnowUpload], ref uploads);
                st.SnowUploadMs = Math.Max(st.SnowUploadMs, (Stopwatch.GetTimestamp() - before) * 1000.0 / Stopwatch.Frequency);
                st.SnowUpload++;
            }
            SnowSpent(st, started);
            if (st.SnowUpload < 4) return;
            st.SnowUpload = -1;
            st.SnowMs = st.SnowRunMs;
            st.SnowLongestMs = Math.Max(st.SnowLongestMs, st.SnowMs);
            st.SnowRefreshes++;
            st.SnowEdgeCheck = Time.frameCount + 30;
        }

        private static void SnowSpent(RainMap st, long started)
        {
            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            st.SnowRunMs += ms;
            st.SnowRunFrameMs = Math.Max(st.SnowRunFrameMs, ms);
            st.SnowFrameMs = Math.Max(st.SnowFrameMs, ms);
        }

        private static bool CopySnowEdge(Map map, RainMap st)
        {
            RainGrid g = st.SnowGrid;
            MapComponent comp = st.Comp ??= ComponentOf(map);
            var pixels = comp == null ? null : snowPixelsField.GetValue(comp) as Color32[];
            if (pixels == null || pixels.Length != g.W * g.H) return false;
            Color32[] ne = st.SnowPx[RealisticRainRules.NorthEast];
            bool changed = !st.EdgeRead;
            st.EdgeRead = true;
            for (int j = 0; j < g.EdgeTexel.Length; j++)
            {
                Color32 px = pixels[g.EdgeMap[j]], had = ne[g.EdgeTexel[j]];
                if (px.r == had.r && px.g == had.g && px.b == had.b && px.a == had.a) continue;
                ne[g.EdgeTexel[j]] = px;
                changed = true;
            }
            return changed;
        }

        private static void Upload(Texture2D tex, Color32[] px, ref int uploads)
        {
            tex.SetPixels32(px);
            tex.Apply(false);
            uploads++;
        }

        internal static string SnowSummary(Map map)
        {
            RainGrid g = map == null ? null : grids.Current(map);
            RainMap st = null;
            if (map != null) maps.TryGetValue(map, out st);
            bool shown = snowMapField != null && snowMapField.GetValue(null) as Map == map;
            return $"snow={Snow} patches={(settingsField != null && SnowPatchesOn())} rrShowsSnow={shown} state={HorizonExtensions.StateOf(SnowId)}"
                + $" strips={g?.SnowStrips.Count ?? 0} open={g?.SnowCount ?? 0} refreshes={st?.SnowRefreshes ?? 0} edgeUploads={st?.SnowEdgeUploads ?? 0}"
                + $" ms={N(st?.SnowMs ?? 0)} longestMs={N(st?.SnowLongestMs ?? 0)} longestFrameMs={N(st?.SnowFrameMs ?? 0)} lastLongestFrameMs={N(st?.SnowRunFrameMs ?? 0)} longestUploadMs={N(st?.SnowUploadMs ?? 0)} failed={st?.SnowFailed ?? false}"
                + ShoreSummary(map, g, st);
        }
    }
}
