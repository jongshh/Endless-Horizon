#if EH_DEV
using LudeonTK;
using Verse;

namespace EndlessHorizon
{
    internal static class LivingWatersProbe
    {
        [DebugAction("Endless Horizon", "LW: check kept fields on/off (PF-11)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Verify()
        {
            Compat_LivingWaters.DevVerify = !Compat_LivingWaters.DevVerify;
            Log.Message($"{HorizonLog.Prefix}EH_LWREUSE verify={Compat_LivingWaters.DevVerify}");
        }
    }
}
#endif
