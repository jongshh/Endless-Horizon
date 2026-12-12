using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class DrawFrame
    {
        internal static Matrix4x4 Matrix { get; private set; } = Matrix4x4.identity;
        internal static int ShiftZ { get; private set; }
        internal static int Level { get; private set; } = -1;

        internal static IntVec3 PrintCell = IntVec3.Invalid;

        internal readonly struct Saved
        {
            internal readonly Matrix4x4 Matrix;
            internal readonly int ShiftZ, Level;

            internal Saved(Matrix4x4 matrix, int shiftZ, int level)
            {
                Matrix = matrix;
                ShiftZ = shiftZ;
                Level = level;
            }
        }

        internal static Saved Enter(int level, int shiftZ)
        {
            var saved = new Saved(Matrix, ShiftZ, Level);
            Level = level;
            ShiftZ = shiftZ;
            Matrix = shiftZ == 0 ? Matrix4x4.identity : Matrix4x4.Translate(new Vector3(0f, 0f, shiftZ));
            return saved;
        }

        internal static void Exit(Saved saved)
        {
            Matrix = saved.Matrix;
            ShiftZ = saved.ShiftZ;
            Level = saved.Level;
        }
    }
}
