using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal sealed class PlayerRoad
    {
        internal const int MinWidth = 1, MaxWidth = 15;
        internal readonly List<Vector2> Points;
        internal readonly int Width;
        internal readonly string FloorName;

        internal PlayerRoad(IEnumerable<Vector2> points, int width, string floorName)
        {
            Points = new List<Vector2>(points);
            Width = Mathf.Clamp(width, MinWidth, MaxWidth);
            FloorName = floorName ?? "";
        }

        internal TerrainDef Floor => DefDatabase<TerrainDef>.GetNamedSilentFail(FloorName);

        internal float Half => Width * 0.5f;

        private const float Tension = 0.5f;

        internal List<Vector2> Path()
        {
            var path = new List<Vector2>();
            if (Points.Count == 0) return path;
            path.Add(Points[0]);
            for (int i = 0; i + 1 < Points.Count; i++)
            {
                Vector2 p0 = Points[Math.Max(i - 1, 0)], p1 = Points[i], p2 = Points[i + 1], p3 = Points[Math.Min(i + 2, Points.Count - 1)];
                Vector2 m1 = (p2 - p0) * (0.5f * Tension), m2 = (p3 - p1) * (0.5f * Tension);
                int samples = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(p1, p2) * 4f));
                for (int s = 1; s <= samples; s++)
                {
                    float t = s / (float)samples, t2 = t * t, t3 = t2 * t;
                    path.Add((2f * t3 - 3f * t2 + 1f) * p1 + (t3 - 2f * t2 + t) * m1 + (3f * t2 - 2f * t3) * p2 + (t3 - t2) * m2);
                }
            }
            return path;
        }

        internal Dictionary<IntVec3, float> Cells()
        {
            var cells = new Dictionary<IntVec3, float>();
            List<Vector2> path = Path();
            float half = Mathf.Max(Half, 0.5f);
            int reach = Mathf.CeilToInt(half) + 1;
            foreach (Vector2 p in path)
            {
                int cx = Mathf.FloorToInt(p.x), cz = Mathf.FloorToInt(p.y);
                for (int x = cx - reach; x <= cx + reach; x++)
                    for (int z = cz - reach; z <= cz + reach; z++)
                    {
                        float d = Vector2.Distance(new Vector2(x + 0.5f, z + 0.5f), p);
                        bool through = x == cx && z == cz;
                        if (d > half && !through) continue;
                        var c = new IntVec3(x, 0, z);
                        if (!cells.TryGetValue(c, out float was) || d < was) cells[c] = through ? Mathf.Min(d, half) : d;
                    }
            }
            return cells;
        }

        internal static string Write(IReadOnlyList<PlayerRoad> roads)
        {
            if (roads == null || roads.Count == 0) return "";
            var text = new System.Text.StringBuilder("1");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (PlayerRoad road in roads)
            {
                text.Append('|').Append(road.FloorName).Append(';').Append(road.Width.ToString(inv)).Append(';');
                for (int i = 0; i < road.Points.Count; i++)
                {
                    if (i > 0) text.Append(' ');
                    text.Append(road.Points[i].x.ToString("0.##", inv)).Append(',').Append(road.Points[i].y.ToString("0.##", inv));
                }
            }
            return text.ToString();
        }

        internal static List<PlayerRoad> Read(string text)
        {
            var roads = new List<PlayerRoad>();
            if (string.IsNullOrEmpty(text)) return roads;
            string[] parts = text.Split('|');
            if (parts[0] != "1") throw new FormatException("unknown outside road format '" + parts[0] + "'");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            for (int r = 1; r < parts.Length; r++)
            {
                string[] fields = parts[r].Split(';');
                if (fields.Length != 3 || fields[0].Length == 0) throw new FormatException("bad outside road '" + parts[r] + "'");
                int width = int.Parse(fields[1], System.Globalization.NumberStyles.Integer, inv);
                var points = new List<Vector2>();
                foreach (string point in fields[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] xz = point.Split(',');
                    if (xz.Length != 2) throw new FormatException("bad outside road point '" + point + "'");
                    float x = float.Parse(xz[0], System.Globalization.NumberStyles.Float, inv), z = float.Parse(xz[1], System.Globalization.NumberStyles.Float, inv);
                    if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(z) || float.IsInfinity(z) || Mathf.Abs(x) > 100000f || Mathf.Abs(z) > 100000f)
                        throw new FormatException("bad outside road point '" + point + "'");
                    points.Add(new Vector2(x, z));
                }
                if (points.Count < 2) throw new FormatException("an outside road needs two points: '" + parts[r] + "'");
                roads.Add(new PlayerRoad(points, width, fields[0]));
            }
            return roads;
        }
    }

    internal sealed partial class RoadExtension
    {
        internal IReadOnlyList<PlayerRoad> Player = Array.Empty<PlayerRoad>();

        internal int PlayerCells, PlayerBridgeCells, PlayerSkipped;

        private IEnumerable<bool> BuildPlayer(RoadSurface surface, Func<int, int, TerrainDef> terrain)
        {
            foreach (PlayerRoad road in Player)
            {
                TerrainDef floor = road.Floor;
                if (floor == null)
                {
                    PlayerSkipped++;
                    Notes.Add($"player road: floor '{road.FloorName}' is not loaded; not drawn");
                    continue;
                }
                int done = 0;
                foreach (KeyValuePair<IntVec3, float> cell in road.Cells())
                {
                    int x = cell.Key.x, z = cell.Key.z;
                    if (Inside(x, z) || !InGrid(x, z)) continue;
                    OpenSky.Add(cell.Key);
                    TerrainDef under = terrain(x, z);
                    if (under != null && under.IsWater)
                    {
                        surface.Set(x, z, TerrainDefOf.Bridge);
                        PlayerBridgeCells++;
                    }
                    else surface.Set(x, z, floor);
                    surface.Clear(x, z);
                    PlayerCells++;
                    if (++done % 256 == 0) yield return false;
                }
                yield return false;
            }
        }
    }
}
