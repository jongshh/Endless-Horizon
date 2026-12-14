#if EH_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using LudeonTK;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class IsoRimDev
    {
        internal static int SinkReads;
        internal static double SinkMs;

        internal static int WaterQuads;
        internal static int WaterStrips;
        internal static double WaterMs, WaterMaxMs;

        internal static readonly List<System.WeakReference<SectionLayer_IsoRimOutside>> Layers = new List<System.WeakReference<SectionLayer_IsoRimOutside>>();

        internal static bool Off;

        private static readonly Stopwatch build = new Stopwatch();
        private static TimeSpan jitAt;
        private static long jitCountAt;
        private static double waterMs, waterJitMs;
        private static int waterQuads;

        internal static void BuildStart()
        {
            build.Restart();
            jitAt = System.Runtime.JitInfo.GetCompilationTime(true);
            jitCountAt = System.Runtime.JitInfo.GetCompiledMethodCount(true);
        }

        internal static void BuildWater(int quads)
        {
            waterQuads = quads;
            waterMs = build.Elapsed.TotalMilliseconds;
            waterJitMs = (System.Runtime.JitInfo.GetCompilationTime(true) - jitAt).TotalMilliseconds;
            if (quads < 0) return;
            WaterQuads += quads;
            WaterStrips++;
            WaterMs += waterMs;
            if (waterMs > WaterMaxMs) WaterMaxMs = waterMs;
        }

        internal static void BuildEnd(CellRect rect)
        {
            double ms = build.Elapsed.TotalMilliseconds;
            if (ms <= 2.0) return;
            double jit = (System.Runtime.JitInfo.GetCompilationTime(true) - jitAt).TotalMilliseconds;
            string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
            Log.Message("[Endless Horizon] EH_ISORIM slow build " + rect + " ms=" + F(ms) + " waterMs=" + F(waterMs) + " waterJitMs=" + F(waterJitMs)
                + " waterQuads=" + waterQuads + " thingsMs=" + F(ms - waterMs) + " thingsJitMs=" + F(jit - waterJitMs)
                + " jitMethods=" + (System.Runtime.JitInfo.GetCompiledMethodCount(true) - jitCountAt) + " frame=" + Time.frameCount);
        }

        internal static int Drawn, Culled, MeshDraws, WaterDraws;

        private static readonly Stopwatch watch = new Stopwatch();
        private static int depth;
        private static int frames;
        private static double cpuMs, cpuFrame, cpuMax, frameMs, frameMax;
        private static float lastAt = -1f;
        private static int lastFrame = -1;

        internal static void Begin()
        {
            if (depth++ == 0) watch.Restart();
        }

        internal static void End()
        {
            if (--depth == 0)
            {
                watch.Stop();
                cpuFrame += watch.Elapsed.TotalMilliseconds;
            }
        }

        internal static void Frame(bool shown)
        {
            float now = Time.realtimeSinceStartup;
            if (lastFrame >= 0 && Time.frameCount == lastFrame + 1)
            {
                double ms = (now - lastAt) * 1000.0;
                frames++;
                frameMs += ms;
                if (ms > frameMax) frameMax = ms;
                cpuMs += cpuFrame;
                if (cpuFrame > cpuMax) cpuMax = cpuFrame;
            }
            cpuFrame = 0;
            lastAt = now;
            lastFrame = Time.frameCount;
        }

        [DebugAction("Endless Horizon", "IsoRim: outside 3D report (and reset)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Report()
        {
            string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
            int n = Mathf.Max(frames, 1);
            Log.Message("[Endless Horizon] EH_ISORIM outside " + (Off ? "off" : "on") + " frames=" + frames
                + " frameAvg=" + F(frameMs / n) + "ms frameMax=" + F(frameMax) + "ms cpuAvg=" + F(cpuMs / n) + "ms cpuMax=" + F(cpuMax)
                + "ms stripsPerFrame=" + F(Drawn / (double)n) + " culledPerFrame=" + F(Culled / (double)n) + " stripDrawsPerFrame=" + F(MeshDraws / (double)n)
                + " waterDrawsPerFrame=" + F(WaterDraws / (double)n) + " waterQuadsBuilt=" + WaterQuads
                + " waterStrips=" + WaterStrips + " waterBuildMs=" + F(WaterMs) + " waterBuildMaxMs=" + F(WaterMaxMs)
                + " modelsPerFrame=" + F(IsoRimModels.DevInstances / (double)n) + " instancedDrawsPerFrame=" + F(IsoRimModels.DevDraws / (double)n));
            frames = 0;
            cpuMs = cpuMax = frameMs = frameMax = 0;
            Drawn = Culled = MeshDraws = WaterDraws = IsoRimModels.DevInstances = IsoRimModels.DevDraws = 0;
        }

        [DebugAction("Endless Horizon", "IsoRim: outside 3D memory", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Memory()
        {
            Map map = Find.CurrentMap;
            var mesh = new long[3];
            var lists = new long[3];
            var verts = new long[3];
            long models = 0, modelCount = 0;
            int strips = 0, readable = 0, meshes = 0;
            Layers.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (System.WeakReference<SectionLayer_IsoRimOutside> w in Layers)
            {
                if (!w.TryGetTarget(out SectionLayer_IsoRimOutside layer) || !layer.DevStrip || layer.DevMap != map) continue;
                strips++;
                foreach (LayerSubMesh sm in layer.subMeshes)
                {
                    int kind = IsoRimWater.Is(sm.material) ? 0 : IsoRimLook.IsCard(sm.material) ? 1 : 2;
                    lists[kind] += sm.verts.Capacity * 12L + sm.normals.Capacity * 12L + sm.uvs.Capacity * 12L
                        + sm.colors.Capacity * 4L + sm.tris.Capacity * 4L;
                    if (sm.mesh == null) continue;
                    meshes++;
                    if (sm.mesh.isReadable) readable++;
                    long stride = 12 + (sm.normals.Count > 0 ? 12 : 0) + (sm.uvs.Count > 0 ? 12 : 0) + (sm.colors.Count > 0 ? 4 : 0);
                    long indices = 0;
                    for (int s = 0; s < sm.mesh.subMeshCount; s++) indices += sm.mesh.GetIndexCount(s);
                    mesh[kind] += sm.mesh.vertexCount * stride + indices * (sm.mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4);
                    verts[kind] += sm.mesh.vertexCount;
                }
                IsoRimModels.Strip strip = layer.DevModels;
                if (strip != null)
                {
                    models += strip.Place.Capacity * 64L + strip.Group.Capacity * 4L;
                    modelCount += strip.Place.Count;
                }
            }
            string M(long b) => (b / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture);
            Log.Message("[Endless Horizon] EH_ISORIM memory strips=" + strips + " meshes=" + meshes + " readable=" + readable
                + " waterVerts=" + verts[0] + " waterMeshMB=" + M(mesh[0]) + " waterListsMB=" + M(lists[0])
                + " cardVerts=" + verts[1] + " cardMeshMB=" + M(mesh[1]) + " cardListsMB=" + M(lists[1])
                + " rockVerts=" + verts[2] + " rockMeshMB=" + M(mesh[2]) + " rockListsMB=" + M(lists[2])
                + " models=" + modelCount + " modelMB=" + M(models)
                + " totalMB=" + M(mesh[0] + mesh[1] + mesh[2] + lists[0] + lists[1] + lists[2] + models)
                + " totalWithReadableCopyMB=" + M(2 * (mesh[0] + mesh[1] + mesh[2]) + lists[0] + lists[1] + lists[2] + models));
        }

        [DebugAction("Endless Horizon", "IsoRim: outside 3D hidden (A/B toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Toggle()
        {
            Off = !Off;
            Log.Message("[Endless Horizon] EH_ISORIM outside hidden=" + Off);
        }
    }
}
#endif
