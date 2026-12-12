#if EH_DEV
using System;
using System.Collections;
using System.Reflection;
using LudeonTK;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class WeatherStencilProbe
    {
        [DebugAction("Endless Horizon", "WR: outside plant shadows as before (toggle and rebuild, CP-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleWrShadows()
        {
            Compat_WeatherReimagined.ShadowsAsBefore = !Compat_WeatherReimagined.ShadowsAsBefore;
            HorizonRegistry.InvalidateAll();
            Log.Message($"{HorizonLog.Prefix}EH_WRSHADOW asBefore={Compat_WeatherReimagined.ShadowsAsBefore}");
        }

        [DebugAction("Endless Horizon", "OG-01: weather mask under the dense fog as before (toggle and rebuild)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleMaskUnderFog()
        {
            HorizonDebug.WeatherMaskUnderFog = !HorizonDebug.WeatherMaskUnderFog;
            HorizonRegistry.Invalidate(Find.CurrentMap);
            Log.Message($"{HorizonLog.Prefix}EH_WEATHERMASK underFog={HorizonDebug.WeatherMaskUnderFog}");
        }

        [DebugAction("Endless Horizon", "CC-01: Clouds report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void CloudsReport()
        {
            Log.Message($"{HorizonLog.Prefix}EH_CLOUDS {Report(Find.CurrentMap)}");
        }

        [DebugAction("Endless Horizon", "CC-01: Clouds hidden (toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleClouds()
        {
            object system = System(Find.CurrentMap, out string why);
            var go = system?.GetType().GetField("clouds", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(system) as GameObject;
            if (go == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_CLOUDSHIDDEN failed {why}");
                return;
            }
            go.SetActive(!go.activeSelf);
            Log.Message($"{HorizonLog.Prefix}EH_CLOUDSHIDDEN hidden={!go.activeSelf}");
        }

        private static object System(Map map, out string why)
        {
            why = "";
            Type assets = GenTypes.GetTypeInAnyAssembly("Clouds.CloudAssets");
            if (assets == null)
            {
                why = "absent";
                return null;
            }
            var all = assets.GetField("clouds", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IDictionary;
            object system = all != null && all.Contains(map) ? all[map] : null;
            if (system == null) why = "no system for this map";
            return system;
        }

        private static string Report(Map map)
        {
            try
            {
                object system = System(map, out string why);
                if (system == null) return why;
                Type t = system.GetType();
                const BindingFlags inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                var particles = t.GetField("particles", inst)?.GetValue(system) as ParticleSystem;
                var go = t.GetField("clouds", inst)?.GetValue(system) as GameObject;
                bool active = (bool)(t.GetProperty("Active", inst)?.GetValue(system) ?? false);
                float alpha = (float)(t.GetProperty("Alpha", inst)?.GetValue(system) ?? float.NaN);
                if (particles == null || go == null) return "no particle system";
                var buffer = new ParticleSystem.Particle[Math.Max(1, particles.main.maxParticles)];
                int count = particles.GetParticles(buffer);
                bool local = particles.main.simulationSpace == ParticleSystemSimulationSpace.Local;
                FieldShape shape = FieldShape.Of(map);
                CellRect bounds = shape.Bounds;
                int w = shape.W, h = shape.H;
                float west = 0f, east = 0f, south = 0f, north = 0f;
                int inside = 0, ring = 0, beyond = 0;
                for (int i = 0; i < count; i++)
                {
                    Vector3 p = local ? go.transform.TransformPoint(buffer[i].position) : buffer[i].position;
                    float half = buffer[i].startSize3D.x * (local ? go.transform.localScale.x : 1f) * 0.5f;
                    west = Mathf.Max(west, -(p.x - half));
                    east = Mathf.Max(east, p.x + half - w);
                    south = Mathf.Max(south, -(p.z - half));
                    north = Mathf.Max(north, p.z + half - h);
                    bool inMap = p.x >= 0f && p.z >= 0f && p.x < w && p.z < h;
                    bool inBounds = p.x >= bounds.minX && p.z >= bounds.minZ && p.x <= bounds.maxX + 1 && p.z <= bounds.maxZ + 1;
                    if (inMap) inside++;
                    else if (inBounds) ring++;
                    else beyond++;
                }
                Vector3 c = go.transform.position;
                return $"map={w}x{h} ring={shape.Ring} active={active} alpha={alpha:F2} particles={count}/{particles.main.maxParticles} "
                    + $"space={(local ? "local" : "world")} centre={c.x:F0},{c.z:F0} scale={go.transform.localScale.x:F1} angle={go.transform.rotation.eulerAngles.y:F0} "
                    + $"emission={particles.emission.rateOverTime.constant:F1} life={particles.main.startLifetime.constantMax:F0} speed={particles.main.simulationSpeed:F2} reachPastEdge west={west:F0} east={east:F0} south={south:F0} north={north:F0} "
                    + $"centres inside={inside} ring={ring} beyond={beyond}";
            }
            catch (Exception ex)
            {
                return "failed: " + ex;
            }
        }
    }
}
#endif
