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
