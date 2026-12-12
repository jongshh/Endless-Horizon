#if EH_DEV
using System.Linq;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace EndlessHorizon
{
    internal static class StreamGapProbe
    {
        private const string Category = "Endless Horizon";
        private static readonly string[] Added = { "VEE_MineralDevoid", "DA_TrollBurrows" };
        private static readonly string[] Biomes = { "BorealForest", "Tundra", "ColdBog" };

        [DebugAction(Category, "Vanilla test map: other mod's PostTerrain + Patches (GEN-09)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Open()
        {
            string tag = EndlessHorizonMod.LogPrefix + HorizonProbe.Tag + "gen09-case: ";
            TileMutatorDef[] defs = Added.Select(n => DefDatabase<TileMutatorDef>.GetNamedSilentFail(n)).ToArray();
            if (defs.Any(d => d == null))
            {
                Log.Message($"{tag}not available: missing [{string.Join(",", Added.Where((n, i) => defs[i] == null))}]");
                return;
            }
            PlanetLayer surface = Find.WorldGrid.Surface;
            PlanetTile best = PlanetTile.Invalid;
            int bestScore = int.MaxValue;
            for (int id = 0; id < surface.TilesCount; id++)
            {
                var at = new PlanetTile(id, surface);
                Tile tile = at.Tile;
                if (!Biomes.Contains(tile.PrimaryBiome?.defName) || tile.hilliness > Hilliness.SmallHills) continue;
                int score = Biomes.ToList().IndexOf(tile.PrimaryBiome.defName) * 100 + (int)tile.hilliness * 10 + tile.Mutators.Count;
                if (score >= bestScore || Find.WorldObjects.AnyWorldObjectAt(at) || !TileFinder.IsValidTileForNewSettlement(at)) continue;
                best = at;
                bestScore = score;
            }
            if (!best.Valid)
            {
                Log.Message($"{tag}not available in this world tiles={surface.TilesCount}");
                return;
            }
            foreach (TileMutatorDef def in defs)
                if (!best.Tile.Mutators.Contains(def)) best.Tile.AddMutator(def);
            LongEventHandler.QueueLongEvent(() =>
            {
                var parent = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                parent.SetFaction(Faction.OfPlayer);
                parent.Tile = best;
                Find.WorldObjects.Add(parent);
                Map map = MapGenerator.GenerateMap(new IntVec3(250, 1, 250), parent, parent.MapGeneratorDef, parent.ExtraGenStepDefs);
                Current.Game.CurrentMap = map;
                Log.Message($"{tag}generated map={map.Index} tile={best.tileId} biome={map.Biome.defName} hilliness={best.Tile.hilliness} mutators=[{string.Join(",", map.TileInfo.Mutators.Select(m => m.defName))}]");
            }, "GeneratingMap", false, ex => Log.Error(tag + "failed: " + ex));
        }
    }
}
#endif
