#if EH_DEV
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace EndlessHorizon
{
    internal static class RainProbe
    {
        private const string Tag = "EH_RAIN ";
        private const int HoldWeatherTicks = 10 * GenDate.TicksPerDay;
        private static readonly FieldInfo WeatherDuration = AccessTools.Field(typeof(WeatherDecider), "curWeatherDuration");

        private static string N(float value) => value.ToString("0.00", CultureInfo.InvariantCulture);

        private static void Run(string what, Action<Map> body)
        {
            try
            {
                Map map = Find.CurrentMap;
                if (map == null)
                {
                    Log.Message(HorizonLog.Prefix + Tag + "action=" + what + " failed=no map");
                    return;
                }
                body(map);
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "action=" + what + " failed. " + ex);
            }
        }

        private static string Line(Map map)
        {
            WeatherManager weather = map.weatherManager;
            return $"weather={weather.curWeather?.defName ?? "-"} transition={N(weather.TransitionLerpFactor)} outdoorTemp={N(map.mapTemperature.OutdoorTemp)} "
                + Compat_RealisticRainOutside.Summary(map);
        }

        private static void Weather(string defName) => Run("weather " + defName, map =>
        {
            WeatherDef def = DefDatabase<WeatherDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                Log.Message($"{HorizonLog.Prefix}{Tag}action=weather target={defName} failed=no such weather");
                return;
            }
            WeatherManager weather = map.weatherManager;
            weather.TransitionTo(def);
            weather.lastWeather = def;
            weather.curWeatherAge = (int)WeatherManager.TransitionTicks;
            bool held = WeatherDuration != null && map.weatherDecider != null;
            if (held) WeatherDuration.SetValue(map.weatherDecider, HoldWeatherTicks);
            Log.Message($"{HorizonLog.Prefix}{Tag}action=weather target={defName} held={held} | {Line(map)}");
        });

        [DebugAction("Endless Horizon", "RR outside: force rain", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Rain() => Weather("Rain");

        [DebugAction("Endless Horizon", "RR outside: force tox rain", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToxRain() => Weather("ToxRain");

        [DebugAction("Endless Horizon", "RR outside: force clear", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Clear() => Weather("Clear");

        [DebugAction("Endless Horizon", "RR outside: fill puddles (RR debug fill)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Fill() => Run("fill", map =>
        {
            MapComponent comp = Compat_RealisticRainOutside.ComponentOfMap(map);
            MethodInfo fill = Compat_RealisticRainOutside.DebugFill;
            if (comp == null || fill == null)
            {
                Log.Message($"{HorizonLog.Prefix}{Tag}action=fill failed={(comp == null ? "no Realistic Rain component" : "no DebugFill")}");
                return;
            }
            fill.Invoke(comp, new object[] { 0.5f, 1f });
            Compat_RealisticRainOutside.MarkDirty(map);
            Log.Message($"{HorizonLog.Prefix}{Tag}action=fill | {Line(map)}");
        });

        [DebugAction("Endless Horizon", "RR outside: toggle A/B", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Toggle() => Run("toggle", map =>
        {
            Compat_RealisticRainOutside.Hidden = !Compat_RealisticRainOutside.Hidden;
            Log.Message($"{HorizonLog.Prefix}{Tag}action=toggle shown={!Compat_RealisticRainOutside.Hidden} | {Line(map)}");
        });

        [DebugAction("Endless Horizon", "RR outside: log summary", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Summary() => Run("summary", map => Log.Message($"{HorizonLog.Prefix}{Tag}action=summary | {Line(map)}"));

        [DebugAction("Endless Horizon", "RR outside: snow waterline report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ShoreReport() => Run("shore", map =>
            Log.Message($"{HorizonLog.Prefix}{Tag}action=shore {Compat_RealisticRainOutside.ShoreReport(map)} | {Line(map)}"));

        [DebugAction("Endless Horizon", "RR outside: stamp tree feet now", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void StampFeet() => Run("feet", map =>
        {
            Compat_RealisticRainOutside.StampFeetNow(map);
            Log.Message($"{HorizonLog.Prefix}{Tag}action=feet stamping on the next frames (in view of a north or east strip) | {Line(map)}");
        });

        [DebugAction("Endless Horizon", "RR outside: reflections report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReflectionReport() => Run("reflections", map =>
            Log.Message($"{HorizonLog.Prefix}{Tag}action=reflections {Compat_RealisticRainOutside.FeetTexels(map)} | {Line(map)}"));

        [DebugAction("Endless Horizon", "RR outside: painted road cells", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PaintedCells() => Run("painted", map =>
        {
            var cells = new HashSet<IntVec3>();
            foreach (PlayerRoad road in HorizonPainter.All(map))
                foreach (IntVec3 c in road.Cells().Keys)
                    if (Api.HorizonSpace.IsOutside(map, c)) cells.Add(c);
            Log.Message($"{HorizonLog.Prefix}{Tag}action=painted {Compat_RealisticRainOutside.CellReport(map, cells)} | {Line(map)}");
        });
    }
}
#endif
