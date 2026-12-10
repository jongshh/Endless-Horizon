using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    [HarmonyPatch(typeof(PlaySettings), nameof(PlaySettings.DoPlaySettingsGlobalControls))]
    internal static class Patch_PlaySettings
    {
        public static void Postfix(WidgetRow row, bool worldView)
        {
            if (worldView || row == null) return;
            try
            {
                HorizonSettings s = EndlessHorizonMod.Settings;
                bool on = s.showBorder;
                row.ToggleableIcon(ref on, BorderIcon.Texture, "EH_ShowBorder".Translate(), SoundDefOf.Mouseover_ButtonToggle);
                if (on != s.showBorder)
                {
                    s.showBorder = on;
                    s.Write();
                }
                if (!s.horizonPainter || Find.CurrentMap == null) return;
                bool painting = Designator_HorizonPainter.Current != null, was = painting;
                row.ToggleableIcon(ref painting, PainterIcon.Texture, "EH_Painter_Button".Translate(), SoundDefOf.Mouseover_ButtonToggle);
                if (painting == was) return;
                if (painting) Designator_HorizonPainter.Open(Find.CurrentMap);
                else Find.DesignatorManager.Deselect();
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "The border toggle failed. " + ex, 0x45484254);
            }
        }
    }

    [StaticConstructorOnStartup]
    internal static class BorderIcon
    {
        internal static readonly Texture2D Texture = ContentFinder<Texture2D>.Get("EndlessHorizon/UI/ShowBorder", true);
    }
}
