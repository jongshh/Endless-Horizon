using System;
using HarmonyLib;
using Verse;

namespace EndlessHorizon
{
    [HarmonyPatch(typeof(MapDrawer), nameof(MapDrawer.DrawMapMesh))]
    internal static class Patch_DrawMapMesh
    {
        public static void Prefix(MapDrawer __instance)
        {
#if EH_DEV
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            try
            {
                MapCover.Apply(__instance);
#if EH_DEV
                DrawCost.Cover(start);
#endif
            }
            catch (Exception ex)
            {
                MapCover.Restore();
                Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "Covering the map's own drawing around the level in view failed; the map draws as it is. " + ex, 0x45484356);
            }
        }

        public static Exception Finalizer(Exception __exception)
        {
            MapCover.Restore();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(LayerSubMesh), nameof(LayerSubMesh.FinalizeMesh))]
    internal static class Patch_FinalizeMesh
    {
        public static void Postfix(LayerSubMesh __instance) => MapCover.Forget(__instance);
    }
}
