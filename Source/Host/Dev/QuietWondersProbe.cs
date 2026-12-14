#if EH_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    [StaticConstructorOnStartup]
    internal static class QuietWondersProbe
    {
        static QuietWondersProbe()
        {
            try
            {
                if (ModsConfig.IsActive(QuietWondersId)) Patched();
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + CountTag + "the count could not be set up at startup. " + ex);
            }
        }

        private const string CountTag = "EH_QWCOUNT ", FleckTag = "EH_QWFLECKS ", BoxTag = "EH_QWFLECKBOX ", ForceTag = "EH_QWFORCE ";
        private const string TimeTag = "EH_QWTIME ", FrostTag = "EH_QWFROST ", WetTag = "EH_QWWET ", FogTag = "EH_QWFOG ";
        private const string QuietWondersId = "choco.quietwonders", DefPrefix = "QW_";
        private const float NearCells = 3f;
        private const int HoldWeatherTicks = 10 * GenDate.TicksPerDay;

        private sealed class Tally
        {
            internal int Inside, Outside, Near;
            internal int MinX = int.MaxValue, MinZ = int.MaxValue, MaxX = int.MinValue, MaxZ = int.MinValue;
        }

        private sealed class Cost
        {
            internal string Name;
            internal long Total, Max;
            internal int Calls, Slow;
        }

        private static readonly string[][] Timed =
        {
            new[] { "QWPlaces", "GroundDrift" }, new[] { "QWEffects", "Butterflies" }, new[] { "QWClassics", "Fireflies" },
            new[] { "QWPond", "Dragonflies" }, new[] { "QWPond", "Frogs" }, new[] { "QWPond", "Fish" },
            new[] { "QWLandscape", "DrawFrost" }, new[] { "QWLandscape", "ScanFrost" },
            new[] { "QWFloors", "DrawWet" }, new[] { "QWFloors", "BuildWet" },
            new[] { "QWEffects", "Pollen" }, new[] { "QWTraces", "Dew" }, new[] { "QWExtra", "DustDevils" },
            new[] { "QWPuddles", "Draw" }, new[] { "QWPuddles", "Rebuild" },
            new[] { "QWPlaces", "Surf" }, new[] { "QWPlaces", "FindShore" }, new[] { "QWPlaces", "Flush", "PlacesFlush" },
            new[] { "QWPlaces", "CaveDrips" }, new[] { "QWPlaces", "FindSeeps" },
            new[] { "QWWild", "Tumbleweeds" }, new[] { "QWWild", "Draw", "WildDraw" },
            new[] { "QWPond", "PickBanks" }, new[] { "QWPond", "ScanBanks" }, new[] { "QWPond", "PickWater" }, new[] { "QWPond", "ScanWater" },
            new[] { "QWFloors", "ScanWet" }, new[] { "QWPuddles", "ScanPuddles" },
            new[] { "QWSky", "DrawFog" }, new[] { "QWSky", "FogScan" }, new[] { "QWLandscape", "FrostBlocksPass" }, new[] { "QWLandscape", "ScanFrostChunk" },
        };

        private static readonly Dictionary<FleckDef, Tally> tallies = new Dictionary<FleckDef, Tally>();
        private static readonly Dictionary<MethodBase, Cost> costs = new Dictionary<MethodBase, Cost>();
        private static readonly string[] PondMethods = { "Frogs", "FindBanks", "Fish", "FindWater", "PickBanks", "ScanBanks", "PickWater", "ScanWater" };
        private const string EhHarmonyId = "jongsh.endlesshorizon";
        private static int startFrame;
        private static readonly FieldInfo WeatherDuration = AccessTools.Field(typeof(WeatherDecider), "curWeatherDuration");
        private static readonly MethodInfo BaseWind = AccessTools.Method(typeof(WindManager), "BaseWindSpeedAt", new[] { typeof(int) });
        private static Harmony harmony;
        private static bool counting, everyDef;
        private static Map countMap;
        private static HorizonDomain mapOnly;
        private static float startTime;
        private static int startTick;
        private static int calls, callsOnMap;
        private static int allMinZ = int.MaxValue, allMaxZ = int.MinValue;

        private static string N(float value, string format = "0.0") => value.ToString(format, CultureInfo.InvariantCulture);

        private static void Run(string tag, string what, Action<Map> body)
        {
            try
            {
                Map map = Find.CurrentMap;
                if (map == null)
                {
                    Log.Message(HorizonLog.Prefix + tag + what + ": no map");
                    return;
                }
                body(map);
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + tag + what + " failed. " + ex);
            }
        }

        private static bool Patched()
        {
            if (harmony != null) return true;
            MethodInfo create = AccessTools.Method(typeof(FleckManager), nameof(FleckManager.CreateFleck), new[] { typeof(FleckCreationData) });
            if (create == null)
            {
                Log.Error(HorizonLog.Prefix + CountTag + "FleckManager.CreateFleck(FleckCreationData) was not found; flecks cannot be counted.");
                return false;
            }
            var made = new Harmony("jongsh.endlesshorizon.dev.quietwonders");
            made.Patch(create, postfix: new HarmonyMethod(typeof(QuietWondersProbe), nameof(Created)));
            harmony = made;
            var before = new HarmonyMethod(typeof(QuietWondersProbe), nameof(TimeBefore)) { priority = Priority.First };
            var after = new HarmonyMethod(typeof(QuietWondersProbe), nameof(TimeAfter)) { priority = Priority.Last };
            foreach (string[] timed in Timed)
            {
                Type type = AccessTools.TypeByName("QuietWonders." + timed[0]) ?? AccessTools.TypeByName(timed[0]);
                if (type == null) continue;
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
                {
                    if (method.Name != timed[1] || method.IsAbstract || method.IsGenericMethodDefinition) continue;
                    try
                    {
                        made.Patch(method, prefix: before, postfix: after);
                        costs[method] = new Cost { Name = timed.Length > 2 ? timed[2] : timed[1] };
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"{HorizonLog.Prefix}{TimeTag}{timed[0]}.{timed[1]} cannot be timed. {ex}");
                    }
                }
            }
            return true;
        }

        private static void TimeBefore(out long __state) => __state = counting ? Stopwatch.GetTimestamp() : 0L;

        private static void TimeAfter(MethodBase __originalMethod, long __state)
        {
            if (__state == 0L || !counting || !costs.TryGetValue(__originalMethod, out Cost cost)) return;
            long took = Stopwatch.GetTimestamp() - __state;
            cost.Total += took;
            cost.Calls++;
            if (took > cost.Max) cost.Max = took;
            if (took >= Stopwatch.Frequency / 1000) cost.Slow++;
        }

        private static HorizonDomain DomainOf(Map map) =>
            HorizonRegistry.Peek(map)?.Domain ?? (mapOnly ??= new HorizonDomain(map.Size.x, map.Size.z, 0));

        private static void Created(FleckManager __instance, ref FleckCreationData __0)
        {
            if (!counting) return;
            try
            {
                calls++;
                FleckDef def = __0.def;
                if (def == null || __instance.parent != countMap) return;
                callsOnMap++;
                if (!everyDef && !def.defName.StartsWith(DefPrefix, StringComparison.Ordinal)) return;
                if (!tallies.TryGetValue(def, out Tally tally)) tallies.Add(def, tally = new Tally());
                int x = Mathf.FloorToInt(__0.spawnPosition.x), z = Mathf.FloorToInt(__0.spawnPosition.z);
                if (z < allMinZ) allMinZ = z;
                if (z > allMaxZ) allMaxZ = z;
                HorizonDomain domain = DomainOf(countMap);
                if (domain.Inside(x, z))
                {
                    tally.Inside++;
                    return;
                }
                tally.Outside++;
                if (domain.Distance(x, z) <= NearCells) tally.Near++;
                if (x < tally.MinX) tally.MinX = x;
                if (z < tally.MinZ) tally.MinZ = z;
                if (x > tally.MaxX) tally.MaxX = x;
                if (z > tally.MaxZ) tally.MaxZ = z;
            }
            catch (Exception ex)
            {
                counting = false;
                Log.Error(HorizonLog.Prefix + CountTag + "counting a fleck failed; the count stopped. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "QW flecks: start count", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void StartCount() => Run(CountTag, "start", map =>
        {
            if (!Patched()) return;
            counting = false;
            tallies.Clear();
            mapOnly = null;
            calls = callsOnMap = 0;
            allMinZ = Compat_QuietWonders.DevLiftMinZ = int.MaxValue;
            allMaxZ = Compat_QuietWonders.DevLiftMaxZ = int.MinValue;
            foreach (Cost cost in costs.Values)
            {
                cost.Total = cost.Max = 0L;
                cost.Calls = cost.Slow = 0;
            }
            startFrame = Time.frameCount;
            countMap = map;
            startTime = Time.realtimeSinceStartup;
            startTick = Find.TickManager.TicksGame;
            counting = true;
            Log.Message($"{HorizonLog.Prefix}{CountTag}started everyDef={everyDef} ring={HorizonRegistry.Peek(map)?.Domain != null} "
                + $"quietWonders={ModsConfig.IsActive(QuietWondersId)}");
        });

        [DebugAction("Endless Horizon", "QW time: frogs and fish without EH (until restart)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PondBaseline() => Run(TimeTag, "baseline", map =>
        {
            if (!Patched()) return;
            Type pond = AccessTools.TypeByName("QuietWonders.QWPond") ?? AccessTools.TypeByName("QWPond");
            var removed = new List<string>();
            if (pond != null)
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(pond))
                {
                    if (Array.IndexOf(PondMethods, method.Name) < 0) continue;
                    Patches patches = Harmony.GetPatchInfo(method);
                    if (patches == null || !patches.Owners.Contains(EhHarmonyId)) continue;
                    harmony.Unpatch(method, HarmonyPatchType.All, EhHarmonyId);
                    removed.Add(method.Name);
                }
            Log.Message($"{HorizonLog.Prefix}{TimeTag}baseline removed=[{string.Join(",", removed)}]");
        });

        [DebugAction("Endless Horizon", "QW time: API reads (ns per call)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ApiReadCost() => Run(TimeTag, "api", map =>
        {
            var outside = new List<IntVec3>();
            var inside = new List<IntVec3>();
            foreach (IntVec3 c in Api.HorizonSpace.Bounds(map))
            {
                if (Api.HorizonSpace.IsPlayable(map, c)) inside.Add(c);
                else if (Api.HorizonSpace.IsOutside(map, c) && Api.HorizonSpace.DistanceFromPlayable(map, c) <= 46f) outside.Add(c);
            }
            var reads = new (string Name, Action<IntVec3> Read)[]
            {
                ("IsPlayable", c => Api.HorizonSpace.IsPlayable(map, c)),
                ("IsOutside", c => Api.HorizonSpace.IsOutside(map, c)),
                ("NearestPlayable", c => Api.HorizonSpace.NearestPlayable(map, c)),
                ("TerrainAt", c => Api.HorizonWorld.TerrainAt(map, c)),
                ("BaseTerrainAt", c => Api.HorizonWorld.BaseTerrainAt(map, c)),
                ("RockAt", c => Api.HorizonWorld.RockAt(map, c)),
                ("RoofAt", c => Api.HorizonWorld.RoofAt(map, c)),
                ("FoggedAt", c => Api.HorizonWorld.FoggedAt(map, c)),
                ("PlantAt", c => Api.HorizonWorld.PlantAt(map, c)),
                ("Value(surface.snow)", c => Api.HorizonWorld.Value(map, "surface.snow", c)),
                ("Value(water.kind)", c => Api.HorizonWorld.Value(map, "water.kind", c)),
            };
            var line = new StringBuilder($"{HorizonLog.Prefix}{TimeTag}api outsideCells={outside.Count} insideCells={inside.Count} | name:outside/inside ns");
            double toNs = 1e9 / Stopwatch.Frequency;
            foreach ((string name, Action<IntVec3> read) in reads)
            {
                line.Append($" {name}:");
                foreach (List<IntVec3> cells in new[] { outside, inside })
                {
                    if (cells.Count == 0)
                    {
                        line.Append("-/");
                        continue;
                    }
                    long best = long.MaxValue;
                    for (int pass = 0; pass < 3; pass++)
                    {
                        long start = Stopwatch.GetTimestamp();
                        for (int i = 0; i < cells.Count; i++) read(cells[i]);
                        best = Math.Min(best, Stopwatch.GetTimestamp() - start);
                    }
                    line.Append(N((float)(best * toNs / cells.Count), "0")).Append('/');
                }
                line.Length--;
            }
            Log.Message(line.ToString());
        });

        [DebugAction("Endless Horizon", "QW flecks: count every def", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void CountEveryDef()
        {
            everyDef = true;
            Log.Message($"{HorizonLog.Prefix}{CountTag}every def counting={counting}");
        }

        [DebugAction("Endless Horizon", "QW flecks: log and stop", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogAndStop()
        {
            try
            {
                counting = false;
                Map map = countMap;
                if (map == null)
                {
                    Log.Message(HorizonLog.Prefix + FleckTag + "none (no count was started)");
                    return;
                }
                float seconds = Time.realtimeSinceStartup - startTime;
                int ticks = Find.TickManager.TicksGame - startTick;
                HorizonDomain domain = DomainOf(map);
                CellRect view = ExtensionMaps.ViewOf(map);
                int inArea = 0, outArea = 0;
                if (view.Width > 0 && view.Height > 0)
                {
                    for (int z = view.minZ; z <= view.maxZ; z++)
                        for (int x = view.minX; x <= view.maxX; x++)
                        {
                            if (domain.Inside(x, z)) inArea++;
                            else if (domain.Drawn(x, z)) outArea++;
                        }
                }
                var defs = new List<FleckDef>(tallies.Keys);
                defs.Sort((a, b) => string.CompareOrdinal(a.defName, b.defName));
                var line = new StringBuilder($"{HorizonLog.Prefix}{FleckTag}seconds={N(seconds, "0.00")} ticks={ticks} inArea={inArea} outArea={outArea} |");
                var boxes = new StringBuilder(HorizonLog.Prefix + BoxTag);
                bool anyBox = false;
                foreach (FleckDef def in defs)
                {
                    Tally tally = tallies[def];
                    line.Append($" {def.defName}:{tally.Inside}/{tally.Outside}/{tally.Near}");
                    if (tally.Outside <= 0) continue;
                    boxes.Append(anyBox ? "; " : "").Append($"{def.defName}={tally.MinX},{tally.MinZ},{tally.MaxX},{tally.MaxZ}");
                    anyBox = true;
                }
                if (defs.Count == 0) line.Append(" none");
                if (!anyBox) boxes.Append("none");
                Log.Message($"{HorizonLog.Prefix}{CountTag}stopped calls={calls} onMap={callsOnMap} defs={defs.Count} everyDef={everyDef}");
                Log.Message(line.ToString());
                Log.Message(boxes.ToString());
                int frames = Mathf.Max(1, Time.frameCount - startFrame);
                double toMs = 1000.0 / Stopwatch.Frequency, all = 0.0;
                var time = new StringBuilder();
                foreach (Cost cost in costs.Values)
                {
                    all += cost.Total * toMs;
                    time.Append($" {cost.Name}:{cost.Calls}/{N((float)(cost.Total * toMs / frames), "0.0000")}/{N((float)(cost.Max * toMs), "0.000")}/{cost.Slow}");
                }
                Log.Message($"{HorizonLog.Prefix}{TimeTag}frames={frames} msPerFrame={N((float)(all / frames), "0.0000")} "
                    + $"view={view.Width}x{view.Height} |{(costs.Count == 0 ? " none" : time.ToString())}");
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + FleckTag + "logging the fleck count failed. " + ex);
            }
            finally
            {
                counting = false;
                everyDef = false;
                countMap = null;
                mapOnly = null;
                tallies.Clear();
            }
        }

        private static string Conditions(Map map)
        {
            WeatherManager weather = map.weatherManager;
            bool both = weather.curWeather != null && weather.lastWeather != null;
            return $"weather={weather.curWeather?.defName ?? "-"} lastWeather={weather.lastWeather?.defName ?? "-"} "
                + $"transition={N(weather.TransitionLerpFactor, "0.00")} rainRate={(both ? N(weather.RainRate, "0.00") : "-")} "
                + $"snowRate={(both ? N(weather.SnowRate, "0.00") : "-")} wind={N(map.windManager.WindSpeed, "0.00")} "
                + $"outdoorTemp={N(map.mapTemperature.OutdoorTemp)} hour={N(GenLocalDate.HourFloat(map))} skyGlow={N(map.skyManager.CurSkyGlow, "0.00")} "
                + $"season={GenLocalDate.Season(map)} "
                + $"dayOfYear={GenLocalDate.DayOfYear(map)} snowCentre={N(map.snowGrid.GetDepth(map.Center), "0.00")} "
                + $"snowMean={N(map.snowGrid.TotalDepth / Mathf.Max(1, map.Area), "0.00")} ticksGame={Find.TickManager.TicksGame} "
                + $"quietWonders={ModsConfig.IsActive(QuietWondersId)}" + QwLevels(map);
        }

        private static string QwLevels(Map map)
        {
            try
            {
                Type bands = AccessTools.TypeByName("QuietWonders.QWBands");
                object drop = bands == null ? null : AccessTools.Field(bands, "Drop")?.GetValue(null);
                MethodInfo decide = AccessTools.Method(typeof(Compat_QuietWonders), "Decide");
                object answers = decide?.Invoke(null, new object[] { map });
                return $" qwDrop={drop ?? "-"} ehAnswers={answers != null} ehView={EndlessHorizon.Api.HorizonView.ViewOf(map)} camera={IntegrationCamera.View()}"
                    + $" lift={Compat_QuietWonders.DevLiftCalls}/{Compat_QuietWonders.DevLiftCtx}/{Compat_QuietWonders.DevLiftOurs}/{Compat_QuietWonders.DevLiftRaised}"
                    + $" seen={Compat_QuietWonders.DevSeenCalls}/{Compat_QuietWonders.DevSeenOurs} widened={Compat_QuietWonders.DevWidened} lastWidened={Compat_QuietWonders.DevLastWidened}"
                    + $" liftZ={Compat_QuietWonders.DevLiftMinZ}..{Compat_QuietWonders.DevLiftMaxZ} abMirror={AbMirror()} allZ={allMinZ}..{allMaxZ}";
            }
            catch (Exception ex)
            {
                return " qwLevels=failed " + ex.GetType().Name;
            }
        }

        private static string AbMirror()
        {
            Type mirror = AccessTools.TypeByName("AsAboveSoBelow.ABFleckMirror");
            if (mirror == null) return "-";
            return $"{AccessTools.Field(mirror, "considered")?.GetValue(null)}/{AccessTools.Field(mirror, "mirrored")?.GetValue(null)}";
        }

        private static void ForceWeather(string defName) => Run(ForceTag, "weather " + defName, map =>
        {
            WeatherDef def = DefDatabase<WeatherDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=weather target={defName} failed=no such weather");
                return;
            }
            WeatherManager weather = map.weatherManager;
            weather.TransitionTo(def);
            weather.lastWeather = def;
            weather.curWeatherAge = (int)WeatherManager.TransitionTicks;
            bool held = WeatherDuration != null && map.weatherDecider != null;
            if (held) WeatherDuration.SetValue(map.weatherDecider, HoldWeatherTicks);
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=weather target={defName} held={held} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: weather SnowHard", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WeatherSnowHard() => ForceWeather("SnowHard");

        [DebugAction("Endless Horizon", "Force: weather Clear", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WeatherClear() => ForceWeather("Clear");

        [DebugAction("Endless Horizon", "Force: weather Rain", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WeatherRain() => ForceWeather("Rain");

        [DebugAction("Endless Horizon", "Force: weather Fog", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WeatherFog() => ForceWeather("Fog");

        [DebugAction("Endless Horizon", "Force: snow depth 0.6", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SnowDepth() => Run(ForceTag, "snow", map =>
        {
            const float depth = 0.6f;
            int covered = 0;
            foreach (IntVec3 c in map.AllCells)
            {
                if (c.Roofed(map)) continue;
                TerrainDef terrain = c.GetTerrain(map);
                if (terrain == null || terrain.IsWater) continue;
                map.snowGrid.SetDepth(c, depth);
                if (map.snowGrid.GetDepth(c) > 0f) covered++;
            }
            HorizonState state = HorizonRegistry.Peek(map);
            bool refresh = state != null && state.Built;
            if (refresh) state.RequestRefresh();
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=snow depth={N(depth, "0.00")} cells={covered} outsideRefresh={refresh} | {Conditions(map)}");
        });

        private static int NameColony()
        {
            int named = 0;
            Faction player = Faction.OfPlayer;
            if (!player.HasName)
            {
                player.Name = "Endless Horizon test";
                named++;
            }
            foreach (Settlement settlement in Find.WorldObjects.Settlements)
                if (settlement.Faction == player && !settlement.namedByPlayer)
                {
                    settlement.namedByPlayer = true;
                    named++;
                }
            return named;
        }

        private static void ForceDate(Season season, int hour, string name) => Run(ForceTag, "date " + name, map =>
        {
            Vector2 longLat = Find.WorldGrid.LongLatOf(map.Tile);
            Twelfth twelfth = season.GetMiddleTwelfth(longLat.y);
            if (twelfth == Twelfth.Undefined)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=date target={name} failed=no twelfth for {season}");
                return;
            }
            long target = (long)(int)twelfth * GenDate.TicksPerTwelfth + (long)(GenDate.DaysPerTwelfth / 2) * GenDate.TicksPerDay
                + (long)hour * GenDate.TicksPerHour;
            long local = GenTicks.TicksAbs + GenDate.LocalTicksOffsetFromLongitude(longLat.x);
            int ahead = (int)GenMath.PositiveMod(target - local, (long)GenDate.TicksPerYear);
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + ahead);
            Find.World.tileTemperatures.ClearCaches();
            int named = NameColony();
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=date target={name} twelfth={twelfth} latitude={N(longLat.y)} "
                + $"advancedTicks={ahead} named={named} | {Conditions(map)}");
        });

        private static int ForwardTo(Map map, int dayOfYear, int hour)
        {
            Vector2 longLat = Find.WorldGrid.LongLatOf(map.Tile);
            long target = (long)dayOfYear * GenDate.TicksPerDay + (long)hour * GenDate.TicksPerHour;
            long local = GenTicks.TicksAbs + GenDate.LocalTicksOffsetFromLongitude(longLat.x);
            int ahead = (int)GenMath.PositiveMod(target - local, (long)GenDate.TicksPerYear);
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + ahead);
            Find.World.tileTemperatures.ClearCaches();
            NameColony();
            return ahead;
        }

        private static Type QW(string name) => AccessTools.TypeByName("QuietWonders." + name) ?? AccessTools.TypeByName(name);

        [DebugAction("Endless Horizon", "Force: QW pollen day (CP-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PollenDay() => Run(ForceTag, "pollen", map =>
        {
            object cal = AccessTools.Method(QW("QWSeasons"), "Get", new[] { typeof(Map) })?.Invoke(null, new object[] { map });
            int start = cal == null ? -1 : (int)(AccessTools.Field(cal.GetType(), "pollenStart")?.GetValue(cal) ?? -1);
            bool warm = cal != null && (bool)(AccessTools.Field(cal.GetType(), "warmAllYear")?.GetValue(cal) ?? false);
            if (start < 0 && !warm)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=pollen failed=no pollen season on this map | {Conditions(map)}");
                return;
            }
            int ahead = ForwardTo(map, start < 0 ? 0 : (start + 3) % GenDate.DaysPerYear, 10);
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=pollen start={start} warmAllYear={warm} advancedTicks={ahead} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: QW dew morning (CP-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DewMorning() => Run(ForceTag, "dew", map =>
        {
            Vector2 longLat = Find.WorldGrid.LongLatOf(map.Tile);
            Twelfth twelfth = Season.Summer.GetMiddleTwelfth(longLat.y);
            int ahead = ForwardTo(map, (int)twelfth * GenDate.DaysPerTwelfth + GenDate.DaysPerTwelfth / 2, 6);
            MethodInfo good = AccessTools.Method(QW("QWTraces"), "DebugDewNight", new[] { typeof(Map), typeof(bool) });
            good?.Invoke(null, new object[] { map, true });
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=dew goodNight={(good != null)} advancedTicks={ahead} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: QW dust devil weather (CP-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DustDevilWeather() => Run(ForceTag, "devil", map =>
        {
            GameCondition heat = GameConditionMaker.MakeCondition(GameConditionDefOf.HeatWave, GenDate.TicksPerDay);
            map.gameConditionManager.RegisterCondition(heat);
            Find.World.tileTemperatures.ClearCaches();
            var next = AccessTools.Field(QW("QWExtra"), "nextDevil")?.GetValue(null) as Dictionary<int, int>;
            if (next != null) next[map.uniqueID] = Find.TickManager.TicksGame + 600;
            (AccessTools.Field(QW("QWExtra"), "devils")?.GetValue(null) as System.Collections.IDictionary)?.Remove(map.uniqueID);
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=devil heatWave=on nextIn600={(next != null)} outdoorTemp={N(map.mapTemperature.OutdoorTemp)} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: QW dust devil outside (CP-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DustDevilOutside() => Run(ForceTag, "devilOutside", map =>
        {
            Type extra = QW("QWExtra"), devilType = extra == null ? null : AccessTools.Inner(extra, "Devil");
            var devils = AccessTools.Field(extra, "devils")?.GetValue(null) as System.Collections.IDictionary;
            PropertyInfo clockProp = AccessTools.Property(QW("QWTime"), "Clock");
            if (devilType == null || devils == null || clockProp == null)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=devilOutside failed=Quiet Wonders' devils not found");
                return;
            }
            float clock = (float)clockProp.GetValue(null);
            object devil = Activator.CreateInstance(devilType);
            var at = new IntVec3(map.Size.x / 2 - 15, 0, map.Size.z + 4);
            AccessTools.Field(devilType, "pos").SetValue(devil, at.ToVector3Shifted());
            AccessTools.Field(devilType, "vel").SetValue(devil, new Vector3(0.35f, 0f, 0f));
            AccessTools.Field(devilType, "end").SetValue(devil, clock + 30f);
            var list = devils.Contains(map.uniqueID) ? devils[map.uniqueID] as System.Collections.IList : null;
            if (list == null)
            {
                list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(devilType));
                devils[map.uniqueID] = list;
            }
            list.Clear();
            list.Add(devil);
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=devilOutside at={at.x},{at.z} outside={Api.HorizonSpace.IsOutside(map, at)} terrain={Api.HorizonWorld.TerrainAt(map, at)?.defName} roof={Api.HorizonWorld.RoofAt(map, at)?.defName ?? "none"}");
        });

        [DebugAction("Endless Horizon", "Force: QW wet ground (CP-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WetGround() => Run(ForceTag, "wet", map =>
        {
            MethodInfo set = AccessTools.Method(QW("QWEffects"), "SetWetness", new[] { typeof(Map), typeof(float) });
            if (set == null)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=wet failed=QWEffects.SetWetness not found");
                return;
            }
            set.Invoke(null, new object[] { map, 0.9f });
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=wet wetness=0.9 | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "QW puddles: report (CP-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PuddleReport()
        {
            Map map = Find.CurrentMap;
            Type puddles = QW("QWPuddles");
            var spots = AccessTools.Field(puddles, "spots")?.GetValue(null) as System.Collections.IList;
            FieldInfo pos = puddles == null ? null : AccessTools.Field(AccessTools.Inner(puddles, "Spot"), "pos");
            if (map == null || spots == null || pos == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_QWPUDDLES failed=Quiet Wonders' puddle spots not found");
                return;
            }
            int inside = 0, outside = 0, beyond = 0;
            foreach (object spot in spots)
            {
                IntVec3 c = ((Vector3)pos.GetValue(spot)).ToIntVec3();
                if (Api.HorizonSpace.IsPlayable(map, c)) inside++;
                else if (Api.HorizonSpace.IsOutside(map, c)) outside++;
                else beyond++;
            }
            Log.Message($"{HorizonLog.Prefix}EH_QWPUDDLES spots={spots.Count} inside={inside} outside={outside} beyond={beyond} view={Api.HorizonView.ViewOf(map)}");
        }

        private const string PlacesTag = "EH_QWPLACES ", WeedsTag = "EH_QWWEEDS ";

        private static string Side(Map map, IntVec3 c) =>
            Api.HorizonSpace.IsPlayable(map, c) ? "in" : Api.HorizonSpace.IsOutside(map, c) ? "out" : "beyond";

        private static object QwSetting(string name)
        {
            Type mod = QW("QuietWondersMod");
            object settings = mod == null ? null : AccessTools.Field(mod, "Settings")?.GetValue(null);
            return settings == null ? null : AccessTools.Field(settings.GetType(), name)?.GetValue(settings);
        }

        private static IntVec3 LookAt(Map map, IntVec3 spot)
        {
            IntVec3 near = Api.HorizonSpace.NearestPlayable(map, spot);
            if (near.IsValid) Find.CameraDriver.JumpToCurrentMapLoc(near);
            return near;
        }

        [DebugAction("Endless Horizon", "Force: QW surf at the edge (CP-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SurfAtEdge() => Run(ForceTag, "surf", map =>
        {
            CellRect bounds = Api.HorizonSpace.Bounds(map);
            var kind = new float[bounds.Area];
            var far = new float[bounds.Area];
            if (!Api.HorizonWorld.Copy(map, "water.kind", bounds, kind) || !Api.HorizonWorld.Copy(map, "space.distance", bounds, far))
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=surf failed=no ring to read | {Conditions(map)}");
                return;
            }
            int shore = 0, best = -1;
            float bestFar = float.MaxValue;
            for (int z = 1; z < bounds.Height - 1; z++)
                for (int x = 1; x < bounds.Width - 1; x++)
                {
                    int i = z * bounds.Width + x;
                    if (kind[i] != 3f || !(far[i] > 0f && far[i] <= 12f)) continue;
                    bool land = false;
                    for (int dz = -1; dz <= 1 && !land; dz++)
                        for (int dx = -1; dx <= 1 && !land; dx++)
                        {
                            int j = i + dz * bounds.Width + dx;
                            land = kind[j] == 0f && far[j] > 0f;
                        }
                    if (!land) continue;
                    shore++;
                    if (far[i] < bestFar)
                    {
                        bestFar = far[i];
                        best = i;
                    }
                }
            Type places = QW("QWPlaces");
            AccessTools.Field(places, "shoreFrame")?.SetValue(null, -999);
            AccessTools.Field(places, "nextWave")?.SetValue(null, -1f);
            if (best < 0)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=surf outsideShore=0 failed=no coast crosses the edge | {Conditions(map)}");
                return;
            }
            var spot = new IntVec3(bounds.minX + best % bounds.Width, 0, bounds.minZ + best / bounds.Width);
            IntVec3 camera = LookAt(map, spot);
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=surf outsideShore={shore} spot={spot.x},{spot.z} camera={camera.x},{camera.z} "
                + $"setting={QwSetting("surf") ?? "?"} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: QW cave drip spot (CP-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void CaveDripSpot() => Run(ForceTag, "drips", map =>
        {
            Type places = QW("QWPlaces");
            MethodInfo hashMethod = places == null ? null : AccessTools.Method(places, "Hash", new[] { typeof(IntVec3), typeof(Map) });
            if (hashMethod == null)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=drips failed=QWPlaces.Hash not found");
                return;
            }
            var hash = AccessTools.MethodDelegate<Func<IntVec3, Map, int>>(hashMethod);
            CellRect bounds = Api.HorizonSpace.Bounds(map);
            var far = new float[bounds.Area];
            if (!Api.HorizonWorld.Copy(map, "space.distance", bounds, far))
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=drips failed=no ring to read | {Conditions(map)}");
                return;
            }
            int roofed = 0, seeps = 0;
            IntVec3 spot = IntVec3.Invalid;
            float bestFar = float.MaxValue;
            for (int i = 0; i < far.Length; i++)
            {
                if (!(far[i] > 0f && far[i] <= 20f)) continue;
                var c = new IntVec3(bounds.minX + i % bounds.Width, 0, bounds.minZ + i / bounds.Width);
                if ((hash(c, map) & 0xFFFF) % 40 != 0) continue;
                RoofDef roof = Api.HorizonWorld.RoofAt(map, c);
                if (roof == null || !roof.isNatural) continue;
                roofed++;
                bool rock = Api.HorizonWorld.RockAt(map, c) != null;
                TerrainDef terrain = Api.HorizonWorld.TerrainAt(map, c);
                if (Api.HorizonWorld.FoggedAt(map, c) || terrain == null || terrain.IsWater || terrain.IsFloor
                    || !Compat_QuietWonders.StandsOut(rock, terrain, Api.HorizonWorld.PlantAt(map, c)?.def)) continue;
                seeps++;
                if (far[i] < bestFar)
                {
                    bestFar = far[i];
                    spot = c;
                }
            }
            AccessTools.Field(places, "seepFrame")?.SetValue(null, -999);
            IntVec3 camera = spot.IsValid ? LookAt(map, spot) : IntVec3.Invalid;
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=drips hashedRoofed={roofed} outsideSeeps={seeps} "
                + $"spot={(spot.IsValid ? spot.x + "," + spot.z : "none")} camera={(camera.IsValid ? camera.x + "," + camera.z : "none")} "
                + $"warm={map.mapTemperature.OutdoorTemp > 0f} setting={QwSetting("caveDrips") ?? "?"} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: QW tumbleweed outside (CP-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TumbleweedOutside() => Run(ForceTag, "weed", map =>
        {
            Type wild = QW("QWWild"), weedType = wild == null ? null : AccessTools.Inner(wild, "Weed");
            var weeds = AccessTools.Field(wild, "weeds")?.GetValue(null) as System.Collections.IList;
            MethodInfo read = AccessTools.Method(QW("QWEffects"), "Read", new[] { typeof(Map) });
            if (weedType == null || weeds == null || read == null)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=weed failed=Quiet Wonders' tumbleweeds not found");
                return;
            }
            object env = read.Invoke(null, new object[] { map });
            var wind = (Vector3)(AccessTools.Field(env.GetType(), "windDir")?.GetValue(env) ?? Vector3.right);
            for (int i = weeds.Count - 1; i >= 0; i--)
                if ((int)AccessTools.Field(weedType, "map").GetValue(weeds[i]) == map.uniqueID) weeds.RemoveAt(i);
            object weed = Activator.CreateInstance(weedType, true);
            var at = new IntVec3(map.Size.x / 2 - 15, 0, map.Size.z + 4);
            void Set(string name, object value) => AccessTools.Field(weedType, name).SetValue(weed, value);
            Set("map", map.uniqueID);
            Set("pos", at.ToVector3Shifted());
            Set("dir", new Vector3(wind.x < 0f ? -1f : 1f, 0f, 0f));
            Set("size", 0.7f);
            Set("maxTravel", 60f);
            Set("phase", Rand.Range(0f, 100f));
            Set("spin", 1f);
            weeds.Add(weed);
            IntVec3 camera = LookAt(map, at);
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=weed at={at.x},{at.z} side={Side(map, at)} wind={N(wind.x, "0.00")},{N(wind.z, "0.00")} "
                + $"camera={camera.x},{camera.z} terrain={Api.HorizonWorld.TerrainAt(map, at)?.defName} rock={Api.HorizonWorld.RockAt(map, at) != null} "
                + $"setting={QwSetting("tumbleweeds") ?? "?"} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "QW places: report (CP-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PlacesReport() => Run(PlacesTag, "report", map =>
        {
            Type places = QW("QWPlaces"), wild = QW("QWWild");
            T Static<T>(Type type, string name) => type != null && AccessTools.Field(type, name)?.GetValue(null) is T v ? v : default;
            string Sides(string list, string inner)
            {
                var items = Static<System.Collections.IList>(places, list);
                FieldInfo cell = places == null ? null : AccessTools.Field(AccessTools.Inner(places, inner), "c");
                if (items == null || cell == null) return "?";
                int inside = 0, outside = 0, beyond = 0;
                foreach (object item in items)
                {
                    switch (Side(map, (IntVec3)cell.GetValue(item)))
                    {
                        case "in": inside++; break;
                        case "out": outside++; break;
                        default: beyond++; break;
                    }
                }
                return $"{inside}/{outside}/{beyond}";
            }
            Log.Message($"{HorizonLog.Prefix}{PlacesTag}shore={Sides("shore", "ShoreCell")} seeps={Sides("seeps", "Seep")} "
                + $"pending={Static<System.Collections.IList>(places, "pending")?.Count.ToString() ?? "?"} "
                + $"made foam={Static<int>(places, "FoamMade")} wet={Static<int>(places, "WetMade")} drips={Static<int>(places, "DripsMade")} rings={Static<int>(places, "RingsMade")} "
                + $"view={Api.HorizonView.ViewOf(map)} settings surf={QwSetting("surf") ?? "?"} caveDrips={QwSetting("caveDrips") ?? "?"} "
                + $"alone surf={Compat_QuietWonders.DevSurfAlone} drips={Compat_QuietWonders.DevDripsAlone} blocksRead={Compat_QuietWonders.DevBlocksRead} "
                + $"shoreSlices={Compat_QuietWonders.DevShoreSlices} cells={Compat_QuietWonders.DevShoreCells} filled={Compat_QuietWonders.DevShoreFilled} "
                + $"openSea={Compat_QuietWonders.DevShoreOpenSea} | in/out/beyond; alone: calls run as Quiet Wonders alone (nothing to find outside)");
            var weeds = Static<System.Collections.IList>(wild, "weeds");
            Type weedType = wild == null ? null : AccessTools.Inner(wild, "Weed");
            var line = new StringBuilder($"{HorizonLog.Prefix}{WeedsTag}made={Static<int>(wild, "WeedsMade")} stops={Static<int>(wild, "WeedStops")} "
                + $"breaks={Static<int>(wild, "WeedBreaks")} last={Static<string>(wild, "WeedLast")} setting={QwSetting("tumbleweeds") ?? "?"} |");
            int alive = 0;
            if (weeds != null && weedType != null)
                foreach (object weed in weeds)
                {
                    object Get(string name) => AccessTools.Field(weedType, name).GetValue(weed);
                    if ((int)Get("map") != map.uniqueID) continue;
                    alive++;
                    var pos = (Vector3)Get("pos");
                    var c = new IntVec3(Mathf.FloorToInt(pos.x), 0, Mathf.FloorToInt(pos.z));
                    line.Append($" weed at={N(pos.x)},{N(pos.z)} side={Side(map, c)} travelled={N((float)Get("travelled"))} blocks={Get("blocks")}");
                }
            if (alive == 0) line.Append(" none alive");
            Log.Message(line.ToString());
        });

        [DebugAction("Endless Horizon", "Force: date midsummer 13h", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void MidsummerDay() => ForceDate(Season.Summer, 13, "midsummer13h");

        [DebugAction("Endless Horizon", "Force: date midsummer 1h", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void MidsummerNight() => ForceDate(Season.Summer, 1, "midsummer1h");

        [DebugAction("Endless Horizon", "Force: date midwinter 13h", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void MidwinterDay() => ForceDate(Season.Winter, 13, "midwinter13h");

        [DebugAction("Endless Horizon", "Force: date midsummer 20h", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void MidsummerEvening() => ForceDate(Season.Summer, 20, "midsummer20h");

        [DebugAction("Endless Horizon", "Force: time to strong wind", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void StrongWind() => Run(ForceTag, "wind", map =>
        {
            if (BaseWind == null)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=wind failed=no WindManager.BaseWindSpeedAt");
                return;
            }
            const int step = 250, window = 8000, search = 6 * GenDate.TicksPerDay;
            float factor = map.weatherManager.CurWindSpeedFactor, longitude = Find.WorldGrid.LongLatOf(map.Tile).x;
            int now = Find.TickManager.TicksAbs, span = window / step;
            var wind = new float[(search + window) / step + 1];
            var at = new object[1];
            for (int i = 0; i < wind.Length; i++)
            {
                at[0] = now + i * step;
                wind[i] = (float)BaseWind.Invoke(map.windManager, at) * factor;
            }
            int best = -1;
            float weakest = 0f;
            for (int i = 0; i + span < wind.Length; i++)
            {
                int hour = GenDate.HourOfDay(now + (long)i * step, longitude);
                if (hour < 9 || hour > 14) continue;
                float min = float.MaxValue;
                for (int k = 0; k <= span; k++) min = Mathf.Min(min, wind[i + k]);
                if (min <= weakest) continue;
                weakest = min;
                best = i;
            }
            if (best < 0)
            {
                Log.Message($"{HorizonLog.Prefix}{ForceTag}action=wind failed=no daytime stretch | {Conditions(map)}");
                return;
            }
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + best * step);
            Find.World.tileTemperatures.ClearCaches();
            int named = NameColony();
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=wind advancedTicks={best * step} weakestOver{window}={N(weakest, "0.00")} "
                + $"factor={N(factor, "0.00")} named={named} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: QW frogs and fish every 2 s", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void FrequentPond() => Run(ForceTag, "pond", map =>
        {
            Type pond = AccessTools.TypeByName("QuietWonders.QWPond") ?? AccessTools.TypeByName("QWPond");
            var set = new List<string>();
            foreach (string name in new[] { "DebugFrogEvery", "DebugFishEvery" })
            {
                MethodInfo method = pond == null ? null : AccessTools.Method(pond, name, new[] { typeof(float) });
                if (method == null || !method.IsStatic) continue;
                method.Invoke(null, new object[] { 2f });
                set.Add(name);
            }
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=pond set=[{string.Join(",", set)}] | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: date midwinter 5h", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void MidwinterMorning() => ForceDate(Season.Winter, 5, "midwinter5h");

        [DebugAction("Endless Horizon", "QW: EH outside off/on (QW-06)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OutsideOff() => Run(FrostTag, "off", map =>
        {
            Compat_QuietWonders.DevOff = !Compat_QuietWonders.DevOff;
            Log.Message($"{HorizonLog.Prefix}{FrostTag}off={Compat_QuietWonders.DevOff}");
        });

        [DebugAction("Endless Horizon", "QW frost: report (QW-06)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void FrostReport() => Run(FrostTag, "report", map =>
        {
            Type land = AccessTools.TypeByName("QuietWonders.QWLandscape") ?? AccessTools.TypeByName("QWLandscape");
            if (land == null)
            {
                Log.Message($"{HorizonLog.Prefix}{FrostTag}report failed=no QWLandscape");
                return;
            }
            T Read<T>(string name) => AccessTools.Field(land, name)?.GetValue(null) is T v ? v : default;
            if (AccessTools.Field(land, "frostBlocks") != null)
            {
                FrostBlocksReport(map, land);
                return;
            }
            var sun = Read<List<IntVec3>>("frostSunCells") ?? new List<IntVec3>();
            var shade = Read<List<IntVec3>>("frostShadeCells") ?? new List<IntVec3>();
            CellRect scanned = Read<CellRect>("frostView");
            int sunIn = 0, sunOut = 0, shadeIn = 0, shadeOut = 0, inArea = 0, outArea = 0;
            IntVec3 spot = IntVec3.Invalid;
            int best = int.MaxValue;
            void Count(List<IntVec3> cells, ref int inside, ref int outside)
            {
                foreach (IntVec3 c in cells)
                {
                    if (c.InBounds(map)) { inside++; continue; }
                    outside++;
                    IntVec3 at = new IntVec3(Mathf.Clamp(c.x, 0, map.Size.x - 1), 0, Mathf.Clamp(c.z, 0, map.Size.z - 1));
                    int d = Mathf.Abs(at.x - c.x) + Mathf.Abs(at.z - c.z);
                    if (d < best) { best = d; spot = at; }
                }
            }
            Count(sun, ref sunIn, ref sunOut);
            Count(shade, ref shadeIn, ref shadeOut);
            if (scanned.Width > 0)
                foreach (IntVec3 c in scanned)
                    if (c.InBounds(map)) inArea++; else outArea++;
            float Alpha(string name) => Read<Material>(name)?.color.a ?? -1f;
            Log.Message($"{HorizonLog.Prefix}{FrostTag}report sunIn={sunIn} sunOut={sunOut} shadeIn={shadeIn} shadeOut={shadeOut} "
                + $"can={Read<int>("frostCan")} inArea={inArea} outArea={outArea} scanned={scanned.minX},{scanned.minZ},{scanned.maxX},{scanned.maxZ} "
                + $"alphaSun={N(Alpha("FrostSun"), "0.00")} alphaShade={N(Alpha("FrostShade"), "0.00")} "
                + $"spot={(spot.IsValid ? spot.x + "," + spot.z : "none")} | {Conditions(map)}");
        });

        private static void FrostBlocksReport(Map map, Type land)
        {
            object Read(string name) => AccessTools.Field(land, name)?.GetValue(null);
            var drawn = Read("frostDraw") as System.Collections.IList;
            var all = Read("frostBlocks") as Array;
            int sunIn = 0, sunOut = 0, shadeIn = 0, shadeOut = 0, inArea = 0, outArea = 0, blocks = 0, ours = 0;
            int w = map.Size.x, h = map.Size.z;
            IntVec3 spot = IntVec3.Invalid;
            int best = int.MaxValue;
            if (drawn != null && all != null)
            {
                int own = (w + 31) / 32 * ((h + 31) / 32);
                foreach (object block in drawn)
                {
                    blocks++;
                    if (Array.IndexOf(all, block) >= own) ours++;
                    var cells = AccessTools.Field(block.GetType(), "cells").GetValue(block) as System.Collections.IList;
                    var colors = AccessTools.Field(block.GetType(), "colors").GetValue(block) as List<Color32>;
                    if (cells == null || colors == null) continue;
                    FieldInfo cellAt = null, shadedAt = null;
                    for (int i = 0; i < cells.Count; i++)
                    {
                        object cell = cells[i];
                        cellAt ??= AccessTools.Field(cell.GetType(), "c");
                        shadedAt ??= AccessTools.Field(cell.GetType(), "shaded");
                        var c = (IntVec3)cellAt.GetValue(cell);
                        bool inside = c.x >= 0 && c.z >= 0 && c.x < w && c.z < h;
                        if (inside) inArea++; else outArea++;
                        if (i * 4 >= colors.Count || colors[i * 4].a == 0) continue;
                        bool shade = Convert.ToInt32(shadedAt.GetValue(cell)) == 1;
                        if (inside)
                        {
                            if (shade) shadeIn++; else sunIn++;
                            continue;
                        }
                        if (shade) shadeOut++; else sunOut++;
                        var at = new IntVec3(Mathf.Clamp(c.x, 0, w - 1), 0, Mathf.Clamp(c.z, 0, h - 1));
                        int d = Mathf.Abs(at.x - c.x) + Mathf.Abs(at.z - c.z);
                        if (d < best)
                        {
                            best = d;
                            spot = at;
                        }
                    }
                }
            }
            float alpha = (Read("FrostMat") as Material)?.color.a ?? -1f;
            Log.Message($"{HorizonLog.Prefix}{FrostTag}report sunIn={sunIn} sunOut={sunOut} shadeIn={shadeIn} shadeOut={shadeOut} "
                + $"inArea={inArea} outArea={outArea} blocks={blocks} ehBlocks={ours} margin={Compat_QuietWonders.CellMargin} slots={all?.Length ?? -1} "
                + $"alphaSun={N(alpha, "0.00")} alphaShade={N(alpha, "0.00")} "
                + $"spot={(spot.IsValid ? spot.x + "," + spot.z : "none")} | {Conditions(map)}");
        }

        [DebugAction("Endless Horizon", "QW fog: report (QW-08)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void FogReport() => Run(FogTag, "report", map =>
        {
            Type sky = AccessTools.TypeByName("QuietWonders.QWSky") ?? AccessTools.TypeByName("QWSky");
            if (sky == null)
            {
                Log.Message($"{HorizonLog.Prefix}{FogTag}report failed=no QWSky");
                return;
            }
            object Read(string name) => AccessTools.Field(sky, name)?.GetValue(null);
            object FieldOf(object of, string name) => of == null ? null : AccessTools.Field(of.GetType(), name)?.GetValue(of);
            var pool = Read("fogPoolCell") as float[];
            var keep = Read("fogKeepCell") as float[];
            object mesh = Read("fogMesh"), picture = Read("fogB");
            CellRect view = mesh == null ? default : (CellRect)AccessTools.Property(mesh.GetType(), "View").GetValue(mesh);
            CellRect valid = picture == null ? default : (CellRect)FieldOf(picture, "valid");
            var pix = FieldOf(picture, "pix") as Color32[];
            bool has = picture != null && (bool)FieldOf(picture, "has");
            int fogW = Read("fogW") is int fw ? fw : 0, fogH = Read("fogH") is int fh ? fh : 0;
            object weight = AccessTools.Method(sky, "FogWeight", new[] { typeof(Map) })?.Invoke(null, new object[] { map });
            int w = map.Size.x, h = map.Size.z, m = Compat_QuietWonders.CellMargin;
            int inCells = 0, outCells = 0, inPool = 0, outPool = 0;
            double inAlpha = 0, outAlpha = 0, outKeep = 0;
            IntVec3 spot = IntVec3.Invalid;
            int best = int.MaxValue;
            CellRect r = view.Width > 0 && valid.Width > 0
                ? CellRect.FromLimits(Math.Max(view.minX, valid.minX), Math.Max(view.minZ, valid.minZ), Math.Min(view.maxX, valid.maxX), Math.Min(view.maxZ, valid.maxZ))
                : default;
            if (has && pix != null && fogW > 0 && fogH > 0 && r.Width > 0 && r.Height > 0)
            {
                for (int z = r.minZ; z <= r.maxZ; z++)
                    for (int x = r.minX; x <= r.maxX; x++)
                    {
                        int at = Compat_QuietWonders.PosMod(z, fogH) * (fogW + 1) + Compat_QuietWonders.PosMod(x, fogW);
                        if (at >= pix.Length) continue;
                        byte a = pix[at].a;
                        bool inside = x >= 0 && z >= 0 && x < w && z < h;
                        int cell = Compat_QuietWonders.LayoutIndex(w, h, m, x, z);
                        float pooled = pool != null && cell < pool.Length && (inside || m > 0) ? pool[cell] : 0f;
                        if (inside)
                        {
                            inCells++;
                            inAlpha += a;
                            if (pooled > 0.05f) inPool++;
                            continue;
                        }
                        outCells++;
                        outAlpha += a;
                        if (pooled > 0.05f) outPool++;
                        if (keep != null && m > 0 && cell < keep.Length) outKeep += keep[cell];
                        if (a == 0) continue;
                        var near = new IntVec3(Mathf.Clamp(x, 0, w - 1), 0, Mathf.Clamp(z, 0, h - 1));
                        int d = Mathf.Abs(near.x - x) + Mathf.Abs(near.z - z);
                        if (d < best)
                        {
                            best = d;
                            spot = near;
                        }
                    }
            }
            Log.Message($"{HorizonLog.Prefix}{FogTag}report has={has} weight={(weight is float f ? N(f, "0.00") : "?")} inCells={inCells} outCells={outCells} "
                + $"inAlpha={N(inCells > 0 ? (float)(inAlpha / inCells) : 0f, "0.0")} outAlpha={N(outCells > 0 ? (float)(outAlpha / outCells) : 0f, "0.0")} "
                + $"inPool={inPool} outPool={outPool} outKeep={N(outCells > 0 ? (float)(outKeep / outCells) : 0f, "0.00")} margin={m} "
                + $"cells={pool?.Length ?? -1} layout={Compat_QuietWonders.LayoutCount(w, h, m)} view={view.minX},{view.minZ},{view.maxX},{view.maxZ} "
                + $"valid={valid.minX},{valid.minZ},{valid.maxX},{valid.maxZ} tex={fogW}x{fogH} spot={(spot.IsValid ? spot.x + "," + spot.z : "none")} | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "QW wet floors: report (HP-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WetReport() => Run(WetTag, "report", map =>
        {
            Type floors = AccessTools.TypeByName("QuietWonders.QWFloors") ?? AccessTools.TypeByName("QWFloors");
            Type effects = AccessTools.TypeByName("QuietWonders.QWEffects") ?? AccessTools.TypeByName("QWEffects");
            if (floors == null)
            {
                Log.Message($"{HorizonLog.Prefix}{WetTag}report failed=no QWFloors");
                return;
            }
            T Read<T>(string name) => AccessTools.Field(floors, name)?.GetValue(null) is T v ? v : default;
            var cells = Read<HashSet<IntVec3>>("wetCells") ?? new HashSet<IntVec3>();
            CellRect scanned = Read<CellRect>("wetView");
            int inside = 0, outside = 0, inArea = 0, outArea = 0;
            var defs = new Dictionary<string, int>();
            foreach (IntVec3 c in cells)
            {
                if (c.InBounds(map))
                {
                    inside++;
                    continue;
                }
                outside++;
                string def = Api.HorizonWorld.TerrainAt(map, c)?.defName ?? "null";
                defs[def] = defs.TryGetValue(def, out int n) ? n + 1 : 1;
            }
            if (scanned.Width > 0)
                foreach (IntVec3 c in scanned)
                    if (c.InBounds(map)) inArea++; else outArea++;
            object wet = AccessTools.Method(effects, "Wetness", new[] { typeof(Map) })?.Invoke(null, new object[] { map });
            Type mod = AccessTools.TypeByName("QuietWonders.QuietWondersMod") ?? AccessTools.TypeByName("QuietWondersMod");
            object settings = mod == null ? null : AccessTools.Field(mod, "Settings")?.GetValue(null);
            object on = settings == null ? null : AccessTools.Field(settings.GetType(), "wetFloors")?.GetValue(settings);
            var outDefs = new List<string>();
            foreach (KeyValuePair<string, int> e in defs) outDefs.Add(e.Key + ":" + e.Value);
            Log.Message($"{HorizonLog.Prefix}{WetTag}report inside={inside} outside={outside} inArea={inArea} outArea={outArea} "
                + $"scanned={scanned.minX},{scanned.minZ},{scanned.maxX},{scanned.maxZ} wetness={(wet is float f ? N(f, "0.00") : "?")} "
                + $"setting={on ?? "?"} outsideFloors=[{string.Join(",", outDefs)}] | {Conditions(map)}");
        });

        [DebugAction("Endless Horizon", "Force: log conditions", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogConditions() => Run(ForceTag, "conditions", map =>
            Log.Message($"{HorizonLog.Prefix}{ForceTag}action=conditions | {Conditions(map)}"));
    }
}
#endif
