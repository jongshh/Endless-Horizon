using System.Collections.Generic;
using EndlessHorizon.Api;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal sealed class SectionLayer_IsoRimOutside : SectionLayer
    {
        private int mapsOwn = -1;
        private bool blocks;
        private IsoRimPlants.Extent plants;
        private IsoRimModels.Strip models;

        private static readonly List<RockFace> faces = new List<RockFace>();
        private static readonly List<ThingDef> kinds = new List<ThingDef>();
        private static readonly Vector3[] Normals = { Vector3.back, Vector3.forward, Vector3.left, Vector3.right };

        public SectionLayer_IsoRimOutside(Section section) : base(section)
        {
#if EH_DEV
            IsoRimDev.Layers.Add(new System.WeakReference<SectionLayer_IsoRimOutside>(this));
#endif
        }

#if EH_DEV
        internal bool DevStrip => !MapsOwn;
        internal Map DevMap => Map;
        internal IsoRimModels.Strip DevModels => models;
#endif

        public override bool Visible => !MapsOwn && Compat_IsoRim.Shown;

        private bool MapsOwn
        {
            get
            {
                if (mapsOwn < 0) mapsOwn = section.GetLayer(typeof(SectionLayer_IsoRimOutside)) == this ? 1 : 0;
                return mapsOwn == 1;
            }
        }

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            blocks = false;
            plants = default;
            models = null;
            if (MapsOwn) return;
            if (!Compat_IsoRim.Shown)
            {
                Compat_IsoRim.BuiltHidden();
                return;
            }
            Map map = Map;
            CellRect rect = section.CellRect;
#if EH_DEV
            IsoRimDev.BuildStart();
#endif
            int quads = Compat_IsoRim.BuiltWaterStyle() ? IsoRimWater.Build(this, map, rect) : -1;
#if EH_DEV
            IsoRimDev.BuildWater(quads);
#endif
            if (IsoRimLook.Ready && HorizonInfo.ThingsShown(map)) BuildThings(map, rect);
#if EH_DEV
            IsoRimDev.BuildEnd(rect);
#endif
            subMeshes.RemoveAll(sm => sm.verts.Count == 0 || sm.tris.Count == 0);
            if (subMeshes.Count > 0) FinalizeMesh(MeshParts.All);
        }

        private void BuildThings(Map map, CellRect rect)
        {
            faces.Clear();
            kinds.Clear();
            IsoRimRockFaces.Find(rect.minX, rect.minZ, rect.maxX, rect.maxZ,
                (x, z) => KindOf(HorizonWorld.RockAt(map, new IntVec3(x, 0, z))),
                (x, z) => HorizonSpace.IsOutside(map, new IntVec3(x, 0, z)),
                (x, z) => HorizonSpace.IsPlayable(map, new IntVec3(x, 0, z)),
                (x, z) => HorizonWorld.FoggedAt(map, new IntVec3(x, 0, z)),
                faces);
            if (faces.Count > 0)
            {
                blocks = true;
                float v = Compat_IsoRim.BuiltWallHeight() / IsoRimLook.SideCellsHigh;
                foreach (RockFace f in faces) Add(f, v);
            }
            if (Compat_IsoRim.OwnsThings) IsoRimPlants.Build(this, map, rect, ref models, ref plants);
        }

        private static int KindOf(ThingDef rock)
        {
            if (rock == null) return -1;
            int i = kinds.IndexOf(rock);
            if (i >= 0) return i;
            kinds.Add(rock);
            return kinds.Count - 1;
        }

        private void Add(RockFace f, float topV)
        {
            ThingDef rock = kinds[f.Rock];
            bool top = f.Facing == RockFace.Top;
            Material mat = f.Fogged ? IsoRimLook.Fog : top ? IsoRimLook.Cap(rock) : IsoRimLook.Side(rock);
            LayerSubMesh sm = GetSubMesh(mat);
            int at = sm.verts.Count;
            if (top)
            {
                Corner(sm, f.X0, 1f, f.Z0, Vector3.up, f.X0 / IsoRimLook.TerrainTileCells, -f.Z0 / IsoRimLook.TerrainTileCells);
                Corner(sm, f.X0, 1f, f.Z1, Vector3.up, f.X0 / IsoRimLook.TerrainTileCells, -f.Z1 / IsoRimLook.TerrainTileCells);
                Corner(sm, f.X1, 1f, f.Z1, Vector3.up, f.X1 / IsoRimLook.TerrainTileCells, -f.Z1 / IsoRimLook.TerrainTileCells);
                Corner(sm, f.X1, 1f, f.Z0, Vector3.up, f.X1 / IsoRimLook.TerrainTileCells, -f.Z0 / IsoRimLook.TerrainTileCells);
            }
            else
            {
                Vector3 n = Normals[f.Facing];
                float u0, u1;
                switch (f.Facing)
                {
                    case RockFace.South: u0 = f.X0 * 0.5f; u1 = f.X1 * 0.5f; break;
                    case RockFace.North: u0 = -f.X0 * 0.5f; u1 = -f.X1 * 0.5f; break;
                    case RockFace.West: u0 = -f.Z0 * 0.5f; u1 = -f.Z1 * 0.5f; break;
                    default: u0 = f.Z0 * 0.5f; u1 = f.Z1 * 0.5f; break;
                }
                Corner(sm, f.X0, 0f, f.Z0, n, u0, 0f);
                Corner(sm, f.X0, 1f, f.Z0, n, u0, topV);
                Corner(sm, f.X1, 1f, f.Z1, n, u1, topV);
                Corner(sm, f.X1, 0f, f.Z1, n, u1, 0f);
            }
            sm.tris.Add(at); sm.tris.Add(at + 1); sm.tris.Add(at + 2);
            sm.tris.Add(at); sm.tris.Add(at + 2); sm.tris.Add(at + 3);
        }

        private static void Corner(LayerSubMesh sm, float x, float y, float z, Vector3 normal, float u, float v)
        {
            sm.verts.Add(new Vector3(x, y, z));
            sm.normals.Add(normal);
            sm.uvs.Add(new Vector3(u, v, 0f));
            sm.colors.Add(new Color32(255, 255, 255, 255));
        }

        public override void DrawLayer()
        {
            if (!Visible) return;
            if (subMeshes.Count == 0 && models == null) return;
#if EH_DEV
            IsoRimDev.Begin();
#endif
            float wall = Compat_IsoRim.WallHeight;
            Vector3 shift = HorizonView.DrawingShift.ToVector3();
            CellRect r = section.CellRect;
            float reach = plants.Reach;
            float top = Mathf.Max(blocks ? wall : 0f, plants.Top) + 0.1f;
            var min = new Vector3(r.minX - reach, 0f, r.minZ - reach) + shift;
            var max = new Vector3(r.maxX + 1 + reach, top, r.maxZ + 1 + reach) + shift;
            if (!Compat_IsoRim.OnScreen(new Bounds((min + max) * 0.5f, max - min)))
            {
#if EH_DEV
                IsoRimDev.Culled++;
                IsoRimDev.End();
#endif
                return;
            }
            Matrix4x4 rock = Matrix4x4.TRS(shift, Quaternion.identity, new Vector3(1f, wall / Compat_IsoRim.Squash, 1f));
            Matrix4x4 flat = Matrix4x4.Translate(shift);
            for (int i = 0; i < subMeshes.Count; i++)
            {
                LayerSubMesh sm = subMeshes[i];
                if (sm.finalized && !sm.disabled && sm.mesh != null && sm.mesh.vertexCount > 0)
                {
                    bool water = IsoRimWater.Is(sm.material);
                    if (water)
                    {
                        if (!Compat_IsoRim.WaterStyle) continue;
                        IsoRimWater.Prepare(Map);
#if EH_DEV
                        IsoRimDev.WaterDraws++;
#endif
                    }
                    Graphics.DrawMesh(sm.mesh, water || IsoRimLook.IsCard(sm.material) ? flat : rock, sm.material, 0);
#if EH_DEV
                    IsoRimDev.MeshDraws++;
#endif
                }
            }
            if (models != null) IsoRimModels.Queue(models, shift);
#if EH_DEV
            IsoRimDev.Drawn++;
            IsoRimDev.End();
#endif
        }
    }
}
