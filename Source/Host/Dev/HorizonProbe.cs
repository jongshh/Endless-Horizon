using System;
using System.Linq;
using System.Text;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class HorizonProbe
    {
        public const string Tag = "EH_PROBE ";

        private static Map probeMap;
        private static float t0;
        private static int step;
        private static float dtSum;
        private static int dtCount;

        public static void OnBuilt(HorizonState s)
        {
            Map map = s.map;
            Log.Message(EndlessHorizonMod.LogPrefix + HorizonDiagnostics.BuiltLine(s));
            if (EndlessHorizonMod.ProbeMode)
            {
                Log.Message(EndlessHorizonMod.LogPrefix + Tag + CoastReport(map, true));
            }
        }

        public static string CoastReport(Map map, bool withReplay)
        {
            CoastNoise.Source src = CoastNoise.Captured(map);
            if (CoastNoise.CoastWorkerOf(map) == null)
            {
                return "coast: no coast mutator on this tile";
            }
            var sb = new StringBuilder();
            if (src == null)
            {
                sb.Append("coast: no capture (map was loaded, not generated this session)");
                if (withReplay)
                {
                    src = CoastNoise.Replay(map);
                    sb.Append(src == null ? "; replay failed" : "; using replay");
                }
                if (src == null)
                {
                    return sb.ToString();
                }
            }
            sb.Append($"coast[{src.origin}] {src.worker.GetType().Name}: ");
            int tp = 0, fp = 0, fn = 0;
            double edgeStep = 0, innerStep = 0;
            int edgeN = 0;
            using (new CoastNoise.Scope(src))
            {
                foreach (IntVec3 c in map.AllCells)
                {
                    bool predicted = CoastNoise.Value(src, c) < 0.5f;
                    TerrainDef t = c.GetTerrain(map);
                    bool actual = t != null && t.IsOcean;
                    if (predicted && actual) tp++;
                    else if (predicted) fp++;
                    else if (actual) fn++;
                }
                foreach (IntVec3 b in CellRect.WholeMap(map).EdgeCells)
                {
                    IntVec3 outward = Outward(map, b);
                    float vb = CoastNoise.Value(src, b);
                    edgeStep += Math.Abs(CoastNoise.Value(src, b + outward) - vb);
                    innerStep += Math.Abs(vb - CoastNoise.Value(src, b - outward));
                    edgeN++;
                }
            }
            sb.Append($"waterAgreement tp={tp} fp={fp} fn={fn} iou={(tp + fp + fn == 0 ? 0f : tp / (float)(tp + fp + fn)):F3}; ");
            sb.Append($"continuity meanStep edge→out={edgeStep / Math.Max(1, edgeN):F4} in→edge={innerStep / Math.Max(1, edgeN):F4}");

            if (withReplay && src.origin == "capture")
            {
                CoastNoise.Source rep = CoastNoise.Replay(map);
                if (rep == null)
                {
                    sb.Append("; replay=null");
                }
                else
                {
                    float maxDiff = 0f;
                    int n = 0;
                    for (int x = -40; x < map.Size.x + 40; x += 7)
                    {
                        for (int z = -40; z < map.Size.z + 40; z += 7)
                        {
                            var c = new IntVec3(x, 0, z);
                            float a, b;
                            using (new CoastNoise.Scope(src)) a = CoastNoise.Value(src, c);
                            using (new CoastNoise.Scope(rep)) b = CoastNoise.Value(rep, c);
                            maxDiff = Math.Max(maxDiff, Math.Abs(a - b));
                            n++;
                        }
                    }
                    sb.Append($"; replay vs capture maxDiff={maxDiff:F6} over {n} samples");
                }
            }
            return sb.ToString();
        }

        private static IntVec3 Outward(Map map, IntVec3 b)
        {
            if (b.x == 0) return IntVec3.West;
            if (b.x == map.Size.x - 1) return IntVec3.East;
            if (b.z == 0) return IntVec3.South;
            return IntVec3.North;
        }

        public static IntVec3? WaterEdgeMidpoint(Map map)
        {
            int best = 10;
            IntVec3? result = null;
            IntVec3 size = map.Size;
            (Rot4 rot, IntVec3 mid)[] edges =
            {
                (Rot4.West, new IntVec3(0, 0, size.z / 2)), (Rot4.East, new IntVec3(size.x - 1, 0, size.z / 2)),
                (Rot4.South, new IntVec3(size.x / 2, 0, 0)), (Rot4.North, new IntVec3(size.x / 2, 0, size.z - 1)),
            };
            foreach ((Rot4 rot, IntVec3 mid) in edges)
            {
                int water = CellRect.WholeMap(map).GetEdgeCells(rot).Count(c => c.GetTerrain(map)?.IsWater ?? false);
                if (water > best)
                {
                    best = water;
                    result = mid;
                }
            }
            return result;
        }

        private static Vector3? pinPos;
        private static float pinSize;

        public static void JumpTo(IntVec3 cell, float size = 30f)
        {
            Find.CameraDriver.SetRootPosAndSize(new Vector3(cell.x, 0f, cell.z), size);
            if (EndlessHorizonMod.ProbeMode)
            {
                pinPos = new Vector3(cell.x, 0f, cell.z);
                pinSize = size;
            }
        }

        private static void Shot(string name, HorizonState s)
        {
            float ms = dtCount == 0 ? 0f : dtSum / dtCount * 1000f;
            Log.Message($"{EndlessHorizonMod.LogPrefix}{Tag}shot={name} hideRing={HorizonDebug.HideRing} drawnChunks={s.LastDrawnChunks} drawCalls={s.LastDrawCalls} avgFrameMs={ms:F2} frames={dtCount} cam={Find.CameraDriver.MapPosition}");
            ScreenshotTaker.TakeNonSteamShot(name);
        }

        private static void ResetFrameStats()
        {
            dtSum = 0f;
            dtCount = 0;
        }

        public static void OnFrame(Map map, HorizonState s)
        {
            if (!EndlessHorizonMod.ProbeMode || step < 0)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (probeMap != map)
            {
                probeMap = map;
                t0 = now;
                step = 0;
                Log.Message(EndlessHorizonMod.LogPrefix + Tag + "start");
            }
            dtSum += Time.deltaTime;
            dtCount++;
            if (pinPos.HasValue)
            {
                Find.CameraDriver.SetRootPosAndSize(pinPos.Value, pinSize);
            }
            float t = now - t0;
            switch (step)
            {
                case 0 when t > 3f:
                    JumpTo(new IntVec3(0, 0, 0));
                    ResetFrameStats();
                    step++;
                    break;
                case 1 when t > 7f:
                    Shot("eh_corner_on", s);
                    step++;
                    break;
                case 2 when t > 9f:
                    HorizonDebug.HideRing = true;
                    ResetFrameStats();
                    step++;
                    break;
                case 3 when t > 13f:
                    Shot("eh_corner_off", s);
                    step++;
                    break;
                case 4 when t > 15f:
                    HorizonDebug.HideRing = false;
                    IntVec3? water = WaterEdgeMidpoint(map);
                    if (water.HasValue)
                    {
                        JumpTo(water.Value, 40f);
                    }
                    else
                    {
                        JumpTo(new IntVec3(map.Size.x / 2, 0, 0), 40f);
                    }
                    Log.Message($"{EndlessHorizonMod.LogPrefix}{Tag}edge view target={(water.HasValue ? "water edge " + water.Value : "south edge (no water edge)")}");
                    ResetFrameStats();
                    step++;
                    break;
                case 5 when t > 19f:
                    Shot("eh_edge_on", s);
                    step++;
                    break;
                case 6 when t > 22f:
                    Log.Message(EndlessHorizonMod.LogPrefix + Tag + "done");
                    pinPos = null;
                    step = -1;
                    break;
            }
        }
    }

}
