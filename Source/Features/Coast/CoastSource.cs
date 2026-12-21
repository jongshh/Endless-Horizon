using System.Collections.Generic;
using Verse;
using RimWorld;

namespace EndlessHorizon
{
    internal sealed class CoastSource
    {
        internal CoastNoise.Source Source;
        internal string Origin = "none";
        internal CoastSearch Pending;
        internal CoastFallback Fallback;

        internal const float SearchFirstMs = 300f;

        internal static IEnumerable<bool> SearchFirst(Map map, bool useCoast, CoastNoise.Source overrideSource)
        {
            if (!useCoast || overrideSource != null || CoastNoise.Captured(map) != null) yield break;
            TileMutatorWorker_Coast worker = CoastNoise.CoastWorkerOf(map);
            if (worker == null) yield break;
            CoastSearch search = CoastSearch.For(map, worker);
            double spentMs = 0;
            while (!search.Done && spentMs < SearchFirstMs)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                search.Step(1f);
                spentMs += (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                yield return false;
            }
        }

        internal const float MaxEdgeDisagreement = 0.25f;
        internal float EdgeDisagreement = -1f;
        internal bool EdgeDropped => EdgeDisagreement > MaxEdgeDisagreement;

        internal IEnumerable<bool> CheckEdgeSteps(Map map, HorizonDomain domain)
        {
            if (Source == null && Fallback == null) yield break;
            var measured = new float[2];
            foreach (bool step in MeasureEdgeSteps(map, domain, Source, Fallback, measured)) yield return step;
            EdgeDisagreement = measured[0];
            HorizonPerf.Record("coast edge check", measured[1]);
            if (EdgeDisagreement <= MaxEdgeDisagreement)
            {
                Origin += $"; edge disagreement {EdgeDisagreement:F2}";
                yield break;
            }
            Origin += $"; edge disagreement {EdgeDisagreement:F2} → not used outside, the map's sea is followed";
            Source = null;
            Fallback = null;
        }

        internal static IEnumerable<bool> MeasureEdgeSteps(Map map, HorizonDomain domain, CoastNoise.Source source, CoastFallback fallback, float[] result)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            System.Func<TerrainDef, bool> sea = CoastNoise.SeaPredicate(map);
            float max = source != null ? CoastNoise.ShallowMax(source.worker) : 0f;
            int valid = 0, wrong = 0, sinceYield = 0;
            for (int z = 0; z < domain.H; z++)
            {
                using (source != null ? new CoastNoise.Scope(source) : (System.IDisposable)null)
                {
                    for (int x = 0; x < domain.W; x++)
                    {
                        if (!domain.InBand(x, z, 3)) continue;
                        var c = new IntVec3(x, 0, z);
                        TerrainDef t = map.terrainGrid.BaseTerrainAt(c);
                        if (t == null || !t.natural || t.bridge || t.dontRender || t.IsRiver || CoastNoise.Ignorable(map, c)) continue;
                        bool predicted = source != null ? CoastNoise.Value(source, c) < max : fallback.PredictedSea(c);
                        valid++;
                        sinceYield++;
                        if (predicted != sea(t)) wrong++;
                    }
                }
                if (sinceYield >= 512)
                {
                    sinceYield = 0;
                    clock.Stop();
                    yield return false;
                    clock.Start();
                }
            }
            result[0] = valid == 0 ? 0f : wrong / (float)valid;
            result[1] = (float)clock.Elapsed.TotalMilliseconds;
        }

        internal static CoastSource Resolve(Map map, bool useCoast, CoastNoise.Source overrideSource)
        {
            var source = new CoastSource();
            if (useCoast)
            {
                source.Source = overrideSource ?? CoastNoise.Captured(map);
                TileMutatorWorker_Coast worker = CoastNoise.CoastWorkerOf(map);
                if (source.Source == null && worker != null)
                {
                    CoastSearch search = CoastSearch.For(map, worker);
                    if (search.Done && search.Result != null)
                    {
                        source.Source = search.Result;
                        source.Origin = search.Report;
                    }
                    else
                    {
                        source.Pending = search.Done ? null : search;
                        source.Fallback = CoastFallback.TryCreate(map);
                        source.Origin = (search.Done ? search.Report : "searching") + " → " + (source.Fallback?.Report ?? "no fallback");
                    }
                }
                else
                {
                    source.Origin = source.Source?.origin ?? "none";
                }
            }
            return source;
        }
    }
}
