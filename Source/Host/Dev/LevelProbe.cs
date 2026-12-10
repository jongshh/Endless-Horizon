#if EH_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using LudeonTK;
using RimWorld;
using Verse;

namespace EndlessHorizon
{
    internal static class LevelProbe
    {
        private const string Tag = "EH_LEVELS ";

        [DebugAction("Endless Horizon", "Stacked map: judge levels", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void JudgeAll()
        {
            try
            {
                Map map = Find.CurrentMap;
                HorizonState state = HorizonRegistry.Peek(map);
                if (state?.Field == null || state.Domain == null)
                {
                    Log.Message(HorizonLog.Prefix + Tag + "count=0 reason=no ring");
                    return;
                }
                LevelModule levels = state.Field.UpperLevels;
                Log.Message(HorizonLog.Prefix + Tag + "count=" + levels.Count + DescribeRules(levels.Rules));
                if (levels.Count == 0) return;
                string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "EH_Levels");
                Directory.CreateDirectory(dir);
                for (int run = 0; run < 2; run++)
                {
                if (run == 1)
                {
                    levels.Forget();
                    Log.Message(HorizonLog.Prefix + Tag + "again");
                }
                for (int n = 1; n <= levels.Count; n++)
                {
                    int steps = 0;
                    double worst = 0, total = 0;
                    var slow = new List<string>();
                    var clock = new Stopwatch();
                    using (IEnumerator<bool> work = levels.JudgeSteps(n).GetEnumerator())
                    {
                        while (true)
                        {
                            clock.Restart();
                            bool more = work.MoveNext();
                            clock.Stop();
                            double ms = clock.Elapsed.TotalMilliseconds;
                            total += ms;
                            worst = Math.Max(worst, ms);
                            if (ms >= 1.0) slow.Add(steps + ":" + ms.ToString("F1"));
                            if (!more) break;
                            steps++;
                        }
                    }
                    if (slow.Count > 0) Log.Message(HorizonLog.Prefix + Tag + "level=" + n + " stepsOver1ms=" + string.Join(",", slow));
                    Report(map, state.Domain, state.Surface, levels.Cells(n), n, steps, total, worst, dir);
                    if (run == 0) Replay(map, state.Domain, levels.Rules, n, dir);
                }
                }
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }

        private static string DescribeRules(StackedLevels rules) => rules == null ? " rules=none" :
            $" surface={rules.Surface.minZ}-{rules.Surface.maxZ} slot={rules.Slot} natural={rules.Natural} cutoff={rules.Cutoff} scale={rules.Scale} terraceMax={rules.TerraceMax} soil={rules.SoilFraction}";

        private static readonly byte[][] Colours =
        {
            new byte[] { 24, 24, 36 },
            new byte[] { 196, 176, 122 },
            new byte[] { 120, 120, 124 },
            new byte[] { 92, 150, 70 },
            new byte[] { 226, 212, 168 },
            new byte[] { 150, 96, 150 },
        };
        private static readonly byte[] Fogged = { 62, 62, 66 }, Nothing = { 0, 0, 70 };

        private static void Report(Map map, HorizonDomain domain, HorizonSurface surface, LevelCells cells, int level, int steps, double total, double worst, string dir)
        {
            if (cells == null)
            {
                Log.Message(HorizonLog.Prefix + Tag + "level=" + level + " judged=False");
                return;
            }
            var count = new int[6];
            int judged = 0, fogged = 0, pairs = 0, agree = 0, window = 0;
            var image = new byte[cells.W * cells.H * 3];
            for (int z = cells.Box.minZ; z <= cells.Box.maxZ; z++)
            {
                for (int x = cells.Box.minX; x <= cells.Box.maxX; x++)
                {
                    int i = cells.Index(x, z);
                    byte k = cells.KindAt(x, z);
                    bool fog = cells.FoggedAt(x, z);
                    bool inside = domain.Inside(x, z), outside = domain.Drawn(x, z);
                    Paint(image, i, !inside && !outside ? Nothing : fog && k == StackedLevels.Wall ? Fogged : Colours[Math.Min(k, (byte)5)], inside);
                    if (!outside) continue;
                    judged++;
                    count[Math.Min(k, (byte)5)]++;
                    if (fog) fogged++;
                    if ((LevelKind)k != surface.KindOnLevel(level, new IntVec3(x, 0, z))) window++;
                    foreach (IntVec3 d in GenAdj.CardinalDirections)
                    {
                        if (!domain.Inside(x + d.x, z + d.z)) continue;
                        pairs++;
                        if (Covered(k) == Covered(cells.KindAt(x + d.x, z + d.z))) agree++;
                    }
                }
            }
            string rocks = string.Join(",", cells.Rocks.Select(r => r.defName));
            string grounds = string.Join(",", cells.Grounds.Select(t => t.defName));
            Log.Message(HorizonLog.Prefix + Tag + $"level={level} shift={surface.LevelShift(level)} ms={total:F1} steps={steps} worstStepMs={worst:F2} judgeMs={cells.Milliseconds:F1} box={cells.W}x{cells.H} judged={judged} open={count[0]} ledge={count[1]} wall={count[2]} plateau={count[3]} capped={count[4]} wallTop={count[5]} fogged={fogged} seam={agree}/{pairs} windowMismatch={window} rocks={rocks} grounds={grounds}");
            WriteBmp(Path.Combine(dir, $"level{level}-ring.bmp"), cells.W, cells.H, image);
        }

        private static bool Covered(byte kind) => kind != StackedLevels.Outside;

        private static void Replay(Map map, HorizonDomain domain, StackedLevels rules, int level, string dir)
        {
            int shift = rules.Shift(level);
            CellRect band = rules.Band(level);
            var cells = new LevelCells(level, band);
            for (int z = band.minZ; z <= band.maxZ; z++)
            {
                for (int x = band.minX; x <= band.maxX; x++)
                {
                    int i = cells.Index(x, z);
                    var below = new IntVec3(x, 0, z - rules.Slot);
                    RoofDef roof = map.roofGrid.RoofAt(below);
                    Building edifice = below.GetEdifice(map);
                    cells.Judged[i] = true;
                    cells.Seed[i] = roof != null && roof.isNatural && roof.isThickRoof;
                    cells.Candidate[i] = cells.Seed[i] || edifice?.def.mineable == true;
                    cells.Open[i] = StackedLevels.OpenOver(roof, edifice);
                }
            }
            foreach (bool _ in rules.Judge(cells, domain, 0)) { }
            bool[] own = rules.BandSolid(map, level);
            var matrix = new int[6, 6];
            var why = new Dictionary<string, int>();
            int covered = 0, total = 0, walls = 0, fogAgree = 0;
            int w = band.Width;
            var image = new byte[(2 * w + 4) * band.Height * 3];
            for (int z = band.minZ; z <= band.maxZ; z++)
            {
                for (int x = band.minX; x <= band.maxX; x++)
                {
                    var c = new IntVec3(x, 0, z);
                    byte real = rules.KindOf(map, c, own[(z - band.minZ) * band.Width + x - band.minX]), ours = cells.KindAt(x, z);
                    matrix[Math.Min(ours, (byte)5), Math.Min(real, (byte)5)]++;
                    total++;
                    if (Covered(real) == Covered(ours)) covered++;
                    else
                    {
                        var under = new IntVec3(x, 0, z - rules.Slot);
                        string key = $"{(Covered(ours) ? "ours" : "real")}:{map.terrainGrid.BaseTerrainAt(c)?.defName}/{c.GetEdifice(map)?.def.defName ?? "-"}"
                            + $" below:{map.roofGrid.RoofAt(under)?.defName ?? "-"}/{under.GetEdifice(map)?.def.defName ?? "-"}";
                        why[key] = why.TryGetValue(key, out int seen) ? seen + 1 : 1;
                    }
                    bool realFog = map.fogGrid.IsFogged(c), ourFog = cells.FoggedAt(x, z);
                    if (real == StackedLevels.Wall && ours == StackedLevels.Wall)
                    {
                        walls++;
                        if (realFog == ourFog) fogAgree++;
                    }
                    int row = (z - band.minZ) * (2 * w + 4);
                    Paint(image, row + x - band.minX, real == StackedLevels.Wall && realFog ? Fogged : Colours[Math.Min(real, (byte)5)], false);
                    Paint(image, row + w + 4 + x - band.minX, ours == StackedLevels.Wall && ourFog ? Fogged : Colours[Math.Min(ours, (byte)5)], false);
                }
            }
            var b = new StringBuilder();
            string[] names = { "open", "ledge", "wall", "plateau", "capped", "wallTop" };
            for (int o = 0; o < 6; o++)
                for (int r = 0; r < 6; r++)
                    if (matrix[o, r] > 0) b.Append($" {names[o]}/{names[r]}={matrix[o, r]}");
            string mismatches = string.Join("; ", why.OrderByDescending(p => p.Value).Take(8).Select(p => p.Key + "=" + p.Value));
            Log.Message(HorizonLog.Prefix + Tag + $"replay level={level} cells={total} covered={covered}/{total} judgeMs={cells.Milliseconds:F1} fogAgree={fogAgree}/{walls} ours/real:{b} mismatches: {mismatches}");
            WriteBmp(Path.Combine(dir, $"level{level}-replay.bmp"), 2 * w + 4, band.Height, image);
        }

        private static void Paint(byte[] image, int pixel, byte[] colour, bool dim)
        {
            for (int c = 0; c < 3; c++) image[pixel * 3 + c] = dim ? (byte)(colour[c] * 3 / 4 + 16) : colour[c];
        }

        private static void WriteBmp(string path, int w, int h, byte[] rgb)
        {
            int stride = (w * 3 + 3) & ~3;
            using (var f = new BinaryWriter(File.Create(path)))
            {
                f.Write((byte)'B');
                f.Write((byte)'M');
                f.Write(54 + stride * h);
                f.Write(0);
                f.Write(54);
                f.Write(40);
                f.Write(w);
                f.Write(h);
                f.Write((short)1);
                f.Write((short)24);
                f.Write(0);
                f.Write(stride * h);
                f.Write(2835);
                f.Write(2835);
                f.Write(0);
                f.Write(0);
                var line = new byte[stride];
                for (int z = 0; z < h; z++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int p = (z * w + x) * 3;
                        line[x * 3] = rgb[p + 2];
                        line[x * 3 + 1] = rgb[p + 1];
                        line[x * 3 + 2] = rgb[p];
                    }
                    f.Write(line);
                }
            }
        }
    }
}
#endif
