using System;
#if EH_DEV
using System.Linq;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class StackedRiverProbe
    {
        private const string Category = "Endless Horizon";

        [DebugAction(Category, "Stacked map: new colony on a north-south river (AB-W)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void NewColony()
        {
            string tag = EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "abw-river: ";
            PlanetLayer surface = Find.WorldGrid.Surface;
            PlanetTile best = PlanetTile.Invalid;
            float bestScore = -1f;
            string bestNote = "";
            int rivers = 0;
            for (int id = 0; id < surface.TilesCount; id++)
            {
                var at = new PlanetTile(id, surface);
                if (!(at.Tile is SurfaceTile tile) || tile.Rivers == null || tile.Rivers.Count == 0) continue;
                rivers++;
                if (Find.WorldObjects.AnyWorldObjectAt(at) || !TileFinder.IsValidTileForNewSettlement(at)) continue;
                float[] headings = tile.Rivers.Select(r => Find.WorldGrid.GetHeadingFromTo(at, r.neighbor)).ToArray();
                float score = headings.Min(h => Mathf.Abs(Mathf.Cos(h * Mathf.Deg2Rad))) + (headings.Length >= 2 ? 1f : 0f);
                if (tile.PrimaryBiome.defName.Contains("Ice") || tile.PrimaryBiome.defName.Contains("Sea")) score -= 2f;
                if (score <= bestScore) continue;
                bestScore = score;
                best = at;
                bestNote = $"headings=[{string.Join(",", headings.Select(h => h.ToString("0")))}] biome={tile.PrimaryBiome.defName} river={tile.Rivers.MaxBy(r => r.river.degradeThreshold).river.defName}";
            }
            if (!best.Valid)
            {
                Log.Message($"{tag}not available in this world tiles={surface.TilesCount} riverTiles={rivers}");
                return;
            }
            LongEventHandler.QueueLongEvent(() =>
            {
                var parent = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                parent.SetFaction(Faction.OfPlayer);
                parent.Tile = best;
                Find.WorldObjects.Add(parent);
                Map map = MapGenerator.GenerateMap(new IntVec3(250, 1, 250), parent, parent.MapGeneratorDef, parent.ExtraGenStepDefs);
                Current.Game.CurrentMap = map;
                Log.Message($"{tag}generated map={map.Index} tile={best.tileId} size={map.Size.x}x{map.Size.z} score={bestScore:0.00} {bestNote} "
                    + $"mutators=[{string.Join(",", map.TileInfo.Mutators.Select(m => m.defName))}]");
            }, "GeneratingMap", false, ex => Log.Error(tag + "failed: " + ex));
        }

        [DebugAction(Category, "Camera: zoom out to 160 (AB-08N)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ZoomFar()
        {
            CameraDriver driver = Find.CameraDriver;
            driver.config.sizeRange = new FloatRange(driver.config.sizeRange.min, 160f);
            var sizes = new System.Text.StringBuilder();
            foreach (System.Reflection.FieldInfo f in typeof(CameraDriver).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                if (f.FieldType != typeof(float) || f.Name.IndexOf("ize", StringComparison.OrdinalIgnoreCase) < 0) continue;
                sizes.Append(f.Name).Append('=').Append(f.GetValue(driver)).Append(' ');
                f.SetValue(driver, 160f);
            }
            Log.Message(EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "abw-zoom: up to 160, was " + sizes);
        }

        [DebugAction(Category, "Settings: ring width 52, not saved (AB-08N)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void RingDefault()
        {
            HorizonSettings.Current.ringWidth = 52;
            HorizonSettings.Current.Sanitize();
            bool rebuild = HorizonRegistry.SettingsWritten();
            if (rebuild)
                foreach (Map map in Find.Maps)
                    ExtensionMaps.Publish(map, Vocabulary.SettingsChanged, HorizonDomain.Of(map, HorizonSettings.Current.ringWidth).Bounds);
            Log.Message(EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "abw-ring: 52 rebuild=" + rebuild);
        }

        [DebugAction(Category, "AASB2: time the camera limit (AB-08N)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TimeCamera()
        {
            CameraDriver driver = Find.CameraDriver;
            string before = Compat_AsAboveSoBelow.DevCameraState();
            Compat_AsAboveSoBelow.CameraPostfix(driver);
            const int calls = 20000;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < calls; i++) Compat_AsAboveSoBelow.CameraPostfix(driver);
            watch.Stop();
            Log.Message(EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "abw-camcost: " + (watch.Elapsed.TotalMilliseconds * 1000.0 / calls).ToString("0.000") + " us a call, "
                + calls + " calls, map " + Find.CurrentMap?.uniqueID + ", before: " + before);
        }

        [DebugAction(Category, "LW: blind edge share off/on (AB-W)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleBlind()
        {
            Map map = Find.CurrentMap;
            Compat_LivingWaters.DevBlindOff = !Compat_LivingWaters.DevBlindOff;
            Compat_LivingWaters.DevRefresh(map);
            Log.Message(EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "abw-blind: " + (Compat_LivingWaters.DevBlindOff ? "off" : "on"));
        }

        [DebugAction(Category, "LW: corner values around the camera (AB-W)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogCorners()
        {
            string tag = EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "abw-corners: ";
            try
            {
                Map map = Find.CurrentMap;
                System.Type type = HarmonyLib.AccessTools.TypeByName("RimWorldRivers.WaterField");
                if (type == null)
                {
                    Log.Message(tag + "Living Waters is not loaded");
                    return;
                }
                System.Reflection.MethodInfo Get(string name) => HarmonyLib.AccessTools.Method(type, name, new[] { typeof(int), typeof(int) });
                var fieldFor = HarmonyLib.AccessTools.Method(type, "For", new[] { typeof(Map) });
                string[] names = { "KindAt", "Corner", "AwayFromSea", "NotFrozen", "MovingNear", "OursNear", "AlongCorner", "FlowWide", "LakeExtentNear" };
                var methods = names.Select(Get).ToArray();
                IntVec3 at = Find.CameraDriver.MapPosition;
                const int Half = 12;
                var rows = names.Select(_ => new System.Text.StringBuilder()).ToArray();
                var space = new System.Text.StringBuilder();
                using (Api.HorizonExtensions.Enter(map, "livingwaters.water"))
                {
                    object field = fieldFor.Invoke(null, new object[] { map });
                    for (int z = at.z + Half; z >= at.z - Half; z--)
                    {
                        for (int k = 0; k < names.Length; k++) rows[k].Append($"\n{z,4}:");
                        space.Append($"\n{z,4}:");
                        for (int x = at.x - Half; x <= at.x + Half; x++)
                        {
                            space.Append(Api.HorizonWorld.Value(map, "space.outside", new IntVec3(x, 0, z)) == 1f ? 'o' : 'p');
                            for (int k = 0; k < names.Length; k++)
                            {
                                if (methods[k] == null) continue;
                                if (names[k] == "FlowWide" && (x < 0 || z < 0 || x >= map.Size.x || z >= map.Size.z))
                                {
                                    rows[k].Append("  ~");
                                    continue;
                                }
                                object v = methods[k].Invoke(field, new object[] { x, z });
                                string s = v switch
                                {
                                    bool b => b ? "  1" : "  .",
                                    byte b => $"{b,3}",
                                    Vector2 f => f.sqrMagnitude < 1e-6f ? "  -" : $"{((Mathf.RoundToInt(Mathf.Atan2(f.y, f.x) / (2f * Mathf.PI) * 16f) % 16) + 16) % 16,3}",
                                    float f => names[k] == "AlongCorner" || names[k] == "LakeExtentNear" ? $"{Mathf.RoundToInt(f),5}" : $"{f,6:0.00}",
                                    _ => " ?",
                                };
                                rows[k].Append(s);
                            }
                        }
                    }
                }
                string head = $"{tag}camera=({at.x},{at.z}) x={at.x - Half}..{at.x + Half} map={map.Size.x}x{map.Size.z} riverFlowMap={(map.waterInfo?.riverFlowMap != null)}";
                Log.Message(head + " space (p playable, o outside; corner (x,z) is the cell's south-west corner)" + space);
                for (int k = 0; k < names.Length; k++)
                    Log.Message($"{head} {names[k]}{(methods[k] == null ? " (not found)" : names[k] == "FlowWide" ? " (16ths of a turn, 0 east, 4 north)" : "")}" + rows[k]);
            }
            catch (System.Exception ex)
            {
                Log.Error(tag + "failed. " + ex);
            }
        }
    }
}
#endif
