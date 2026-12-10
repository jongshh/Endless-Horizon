using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal class HorizonSettings : ModSettings
    {
        internal static HorizonSettings Current;

        public bool enabled = true;
        public int ringWidth = 52;
        public int fogStart = 32;
        public bool fog = true;
        public bool clouds = true;
        public bool lighting = true;
        public bool drawWaterDepth = true;
        public bool useCoastNoise = true;
        public bool useGenerator = true;
        public bool things = true;
        public bool snow = true;
        public bool showBorder;
        public bool horizonPainter;
        public Color borderColor = DefaultBorderColor;
        public float borderOpacity = DefaultBorderOpacity;
        internal static readonly Color DefaultBorderColor = new Color(1f, 1f, 1f, 1f);
        internal const float DefaultBorderOpacity = 1f;
        internal static readonly Color GreyBorderColor = new Color(0.55f, 0.55f, 0.55f, 1f);
        internal const float GreyBorderOpacity = 0.5f;

        internal Color BorderDrawColor => new Color(borderColor.r, borderColor.g, borderColor.b, borderOpacity);

        public float fogBrightness = 1f;
        public float fogSaturation;
        public float fogHue = DefaultFogHue;
        internal const float DefaultFogHue = 210f;
        internal const float MinFogBrightness = 0.3f, MaxFogBrightness = 1.5f;

        public float fogEvents = 1f;

        internal bool FogColorAutomatic => fogBrightness == 1f && fogSaturation <= 0f;

        internal Color AdjustFog(Color automatic)
        {
            if (FogColorAutomatic) return automatic;
            Color.RGBToHSV(automatic, out float h, out float s, out float v);
            v = Mathf.Clamp01(v * fogBrightness);
            if (fogSaturation > 0f)
            {
                h = Mathf.Repeat(fogHue / 360f, 1f);
                s = Mathf.Lerp(s, 1f, fogSaturation);
            }
            Color c = Color.HSVToRGB(h, s, v);
            c.a = automatic.a;
            return c;
        }
        public System.Collections.Generic.List<string> restored = new System.Collections.Generic.List<string>();

        internal bool Restored(string id) => restored != null && restored.Contains(id);

        internal void SetRestored(string id, bool on)
        {
            restored ??= new System.Collections.Generic.List<string>();
            if (!on) restored.Remove(id);
            else if (!restored.Contains(id)) restored.Add(id);
        }
        private int settingsVersion = CurrentSettingsVersion;
        private const int CurrentSettingsVersion = 3;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref settingsVersion, "settingsVersion", 1);
            Scribe_Values.Look(ref enabled, "enabled", true);
            Scribe_Values.Look(ref ringWidth, "ringWidth", 52);
            Scribe_Values.Look(ref fogStart, "fogStart", 32);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                settingsVersion = CurrentSettingsVersion;
            }
            Scribe_Values.Look(ref fog, "fog", true);
            Scribe_Values.Look(ref clouds, "clouds", true);
            Scribe_Values.Look(ref lighting, "lighting", true);
            Scribe_Values.Look(ref drawWaterDepth, "drawWaterDepth", true);
            Scribe_Values.Look(ref useCoastNoise, "useCoastNoise", true);
            Scribe_Values.Look(ref useGenerator, "useGenerator", true);
            Scribe_Values.Look(ref things, "things", true);
            Scribe_Values.Look(ref snow, "snow", true);
            Scribe_Values.Look(ref showBorder, "showBorder", false);
            Scribe_Values.Look(ref horizonPainter, "horizonPainter", false);
            Scribe_Values.Look(ref borderColor, "borderColor", DefaultBorderColor);
            Scribe_Values.Look(ref borderOpacity, "borderOpacity", DefaultBorderOpacity);
            Scribe_Values.Look(ref fogBrightness, "fogBrightness", 1f);
            Scribe_Values.Look(ref fogSaturation, "fogSaturation", 0f);
            Scribe_Values.Look(ref fogHue, "fogHue", DefaultFogHue);
            Scribe_Values.Look(ref fogEvents, "fogEvents", 1f);
            Scribe_Collections.Look(ref restored, "restored", LookMode.Value);
        }

        internal string BuildKey()
        {
            return string.Join("|", enabled, ringWidth, fogStart, fog, clouds, lighting, drawWaterDepth, useCoastNoise,
                useGenerator, things, snow, horizonPainter, restored == null ? "" : string.Join(",", restored));
        }

        public void ResetToDefaults()
        {
            var d = new HorizonSettings();
            enabled = d.enabled;
            ringWidth = d.ringWidth;
            fogStart = d.fogStart;
            fog = d.fog;
            clouds = d.clouds;
            lighting = d.lighting;
            drawWaterDepth = d.drawWaterDepth;
            useCoastNoise = d.useCoastNoise;
            useGenerator = d.useGenerator;
            things = d.things;
            snow = d.snow;
            showBorder = d.showBorder;
            horizonPainter = d.horizonPainter;
            borderColor = d.borderColor;
            borderOpacity = d.borderOpacity;
            fogBrightness = d.fogBrightness;
            fogSaturation = d.fogSaturation;
            fogHue = d.fogHue;
            fogEvents = d.fogEvents;
            restored = d.restored;
        }

        public void Sanitize()
        {
            ringWidth = Mathf.Clamp(ringWidth, 8, 96);
            fogStart = Mathf.Clamp(fogStart, 0, ringWidth - 4);
            borderColor = new Color(Mathf.Clamp01(borderColor.r), Mathf.Clamp01(borderColor.g), Mathf.Clamp01(borderColor.b), 1f);
            borderOpacity = float.IsNaN(borderOpacity) ? DefaultBorderOpacity : Mathf.Clamp(borderOpacity, 0.1f, 1f);
            fogBrightness = float.IsNaN(fogBrightness) ? 1f : Mathf.Clamp(fogBrightness, MinFogBrightness, MaxFogBrightness);
            fogSaturation = float.IsNaN(fogSaturation) ? 0f : Mathf.Clamp01(fogSaturation);
            fogHue = float.IsNaN(fogHue) ? DefaultFogHue : Mathf.Clamp(fogHue, 0f, 360f);
            fogEvents = float.IsNaN(fogEvents) ? 1f : Mathf.Clamp01(fogEvents);
        }
    }
}
