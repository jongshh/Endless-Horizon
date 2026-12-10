using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal sealed class BorderLine : IDisposable
    {
        internal const float Width = 0.2f;
        private static Material material;
        private static Color materialColor;
        private static bool materialFlat;

        private static Material MaterialFor(Color color)
        {
            bool flat = false;
#if EH_DEV
            flat = HorizonDebug.FlatBorderLine;
#endif
            if (material == null || flat != materialFlat || color.r != materialColor.r || color.g != materialColor.g
                || color.b != materialColor.b || color.a != materialColor.a)
            {
                material = flat ? MaterialPool.MatFrom(BaseContent.WhiteTex, ShaderDatabase.MetaOverlay, color)
                                : MaterialPool.MatFrom(GenDraw.LineTexPath, ShaderDatabase.MetaOverlay, color);
                materialColor = color;
                materialFlat = flat;
            }
            return material;
        }

        private readonly List<(CellRect rect, Mesh mesh)> pieces = new List<(CellRect, Mesh)>();

        internal int Pieces => pieces.Count;

        internal BorderLine(HorizonDomain domain)
        {
            float y = AltitudeLayer.MetaOverlays.AltitudeFor();
            var byPiece = new Dictionary<(int x, int z), List<Vector3>>();
            var uvByPiece = new Dictionary<(int x, int z), List<Vector2>>();
            List<Run> runs = Runs(domain);
            List<Quad> quads = Quads(runs);
            for (int i = 0; i < runs.Count; i++)
            {
                Run run = runs[i];
                Quad q = quads[i];
                var a = new Vector3(q.MinX, y, q.MinZ);
                var b = new Vector3(q.MinX, y, q.MaxZ);
                var c = new Vector3(q.MaxX, y, q.MaxZ);
                var d = new Vector3(q.MaxX, y, q.MinZ);
                (int x, int z) key = run.Horizontal ? (FloorTo(run.From, Section.Size), FloorTo(run.Line, Section.Size))
                                                     : (FloorTo(run.Line, Section.Size), FloorTo(run.From, Section.Size));
                if (!byPiece.TryGetValue(key, out List<Vector3> verts))
                {
                    byPiece[key] = verts = new List<Vector3>();
                    uvByPiece[key] = new List<Vector2>();
                }
                verts.Add(a);
                verts.Add(b);
                verts.Add(c);
                verts.Add(d);
                List<Vector2> uv = uvByPiece[key];
                if (run.Horizontal)
                {
                    uv.Add(new Vector2(0f, 0f)); uv.Add(new Vector2(1f, 0f)); uv.Add(new Vector2(1f, 1f)); uv.Add(new Vector2(0f, 1f));
                }
                else
                {
                    uv.Add(new Vector2(0f, 0f)); uv.Add(new Vector2(0f, 1f)); uv.Add(new Vector2(1f, 1f)); uv.Add(new Vector2(1f, 0f));
                }
            }
            foreach (KeyValuePair<(int x, int z), List<Vector3>> piece in byPiece)
            {
                List<Vector3> verts = piece.Value;
                var tris = new List<int>(verts.Count / 4 * 6);
                var colors = new List<Color32>(verts.Count);
                for (int i = 0; i < verts.Count; i += 4)
                {
                    tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
                    tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
                }
                for (int i = 0; i < verts.Count; i++) colors.Add(new Color32(255, 255, 255, 255));
                var mesh = new Mesh { name = "EndlessHorizon_Border" };
                mesh.SetVertices(verts);
                mesh.SetUVs(0, uvByPiece[piece.Key]);
                mesh.SetColors(colors);
                mesh.SetTriangles(tris, 0);
                var rect = new CellRect(piece.Key.x, piece.Key.z, Section.Size, Section.Size).ExpandedBy(1);
                mesh.bounds = rect.ToBounds();
                pieces.Add((rect, mesh));
            }
        }

        internal int Draw(CellRect view, Color color)
        {
            int calls = 0;
            Material mat = null;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (!pieces[i].rect.Overlaps(view)) continue;
                Graphics.DrawMesh(pieces[i].mesh, DrawFrame.Matrix, mat ??= MaterialFor(color), 0);
                calls++;
            }
            return calls;
        }

        public void Dispose()
        {
            foreach ((CellRect _, Mesh mesh) in pieces) UnityEngine.Object.Destroy(mesh);
            pieces.Clear();
        }

        internal readonly struct Run
        {
            internal readonly bool Horizontal;
            internal readonly int Line;
            internal readonly int From, To;

            internal Run(bool horizontal, int line, int from, int to)
            {
                Horizontal = horizontal;
                Line = line;
                From = from;
                To = to;
            }
        }

        internal readonly struct Quad
        {
            internal readonly float MinX, MinZ, MaxX, MaxZ;

            internal Quad(float minX, float minZ, float maxX, float maxZ)
            {
                MinX = minX;
                MinZ = minZ;
                MaxX = maxX;
                MaxZ = maxZ;
            }
        }

        internal static List<Quad> Quads(List<Run> runs)
        {
            var starts = new HashSet<(bool, int, int)>();
            var ends = new HashSet<(bool, int, int)>();
            foreach (Run run in runs)
            {
                starts.Add((run.Horizontal, run.Line, run.From));
                ends.Add((run.Horizontal, run.Line, run.To));
            }
            float h = Width / 2f;
            var quads = new List<Quad>(runs.Count);
            foreach (Run run in runs)
            {
                float turn = run.Horizontal ? h : -h;
                float from = ends.Contains((run.Horizontal, run.Line, run.From)) ? run.From : run.From - turn;
                float to = starts.Contains((run.Horizontal, run.Line, run.To)) ? run.To : run.To + turn;
                quads.Add(run.Horizontal ? new Quad(from, run.Line - h, to, run.Line + h)
                                         : new Quad(run.Line - h, from, run.Line + h, to));
            }
            return quads;
        }

        internal static List<Run> Runs(HorizonDomain domain)
        {
            var horizontal = new SortedSet<(int line, int at)>();
            var vertical = new SortedSet<(int line, int at)>();
            foreach (int index in domain.Boundary)
            {
                int x = index % domain.W, z = index / domain.W;
                if (!domain.Inside(x, z - 1)) horizontal.Add((z, x));
                if (!domain.Inside(x, z + 1)) horizontal.Add((z + 1, x));
                if (!domain.Inside(x - 1, z)) vertical.Add((x, z));
                if (!domain.Inside(x + 1, z)) vertical.Add((x + 1, z));
            }
            var runs = new List<Run>();
            Join(horizontal, true, runs);
            Join(vertical, false, runs);
            return runs;
        }

        private static void Join(SortedSet<(int line, int at)> sides, bool horizontal, List<Run> runs)
        {
            bool open = false;
            int line = 0, from = 0, to = 0;
            foreach ((int l, int at) in sides)
            {
                bool continues = open && l == line && at == to && FloorTo(at, Section.Size) == FloorTo(from, Section.Size);
                if (!continues)
                {
                    if (open) runs.Add(new Run(horizontal, line, from, to));
                    open = true;
                    line = l;
                    from = at;
                }
                to = at + 1;
            }
            if (open) runs.Add(new Run(horizontal, line, from, to));
        }

        private static int FloorTo(int value, int step) => (int)Math.Floor(value / (double)step) * step;
    }
}
