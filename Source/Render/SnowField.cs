using System;
using System.Collections.Generic;
using System.Diagnostics;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal sealed class SnowField : IDisposable
    {
        internal sealed class Values
        {
            internal CellRect Area;
            internal Color32[] Texels;
            internal bool Any;
        }

        private static readonly IntVec3[] Around = GenAdj.AdjacentCellsAndInsideForUV;

        private readonly CellRect area;
        private readonly CellRect bounds;
        private readonly Color32[] pixels;
        private readonly Texture2D tex;
        private readonly Material mat;
        private readonly List<bool> shown = new List<bool>(), pending = new List<bool>();
        private readonly List<Mesh> quads = new List<Mesh>();
        private bool dirty;
        private float dirtySince;
        private int boundFrame = -1;
        private Texture boundMain, boundPolluted, boundMacro, boundAlphaAdd;
        private Color boundColour;

        internal int Uploads { get; private set; }
        internal double UploadMs { get; private set; }
        internal bool Dirty => dirty;

        internal float DirtySeconds => dirty ? Time.realtimeSinceStartup - dirtySince : 0f;

        internal static SnowField TryMake(HorizonDomain domain)
        {
#if EH_DEV
            if (HorizonDebug.SnowCpu) return null;
#endif
            Shader shader = HorizonAssets.SnowShader;
            return shader == null ? null : new SnowField(domain, shader);
        }

        private SnowField(HorizonDomain domain, Shader shader)
        {
            bounds = domain.Bounds;
            area = bounds.ExpandedBy(1);
            pixels = new Color32[area.Area];
            tex = new Texture2D(area.Width, area.Height, TextureFormat.RGBA32, false, true)
            {
                name = "EndlessHorizon_SnowCells",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            mat = new Material(shader) { name = "EndlessHorizon_Snow", renderQueue = MatBases.Snow.renderQueue };
            mat.SetTexture("_CellTex", tex);
            mat.SetVector("_CellRect", new Vector4(area.minX, area.minZ, area.Width, area.Height));
        }

        internal Values Compute(HorizonSurface surface, CellRect rect)
        {
            CellRect r = rect.ExpandedBy(1).ClipInsideRect(area);
            var v = new Values { Area = r, Texels = new Color32[Math.Max(0, r.Area)] };
            if (r.Area <= 0) return v;
            var depth = new float[r.Area];
            var drawn = new bool[r.Area];
            int k = 0;
            for (int z = r.minZ; z <= r.maxZ; z++)
            {
                for (int x = r.minX; x <= r.maxX; x++, k++)
                {
                    var c = new IntVec3(x, 0, z);
                    float snow = surface.Snow(x, z);
                    depth[k] = snow;
                    drawn[k] = surface.Domain.Drawn(c);
                    v.Texels[k] = new Color32(ToByte(snow), surface.Polluted(c) ? (byte)255 : (byte)0, drawn[k] ? (byte)255 : (byte)0, 255);
                }
            }
            CellRect inner = rect.ClipInsideRect(r.ContractedBy(1));
            for (int z = inner.minZ; z <= inner.maxZ && !v.Any; z++)
            {
                for (int x = inner.minX; x <= inner.maxX && !v.Any; x++)
                {
                    if (!drawn[(z - r.minZ) * r.Width + (x - r.minX)]) continue;
                    for (int l = 0; l < 9 && !v.Any; l++)
                    {
                        List<int> weights = SectionLayer_Snow.vertexWeights[l];
                        float sum = 0f;
                        for (int m = 0; m < weights.Count; m++)
                        {
                            IntVec3 o = Around[weights[m]];
                            sum += depth[(z + o.z - r.minZ) * r.Width + (x + o.x - r.minX)];
                        }
                        if (sum / weights.Count > 0.01f) v.Any = true;
                    }
                }
            }
            return v;
        }

        internal void Write(int index, Values v)
        {
            while (pending.Count <= index)
            {
                pending.Add(false);
                shown.Add(false);
            }
            pending[index] = v.Any;
            CellRect r = v.Area;
            for (int z = r.minZ; z <= r.maxZ; z++)
                Array.Copy(v.Texels, (z - r.minZ) * r.Width, pixels, (z - area.minZ) * area.Width + (r.minX - area.minX), r.Width);
            if (!dirty) dirtySince = Time.realtimeSinceStartup;
            dirty = true;
        }

        internal void Upload()
        {
            if (!dirty) return;
            long started = Stopwatch.GetTimestamp();
            tex.SetPixels32(pixels);
            tex.Apply(false);
            for (int i = 0; i < pending.Count; i++) shown[i] = pending[i];
            dirty = false;
            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            Uploads++;
            UploadMs += ms;
            HorizonPerf.Record("snow texture upload", ms);
        }

        internal int Draw(int index, CellRect rect)
        {
            if (index >= shown.Count || !shown[index]) return 0;
            while (quads.Count <= index) quads.Add(null);
            Mesh quad = quads[index] ??= Quad(rect.ClipInsideRect(bounds));
            Bind();
            Graphics.DrawMesh(quad, DrawFrame.Matrix, mat, 0);
            return 1;
        }

        internal int DrawParts(int index, List<CellRect> parts)
        {
            if (index >= shown.Count || !shown[index]) return 0;
            Bind();
            int calls = 0;
            foreach (CellRect part in parts)
            {
                if (!partQuads.TryGetValue(part, out Mesh quad)) partQuads[part] = quad = Quad(part.ClipInsideRect(bounds));
                Graphics.DrawMesh(quad, DrawFrame.Matrix, mat, 0);
                calls++;
            }
            return calls;
        }

        private readonly Dictionary<CellRect, Mesh> partQuads = new Dictionary<CellRect, Mesh>();

        private void Bind()
        {
            if (boundFrame == Time.frameCount) return;
            boundFrame = Time.frameCount;
            Material snow = MatBases.Snow;
            Bind("_MainTex", ref boundMain, snow.GetTexture("_MainTex"));
            Bind("_PollutedTex", ref boundPolluted, snow.GetTexture(ShaderPropertyIDs.PollutedTex));
            Bind("_MacroTex", ref boundMacro, snow.GetTexture("_MacroTex"));
            Bind("_AlphaAddTex", ref boundAlphaAdd, snow.GetTexture("_AlphaAddTex"));
            Color colour = snow.color;
            if (colour != boundColour)
            {
                boundColour = colour;
                mat.SetColor("_Color", colour);
            }
        }

        private void Bind(string name, ref Texture bound, Texture texture)
        {
            texture ??= BaseContent.WhiteTex;
            if (texture == bound) return;
            bound = texture;
            mat.SetTexture(name, texture);
        }

        private static Mesh Quad(CellRect r)
        {
            float y = AltitudeLayer.Terrain.AltitudeFor();
            var mesh = new Mesh { name = "EndlessHorizon_SnowQuad" };
            mesh.SetVertices(new List<Vector3>
            {
                new Vector3(r.minX, y, r.minZ),
                new Vector3(r.minX, y, r.maxZ + 1),
                new Vector3(r.maxX + 1, y, r.maxZ + 1),
                new Vector3(r.maxX + 1, y, r.minZ),
            });
            mesh.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) });
            mesh.SetNormals(new List<Vector3> { Vector3.up, Vector3.up, Vector3.up, Vector3.up });
            mesh.SetTriangles(new List<int> { 0, 1, 2, 0, 2, 3 }, 0);
            mesh.bounds = r.ExpandedBy(1).ToBounds();
            return mesh;
        }

        private static byte ToByte(float value) => (byte)Mathf.Clamp(Mathf.RoundToInt(value * 255f), 0, 255);

        public void Dispose()
        {
            foreach (Mesh quad in quads)
                if (quad != null) UnityEngine.Object.Destroy(quad);
            quads.Clear();
            foreach (Mesh quad in partQuads.Values) UnityEngine.Object.Destroy(quad);
            partQuads.Clear();
            UnityEngine.Object.Destroy(mat);
            UnityEngine.Object.Destroy(tex);
        }

        internal static float Interpolate(float centre, float x, float z, float diagonal, float s, float t)
        {
            float edgeX = (centre + x) * 0.5f;
            float edgeZ = (centre + z) * 0.5f;
            float corner = (centre + x + z + diagonal) * 0.25f;
            return s + t <= 1f
                ? centre + (edgeX - centre) * s + (edgeZ - centre) * t
                : corner + (edgeZ - corner) * (1f - s) + (edgeX - corner) * (1f - t);
        }
    }
}
