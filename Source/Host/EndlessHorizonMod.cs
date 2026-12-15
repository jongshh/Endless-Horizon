using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal class EndlessHorizonMod : Mod
    {
        public const string Version = "1.0.1.2";
        public const string LogPrefix = HorizonLog.Prefix;

        public static HorizonSettings Settings
        {
            get => HorizonSettings.Current;
            set => HorizonSettings.Current = value;
        }

#if EH_DEV
        public static readonly bool IsDevBuild = true;
        public static readonly bool ProbeMode = Environment.GetEnvironmentVariable("ENDLESS_HORIZON_PROBE") == "1";
#else
        public static readonly bool IsDevBuild = false;
        public static readonly bool ProbeMode = false;
#endif

        public EndlessHorizonMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<HorizonSettings>();
            Settings.Sanitize();
            HorizonRegistry.SettingsLoaded();
            var harmony = new Harmony("jongsh.endlesshorizon");
            harmony.PatchAll(typeof(EndlessHorizonMod).Assembly);
            HorizonDiagnostics.Init(harmony);
            HorizonRegistry.ConnectApi();
            IntegrationList.Init(harmony);
            HorizonAssets.FogShaderLoader = () => LoadShader(content, "ehfog.shader");
            HorizonAssets.SnowShaderLoader = () => LoadShader(content, "ehsnow.shader");
            string patched = string.Join(", ", harmony.GetPatchedMethods().Select(m => m.DeclaringType?.Name + "." + m.Name));
            Log.Message($"{LogPrefix}{Version}{(IsDevBuild ? " (development build)" : "")} loaded. Patched: {patched}.{(IsDevBuild ? " Probe mode: " + ProbeMode + "." : "")}");
        }

        private static Shader LoadShader(ModContentPack content, string file)
        {
            var bundles = content?.assetBundles?.loadedAssetBundles;
            if (bundles == null) return null;
            foreach (AssetBundle bundle in bundles)
            {
                if (bundle == null) continue;
                foreach (string name in bundle.GetAllAssetNames())
                {
                    if (!name.EndsWith("/" + file, System.StringComparison.OrdinalIgnoreCase)) continue;
                    Shader shader = bundle.LoadAsset<Shader>(name);
                    if (shader != null) return shader;
                }
            }
            return null;
        }

        public override string SettingsCategory() => "Endless Horizon";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            HorizonSettings st = Settings;
            var viewRect = new Rect(0f, 0f, inRect.width - 16f, Mathf.Max(settingsHeight, inRect.height));
            Widgets.BeginScrollView(inRect, ref settingsScroll, viewRect);
            var list = new Listing_Standard { maxOneColumn = true };
            list.Begin(viewRect);

            void Header(string key)
            {
                list.Gap(10f);
                Text.Font = GameFont.Medium;
                list.Label(key.Translate(), -1f, (TipSignal?)null);
                Text.Font = GameFont.Small;
                list.GapLine(6f);
            }
            void Note(string key)
            {
                Text.Font = GameFont.Tiny;
                GUI.color = new Color(0.72f, 0.72f, 0.72f);
                list.Label(key.Translate(), -1f, (TipSignal?)null);
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                list.Gap(4f);
            }
            void Check(string key, ref bool value)
            {
                list.CheckboxLabeled(key.Translate(), ref value, (key + "_Desc").Translate(), 0f, 1f);
                Note(key + "_Desc");
            }

            Rect top = list.GetRect(28f);
            if (Widgets.ButtonText(new Rect(top.xMax - 200f, top.y, 200f, top.height), "EH_Reset".Translate())) AskReset(st);
            Note("EH_Reset_Desc");

            Header("EH_Section_Outside");
            Check("EH_Enabled", ref st.enabled);
            st.ringWidth = (int)list.SliderLabeled("EH_RingWidth".Translate(st.ringWidth), st.ringWidth, 8f, 96f, 0.6f, null);
            Note("EH_RingWidth_Desc");

            Header("EH_Section_Fog");
            Check("EH_Fog", ref st.fog);
            st.fogStart = (int)list.SliderLabeled("EH_FogStart".Translate(st.fogStart), st.fogStart, 0f, st.ringWidth - 4, 0.6f, null);
            Note("EH_FogStart_Desc");
            Check("EH_Clouds", ref st.clouds);
            float brightness = list.SliderLabeled("EH_FogBrightness".Translate(Mathf.RoundToInt(st.fogBrightness * 100f)),
                st.fogBrightness, HorizonSettings.MinFogBrightness, HorizonSettings.MaxFogBrightness, 0.6f, null);
            st.fogBrightness = Mathf.Round(brightness * 20f) / 20f;
            float saturation = list.SliderLabeled("EH_FogSaturation".Translate(Mathf.RoundToInt(st.fogSaturation * 100f)),
                st.fogSaturation, 0f, 1f, 0.6f, null);
            st.fogSaturation = Mathf.Round(saturation * 20f) / 20f;
            float hue = list.SliderLabeled("EH_FogHue".Translate(Mathf.RoundToInt(st.fogHue)), st.fogHue, 0f, 360f, 0.6f, null);
            st.fogHue = Mathf.Round(hue / 5f) * 5f;
            Rect fogSample = list.GetRect(18f);
            fogSample.width = Mathf.Min(fogSample.width, 220f);
            float third = fogSample.width / 3f;
            Color clear = new Color(0.70f, 0.72f, 0.75f), rain = Color.Lerp(clear, new Color(0.55f, 0.57f, 0.6f), 0.5f);
            Color dusk = Color.Lerp(new Color(0.05f, 0.06f, 0.08f), clear, 0.45f);
            Widgets.DrawBoxSolid(new Rect(fogSample.x, fogSample.y, third, fogSample.height), st.AdjustFog(clear));
            Widgets.DrawBoxSolid(new Rect(fogSample.x + third, fogSample.y, third, fogSample.height), st.AdjustFog(rain));
            Widgets.DrawBoxSolid(new Rect(fogSample.x + 2f * third, fogSample.y, third, fogSample.height), st.AdjustFog(dusk));
            list.Gap(4f);
            Note("EH_FogColor_Desc");
            float events = list.SliderLabeled("EH_FogEvents".Translate(Mathf.RoundToInt(st.fogEvents * 100f)), st.fogEvents, 0f, 1f, 0.6f, null);
            st.fogEvents = Mathf.Round(events * 20f) / 20f;
            Note("EH_FogEvents_Desc");

            Header("EH_Section_Drawn");
            Check("EH_Generator", ref st.useGenerator);
            Check("EH_Things", ref st.things);
            Check("EH_Snow", ref st.snow);
            Check("EH_Lighting", ref st.lighting);
            Check("EH_Coast", ref st.useCoastNoise);
            Check("EH_WaterDepth", ref st.drawWaterDepth);

            Header("EH_Section_Border");
            Check("EH_BorderShow", ref st.showBorder);
            list.Label("EH_BorderColor".Translate(), -1f, (TipSignal?)null);
            Color picked = st.borderColor;
            Widgets.ColorSelector(list.GetRect(borderPaletteHeight), ref picked, BorderPalette, out float paletteHeight);
            borderPaletteHeight = Mathf.Max(26f, paletteHeight);
            st.borderColor = picked;
            float opacity = list.SliderLabeled("EH_BorderOpacity".Translate(Mathf.RoundToInt(st.borderOpacity * 100f)),
                st.borderOpacity, 0.1f, 1f, 0.6f, null);
            st.borderOpacity = Mathf.Round(opacity * 20f) / 20f;
            Rect sample = list.GetRect(18f);
            sample.width = Mathf.Min(sample.width, 220f);
            Widgets.DrawBoxSolid(sample, new Color(0.33f, 0.31f, 0.24f));
            Widgets.DrawBoxSolid(new Rect(sample.x, sample.center.y - 2f, sample.width, 4f), st.BorderDrawColor);
            list.Gap(4f);
            Note("EH_BorderColor_Desc");

            Header("EH_Section_Painter");
            Check("EH_Painter", ref st.horizonPainter);

            Header("EH_Section_Compat");
            foreach (IntegrationEntry e in IntegrationList.Entries)
            {
                string state = ("EH_Compat_" + e.State).Translate();
                GUI.color = e.State == CompatState.Detected ? new Color(0.6f, 0.9f, 0.6f)
                    : e.State == CompatState.NotInstalled ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.95f, 0.75f, 0.45f);
                list.Label(e.Name + " — " + state, -1f, e.Detail.Length > 0 ? (TipSignal?)e.Detail : null);
                GUI.color = Color.white;
            }
            Note("EH_Compat_Note");
            bool anyReplaced = false;
            foreach (System.Collections.Generic.KeyValuePair<string, string> replaced in ExtensionRegistry.Replaced)
            {
                if (!anyReplaced) Header("EH_Section_Replaced");
                anyReplaced = true;
                bool taken = !st.Restored(replaced.Key), was = taken;
                list.CheckboxLabeled("EH_Replaced".Translate(replaced.Key, replaced.Value), ref taken, "EH_Replaced_Desc".Translate(), 0f, 1f);
                if (taken != was) st.SetRestored(replaced.Key, !taken);
            }
            if (anyReplaced) Note("EH_Replaced_Desc");

            list.Gap(12f);
            Rect row = list.GetRect(30f);
            if (Widgets.ButtonText(new Rect(row.x, row.y, row.width * 0.3f, row.height), "EH_Reset".Translate())) AskReset(st);
            if (Widgets.ButtonText(new Rect(row.x + row.width * 0.32f, row.y, row.width * 0.3f, row.height), "EH_Diagnostics_Copy".Translate()))
            {
                string report;
                try
                {
                    report = HorizonDiagnostics.Collect();
                }
                catch (Exception ex)
                {
                    report = "Endless Horizon diagnostics failed: " + ex;
                }
                GUIUtility.systemCopyBuffer = report;
                Messages.Message("EH_Diagnostics_Copied".Translate(), RimWorld.MessageTypeDefOf.NeutralEvent, false);
            }
            list.Gap(4f);
            Note("EH_Diagnostics_Note");
            Note("EH_ApplyNote");
            if (IsDevBuild)
            {
                Note("EH_DevNote");
            }
            settingsHeight = list.CurHeight + 12f;
            list.End();
            Widgets.EndScrollView();
