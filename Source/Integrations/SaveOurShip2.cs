using EndlessHorizon.Api;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_SaveOurShip2
    {
        private const string Owner = "saveourship2", SpaceGenerator = "EmptySpaceMap";

        internal static string Detail => "space maps (" + SpaceGenerator + ") left to SoS2";

        internal static string Enable() =>
            HorizonExtensions.RegisterMapFilter(Owner, Shown) ? null : "the map filter was refused";

        private static bool Shown(Map map) => map.generatorDef?.defName != SpaceGenerator;
    }
}
