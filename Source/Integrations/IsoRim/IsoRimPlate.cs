using EndlessHorizon.Api;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class IsoRimPlate
    {
        private const float Far = 2000f;

        private static Mesh quad;
        private static Material material;
        private static bool tried;
        private static readonly int paramsId = Shader.PropertyToID("_EHParams");

        internal static void Draw(Map map, CellRect view)
        {
            if (!Compat_IsoRim.Shown || !Compat_IsoRim.Perspective || !Ready()) return;
            CellRect bounds = HorizonSpace.Bounds(map);
            if (bounds.Width <= 0) return;
            float far = HorizonInfo.FogShown(map) ? Far : 0f;
            Vector3 corner = new Vector3(bounds.minX - far, 0f, bounds.minZ - far) + HorizonView.DrawingShift.ToVector3();
            Vector3 size = new Vector3(bounds.Width + 2f * far, 1f, bounds.Height + 2f * far);
            material.SetVector(paramsId, new Vector4(0f, 0f, Compat_IsoRim.ViewDistance, Compat_IsoRim.DistanceFog ? 0f : 1f));
            Graphics.DrawMesh(quad, Matrix4x4.TRS(corner, Quaternion.identity, size), material, 0);
        }

        private static bool Ready()
        {
            if (!tried)
            {
                tried = true;
                Shader shader = DefDatabase<ShaderDef>.GetNamedSilentFail("EH_IsoDepth")?.Shader;
                if (shader == null)
                {
                    Log.ErrorOnce("[Endless Horizon] IsoRim: the shader EH_IsoDepth did not load; the outside has no depth in the perspective view.", 0x45484950);
                    return false;
                }
                material = new Material(shader) { name = "EH_IsoRim_DepthPlate" };
                quad = new Mesh { name = "EH_IsoRim_DepthPlate" };
                quad.SetVertices(new System.Collections.Generic.List<Vector3> { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector3(1f, 0f, 1f), new Vector3(1f, 0f, 0f) });
                quad.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
                quad.RecalculateBounds();
            }
            return material != null;
        }
    }
}