#if EH_DEV
            settingsView = inRect.height;
#endif
        }

#if EH_DEV
        internal static string SettingsScrollReport => $"content={settingsHeight:F0} view={settingsView:F0} scroll={settingsScroll.y:F0}";
        internal static void ScrollSettings(float y) => settingsScroll = new Vector2(0f, y);
        private static float settingsView;
#endif

        private static void AskReset(HorizonSettings st)
        {
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("EH_Reset_Confirm".Translate(), st.ResetToDefaults, destructive: true));
        }

        private static Vector2 settingsScroll;
        private static float settingsHeight = 1200f;
        private static float borderPaletteHeight = 26f;

        internal static readonly System.Collections.Generic.List<Color> BorderPalette = new System.Collections.Generic.List<Color>
        {
            HorizonSettings.DefaultBorderColor,
            HorizonSettings.GreyBorderColor,
            new Color(0f, 0f, 0f),
            new Color(0.90f, 0.20f, 0.20f),
            new Color(1f, 0.55f, 0.10f),
            new Color(0.95f, 0.85f, 0.20f),
            new Color(0.35f, 0.80f, 0.30f),
            new Color(0.30f, 0.85f, 0.90f),
            new Color(0.30f, 0.50f, 1f),
            new Color(0.70f, 0.40f, 0.95f),
            new Color(1f, 0.50f, 0.75f),
        };

        public override void WriteSettings()
        {
            Settings.Sanitize();
            base.WriteSettings();
            if (!HorizonRegistry.SettingsWritten()) return;
            AnnounceSettings();
        }

        internal static void AnnounceSettings()
        {
            if (Current.ProgramState != ProgramState.Playing) return;
            foreach (Map map in Find.Maps)
            {
                ExtensionMaps.Publish(map, Vocabulary.SettingsChanged, HorizonDomain.Of(map, Settings.ringWidth).Bounds);
                if (HorizonRegistry.Peek(map) != null && HorizonActivity.TurnedAway?.Invoke(map) == true) HorizonRegistry.Invalidate(map);
            }
        }
    }
}
