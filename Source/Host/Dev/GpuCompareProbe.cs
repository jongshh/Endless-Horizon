#if EH_DEV
using System.Linq;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class GpuCompareProbe
    {
        [DebugAction("Endless Horizon", "Toggle: snow on the CPU (GPU-01 compare)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleSnowCpu()
        {
            HorizonDebug.SnowCpu = !HorizonDebug.SnowCpu;
            HorizonRegistry.InvalidateAll();
            Log.Message($"{HorizonLog.Prefix}EH_SNOWPATH cpu={HorizonDebug.SnowCpu} shader={HorizonAssets.SnowState}");
        }

        [DebugAction("Endless Horizon", "Toggle: map border (BD-01, not saved)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleBorder()
        {
            HorizonSettings s = EndlessHorizonMod.Settings;
            s.showBorder = !s.showBorder;
            Log.Message($"{HorizonLog.Prefix}EH_BORDER on={s.showBorder}");
        }

        [DebugAction("Endless Horizon", "Border: next colour, saved (BD-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void NextBorderColour()
        {
            HorizonSettings s = EndlessHorizonMod.Settings;
            var palette = EndlessHorizonMod.BorderPalette;
            int at = palette.FindIndex(c => c.IndistinguishableFrom(s.borderColor));
            s.borderColor = palette[(at + 1) % palette.Count];
            s.borderOpacity = 1f;
            HorizonState before = HorizonRegistry.Get(Find.CurrentMap);
            LoadedModManager.GetMod<EndlessHorizonMod>().WriteSettings();
            bool rebuilt = HorizonRegistry.Get(Find.CurrentMap) != before;
            Color c = s.BorderDrawColor;
            Log.Message($"{HorizonLog.Prefix}EH_BORDERCOLOUR rgba={c.r:F2},{c.g:F2},{c.b:F2},{c.a:F2} rebuilt={rebuilt}");
        }

        [DebugAction("Endless Horizon", "Border: flat line as before (toggle, BD-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void FlatBorder()
        {
            HorizonDebug.FlatBorderLine = !HorizonDebug.FlatBorderLine;
            Log.Message($"{HorizonLog.Prefix}EH_BORDERSTYLE flat={HorizonDebug.FlatBorderLine}");
        }

        [DebugAction("Endless Horizon", "Border: grey 50% as before or default, not saved (BD-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void GreyBorder()
        {
            HorizonSettings s = EndlessHorizonMod.Settings;
            bool grey = s.borderColor.IndistinguishableFrom(HorizonSettings.DefaultBorderColor)
                        && Mathf.Approximately(s.borderOpacity, HorizonSettings.DefaultBorderOpacity);
            s.borderColor = grey ? HorizonSettings.GreyBorderColor : HorizonSettings.DefaultBorderColor;
            s.borderOpacity = grey ? HorizonSettings.GreyBorderOpacity : HorizonSettings.DefaultBorderOpacity;
            Log.Message($"{HorizonLog.Prefix}EH_BORDERSTYLE grey={grey}");
        }

        [DebugAction("Endless Horizon", "Border: select the wall build tool (BD-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SelectWallTool()
        {
            Find.DesignatorManager.Select(new RimWorld.Designator_Build(RimWorld.ThingDefOf.Wall));
            Log.Message($"{HorizonLog.Prefix}EH_BORDERSTYLE tool={Find.DesignatorManager.SelectedDesignator?.GetType().Name}");
        }

        private static readonly float[][] FogPresets =
        {
            new[] { 1f, 0f, HorizonSettings.DefaultFogHue }, new[] { 0.6f, 0f, HorizonSettings.DefaultFogHue },
            new[] { 1f, 0.5f, 210f }, new[] { 0.9f, 0.4f, 35f },
        };

        [DebugAction("Endless Horizon", "Fog: next colour preset, saved (ST-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void NextFogColour()
        {
            HorizonSettings s = EndlessHorizonMod.Settings;
            int at = System.Array.FindIndex(FogPresets, p => p[0] == s.fogBrightness && p[1] == s.fogSaturation && (p[1] == 0f || p[2] == s.fogHue));
            float[] next = FogPresets[(at + 1) % FogPresets.Length];
            s.fogBrightness = next[0];
            s.fogSaturation = next[1];
            s.fogHue = next[2];
            HorizonState before = HorizonRegistry.Get(Find.CurrentMap);
            LoadedModManager.GetMod<EndlessHorizonMod>().WriteSettings();
            bool rebuilt = HorizonRegistry.Get(Find.CurrentMap) != before;
            Color c = HorizonFog.FogColorFor(Find.CurrentMap);
            Log.Message($"{HorizonLog.Prefix}EH_FOGCOLOUR preset={(at + 1) % FogPresets.Length} brightness={s.fogBrightness:F2} saturation={s.fogSaturation:F2} "
                + $"hue={s.fogHue:F0} automatic={s.FogColorAutomatic} rgb={c.r:F3},{c.g:F3},{c.b:F3} rebuilt={rebuilt}");
        }

        private static readonly string[] SkyEvents = { "ToxicFallout", "NoxiousHaze", "VolcanicWinter", "Eclipse", "Aurora", "BloodRain" };
        private static RimWorld.GameCondition skyEvent;

        [DebugAction("Endless Horizon", "Fog: next sky event (ST-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void NextSkyEvent()
        {
            Map map = Find.CurrentMap;
            int at = skyEvent == null ? -1 : System.Array.IndexOf(SkyEvents, skyEvent.def.defName);
            if (skyEvent != null)
            {
                bool forced = skyEvent.ForcedWeather() != null;
                if (map.gameConditionManager.ActiveConditions.Contains(skyEvent)) skyEvent.End();
                skyEvent = null;
                if (forced) SetWeatherNow(map, RimWorld.WeatherDefOf.Clear);
            }
            for (int i = at + 1; i < SkyEvents.Length; i++)
            {
                GameConditionDef def = DefDatabase<GameConditionDef>.GetNamedSilentFail(SkyEvents[i]);
                if (def == null) continue;
                RimWorld.GameCondition c = RimWorld.GameConditionMaker.MakeCondition(def, 600000);
                map.gameConditionManager.RegisterCondition(c);
                c.startTick = Find.TickManager.TicksGame - 120000;
                WeatherDef forced = c.ForcedWeather();
                if (forced != null) SetWeatherNow(map, forced);
                skyEvent = c;
                break;
            }
            Log.Message($"{HorizonLog.Prefix}EH_SKYEVENT started={skyEvent?.def.defName ?? "none"}");
        }

        private static void SetWeatherNow(Map map, WeatherDef def)
        {
            map.weatherManager.TransitionTo(def);
            map.weatherManager.lastWeather = def;
            map.weatherManager.curWeatherAge = 10000;
        }

        private static readonly string[] SurveyWeathers =
        {
            "Overcast", "DryThunderstorm", "Windy", "Sandstorm", "Blizzard", "ToxRain", "TorrentialRain", "BlindFog", "GrayPall",
            "UnnaturalFog", "Rain", "FoggyRain", "Fog", "SnowHard", "SnowGentle", "Clear",
        };

        [DebugAction("Endless Horizon", "Fog: next weather (ST-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void NextWeather()
        {
            Map map = Find.CurrentMap;
            int at = System.Array.IndexOf(SurveyWeathers, map.weatherManager.curWeather.defName);
            if (at == SurveyWeathers.Length - 1) at = -1;
            WeatherDef next = null;
            for (int i = at + 1; i < SurveyWeathers.Length && next == null; i++)
                next = DefDatabase<WeatherDef>.GetNamedSilentFail(SurveyWeathers[i]);
            next ??= WeatherDefOf.Clear;
            SetWeatherNow(map, next);
            Log.Message($"{HorizonLog.Prefix}EH_SKYEVENT weather={next.defName}");
        }

        private static readonly System.Collections.Generic.Dictionary<System.Type, System.Reflection.FieldInfo[]> overlayMaterialFields =
            new System.Collections.Generic.Dictionary<System.Type, System.Reflection.FieldInfo[]>();

        private static System.Collections.Generic.IEnumerable<Material> OverlayMaterials(SkyOverlay overlay)
        {
            if (overlay == null) yield break;
            System.Type type = overlay.GetType();
            if (!overlayMaterialFields.TryGetValue(type, out System.Reflection.FieldInfo[] fields))
            {
                var found = new System.Collections.Generic.List<System.Reflection.FieldInfo>();
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
                for (System.Type t = type; t != null && t != typeof(SkyOverlay) && t != typeof(object); t = t.BaseType)
                    foreach (System.Reflection.FieldInfo f in t.GetFields(all))
                        if (typeof(Material).IsAssignableFrom(f.FieldType)) found.Add(f);
                overlayMaterialFields[type] = fields = found.ToArray();
            }
            foreach (System.Reflection.FieldInfo f in fields)
                if ((f.IsStatic ? f.GetValue(null) : f.GetValue(overlay)) is Material m && m != null) yield return m;
        }

        private static readonly System.Collections.Generic.Dictionary<Texture, Color> textureAverages = new System.Collections.Generic.Dictionary<Texture, Color>();

        private static Color TextureAverage(Texture tex)
        {
            if (tex == null) return Color.clear;
            if (textureAverages.TryGetValue(tex, out Color average)) return average;
            average = Color.clear;
            RenderTexture before = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D read = null;
            try
            {
                rt = RenderTexture.GetTemporary(32, 32, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                read = new Texture2D(32, 32, TextureFormat.RGBA32, false);
                read.ReadPixels(new Rect(0, 0, 32, 32), 0, 0);
                read.Apply();
                Color32[] px = read.GetPixels32();
                float r = 0f, g = 0f, b = 0f, a = 0f;
                for (int i = 0; i < px.Length; i++)
                {
                    float w = px[i].a / 255f;
                    r += px[i].r / 255f * w;
                    g += px[i].g / 255f * w;
                    b += px[i].b / 255f * w;
                    a += w;
                }
                average = a > 0f ? new Color(r / a, g / a, b / a, a / px.Length) : Color.clear;
            }
            catch (System.Exception ex)
            {
                Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "Reading the colour of a weather texture failed; the fog ignores it. " + ex, 0x45485457);
            }
            finally
            {
                RenderTexture.active = before;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (read != null) UnityEngine.Object.Destroy(read);
            }
            textureAverages[tex] = average;
            return average;
        }

        private static string WeatherFogText(Map map)
        {
            Color c = HorizonFog.WeatherBySky(map, new Color(0.70f, 0.72f, 0.75f));
            return $"{c.r:F3},{c.g:F3},{c.b:F3}";
        }

        private static string OverlayReport(Map map)
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (SkyOverlay o in map.weatherManager.curWeather.Worker.overlays)
            {
                var mats = new System.Collections.Generic.List<string>();
                foreach (Material m in OverlayMaterials(o))
                {
                    var texs = new System.Collections.Generic.List<string>();
                    foreach (string prop in new[] { "_MainTex", "_MainTex2" })
                    {
                        if (!m.HasProperty(prop) || m.GetTexture(prop) == null) continue;
                        Color avg = TextureAverage(m.GetTexture(prop));
                        texs.Add($"{prop}:{m.GetTexture(prop).name}={avg.r:F2},{avg.g:F2},{avg.b:F2},{avg.a:F2}");
                    }
                    mats.Add($"{m.name}(col={m.color.r:F2},{m.color.g:F2},{m.color.b:F2},{m.color.a:F2};{string.Join(";", texs)})");
                }
                Color? forced = o.ForcedOverlayColor;
                parts.Add($"{o.GetType().Name}{(forced.HasValue ? "!forced" : "")}[{string.Join(" ", mats)}]");
            }
            return string.Join(" ", parts);
        }

        [DebugAction("Endless Horizon", "Fog: sky events on or off, not saved (ST-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleSkyEvents()
        {
            HorizonSettings s = EndlessHorizonMod.Settings;
            s.fogEvents = s.fogEvents > 0f ? 0f : 1f;
            Log.Message($"{HorizonLog.Prefix}EH_SKYEVENT fogEvents={s.fogEvents:F2}");
        }

        [DebugAction("Endless Horizon", "Fog: report sky event (ST-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReportSkyEvent()
        {
            Map map = Find.CurrentMap;
            WeatherManager w = map.weatherManager;
            Color weather = SkyTarget.Lerp(w.lastWeather.Worker.CurSkyTarget(map), w.curWeather.Worker.CurSkyTarget(map),
                                                    w.TransitionLerpFactor).colors.sky;
            Color sky = map.skyManager.CurSky.colors.sky;
            Color tint = HorizonFog.SkyEventTint(map);
            Color overlay = HorizonFog.OverlayEventTint(map);
            Color fog = HorizonFog.FogColorFor(map);
            string conditions = string.Join(",", map.gameConditionManager.ActiveConditions.Select(c => $"{c.def.defName}:{c.SkyTargetLerpFactor(map):F2}"));
            Log.Message($"{HorizonLog.Prefix}EH_SKYEVENT report event={skyEvent?.def.defName ?? "none"} conditions=[{conditions}] weather={w.curWeather.defName} " +
                        $"sky={sky.r:F3},{sky.g:F3},{sky.b:F3} weatherSky={weather.r:F3},{weather.g:F3},{weather.b:F3} tint={tint.r:F3},{tint.g:F3},{tint.b:F3} overlay={overlay.r:F3},{overlay.g:F3},{overlay.b:F3} " +
                        $"glow={map.skyManager.CurSkyGlow:F2} fog={fog.r:F3},{fog.g:F3},{fog.b:F3} fogEvents={EndlessHorizonMod.Settings.fogEvents:F2} selfLit={HorizonFog.SelfLit} " +
                        $"weatherFog={WeatherFogText(map)} overlays={OverlayReport(map)}");
        }

        [DebugAction("Endless Horizon", "Settings: open window (ST-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OpenSettings()
        {
            Find.WindowStack.Add(new RimWorld.Dialog_ModSettings(LoadedModManager.GetMod<EndlessHorizonMod>()));
            Log.Message($"{HorizonLog.Prefix}EH_SETTINGSWINDOW open");
        }

        [DebugAction("Endless Horizon", "Settings: scroll to the end (ST-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ScrollSettingsToEnd()
        {
            EndlessHorizonMod.ScrollSettings(100000f);
            Log.Message($"{HorizonLog.Prefix}EH_SETTINGSWINDOW end {EndlessHorizonMod.SettingsScrollReport}");
        }

        [DebugAction("Endless Horizon", "Settings: scroll report (ST-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SettingsScrollReport()
        {
            Log.Message($"{HorizonLog.Prefix}EH_SETTINGSWINDOW report {EndlessHorizonMod.SettingsScrollReport}");
        }

        [DebugAction("Endless Horizon", "Settings: reset to defaults, saved (ST-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ResetSettings()
        {
            HorizonSettings s = EndlessHorizonMod.Settings;
            s.ResetToDefaults();
            LoadedModManager.GetMod<EndlessHorizonMod>().WriteSettings();
            Log.Message($"{HorizonLog.Prefix}EH_SETTINGSRESET key={s.BuildKey()} fogAutomatic={s.FogColorAutomatic} border={s.showBorder}");
        }

        [DebugAction("Endless Horizon", "Force: snow pattern (GPU-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SnowPattern()
        {
            Map map = Find.CurrentMap;
            int covered = 0;
            foreach (IntVec3 c in map.AllCells)
            {
                if (c.Roofed(map)) continue;
                TerrainDef terrain = c.GetTerrain(map);
                if (terrain == null || terrain.IsWater) continue;
                float wave = 0.5f + 0.5f * Mathf.Sin(c.x * 0.21f) * Mathf.Cos(c.z * 0.17f);
                float depth = (c.x / 7 + c.z / 5) % 4 == 0 ? 0f : Mathf.Clamp01(wave + ((c.x * 31 + c.z * 17) % 7 == 0 ? -0.6f : 0f));
                map.snowGrid.SetDepth(c, depth);
                if (map.snowGrid.GetDepth(c) > 0f) covered++;
            }
            HorizonState state = HorizonRegistry.Peek(map);
            bool refresh = state != null && state.Built;
            if (refresh) state.RequestRefresh();
            Log.Message($"{HorizonLog.Prefix}EH_SNOWPATTERN cells={covered} outsideRefresh={refresh} path={state?.SnowPath ?? "none"}");
        }
    }
}
#endif
