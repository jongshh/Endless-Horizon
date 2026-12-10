using Verse;

namespace EndlessHorizon
{
    internal static class RockDefs
    {
        internal static bool IsWall(ThingDef d) => d != null && d.mineable && (d.graphic is Graphic_Linked || d.building != null && d.building.isNaturalRock);

        internal static Graphic Current(ThingDef d) => d?.graphicData?.Graphic ?? d?.graphic;
    }
}
