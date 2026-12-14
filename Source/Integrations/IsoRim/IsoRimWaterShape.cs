using System;
using System.Runtime.CompilerServices;

namespace EndlessHorizon
{
    internal sealed class IsoRimWaterShape
    {
        internal const int Reach = 3;
        internal const int Margin = Reach + 1;
        internal const int Bands = 6;
        internal const float MaxIndex = Bands - 1.001f;

        internal const int Water = 1, Shore = 2, Playable = 4, Drawn = 8, Moving = 16;
        internal const int DepthShift = 5;

        private int x0, z0, w, h;
        private int[] cell = Array.Empty<int>();
        private int[] isoD = Array.Empty<int>(), isoP = Array.Empty<int>(), realD = Array.Empty<int>(), realP = Array.Empty<int>();

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void Measure(int minX, int minZ, int maxX, int maxZ, Func<int, int, int> cellAt)
        {
            x0 = minX - Margin;
            z0 = minZ - Margin;
            w = maxX - minX + 1 + 2 * Margin;
            h = maxZ - minZ + 1 + 2 * Margin;
            int n = w * h;
            if (cell.Length < n)
            {
                cell = new int[n];
                isoD = new int[n];
                isoP = new int[n];
                realD = new int[n];
                realP = new int[n];
            }
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                    cell[j * w + i] = cellAt(x0 + i, z0 + j);
            for (int z = minZ - 1; z <= maxZ + 1; z++)
            {
                for (int x = minX - 1; x <= maxX + 1; x++)
                {
                    int i = Index(x, z), k = cell[i];
                    bool water = (k & Water) != 0;
                    int depth = (k >> DepthShift) & 3;
                    ShoreDistance(x, z, out int all, out int playable);
                    if ((k & Playable) != 0)
                    {
                        isoD[i] = water ? playable : 0;
                        isoP[i] = water ? depth : 0;
                    }
                    else
                    {
                        isoD[i] = playable;
                        isoP[i] = 2;
                    }
                    realD[i] = water ? all : 0;
                    realP[i] = water ? depth : 0;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void ShoreDistance(int x, int z, out int all, out int playable)
        {
            all = Reach + 1;
            playable = Reach + 1;
            for (int dz = -Reach; dz <= Reach; dz++)
            {
                for (int dx = -Reach; dx <= Reach; dx++)
                {
                    int r = Math.Max(Math.Abs(dx), Math.Abs(dz));
                    if (r == 0 || r >= all && r >= playable) continue;
                    int k = cell[Index(x + dx, z + dz)];
                    if ((k & Shore) == 0) continue;
                    if (r < all) all = r;
                    if ((k & Playable) != 0 && r < playable) playable = r;
                }
            }
        }

        private int Index(int x, int z) => (z - z0) * w + (x - x0);

        internal int CellAt(int x, int z) => cell[Index(x, z)];

        internal float CornerIndex(int cx, int cz)
        {
            int a = Index(cx - 1, cz - 1), b = Index(cx, cz - 1), c = Index(cx - 1, cz), d = Index(cx, cz);
            bool iso = ((cell[a] | cell[b] | cell[c] | cell[d]) & Playable) != 0;
            int[] dist = iso ? isoD : realD, deep = iso ? isoP : realP;
            float mean = (dist[a] + dist[b] + dist[c] + dist[d]) * 0.25f;
            float dp = (deep[a] + deep[b] + deep[c] + deep[d]) * 0.25f;
            float index = mean * 0.85f + dp;
            return index < 0f ? 0f : index > MaxIndex ? MaxIndex : index;
        }

        internal bool Rounds(int x, int z, int sx, int sz)
        {
            int k = cell[Index(x, z)];
            if ((k & (Shore | Drawn)) != (Shore | Drawn)) return false;
            return (cell[Index(x + sx, z)] & Water) != 0 && (cell[Index(x, z + sz)] & Water) != 0
                && (cell[Index(x + sx, z + sz)] & Water) != 0;
        }
    }
}
