using System.Diagnostics;

namespace EndlessHorizon
{
    internal static class DrawCost
    {
        internal const int Get = 0, Before = 1, Terrain = 2, Depth = 3, AfterTerrain = 4, Advance = 5, Layers = 6, Work = 7, Retire = 8,
            Things = 9, Coast = 10, BeforeLighting = 11, Lighting = 12, BeforeFog = 13, FogUpdate = 14, FogDraw = 15, After = 16, Border = 17;

        [Conditional("EH_DEV")]
        internal static void Begin()
        {
        }

        [Conditional("EH_DEV")]
        internal static void Lap(int section)
        {
        }

        [Conditional("EH_DEV")]
        internal static void Cover(long start)
        {
        }

        [Conditional("EH_DEV")]
        internal static void End()
        {
        }

    }
}
