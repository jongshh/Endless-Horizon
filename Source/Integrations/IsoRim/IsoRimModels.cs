using System;
using System.Collections.Generic;
using IsoRim;
using UnityEngine;
using UnityEngine.Rendering;

namespace EndlessHorizon
{
    internal static class IsoRimModels
    {
        private const int Batch = 1023;

        private sealed class Group
        {
            internal ModelHandle Model;
            internal Color Tint;
            internal string Swatch;
            internal Matrix4x4[] Queued = new Matrix4x4[64];
            internal int Count;
        }

        internal sealed class Strip
        {
            internal readonly List<int> Group = new List<int>();
            internal readonly List<Matrix4x4> Place = new List<Matrix4x4>();
        }

        private static readonly List<Group> groups = new List<Group>();
        private static readonly Dictionary<(ModelHandle, Color, string), int> index = new Dictionary<(ModelHandle, Color, string), int>();
        private static readonly List<FigureMeshPart> parts = new List<FigureMeshPart>();
        private static readonly Matrix4x4[] batch = new Matrix4x4[Batch];

#if EH_DEV
        internal static int DevInstances, DevDraws;
#endif

        internal static int GroupOf(ModelHandle model, Color tint, string swatch)
        {
            var key = (model, tint, swatch ?? "");
            if (index.TryGetValue(key, out int g)) return g;
            groups.Add(new Group { Model = model, Tint = tint, Swatch = swatch });
            g = groups.Count - 1;
            index[key] = g;
            return g;
        }

        internal static void Queue(Strip strip, Vector3 shift)
        {
            List<int> group = strip.Group;
            List<Matrix4x4> place = strip.Place;
            for (int i = 0; i < group.Count; i++)
            {
                Group g = groups[group[i]];
                if (g.Count == g.Queued.Length) Array.Resize(ref g.Queued, g.Count * 2);
                Matrix4x4 m = place[i];
                m.m03 += shift.x;
                m.m23 += shift.z;
                g.Queued[g.Count++] = m;
            }
        }

        internal static void Clear(Verse.Map map, Verse.CellRect view)
        {
            for (int i = 0; i < groups.Count; i++) groups[i].Count = 0;
        }

        internal static void Flush(Verse.Map map, Verse.CellRect view)
        {
#if EH_DEV
            IsoRimDev.Begin();
#endif
            for (int i = 0; i < groups.Count; i++)
            {
                Group g = groups[i];
                if (g.Count == 0) continue;
                Compat_IsoRim.Parts(g.Model, g.Tint, g.Swatch, parts);
                for (int p = 0; p < parts.Count; p++)
                {
                    FigureMeshPart part = parts[p];
                    if (part.Outline || part.Mesh == null || part.Material == null) continue;
                    Material mat = IsoRimLook.Model(part.Material);
                    for (int start = 0; start < g.Count; start += Batch)
                    {
                        int n = Math.Min(Batch, g.Count - start);
                        Array.Copy(g.Queued, start, batch, 0, n);
                        Graphics.DrawMeshInstanced(part.Mesh, 0, mat, batch, n, null, ShadowCastingMode.Off, false, 0);
#if EH_DEV
                        DevDraws++;
#endif
                    }
                }
#if EH_DEV
                DevInstances += g.Count;
#endif
                g.Count = 0;
            }
            IsoRimLook.Sweep();
#if EH_DEV
            IsoRimDev.End();
#endif
        }
    }
}
