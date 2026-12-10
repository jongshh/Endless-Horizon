using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class GenerationRocks
    {
        internal static IEnumerable<bool> Build(GenReconstruction generator,GenerationSnapshot snapshot)
        {
            GenerationContext context=generator.Context; Map map=context.Map;
            GenerationCaves caves=generator.Mutators?.Caves;
            if (caves!=null) foreach (bool unit in caves.Run(generator,snapshot)) yield return unit;
            int stage=context.StepIndex(typeof(GenStep_RocksFromGrid));
            if (stage<0 || map.TileInfo.WaterCovered) { snapshot.SolidReady=true; yield break; }
            for(int z=snapshot.Bottom-snapshot.Ring;z<snapshot.Top+snapshot.Ring;z++)
            {
                for(int x=-snapshot.Ring;x<snapshot.Width+snapshot.Ring;x++)
                {
                    int i=snapshot.Index(x,z);
                    snapshot.Solid[i]=snapshot.Elevation[i]>0.7f && snapshot.Caves[i]<=0;
                }
                yield return false;
            }
            var step=(GenStep_RocksFromGrid)context.Steps[stage].def.genStep;
            float maximum=(float)AccessTools.Field(typeof(GenStep_RocksFromGrid),"maxMineableValue").GetValue(step);
            bool ignore=(bool)AccessTools.Field(typeof(GenStep_RocksFromGrid),"ignoreMaxIfGravship").GetValue(step);
            float? custom=(float?)AccessTools.Field(typeof(GenStep_RocksFromGrid),"overrideBlotchesPer10kCells").GetValue(step);
            float density=context.MineableDensity??custom??GenStep_RocksFromGrid.GetResourceBlotchesPer10KCellsForMap(map);
            var chooser=new GenStep_ScatterLumpsMineable { maxValue=ModsConfig.OdysseyActive && ignore && map.wasSpawnedViaGravShipLanding?float.MaxValue:maximum };
            var random=new GenerationRandom(context.SeedFor(typeof(GenStep_RocksFromGrid),1182952823));
            int count;
            using(random.Enter())
            {
#if EH_DEV
                GenerationReference.CheckMineralRandom(map);
#endif
                float rate=new FloatRange(density,density).RandomInRange;
                if (!map.IsStartingMap) rate*=Current.Game.storyteller.difficulty.nomadicMineableResourcesFactor;
                count=GenStep_Scatterer.CountFromPer10kCells(rate,map);
            }
            bool tutorial=Current.ProgramState==ProgramState.MapInitializing && Find.Storyteller.def.tutorialMode;
            Func<ThingDef> choose=()=>tutorial?null:(ThingDef)AccessTools.Method(typeof(GenStep_ScatterLumpsMineable),"ChooseThingDef").Invoke(chooser,null);
            StackedCells beyond=context.Stacked==null?null:new StackedCells(context.Stacked,generator.BaseElevationAt,caves?.Grid,context.Width);
            foreach (bool unit in Scatter(map,snapshot,count,choose,random,beyond)) yield return unit;
            snapshot.SolidReady=true;
            context.Applied.Add("RocksFromGrid mineral footprints (original domain)");
        }

        internal sealed class StackedCells
        {
            private readonly GenerationStacked stacked;
            private readonly Func<int,int,float> elevation;
            private readonly float[] caves;
            private readonly int width;
            private readonly Dictionary<int,bool> natural=new Dictionary<int,bool>();

            internal StackedCells(GenerationStacked stacked,Func<int,int,float> elevation,float[] caves,int width)
            {
                this.stacked=stacked; this.elevation=elevation; this.caves=caves; this.width=width;
            }

            internal GenerationStacked Stacked => stacked;
            internal bool Cave(int x,int z) => caves!=null && caves[z*width+x]>0;
            internal bool Rock(int x,int z) => !stacked.InSkyBand(z) && !Cave(x,z) && elevation(x,z)>0.7f;
            internal bool Natural(int x,int z) => natural.TryGetValue(z*width+x,out bool n)?n:Rock(x,z);
            internal void Set(int x,int z,bool isNatural) => natural[z*width+x]=isNatural;
        }

        internal static IEnumerable<bool> Scatter(Map map,GenerationSnapshot snapshot,int count,Func<ThingDef> choose,GenerationRandom random,
            StackedCells beyond=null)
        {
            var natural=(bool[])snapshot.Solid.Clone();
            if (beyond!=null)
                for (int z=snapshot.Bottom-snapshot.Ring;z<snapshot.Top+snapshot.Ring;z++)
                    if (z>=0 && z<snapshot.Height && (z<snapshot.Bottom || z>=snapshot.Top) && beyond.Stacked.InSkyBand(z))
                        for (int x=0;x<snapshot.Width;x++) natural[snapshot.Index(x,z)]=false;
            var spots=new List<IntVec3>();
            bool Natural(IntVec3 c) => snapshot.Covers(c.x,c.z)?natural[snapshot.Index(c.x,c.z)]:beyond.Natural(c.x,c.z);
            bool Open(IntVec3 c) => snapshot.Covers(c.x,c.z)?snapshot.Caves[snapshot.Index(c.x,c.z)]==0:!beyond.Cave(c.x,c.z);
            bool Valid(IntVec3 c) => Natural(c) && !spots.Any(s=>(s-c).LengthHorizontalSquared<=25);
            for(int n=0;n<count;n++)
            {
                bool found;
                using(random.Enter())
                {
                    IntVec3 center;
                    if (beyond==null) found=CellFinderLoose.TryFindRandomNotEdgeCellWith(5,Valid,map,out center);
                    else found=NotEdgeCellWith(beyond.Stacked,5,Valid,out center);
                    if(found)
                    {
                        ThingDef ore=choose();
                        if (ore!=null)
                        {
                            int cells=ore.building.mineableScatterLumpSizeRange.RandomInRange;
                            foreach(IntVec3 c in GridShapeMaker.IrregularLump(center,map,cells,Open))
                            {
                                if (!snapshot.Covers(c.x,c.z)) { beyond?.Set(c.x,c.z,ore.building.isNaturalRock); continue; }
                                int i=snapshot.Index(c.x,c.z);
                                snapshot.Solid[i]=true; natural[i]=ore.building.isNaturalRock;
                            }
                        }
                        spots.Add(center);
                    }
                }
                if(!found) break;
                yield return false;
            }
        }

        private static bool NotEdgeCellWith(GenerationStacked stacked,int minEdge,Predicate<IntVec3> validator,out IntVec3 result)
        {
            for (int i=0;i<1000;i++)
            {
                result=stacked.NotEdgeCell(minEdge);
                if (result.IsValid && validator(result)) return true;
            }
            result=IntVec3.Invalid;
            return false;
        }
    }
}
