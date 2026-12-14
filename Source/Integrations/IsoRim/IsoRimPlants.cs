using System;
using System.Collections.Generic;
using EndlessHorizon.Api;
using IsoRim;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class IsoRimPlants
    {
        private const float Hidden = 0.97f;

        private const int SinkSamples = 32;
        private const float MaxSink = 0.6f;
        private const byte Painted = 90;

        private static readonly List<int> before = new List<int>();
        private static readonly Dictionary<Texture, float> sinks = new Dictionary<Texture, float>();

        internal struct Extent
        {
            internal float Top, Reach;
        }

        internal static void Build(SectionLayer layer, Map map, CellRect rect, ref IsoRimModels.Strip models, ref Extent extent)
        {
            bool modelsOn = Compat_IsoRim.ModelsOn();
            float cardSize = Compat_IsoRim.CardSize();
#if EH_DEV
            var dev = System.Diagnostics.Stopwatch.StartNew();
            double devModel = 0;
            int devReads = IsoRimDev.SinkReads, devCards = 0, devModels = 0;
            double devSink = IsoRimDev.SinkMs;
#endif
            foreach (IntVec3 c in rect)
            {
                if (!HorizonSpace.IsOutside(map, c)) continue;
                Plant plant = HorizonWorld.PlantAt(map, c);
                if (plant == null || plant.def?.plant == null) continue;
                if (!plant.def.seeThroughFog && HorizonWorld.FoggedAt(map, c)) continue;
                if (HorizonWorld.Value(map, "fog.opacity", c) >= Hidden) continue;
#if EH_DEV
                double devAt = dev.Elapsed.TotalMilliseconds;
#endif
                ThingModelInfo info = default;
                bool model = modelsOn && !plant.LeaflessNow && Compat_IsoRim.GroundModel(plant, out info) && info.Model != null;
#if EH_DEV
                devModel += dev.Elapsed.TotalMilliseconds - devAt;
                if (model) devModels++; else devCards++;
#endif
                if (model)
                    AddModel(plant, c, info, ref models, ref extent);
                else
                    AddCards(layer, plant, c, plant.def.plant.IsTree ? 1f : cardSize, ref extent);
            }
#if EH_DEV
            if (dev.Elapsed.TotalMilliseconds > 2.0)
                Log.Message($"[Endless Horizon] EH_ISORIM slow strip {rect} ms={dev.Elapsed.TotalMilliseconds:F2} sinkReads={IsoRimDev.SinkReads - devReads} sinkMs={IsoRimDev.SinkMs - devSink:F2} modelAskMs={devModel:F2} cards={devCards} models={devModels}");
#endif
        }

        private static void AddModel(Plant plant, IntVec3 c, ThingModelInfo info, ref IsoRimModels.Strip models, ref Extent extent)
        {
            float growth = plant.def.plant.visualSizeRange.LerpThroughRange(plant.Growth);
            float scale = Mathf.Max(info.Scale, 0.01f) * Mathf.Max(growth, 0.05f);
            float spread = plant.def.plant.maxMeshCount == 1 ? 0.12f : 0.3f;
            var at = new Vector3(c.x + 0.5f + (Unit(c, 1) - 0.5f) * 2f * spread, 0f, c.z + 0.5f + (Unit(c, 2) - 0.5f) * 2f * spread);
            float yaw = info.Yaw + Unit(c, 3) * 360f;
            models ??= new IsoRimModels.Strip();
            models.Group.Add(IsoRimModels.GroupOf(info.Model, info.Tint, info.Swatch));
            models.Place.Add(Matrix4x4.TRS(at, Quaternion.AngleAxis(yaw, Vector3.up), Vector3.one * scale));
            Vector3 lo = info.Model.Min, hi = info.Model.Max;
            float r = Mathf.Max(Mathf.Max(Mathf.Abs(lo.x), Mathf.Abs(hi.x)), Mathf.Max(Mathf.Abs(lo.z), Mathf.Abs(hi.z))) * scale;
            extent.Top = Mathf.Max(extent.Top, hi.y * scale);
            extent.Reach = Mathf.Max(extent.Reach, r + 1f);
        }

        private static void AddCards(SectionLayer layer, Plant plant, IntVec3 c, float size, ref Extent extent)
        {
            List<LayerSubMesh> subs = layer.subMeshes;
            before.Clear();
            for (int m = 0; m < subs.Count; m++) before.Add(subs[m].verts.Count);
            try
            {
                if (plant.def.drawerType == DrawerType.RealtimeOnly) plant.Graphic.Print(layer, plant, 0f);
                else plant.Print(layer);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce("[Endless Horizon] IsoRim: printing " + plant.def.defName + " outside the map failed; it is left out there.\n" + ex,
                    0x45480000 ^ plant.def.shortHash);
                for (int m = 0; m < subs.Count; m++) Truncate(subs[m], m < before.Count ? before[m] : 0);
                return;
            }
            IntVec3 src = plant.Position;
            var delta = new Vector3(c.x - src.x, 0f, c.z - src.z);
            int count = subs.Count;
            for (int m = 0; m < count; m++)
            {
                LayerSubMesh sm = subs[m];
                int from = m < before.Count ? before[m] : 0;
                int added = sm.verts.Count - from;
                if (added <= 0) continue;
                Material mat = sm.material;
                if (added % 4 == 0 && mat != null && mat.mainTexture != null && !IsoRimLook.IsOurs(mat) && !Shadow(mat))
                {
                    LayerSubMesh cs = layer.GetSubMesh(IsoRimLook.Card(mat));
                    for (int q = from; q < sm.verts.Count; q += 4)
                        Stand(cs, sm, q, delta, plant, size, mat, ref extent);
                }
                Truncate(sm, from);
            }
        }

        private static void Stand(LayerSubMesh cs, LayerSubMesh sm, int q, Vector3 delta, Plant plant, float size, Material mat, ref Extent extent)
        {
            float xMin = float.MaxValue, xMax = float.MinValue, zMin = float.MaxValue, zMax = float.MinValue;
            for (int i = q; i < q + 4; i++)
            {
                Vector3 v = sm.verts[i];
                xMin = Mathf.Min(xMin, v.x);
                xMax = Mathf.Max(xMax, v.x);
                zMin = Mathf.Min(zMin, v.z);
                zMax = Mathf.Max(zMax, v.z);
            }
            float height = zMax - zMin;
            if (height <= 0f) return;
            var pivot = new Vector3((xMin + xMax) * 0.5f, 0f, zMin);
            float foot = plant.def.plant.maxMeshCount == 1 ? plant.Position.z + 0.5f : pivot.z + height * 0.5f;
            float sink = Sink(mat) * height;
            var hinge = new Vector3(pivot.x + delta.x, 0f, foot + delta.z);
            int start = cs.verts.Count;
            for (int i = q; i < q + 4; i++)
            {
                Vector3 v = sm.verts[i];
                cs.verts.Add(hinge);
                cs.normals.Add(Vector3.up);
                cs.uvsChannelTwo.Add(new Vector3((v.x - pivot.x) * size, 0f, (v.z - pivot.z - sink) * size));
                cs.uvs.Add(sm.uvs[i]);
                cs.colors.Add(new Color32(255, 255, 255, i < sm.colors.Count ? sm.colors[i].a : (byte)0));
            }
            cs.tris.Add(start);
            cs.tris.Add(start + 1);
            cs.tris.Add(start + 2);
            cs.tris.Add(start);
            cs.tris.Add(start + 2);
            cs.tris.Add(start + 3);
            float tall = (height - sink) * size;
            extent.Top = Mathf.Max(extent.Top, tall);
            extent.Reach = Mathf.Max(extent.Reach, Mathf.Max(tall, (xMax - xMin) * 0.5f * size) + 1f);
        }

        private static bool Shadow(Material mat) => mat == MatBases.SunShadowFade || mat == MatBases.SunShadow;

        private static float Sink(Material mat)
        {
            Texture tex = mat.mainTexture;
            if (sinks.TryGetValue(tex, out float f)) return f;
            f = 0f;
#if EH_DEV
            var dev = System.Diagnostics.Stopwatch.StartNew();
#endif
            Color32[] px = Compat_IsoRim.SpritePixels(tex, SinkSamples);
#if EH_DEV
            IsoRimDev.SinkReads++;
            IsoRimDev.SinkMs += dev.Elapsed.TotalMilliseconds;
#endif
            if (px != null && px.Length >= SinkSamples * SinkSamples)
            {
                for (int row = 0; row < SinkSamples && f == 0f; row++)
                {
                    for (int x = 0; x < SinkSamples; x++)
                    {
                        if (px[row * SinkSamples + x].a < Painted) continue;
                        f = Mathf.Min(row / (float)SinkSamples, MaxSink);
                        if (f == 0f) f = -1f;
                        break;
                    }
                }
                if (f < 0f) f = 0f;
            }
            sinks[tex] = f;
            return f;
        }

        private static void Truncate(LayerSubMesh sm, int verts)
        {
            if (sm.verts.Count <= verts) return;
            sm.verts.RemoveRange(verts, sm.verts.Count - verts);
            if (sm.uvs.Count > verts) sm.uvs.RemoveRange(verts, sm.uvs.Count - verts);
            if (sm.colors.Count > verts) sm.colors.RemoveRange(verts, sm.colors.Count - verts);
            if (sm.uvsChannelTwo.Count > verts) sm.uvsChannelTwo.RemoveRange(verts, sm.uvsChannelTwo.Count - verts);
            if (sm.normals.Count > verts) sm.normals.RemoveRange(verts, sm.normals.Count - verts);
            sm.tris.RemoveAll(t => t >= verts);
        }

        private static float Unit(IntVec3 c, int salt)
        {
            unchecked
            {
                uint h = (uint)(c.x * 73856093) ^ (uint)(c.z * 19349663) ^ (uint)(salt * 83492791);
                h ^= h >> 16;
                h *= 0x7feb352d;
                h ^= h >> 15;
                h *= 0x846ca68b;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }
    }
}
