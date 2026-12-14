using System;
using System.Collections.Generic;

namespace EndlessHorizon
{
    internal struct RockFace
    {
        internal const int Top = -1, South = 0, North = 1, West = 2, East = 3;

        internal int X0, Z0, X1, Z1;
        internal int Facing;
        internal int Rock;
        internal bool Fogged;
    }

    internal static class IsoRimRockFaces
    {
        private static readonly int[] DX = { 0, 0, -1, 1 };
        private static readonly int[] DZ = { -1, 1, 0, 0 };

        internal static void Find(int minX, int minZ, int maxX, int maxZ, Func<int, int, int> rockAt, Func<int, int, bool> outside,
            Func<int, int, bool> playable, Func<int, int, bool> fogged, List<RockFace> into)
        {
            int w = maxX - minX + 3, h = maxZ - minZ + 3;
            var rock = new int[w * h];
            for (int z = 0; z < h; z++)
                for (int x = 0; x < w; x++) rock[z * w + x] = rockAt(minX - 1 + x, minZ - 1 + z);
            int RockOf(int x, int z) => rock[(z - minZ + 1) * w + (x - minX + 1)];

            for (int z = minZ; z <= maxZ; z++)
            {
                int runStart = minX, runRock = -1;
                bool runFog = false;
                for (int x = minX; x <= maxX + 1; x++)
                {
                    bool drawn = x <= maxX && outside(x, z);
                    int here = drawn ? RockOf(x, z) : -1;
                    bool fog = here >= 0 && fogged(x, z);
                    if (here != runRock || fog != runFog)
                    {
                        if (runRock >= 0)
                            into.Add(new RockFace { X0 = runStart, Z0 = z, X1 = x, Z1 = z + 1, Facing = RockFace.Top, Rock = runRock, Fogged = runFog });
                        runStart = x;
                        runRock = here;
                        runFog = fog;
                    }
                    if (!drawn) continue;
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = x + DX[d], nz = z + DZ[d];
                        int there = RockOf(nx, nz);
                        if (here >= 0)
                        {
                            if (there < 0) into.Add(Side(x, z, d, here, fog));
                        }
                        else if (there >= 0 && playable(nx, nz))
                        {
                            into.Add(Side(nx, nz, d ^ 1, there, fogged(nx, nz)));
                        }
                    }
                }
            }
        }

        internal static RockFace Side(int x, int z, int d, int rock, bool fogged)
        {
            var f = new RockFace { Facing = d, Rock = rock, Fogged = fogged };
            switch (d)
            {
                case RockFace.South: f.X0 = x; f.Z0 = z; f.X1 = x + 1; f.Z1 = z; break;
                case RockFace.North: f.X0 = x; f.Z0 = z + 1; f.X1 = x + 1; f.Z1 = z + 1; break;
                case RockFace.West: f.X0 = x; f.Z0 = z; f.X1 = x; f.Z1 = z + 1; break;
                default: f.X0 = x + 1; f.Z0 = z; f.X1 = x + 1; f.Z1 = z + 1; break;
            }
            return f;
        }
    }
}
