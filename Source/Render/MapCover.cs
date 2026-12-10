using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class MapCover
    {
        private sealed class Request
        {
            internal HorizonDomain Domain;
            internal int ShiftZ, Frame;
            internal readonly Dictionary<int, List<IntVec2>> Covered = new Dictionary<int, List<IntVec2>>();
            internal HorizonDomain CoveredFor;
        }

        private sealed class Trim
        {
            internal Map Map;
            internal HorizonDomain Domain;
            internal int ShiftZ;
            internal Mesh Source, Copy;
            internal bool None;
        }

        private static readonly ConditionalWeakTable<Map, Request> requests = new ConditionalWeakTable<Map, Request>();
        private static readonly Dictionary<LayerSubMesh, Trim> trims = new Dictionary<LayerSubMesh, Trim>();
        private static readonly List<(LayerSubMesh sub, Mesh mesh)> swapped = new List<(LayerSubMesh, Mesh)>();
        private static readonly List<Vector3> verts = new List<Vector3>();
        private static readonly List<int> kept = new List<int>();
        private static Mesh empty;

        private static Mesh Empty => empty ??= new Mesh { name = "EH cover: nothing" };
        private static int lastRequestFrame = -10;

        private static readonly AccessTools.FieldRef<MapDrawer, Section[,]> drawerSections = AccessTools.FieldRefAccess<MapDrawer, Section[,]>("sections");
        private static readonly AccessTools.FieldRef<MapDrawer, Map> drawerMap = AccessTools.FieldRefAccess<MapDrawer, Map>("map");
        private static readonly AccessTools.FieldRef<Section, List<SectionLayer>> sectionLayers = AccessTools.FieldRefAccess<Section, List<SectionLayer>>("layers");
        private static readonly AccessTools.FieldRef<Section, bool> anyLayerDirty = AccessTools.FieldRefAccess<Section, bool>("anyLayerDirty");
        private static readonly Action<Section> regenerateDirty = AccessTools.MethodDelegate<Action<Section>>(AccessTools.Method(typeof(Section), "RegenerateDirtyLayers"));

        internal static int SectionsLastFrame { get; private set; }

        internal static void Ask(Map map, HorizonDomain domain, int shiftZ)
        {
            Request r = requests.GetValue(map, _ => new Request());
            r.Domain = domain;
            r.ShiftZ = shiftZ;
            r.Frame = Time.frameCount;
            lastRequestFrame = r.Frame;
        }

        internal static void Apply(MapDrawer drawer)
        {
            swapped.Clear();
            SectionsLastFrame = 0;
            int frame = Time.frameCount;
            if (frame - lastRequestFrame > 1) return;
            Map map = drawerMap(drawer);
            if (map == null || !requests.TryGetValue(map, out Request r) || frame - r.Frame > 1 || r.Domain == null) return;
            Section[,] sections = drawerSections(drawer);
            if (sections == null) return;
            CellRect view = Find.CameraDriver.CurrentViewRect.ExpandedBy(1);
            foreach (IntVec2 at in CoveredSections(r, sections))
            {
                Section section = sections[at.x, at.z];
                if (section == null || !section.Bounds.Overlaps(view)) continue;
                if (anyLayerDirty(section)) regenerateDirty(section);
                List<SectionLayer> layers = sectionLayers(section);
                if (layers == null) continue;
                bool none = NothingPlayable(r, section);
                foreach (SectionLayer layer in layers)
                {
                    foreach (LayerSubMesh sub in layer.subMeshes)
                    {
                        if (!sub.finalized || sub.mesh == null) continue;
                        Mesh copy = none ? Empty : Trimmed(map, r, sub);
                        if (copy == null) continue;
                        swapped.Add((sub, sub.mesh));
                        sub.mesh = copy;
                    }
                }
                SectionsLastFrame++;
            }
        }

        internal static void Restore()
        {
            for (int i = 0; i < swapped.Count; i++) swapped[i].sub.mesh = swapped[i].mesh;
            swapped.Clear();
        }

        internal static void Forget(LayerSubMesh sub)
        {
            if (trims.Count == 0 || !trims.TryGetValue(sub, out Trim t)) return;
            if (t.Copy != null) UnityEngine.Object.Destroy(t.Copy);
            trims.Remove(sub);
        }

        internal static void Forget(Map map)
        {
            requests.Remove(map);
            if (trims.Count == 0) return;
            foreach (KeyValuePair<LayerSubMesh, Trim> pair in trims)
                if (pair.Value.Map == map) leaving.Add(pair.Key);
            for (int i = 0; i < leaving.Count; i++) Forget(leaving[i]);
            leaving.Clear();
        }

        private static readonly List<LayerSubMesh> leaving = new List<LayerSubMesh>();

        private static List<IntVec2> CoveredSections(Request r, Section[,] sections)
        {
            if (r.CoveredFor != r.Domain)
            {
                r.Covered.Clear();
                r.CoveredFor = r.Domain;
            }
            if (r.Covered.TryGetValue(r.ShiftZ, out List<IntVec2> found)) return found;
            found = new List<IntVec2>();
            HorizonDomain d = r.Domain;
            for (int sx = 0; sx < sections.GetLength(0); sx++)
            {
                for (int sz = 0; sz < sections.GetLength(1); sz++)
                {
                    Section section = sections[sx, sz];
                    if (section == null) continue;
                    foreach (IntVec3 c in section.CellRect)
                    {
                        if (!d.Drawn(c.x, c.z - r.ShiftZ)) continue;
                        found.Add(new IntVec2(sx, sz));
                        break;
                    }
                }
            }
            r.Covered[r.ShiftZ] = found;
            return found;
        }

        private sealed class Reach
        {
            internal CellRect Bounds;
            internal HorizonDomain Domain;
            internal int ShiftZ;
            internal bool None;
        }

        private static readonly ConditionalWeakTable<Section, Reach> reaches = new ConditionalWeakTable<Section, Reach>();

        private static bool NothingPlayable(Request r, Section section)
        {
            CellRect bounds = section.Bounds;
            Reach reach = reaches.GetValue(section, _ => new Reach { Domain = null });
            if (reach.Domain == r.Domain && reach.ShiftZ == r.ShiftZ && reach.Bounds == bounds) return reach.None;
            reach.Domain = r.Domain;
            reach.ShiftZ = r.ShiftZ;
            reach.Bounds = bounds;
            reach.None = true;
            foreach (IntVec3 c in bounds)
            {
                if (!r.Domain.Inside(c.x, c.z - r.ShiftZ)) continue;
                reach.None = false;
                break;
            }
            return reach.None;
        }

        private static Mesh Trimmed(Map map, Request r, LayerSubMesh sub)
        {
            if (trims.TryGetValue(sub, out Trim t))
            {
                if (t.Source == sub.mesh && t.Domain == r.Domain && t.ShiftZ == r.ShiftZ) return t.None ? Empty : t.Copy;
                if (t.Copy != null) UnityEngine.Object.Destroy(t.Copy);
            }
            t = new Trim { Map = map, Domain = r.Domain, ShiftZ = r.ShiftZ, Source = sub.mesh };
            trims[sub] = t;
            Mesh mesh = sub.mesh;
            if (mesh.vertexCount == 0 || mesh.GetIndexCount(0) == 0) return null;
            mesh.GetVertices(verts);
            int[] tris = mesh.GetIndices(0);
            HorizonDomain d = r.Domain;
            bool In(Vector3 p)
            {
                float fx = Mathf.Floor(p.x), fz = Mathf.Floor(p.z);
                return p.x != fx && p.z != fz && d.Inside((int)fx, (int)fz - r.ShiftZ);
            }
            kept.Clear();
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                Vector3 a = verts[tris[i]], b = verts[tris[i + 1]], c = verts[tris[i + 2]];
                Vector3 mid = (a + b + c) / 3f;
                if (!In(a) && !In(b) && !In(c) && !d.Inside(Mathf.FloorToInt(mid.x), Mathf.FloorToInt(mid.z) - r.ShiftZ)) continue;
                kept.Add(tris[i]);
                kept.Add(tris[i + 1]);
                kept.Add(tris[i + 2]);
            }
            verts.Clear();
            if (kept.Count == tris.Length)
            {
                kept.Clear();
                return null;
            }
            if (kept.Count == 0)
            {
                t.None = true;
                return Empty;
            }
            Mesh copy = CopyOf(mesh);
            copy.SetTriangles(kept, 0, true);
            kept.Clear();
            t.Copy = copy;
            return copy;
        }

        private static readonly List<Vector3> vectors = new List<Vector3>();
        private static readonly List<Vector4> quads = new List<Vector4>();
        private static readonly List<Color32> colors = new List<Color32>();

        private static Mesh CopyOf(Mesh mesh)
        {
            int count = mesh.vertexCount;
            var copy = new Mesh { name = "EH cover: " + mesh.name };
            mesh.GetVertices(vectors);
            copy.SetVertices(vectors);
            mesh.GetNormals(vectors);
            if (vectors.Count == count) copy.SetNormals(vectors);
            mesh.GetTangents(quads);
            if (quads.Count == count) copy.SetTangents(quads);
            mesh.GetColors(colors);
            if (colors.Count == count) copy.SetColors(colors);
            for (int channel = 0; channel < 4; channel++)
            {
                mesh.GetUVs(channel, quads);
                if (quads.Count == count) copy.SetUVs(channel, quads);
            }
            vectors.Clear();
            quads.Clear();
            colors.Clear();
            return copy;
        }
    }
}
