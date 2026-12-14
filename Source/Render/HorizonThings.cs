using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class HorizonThings
    {
        private static readonly FieldInfo MapField = AccessTools.Field(typeof(MapDrawLayer), "map");
        public static SectionLayer MakeScratchLayer(Map map)
        {
            var layer = (SectionLayer)RuntimeHelpers.GetUninitializedObject(typeof(SectionLayer_ThingsGeneral));
            MapField.SetValue(layer, map);
            layer.subMeshes = new List<LayerSubMesh>();
            return layer;
        }

        private static void Truncate(LayerSubMesh sm, int vertCount)
        {
            void Cut<T>(List<T> list)
            {
                if (list.Count > vertCount) list.RemoveRange(vertCount, list.Count - vertCount);
            }
            Cut(sm.verts);
            Cut(sm.colors);
            Cut(sm.uvs);
            Cut(sm.uvsChannelTwo);
            Cut(sm.normals);
            Cut(sm.pollution);
            int t = sm.tris.Count;
            while (t >= 3 && (sm.tris[t - 1] >= vertCount || sm.tris[t - 2] >= vertCount || sm.tris[t - 3] >= vertCount))
            {
                t -= 3;
            }
            sm.tris.RemoveRange(t, sm.tris.Count - t);
        }

        private static void AddWeatherMask(HorizonSurface surface, CellRect rect, SectionLayer layer)
        {
            bool edgeFog = HorizonSettings.Current?.fog ?? true;
#if EH_DEV
            if (HorizonDebug.WeatherMaskUnderFog) edgeFog = false;
#endif
            FogMask fog = null;
            LayerSubMesh indoor = null, outdoor = null;
            foreach (IntVec3 c in rect)
            {
                if (!surface.Domain.Drawn(c))
                {
                    continue;
                }
                WeatherCover cover = surface.Cover(c, out float overage);
                if (cover == WeatherCover.Open) continue;
                LayerSubMesh mask = cover == WeatherCover.Indoors
                    ? (indoor ??= layer.GetSubMesh(MatBases.IndoorMask))
                    : (outdoor ??= layer.GetSubMesh(MatBases.RoofedOutdoorMask));
                if (!edgeFog) SectionLayer_IndoorMask.AppendQuadToMesh(mask, c.x, c.z, overage);
                else AppendUnderThinFog(mask, fog ??= surface.FogMask, c.x, c.z, overage);
            }
        }

        private static void AppendUnderThinFog(LayerSubMesh mesh, FogMask fog, int x, int z, float overage)
        {
            const float open = FogRamp.WeatherOpenAlpha;
            float x0 = x - overage, z0 = z - overage, x1 = x + 1f + overage, z1 = z + 1f + overage;
            Vector2 a = new Vector2(x0, z0), b = new Vector2(x0, z1), c = new Vector2(x1, z1), d = new Vector2(x1, z0);
            float va = fog.RestingOpacityAt(a.x, a.y), vb = fog.RestingOpacityAt(b.x, b.y);
            float vc = fog.RestingOpacityAt(c.x, c.y), vd = fog.RestingOpacityAt(d.x, d.y);
            if (va < open && vb < open && vc < open && vd < open)
            {
                SectionLayer_IndoorMask.AppendQuadToMesh(mesh, x, z, overage);
                return;
            }
            if (va >= open && vb >= open && vc >= open && vd >= open) return;
            float y = AltitudeLayer.MetaOverlays.AltitudeFor();
            int first = mesh.verts.Count;
            void Edge(Vector2 p, float vp, Vector2 q, float vq)
            {
                if (vp < open) mesh.verts.Add(new Vector3(p.x, y, p.y));
                if (vp < open != vq < open)
                {
                    Vector2 cut = Vector2.Lerp(p, q, (open - vp) / (vq - vp));
                    mesh.verts.Add(new Vector3(cut.x, y, cut.y));
                }
            }
            Edge(a, va, b, vb);
            Edge(b, vb, c, vc);
            Edge(c, vc, d, vd);
            Edge(d, vd, a, va);
            for (int i = first + 1; i + 1 < mesh.verts.Count; i++)
            {
                mesh.tris.Add(first);
                mesh.tris.Add(i);
                mesh.tris.Add(i + 1);
            }
        }

        private static float SmoothStep(float a, float b, float v)
        {
            float t = Mathf.Clamp01((v - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        public static HorizonThingsChunk Build(HorizonSurface surface, CellRect rect, RockRender rocks, FogTint tint, ref int printed, ref int fogCells)
        {
            using var work = BeginBuild(surface, rect, rocks, tint);
            while (work.Steps.MoveNext()) { }
            printed += work.Printed;
            fogCells += work.FogCells;
            return work.Result;
        }

        public sealed class BuildWork : IDisposable
        {
            internal SectionLayer Layer;
            internal SectionLayer[] PartLayers;
            public int Printed, FogCells;
            public HorizonThingsChunk Result { get; internal set; }
            public IEnumerator<bool> Steps { get; internal set; }

            public void Dispose()
            {
                Steps?.Dispose();
                Free(Layer);
                Layer = null;
                if (PartLayers != null)
                    foreach (SectionLayer part in PartLayers) Free(part);
                PartLayers = null;
            }

            private static void Free(SectionLayer layer)
            {
                if (layer == null) return;
                foreach (LayerSubMesh sm in layer.subMeshes)
                    if (sm.mesh != null) UnityEngine.Object.Destroy(sm.mesh);
                layer.subMeshes.Clear();
            }
        }

        private static bool PrintRoadBuilding(SectionLayer layer, IntVec3 c, ThingDef def)
        {
            Graphic graphic = def.graphic;
            if (graphic == null || graphic is Graphic_Linked) return false;
            if (graphic is Graphic_Random random && random.SubGraphicsCount > 0)
            {
                int pick = (Gen.HashCombineInt(Gen.HashCombineInt(c.x, c.z), def.shortHash) & int.MaxValue) % random.SubGraphicsCount;
                graphic = random.SubGraphicAtIndex(pick);
            }
            Vector3 center = c.ToVector3Shifted();
            center.y = def.Altitude;
            center += graphic.DrawOffset(Rot4.North);
            Printer_Plane.PrintPlane(layer, center, graphic.drawSize, graphic.MatSingle);
            if (def.graphicData?.shadowData != null)
            {
                Vector3 shadowAt = c.ToVector3Shifted();
                shadowAt.y = def.Altitude;
                Printer_Shadow.PrintShadow(layer, shadowAt, def.graphicData.shadowData, Rot4.North);
            }
            return true;
        }

        public static BuildWork BeginBuild(HorizonSurface surface, CellRect rect, RockRender rocks, FogTint tint, IReadOnlyList<CellRect> parts = null)
        {
            var work = new BuildWork();
            work.Steps = BuildSteps(surface, rect, rocks, tint, work, parts).GetEnumerator();
            return work;
        }

        private static IEnumerable<bool> BuildSteps(HorizonSurface surface, CellRect rect, RockRender rocks, FogTint tint, BuildWork work,
            IReadOnlyList<CellRect> parts)
        {
            Map map = surface.Map;
            HorizonDomain domain = surface.Domain;
            int fogStart = surface.FogStart;
            bool printThings = HorizonDebug.Things && HorizonSettings.Current.things;
            SectionLayer layer = work.Layer = MakeScratchLayer(map);
            SectionLayer[] partLayers = parts != null && parts.Count > 0 ? work.PartLayers = new SectionLayer[parts.Count] : null;
            SectionLayer Into(IntVec3 cell)
            {
                if (partLayers == null) return layer;
                for (int k = 0; k < parts.Count; k++)
                    if (parts[k].Contains(cell)) return partLayers[k] ??= MakeScratchLayer(map);
                return layer;
            }
            var before = new List<int>();
            float maxDist = FogRamp.CoveredFrom(fogStart, surface.Ring, FogRamp.HiddenAlpha);
            bool anyFog = false;
            foreach (IntVec3 c in printThings ? rect.Cells : System.Linq.Enumerable.Empty<IntVec3>())
            {
                yield return false;
                if (!domain.Drawn(c))
                {
                    continue;
                }
                float d = domain.Steps(c);
                SectionLayer into = Into(c);
                if (rocks != null)
                {
                    if (d <= fogStart + 4)
                    {
                        rocks.PrintEdgeShadow(into, c);
                    }
                    if (surface.OutsideRock(c.x, c.z))
                    {
                        rocks.PrintRock(into, c);
                        work.Printed++;
                        if (surface.Fogged(c))
                        {
                            anyFog = true;
                        }
                        continue;
                    }
                }
                ThingDef roadBuilding = surface.RoadBuildingAt(c);
                if (roadBuilding != null)
                {
                    bool hidden = surface.Fogged(c);
                    if (hidden) anyFog = true;
                    if (d <= maxDist && !(hidden && !roadBuilding.seeThroughFog) && PrintRoadBuilding(into, c, roadBuilding)) work.Printed++;
                    continue;
                }
                if (!surface.TryThingSource(c, out IntVec3 src))
                {
                    continue;
                }
                bool fogged = surface.Fogged(c);
                if (fogged)
                {
                    anyFog = true;
                }
                if (d > maxDist)
                {
                    continue;
                }

                List<Thing> things = map.thingGrid.ThingsListAtFast(map.cellIndices.CellToIndex(src));
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t.Position != src || !HorizonSurface.ShownOutside(t))
                    {
                        continue;
                    }
                    if (fogged && !t.def.seeThroughFog)
                    {
                        continue;
                    }
                    if (t is Plant && surface.Drowned(c, t.def))
                    {
                        continue;
                    }
                    before.Clear();
                    for (int m = 0; m < into.subMeshes.Count; m++)
                    {
                        before.Add(into.subMeshes[m].verts.Count);
                    }
                    try
                    {
                        DrawFrame.PrintCell = c;
                        if (t.def.drawerType == DrawerType.RealtimeOnly) t.Graphic.Print(into, t, 0f);
                        else t.Print(into);
                    }
                    catch (Exception ex)
                    {
                        surface.PrintFailed(t.def);
                        Log.Error($"{HorizonLog.Prefix}Printing {t.def.defName} outside the map failed; skipping this def.\n{ex}");
                        for (int m = 0; m < into.subMeshes.Count; m++)
                        {
                            Truncate(into.subMeshes[m], m < before.Count ? before[m] : 0);
                        }
                        continue;
                    }
                    finally
                    {
                        DrawFrame.PrintCell = IntVec3.Invalid;
                    }
                    var delta = new Vector3(c.x - src.x, 0f, c.z - src.z);
                    for (int m = 0; m < into.subMeshes.Count; m++)
                    {
                        List<Vector3> verts = into.subMeshes[m].verts;
                        for (int v = m < before.Count ? before[m] : 0; v < verts.Count; v++)
                        {
                            verts[v] += delta;
                        }
                    }
                    work.Printed++;
                }
            }
            if (!anyFog)
            {
                foreach (IntVec3 c in rect.ExpandedBy(1))
                {
                    if (domain.Inside(c) ? map.fogGrid.IsFogged(surface.MapCell(c)) : domain.InGrid(c) && surface.Fogged(c))
                    {
                        anyFog = true;
                        break;
                    }
                }
            }
            yield return false;
            if (anyFog)
            {
                work.FogCells += AddFog(surface, rect, layer, tint);
            }
            yield return false;
            AddWeatherMask(surface, rect, layer);
            yield return false;
            if (printThings && rocks != null)
            {
                foreach (IntVec3 c in rect)
                {
                    if (domain.OnEdge(c))
                    {
                        rocks.PrintEdgeShadow(layer, c, outsideNeighboursOnly: true);
                    }
                }
            }
            layer.subMeshes.RemoveAll(sm => sm.verts.Count == 0 || sm.tris.Count == 0);
            List<(CellRect, List<LayerSubMesh>)> printedParts = null;
            if (partLayers != null)
            {
                for (int k = 0; k < partLayers.Length; k++)
                {
                    SectionLayer part = partLayers[k];
                    if (part == null) continue;
                    part.subMeshes.RemoveAll(sm => sm.verts.Count == 0 || sm.tris.Count == 0);
                    if (part.subMeshes.Count == 0) continue;
                    Bounds partBounds = parts[k].ExpandedBy(4).ToBounds();
                    foreach (LayerSubMesh sm in part.subMeshes)
                    {
                        sm.FinalizeMesh(MeshParts.All);
                        sm.mesh.bounds = partBounds;
                        yield return false;
                    }
                    (printedParts ??= new List<(CellRect, List<LayerSubMesh>)>()).Add((parts[k], part.subMeshes));
                }
            }
            if (layer.subMeshes.Count == 0 && printedParts == null)
            {
                yield break;
            }
            Bounds bounds = rect.ExpandedBy(4).ToBounds();
            foreach (LayerSubMesh sm in layer.subMeshes)
            {
                sm.FinalizeMesh(MeshParts.All);
                sm.mesh.bounds = bounds;
                yield return false;
            }
            work.Result = new HorizonThingsChunk(rect, layer.subMeshes, printedParts);
            work.Layer = null;
            work.PartLayers = null;
        }

        private static int AddFog(HorizonSurface surface, CellRect rect, SectionLayer layer, FogTint fogTint)
        {
            Map map = surface.Map;
            HorizonDomain domain = surface.Domain;
            bool Fogged(int x, int z)
            {
                var c = new IntVec3(x, 0, z);
                if (domain.Inside(c))
                {
                    return map.fogGrid.IsFogged(surface.MapCell(c));
                }
                return domain.InGrid(c) && surface.Fogged(c);
            }
            bool MapFogged(int x, int z)
            {
                var c = new IntVec3(x, 0, z);
                return domain.Inside(c) && map.fogGrid.IsFogged(surface.MapCell(c));
            }
            bool anyOutside = false;
            foreach (IntVec3 c in rect)
            {
                if (domain.MayDraw(c)) { anyOutside = true; break; }
            }
            if (!anyOutside)
            {
                return 0;
            }
            LayerSubMesh sm = layer.GetSubMesh(MatBases.FogOfWar);
            float y = AltitudeLayer.FogOfWar.AltitudeFor();
            bool edgeFog = HorizonSettings.Current?.fog ?? true;
            float fadeFrom = edgeFog ? FogRamp.CoveredFrom(surface.FogStart, surface.Ring, FogRamp.HiddenAlpha) : float.MaxValue;
            float fadeTo = edgeFog ? Mathf.Max(fadeFrom + 1f, surface.Ring - FogRamp.SolidTo) : float.MaxValue;
            int w = rect.Width, h = rect.Height;
            int baseIndex = sm.verts.Count;
            for (int z = 0; z <= h; z++)
            {
                for (int x = 0; x <= w; x++)
                {
                    int cx = rect.minX + x, cz = rect.minZ + z;
                    bool touchesMap = domain.Inside(cx, cz) || domain.Inside(cx - 1, cz)
                                      || domain.Inside(cx, cz - 1) || domain.Inside(cx - 1, cz - 1);
                    bool covered;
                    if (touchesMap)
                    {
                        covered = MapFogged(cx, cz) || MapFogged(cx - 1, cz) || MapFogged(cx, cz - 1) || MapFogged(cx - 1, cz - 1);
                    }
                    else
                    {
                        covered = Fogged(cx, cz) || Fogged(cx - 1, cz) || Fogged(cx, cz - 1) || Fogged(cx - 1, cz - 1);
                    }
                    float fade = edgeFog ? 1f - SmoothStep(fadeFrom, fadeTo, domain.DistanceFromPoint(cx, cz)) : 1f;
                    sm.verts.Add(new Vector3(cx, y, cz));
                    Color32 tint = fogTint?.At(cx, cz) ?? new Color32(255, 255, 255, 255);
                    tint.a = covered ? (byte)Mathf.RoundToInt(255f * fade) : (byte)0;
                    sm.colors.Add(tint);
                }
            }
            int count = 0;
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    var c = new IntVec3(rect.minX + x, 0, rect.minZ + z);
                    if (!domain.MayDraw(c))
                    {
                        continue;
                    }
                    int i0 = baseIndex + z * (w + 1) + x;
                    int i1 = i0 + (w + 1);
                    sm.tris.Add(i0); sm.tris.Add(i1); sm.tris.Add(i1 + 1);
                    sm.tris.Add(i0); sm.tris.Add(i1 + 1); sm.tris.Add(i0 + 1);
                    if (Fogged(c.x, c.z)) count++;
                }
            }
            return count;
        }
    }

    internal sealed class HorizonThingsChunk : IDisposable
    {
        public readonly CellRect Rect;
        public readonly List<LayerSubMesh> subMeshes;
        public readonly List<(CellRect Strip, List<LayerSubMesh> Meshes)> Parts;

        public HorizonThingsChunk(CellRect rect, List<LayerSubMesh> subMeshes, List<(CellRect, List<LayerSubMesh>)> parts = null)
        {
            Rect = rect;
            this.subMeshes = subMeshes;
            Parts = parts;
        }

        public IEnumerable<LayerSubMesh> AllMeshes
        {
            get
            {
                foreach (LayerSubMesh sm in subMeshes) yield return sm;
                if (Parts == null) yield break;
                foreach ((CellRect _, List<LayerSubMesh> meshes) in Parts)
                    foreach (LayerSubMesh sm in meshes) yield return sm;
            }
        }

        public int Draw() => Draw(null);

        public int Draw(Predicate<CellRect> theirs)
        {
            int calls = DrawMeshes(subMeshes);
            if (Parts != null)
                for (int i = 0; i < Parts.Count; i++)
                    if (theirs == null || !theirs(Parts[i].Strip)) calls += DrawMeshes(Parts[i].Meshes);
            return calls;
        }

        private static int DrawMeshes(List<LayerSubMesh> meshes)
        {
            int calls = 0;
            for (int i = 0; i < meshes.Count; i++)
            {
                LayerSubMesh sm = meshes[i];
                if (sm.finalized && !sm.disabled)
                {
                    Graphics.DrawMesh(sm.mesh, DrawFrame.Matrix, sm.material, sm.renderLayer);
                    calls++;
                }
            }
            return calls;
        }

        public void Dispose()
        {
            foreach (LayerSubMesh sm in AllMeshes)
            {
                UnityEngine.Object.Destroy(sm.mesh);
            }
            subMeshes.Clear();
            Parts?.Clear();
        }
    }
}
