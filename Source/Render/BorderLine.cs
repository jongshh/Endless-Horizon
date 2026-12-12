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
                (int x, int z) key = run.Horizontal ? (FloorTo(run.From, Section.Size), FloorTo(run.Line, Section.Size))
                                                     : (FloorTo(run.Line, Section.Size), FloorTo(run.From, Section.Size));
                if (!byPiece.TryGetValue(key, out List<Vector3> verts))
                {
                    byPiece[key] = verts = new List<Vector3>();
                    uvByPiece[key] = new List<Vector2>();
                }
                List<Vector2> uv = uvByPiece[key];
                Vector2[] corners = { q.A, q.B, q.C, q.D };
                float first = float.MaxValue, last = float.MinValue;
                foreach (Vector2 corner in corners)
                {
                    float along = run.Horizontal ? corner.x : corner.y;
                    first = Math.Min(first, along);
                    last = Math.Max(last, along);
                }
                foreach (Vector2 corner in corners)
                {
                    verts.Add(new Vector3(corner.x, y, corner.y));
                    uv.Add(new Vector2(U(run, corner.x, corner.y), ((run.Horizontal ? corner.x : corner.y) - first) / (last - first)));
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
            internal readonly bool OutsideHigh;

            internal Run(bool horizontal, int line, int from, int to, bool outsideHigh)
            {
                Horizontal = horizontal;
                Line = line;
                From = from;
                To = to;
                OutsideHigh = outsideHigh;
            }
        }

        internal readonly struct Quad
        {
            internal readonly Vector2 A, B, C, D;

            internal Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
            {
                A = a;
                B = b;
                C = c;
                D = d;
            }
        }

        internal static List<Quad> Quads(List<Run> runs)
        {
            var horizontalEnds = new Dictionary<(int x, int z), int>();
            var verticalEnds = new Dictionary<(int x, int z), int>();
            foreach (Run run in runs)
            {
                Dictionary<(int x, int z), int> ends = run.Horizontal ? horizontalEnds : verticalEnds;
                Mark(ends, Point(run, run.From), 1);
                Mark(ends, Point(run, run.To), 2);
            }
            float h = Width / 2f;
            var quads = new List<Quad>(runs.Count);
            foreach (Run run in runs)
            {
                (float fromLow, float fromHigh) = End(run, run.From, 1);
                (float toLow, float toHigh) = End(run, run.To, -1);
                float low = run.Line - h, high = run.Line + h;
                quads.Add(run.Horizontal
                    ? new Quad(new Vector2(fromLow, low), new Vector2(fromHigh, high), new Vector2(toHigh, high), new Vector2(toLow, low))
                    : new Quad(new Vector2(low, fromLow), new Vector2(low, toLow), new Vector2(high, toHigh), new Vector2(high, fromHigh)));
            }
            return quads;

            (float low, float high) End(Run run, int at, int into)
            {
                (int x, int z) p = Point(run, at);
                Dictionary<(int x, int z), int> same = run.Horizontal ? horizontalEnds : verticalEnds;
                Dictionary<(int x, int z), int> other = run.Horizontal ? verticalEnds : horizontalEnds;
                other.TryGetValue(p, out int arm);
                if (same[p] == 3 || (arm != 1 && arm != 2)) return (at, at);
                float inner = at + into * h, outer = at - into * h;
                return arm == 1 ? (outer, inner) : (inner, outer);
            }
        }

        internal static float U(Run run, float x, float z)
        {
            float t = ((run.Horizontal ? z : x) - (run.Line - Width / 2f)) / Width;
            return run.OutsideHigh ? 1f - t : t;
        }

        private static (int x, int z) Point(Run run, int at) => run.Horizontal ? (at, run.Line) : (run.Line, at);

        private static void Mark(Dictionary<(int x, int z), int> ends, (int x, int z) p, int end) =>
            ends[p] = ends.TryGetValue(p, out int had) ? had | end : end;

        internal static List<Run> Runs(HorizonDomain domain)
        {
            var horizontal = new SortedSet<(int line, int at, bool high)>();
            var vertical = new SortedSet<(int line, int at, bool high)>();
            foreach (int index in domain.Boundary)
            {
                int x = index % domain.W, z = index / domain.W;
                if (!domain.Inside(x, z - 1)) horizontal.Add((z, x, false));
                if (!domain.Inside(x, z + 1)) horizontal.Add((z + 1, x, true));
                if (!domain.Inside(x - 1, z)) vertical.Add((x, z, false));
                if (!domain.Inside(x + 1, z)) vertical.Add((x + 1, z, true));
            }
            var runs = new List<Run>();
            Join(horizontal, true, runs);
            Join(vertical, false, runs);
            return runs;
        }

        private static void Join(SortedSet<(int line, int at, bool high)> sides, bool horizontal, List<Run> runs)
        {
            bool open = false, outsideHigh = false;
            int line = 0, from = 0, to = 0;
            foreach ((int l, int at, bool high) in sides)
            {
                bool continues = open && l == line && at == to && high == outsideHigh
                                 && FloorTo(at, Section.Size) == FloorTo(from, Section.Size);
                if (!continues)
                {
                    if (open) runs.Add(new Run(horizontal, line, from, to, outsideHigh));
                    open = true;
                    line = l;
                    from = at;
                    outsideHigh = high;
                }
                to = at + 1;
            }
            if (open) runs.Add(new Run(horizontal, line, from, to, outsideHigh));
        }

        private static int FloorTo(int value, int step) => (int)Math.Floor(value / (double)step) * step;
    }
}
