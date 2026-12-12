#if EH_DEV
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EndlessHorizon.Api;
using HarmonyLib;
using LudeonTK;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class WavesLifeProbe
    {
        private const string Tag = "EH_SEALIFE ";
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static Type seaLife;

        private static bool Bound()
        {
            seaLife ??= AccessTools.TypeByName("RimWorldWaves.SeaLife");
            if (seaLife != null) return true;
            Log.Message(HorizonLog.Prefix + Tag + "Waves is not loaded");
            return false;
        }

        private static object Static(string name) => seaLife.GetField(name, All)?.GetValue(null);

        private static object Field(object o, string name) => o.GetType().GetField(name, All)?.GetValue(o);

        [DebugAction("Endless Horizon", "Waves: sea life census (WV-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Census()
        {
            if (!Bound()) return;
            Map map = Find.CurrentMap;
            try
            {
                int onMap = 0, outside = 0, undrawn = 0;
                foreach (object group in (IList)Static("Groups"))
                {
                    var at = (Vector2)Field(group, "Position");
                    var cell = new IntVec3(Mathf.FloorToInt(at.x), 0, Mathf.FloorToInt(at.y));
                    string where = cell.InBounds(map) ? "map" : HorizonSpace.IsOutside(map, cell) ? "outside" : "undrawn";
                    if (where == "map") onMap++;
                    else if (where == "outside") outside++;
                    else undrawn++;
                    object def = Field(Field(group, "Look"), "Def");
                    float distance = where == "map" ? 0f : HorizonSpace.DistanceFromPlayable(map, cell);
                    Log.Message($"{HorizonLog.Prefix}{Tag}group {(def as Def)?.defName} at ({at.x:F1}, {at.y:F1}) {where} {distance:F1} cells past the edge, "
                        + $"{((IList)Field(group, "Members")).Count} members, fog {HorizonWorld.Value(map, "fog.opacity", cell):F2}");
                }
                string line = $"census map={onMap} outside={outside} undrawn={undrawn}; {Compat_WavesSeaLife.Detail}; {Compat_WavesSeaLife.Counts()}";
                Log.Message(HorizonLog.Prefix + Tag + line);
                HorizonInfo.Report("waves", "sea life outside, census", line);
            }
            catch (Exception ex) { Log.Error(HorizonLog.Prefix + Tag + "census failed. " + ex); }
        }

        [DebugAction("Endless Horizon", "Waves: sea life past the edge (WV-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PastEdge()
        {
            if (!Bound()) return;
            Map map = Find.CurrentMap;
            try
            {
                MethodInfo suits = AccessTools.DeclaredMethod(seaLife, "Suits"), add = AccessTools.DeclaredMethod(seaLife, "Add");
                MethodInfo peek = AccessTools.Method(AccessTools.TypeByName("RimWorldWaves.ShoreField"), "Peek", new[] { typeof(Map) });
                PropertyInfo now = AccessTools.Property(AccessTools.TypeByName("RimWorldWaves.LifeClock"), "Now");
                string climate = AccessTools.Method(seaLife, "Climate", new[] { typeof(Map) })?.Invoke(null, new object[] { map }) as string;
                object field = peek?.Invoke(null, new object[] { map });
                if (suits == null || add == null || now == null || field == null)
                {
                    Log.Message(HorizonLog.Prefix + Tag + "not forced: Waves' SeaLife.Suits/Add, LifeClock or its shore field for this map not found");
                    return;
                }
                var looks = new List<object>();
                foreach (object look in (IList)Static("Looks"))
                {
                    object def = Field(look, "Def");
                    if ((float)Field(def, "commonality") <= 0f) continue;
                    var climates = Field(def, "climates") as IList;
                    if (climates == null || climates.Count == 0 || climate == null || climates.Contains(climate)) looks.Add(look);
                }
                CellRect view = Find.CameraDriver.CurrentViewRect;
                IntVec3 middle = view.CenterCell;
                List<IntVec3> cells = Candidates(map, view);
                if (cells.Count == 0) cells = Candidates(map, HorizonSpace.Bounds(map));
                foreach (IntVec3 c in cells.OrderBy(c => Mathf.FloorToInt(HorizonSpace.DistanceFromPlayable(map, c))).ThenBy(c => (c - middle).LengthHorizontalSquared).Take(6000))
                {
                    foreach (object look in looks)
                    {
                        object def = Field(look, "Def");
                        if (!(bool)suits.Invoke(null, new[] { map, field, def, c })) continue;
                        var life = (FloatRange)Field(def, "life");
                        add.Invoke(null, new[] { look, new Vector2(c.x, c.z), (object)Rand.Range(0f, 360f), now.GetValue(null), life.RandomInRange });
                        Log.Message($"{HorizonLog.Prefix}{Tag}forced {(def as Def)?.defName} at {c}, {HorizonSpace.DistanceFromPlayable(map, c):F1} cells past the edge, "
                            + $"{(view.Contains(c) ? "in view" : "out of view")}; {Compat_WavesSeaLife.Detail}");
                        return;
                    }
                }
                Log.Message($"{HorizonLog.Prefix}{Tag}not forced: no cell 3-12 past the edge takes any of {looks.Count} kinds ({Compat_WavesSeaLife.Detail}; "
                    + $"{cells.Count} cells tried; {Compat_WavesSeaLife.Counts()})");
            }
            catch (Exception ex) { Log.Error(HorizonLog.Prefix + Tag + "forcing sea life past the edge failed. " + ex); }
        }

        private static List<IntVec3> Candidates(Map map, CellRect area)
        {
            var cells = new List<IntVec3>();
            foreach (IntVec3 c in area)
            {
                if (c.InBounds(map) || !HorizonSpace.IsOutside(map, c)) continue;
                float d = HorizonSpace.DistanceFromPlayable(map, c);
                if (d >= 3f && d <= 12f) cells.Add(c);
            }
            return cells;
        }

        [DebugAction("Endless Horizon", "Waves: spawn sea life now (WV-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SpawnNow()
        {
            if (!Bound()) return;
            try
            {
                FieldInfo next = seaLife.GetField("nextSpawn", All);
                PropertyInfo now = AccessTools.Property(AccessTools.TypeByName("RimWorldWaves.LifeClock"), "Now");
                if (next == null || now == null)
                {
                    Log.Message(HorizonLog.Prefix + Tag + "SeaLife.nextSpawn or LifeClock.Now not found");
                    return;
                }
                next.SetValue(null, (float)now.GetValue(null));
                Log.Message($"{HorizonLog.Prefix}{Tag}spawn at the next frame; spawned outside so far {Compat_WavesSeaLife.SpawnedOutside}");
            }
            catch (Exception ex) { Log.Error(HorizonLog.Prefix + Tag + "spawn now failed. " + ex); }
        }
    }
}
#endif
