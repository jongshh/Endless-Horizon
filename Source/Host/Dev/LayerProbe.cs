#if EH_DEV
using System;
using System.Collections.Generic;
using System.Linq;
using LudeonTK;
using Verse;

namespace EndlessHorizon
{
    internal static class LayerProbe
    {
        private const string Tag = "EH_LAYERS ";

        [DebugAction("Endless Horizon", "Extensions: hide layers of the next owner", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void HideNext()
        {
            try
            {
                List<string> names = ExtensionMaps.RingOf(Find.CurrentMap)?.OwnerNames.ToList() ?? new List<string>();
                string hidden = ExtensionRing.HiddenOwners.FirstOrDefault();
                int next = hidden == null ? 0 : names.IndexOf(hidden) + 1;
                ExtensionRing.HiddenOwners.Clear();
                if (next < names.Count) ExtensionRing.HiddenOwners.Add(names[next]);
                Log.Message(HorizonLog.Prefix + Tag + "hidden=" + (ExtensionRing.HiddenOwners.FirstOrDefault() ?? "none")
                            + " owners=" + string.Join(",", names));
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "Extensions: log layers at the camera cell", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogAt()
        {
            try
            {
                Map map = Find.CurrentMap;
                IntVec3 c = Find.CameraDriver.MapPosition;
                ExtensionRing ring = ExtensionMaps.RingOf(map);
                List<string> lines = ring == null ? new List<string>() : ring.DescribeAt(c).ToList();
                Log.Message(HorizonLog.Prefix + Tag + $"at {c.x},{c.z} strips={lines.Count}\n" + string.Join("\n", lines));
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }

        private static System.Reflection.MethodInfo wavesPeek, wavesCorner;

        [DebugAction("Endless Horizon", "Extensions: log Waves shore distance around the camera", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogShoreDistance()
        {
            try
            {
                Map map = Find.CurrentMap;
                IntVec3 c = Find.CameraDriver.MapPosition;
                Type field = HarmonyLib.AccessTools.TypeByName("RimWorldWaves.ShoreField");
                wavesPeek ??= HarmonyLib.AccessTools.Method(field, "Peek");
                wavesCorner ??= HarmonyLib.AccessTools.Method(field, "Corner");
                object f = wavesPeek?.Invoke(null, new object[] { map });
                var window = new CellRect(c.x - 24, c.z - 16, 49, 33);
                char Mark(float v) => float.IsNaN(v) ? '?' : v < 0f ? '.' : v >= 10f ? '+' : (char)('0' + (int)v);
                string Grid(string title, Func<int, int, float> at)
                {
                    var text = new System.Text.StringBuilder(title);
                    for (int z = window.maxZ; z >= window.minZ; z--)
                    {
                        text.Append('\n').Append(z.ToString().PadLeft(5)).Append(' ');
                        for (int x = window.minX; x <= window.maxX; x++) text.Append(Mark(at(x, z)));
                    }
                    return text.ToString();
                }
                var lines = new List<string>
                {
                    Grid($"channel waves.shoreDistance window={window}", (x, z) => EndlessHorizon.Api.HorizonWorld.Value(map, "waves.shoreDistance", new IntVec3(x, 0, z))),
                };
                if (f != null)
                {
                    using (EndlessHorizon.Api.HorizonExtensions.Enter(map, "waves.shore"))
                        lines.Add(Grid("Waves Corner inside waves.shore", (x, z) => (float)wavesCorner.Invoke(f, new object[] { x, z })));
                    lines.Add(Grid("Waves Corner outside the scope", (x, z) => (float)wavesCorner.Invoke(f, new object[] { x, z })));
                }
                Log.Message(HorizonLog.Prefix + Tag + $"shore distance camera={c.x},{c.z}\n" + string.Join("\n", lines));
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "Extensions: log layer coverage around the camera", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogCoverage()
        {
            try
            {
                Map map = Find.CurrentMap;
                IntVec3 c = Find.CameraDriver.MapPosition;
                ExtensionRing ring = ExtensionMaps.RingOf(map);
                string owner = ring?.OwnerNames.FirstOrDefault(n => n == "waves") ?? ring?.OwnerNames.FirstOrDefault();
                if (owner == null)
                {
                    Log.Message(HorizonLog.Prefix + Tag + "coverage: no owner");
                    return;
                }
                var window = new CellRect(c.x - 30, c.z - 20, 61, 45);
                foreach (int sub in new[] { 2, 9, 11 })
                    Log.Message(HorizonLog.Prefix + Tag + $"coverage camera={c.x},{c.z}\n" + string.Join("\n", ring.CoverageIn(owner, sub, window)));
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }
    }
}
#endif
