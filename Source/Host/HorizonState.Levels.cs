using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal sealed partial class HorizonState
    {
        [Flags]
        private enum LevelParts
        {
            None = 0,
            Terrain = 1,
            Things = 2,
            Snow = 4,
            Light = 8,
            All = Terrain | Things | Snow | Light,
        }

        private sealed class LevelBlock
        {
            internal HorizonChunk Terrain, Depth;
            internal HorizonThingsChunk Things;
            internal Mesh Light, Snow;
            internal bool Ready;
            internal LevelParts Dirty = LevelParts.All;
        }

        private sealed class LevelRing
        {
            internal readonly int Level;
            internal HorizonSurface Surface;
            internal RockRender Rocks;
            internal LevelBlock[] Blocks;
            internal readonly Queue<int> Queue = new Queue<int>();
            internal readonly HashSet<int> Queued = new HashSet<int>();
            internal int Needed, Made, Remade;
            internal double Milliseconds;

            internal LevelRing(int level) => Level = level;

            internal void Enqueue(int i)
            {
                if (Queued.Add(i)) Queue.Enqueue(i);
            }
        }

        private LevelRing[] levelRings;
        private bool levelsFailed;
        private int levelInView;
        private int levelDrawFrame = -10, levelDrawShift;

        internal bool PlayableLevelInView => levelInView == 0 && levelDrawShift == 0 && Time.frameCount - levelDrawFrame <= 1;
        private int[] levelsToMake;

        internal int LevelsShown => Built && Surface != null ? Surface.LevelCount : 0;

        private LevelBlock[] LevelBlocksInView(int level)
        {
            if (level <= 0 || levelsFailed || levelRings == null || level > levelRings.Length) return null;
            return levelRings[level - 1]?.Blocks;
        }

        private LevelBlock LevelBlockAt(LevelBlock[] level, CellRect rect) =>
            chunkByCorner.TryGetValue((rect.minX, rect.minZ), out int i) && level[i]?.Ready == true ? level[i] : null;

        private void LevelDrawn(int level, int shiftZ)
        {
            levelInView = level;
            levelDrawFrame = Time.frameCount;
            levelDrawShift = shiftZ;
            if (level <= 0 || levelsFailed || !Built || level > LevelsShown || !Surface.LevelJudged(level)) return;
            levelRings ??= new LevelRing[LevelsShown];
            levelRings[level - 1] ??= new LevelRing(level);
        }

        private int[] LevelOnScreen()
        {
            if (levelRings == null || levelsFailed || levelInView <= 0 || levelInView > levelRings.Length) return null;
            return levelRings[levelInView - 1]?.Blocks != null ? new[] { levelInView } : null;
        }

        private void LevelsFailed(string what, Exception ex)
        {
            if (levelsFailed) return;
            levelsFailed = true;
            Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "The outside of the levels above the map failed (" + what + "); they show the playable level's ring. " + ex, 0x45484C32);
        }

        private IEnumerator<bool> NextLevelWork()
        {
            if (levelInView <= 0 || levelsFailed || levelRings == null || levelInView > levelRings.Length) return null;
            LevelRing ring = levelRings[levelInView - 1];
            if (ring == null) return null;
            if (ring.Blocks == null) return Guarded("plan", PlanLevel(ring, ExtensionMaps.ViewOf(map))).GetEnumerator();
            if (ring.Queue.Count == 0) return null;
            int i = ring.Queue.Dequeue();
            ring.Queued.Remove(i);
            return Guarded("block", MakeLevelBlock(ring, i, false)).GetEnumerator();
        }

        private IEnumerable<bool> Guarded(string what, IEnumerable<bool> work)
        {
            using (IEnumerator<bool> steps = work.GetEnumerator())
            {
                while (true)
                {
                    bool more;
                    try { more = steps.MoveNext(); }
                    catch (Exception ex)
                    {
                        LevelsFailed(what, ex);
                        more = false;
                    }
                    if (!more) yield break;
                    yield return false;
                }
            }
        }

        private IEnumerable<bool> PlanLevel(LevelRing ring, CellRect view)
        {
            refreshPhase = "refresh level plan unit";
            var clock = Stopwatch.StartNew();
            HorizonSurface seen = Surface.OnLevel(ring.Level);
            if (seen == null) throw new InvalidOperationException("level " + ring.Level + " is not judged");
            clock.Stop();
            yield return false;
            clock.Start();
            var blocks = new LevelBlock[dynRects.Count];
            var needed = new List<int>();
            for (int i = 0; i < dynRects.Count; i++)
            {
                if (Differs(seen, dynRects[i]))
                {
                    blocks[i] = new LevelBlock();
                    needed.Add(i);
                }
                if (i % 16 == 15)
                {
                    clock.Stop();
                    yield return false;
                    clock.Start();
                }
            }
            IntVec3 centre = view.Area > 0 ? view.CenterCell : new IntVec3(Domain.W / 2, 0, Domain.H / 2);
            needed.Sort((a, b) => Far(dynRects[a], centre).CompareTo(Far(dynRects[b], centre)));
            ring.Surface = seen;
            ring.Rocks = new RockRender(seen);
            ring.Needed = needed.Count;
            foreach (int i in needed) ring.Enqueue(i);
            ring.Blocks = blocks;
            clock.Stop();
            ring.Milliseconds += clock.Elapsed.TotalMilliseconds;
        }

        private static int Far(CellRect rect, IntVec3 c)
        {
            int dx = Math.Max(0, Math.Max(rect.minX - c.x, c.x - rect.maxX)), dz = Math.Max(0, Math.Max(rect.minZ - c.z, c.z - rect.maxZ));
            return dx * dx + dz * dz;
        }

        private static bool Differs(HorizonSurface seen, CellRect rect)
        {
            foreach (IntVec3 c in rect.ExpandedBy(1))
                if (seen.ShownLevel(c) > 0) return true;
            return false;
        }

        private IEnumerable<bool> MakeLevelBlock(LevelRing ring, int i, bool now)
        {
            LevelBlock block = ring.Blocks[i];
            if (block == null) yield break;
            LevelParts parts = block.Ready ? block.Dirty : LevelParts.All;
            block.Dirty = LevelParts.None;
            if (parts == LevelParts.None) yield break;
            var clock = Stopwatch.StartNew();
            CellRect rect = dynRects[i];
            HorizonSurface seen = ring.Surface;
            HorizonChunk terrain = null, depth = null;
            HorizonThingsChunk things = null;
            Mesh light = null, snow = null;
            bool published = false;
            try
            {
                if ((parts & LevelParts.Terrain) != 0)
                {
                    refreshPhase = "refresh level terrain unit";
                    terrain = new HorizonChunk(seen, rect, false, PartsOf(rect));
                    terrain.Regenerate();
                    clock.Stop();
                    yield return false;
                    clock.Start();
                    if (EndlessHorizonMod.Settings.drawWaterDepth && Field.AnyWaterIn(rect))
                    {
                        depth = new HorizonChunk(seen, rect, true, PartsOf(rect));
                        depth.Regenerate();
                        if (!depth.HasGeometry)
                        {
                            depth.Dispose();
                            depth = null;
                        }
                        clock.Stop();
                        yield return false;
                        clock.Start();
                    }
                }
                if ((parts & LevelParts.Things) != 0)
                {
                    refreshPhase = "refresh level things unit";
                    using (var work = HorizonThings.BeginBuild(seen, rect, ring.Rocks, Tint))
                    {
                        while (true)
                        {
                            if (!work.Steps.MoveNext()) break;
                            clock.Stop();
                            yield return false;
                            clock.Start();
                        }
                        things = work.Result;
                    }
                }
                if ((parts & LevelParts.Light) != 0)
                {
                    refreshPhase = "refresh level light unit";
                    light = RingLighting.BuildChunk(seen, rect);
                    clock.Stop();
                    yield return false;
                    clock.Start();
                }
                if ((parts & LevelParts.Snow) != 0)
                {
                    refreshPhase = "refresh level snow unit";
                    snow = EndlessHorizonMod.Settings.snow ? SnowLayer.BuildChunk(seen, rect) : null;
                }
                clock.Stop();
                yield return false;
                clock.Start();
                bool first = !block.Ready;
                void Swap()
                {
                    if ((parts & LevelParts.Terrain) != 0)
                    {
                        Retire(block.Terrain);
                        Retire(block.Depth);
                        block.Terrain = terrain;
                        block.Depth = depth;
                    }
                    if ((parts & LevelParts.Things) != 0)
                    {
                        HorizonThingsChunk old = block.Things;
                        if (old != null) Bury(old.Dispose);
                        block.Things = things;
                    }
                    if ((parts & LevelParts.Light) != 0) RetireMesh(ref block.Light, light);
                    if ((parts & LevelParts.Snow) != 0) RetireMesh(ref block.Snow, snow);
                    block.Ready = true;
                }
                if (now) Swap();
                else pendingSwaps.Add(Swap);
                published = true;
                if (first) ring.Made++;
                else ring.Remade++;
            }
            finally
            {
                clock.Stop();
                ring.Milliseconds += clock.Elapsed.TotalMilliseconds;
                if (!published)
                {
                    terrain?.Dispose();
                    depth?.Dispose();
                    things?.Dispose();
                    if (light != null) UnityEngine.Object.Destroy(light);
                    if (snow != null) UnityEngine.Object.Destroy(snow);
                    if (block.Ready) block.Dirty |= parts;
                }
            }
        }

        private void Retire(HorizonChunk chunk)
        {
            if (chunk != null) Bury(chunk.Dispose);
        }

        private void RetireMesh(ref Mesh slot, Mesh fresh)
        {
            Mesh old = slot;
            slot = fresh;
            if (old != null) Bury(() => UnityEngine.Object.Destroy(old));
        }

        private void LevelBlockChanged(int i, LevelParts parts)
        {
            if (levelRings == null) return;
            foreach (LevelRing ring in levelRings)
            {
                LevelBlock block = ring?.Blocks?[i];
                if (block == null || !block.Ready) continue;
                block.Dirty |= parts;
                ring.Enqueue(i);
            }
        }

        internal void MarkLevelDirty(IntVec3 loc)
        {
            if (levelRings == null || levelsFailed || Surface == null) return;
            int level = Surface.LevelOfMapCell(loc);
            if (level == 0) return;
            var at = new IntVec3(loc.x, 0, loc.z - Surface.LevelShift(level));
            if (!Domain.NearEdge(at.x, at.z, 3)) return;
            CellRect around = CellRect.CenteredOn(at, 3);
            for (int x = FloorTo(around.minX, Section.Size); x <= around.maxX; x += Section.Size)
                for (int z = FloorTo(around.minZ, Section.Size); z <= around.maxZ; z += Section.Size)
                {
                    if (!chunkByCorner.TryGetValue((x, z), out int i)) continue;
                    for (int k = level; k <= levelRings.Length; k++)
                    {
                        LevelRing ring = levelRings[k - 1];
                        LevelBlock block = ring?.Blocks?[i];
                        if (block == null || !block.Ready) continue;
                        block.Dirty |= LevelParts.All;
                        ring.Enqueue(i);
                    }
                }
        }

        private IEnumerable<bool> MakeLevelsSteps()
        {
            if (levelsToMake == null || LevelsShownWhileBuilding == 0) yield break;
            levelRings = new LevelRing[LevelsShownWhileBuilding];
            foreach (int level in levelsToMake)
            {
                if (level < 1 || level > levelRings.Length || !Surface.LevelJudged(level) || levelsFailed) continue;
                var ring = levelRings[level - 1] = new LevelRing(level);
                buildPhase = "level plan";
                foreach (bool step in Guarded("plan", PlanLevel(ring, ExtensionMaps.ViewOf(map)))) yield return step;
                if (ring.Blocks == null) continue;
                buildPhase = "level block";
                while (ring.Queue.Count > 0 && !levelsFailed)
                {
                    int i = ring.Queue.Dequeue();
                    ring.Queued.Remove(i);
                    foreach (bool step in Guarded("block", MakeLevelBlock(ring, i, true))) yield return step;
                }
            }
            levelsToMake = null;
        }

        private int LevelsShownWhileBuilding => Surface?.LevelCount ?? 0;

        private IEnumerable<bool> DisposeLevelSteps()
        {
            if (levelRings == null) yield break;
            foreach (LevelRing ring in levelRings)
            {
                if (ring?.Blocks == null) continue;
                foreach (LevelBlock block in ring.Blocks)
                {
                    if (block == null) continue;
                    block.Terrain?.Dispose();
                    block.Depth?.Dispose();
                    block.Things?.Dispose();
                    if (block.Light != null) UnityEngine.Object.Destroy(block.Light);
                    if (block.Snow != null) UnityEngine.Object.Destroy(block.Snow);
                    block.Terrain = block.Depth = null;
                    block.Things = null;
                    block.Light = block.Snow = null;
                    block.Ready = false;
                    yield return false;
                }
            }
            levelRings = null;
        }

        internal string LevelReport()
        {
            if (LevelsShown == 0) return "levels=0";
            var text = new System.Text.StringBuilder("levels=" + LevelsShown + " inView=" + levelInView + (levelsFailed ? " failed" : ""));
            if (levelRings == null) return text.ToString();
            foreach (LevelRing ring in levelRings)
            {
                if (ring == null) continue;
                int verts = 0, ready = 0;
                if (ring.Blocks != null)
                    foreach (LevelBlock block in ring.Blocks)
                    {
                        if (block == null || !block.Ready) continue;
                        ready++;
                        verts += block.Terrain?.VertexCount ?? 0;
                        if (block.Things != null)
                            foreach (LayerSubMesh sm in block.Things.subMeshes) verts += sm.verts.Count;
                    }
                text.Append($" | level={ring.Level} planned={ring.Blocks != null} blocks={ring.Needed} ready={ready} made={ring.Made} remade={ring.Remade} queued={ring.Queue.Count} verts={verts} ms={ring.Milliseconds:F1}");
            }
            return text.ToString();
        }
    }
}
