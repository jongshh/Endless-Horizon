using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace EndlessHorizon
{
    internal static class HorizonPainter
    {
        internal const string SaveLabel = "endlessHorizonOutsideRoads";

        private sealed class MapRoads
        {
            internal List<PlayerRoad> Roads = new List<PlayerRoad>();
            internal List<PlayerRoad> Before;
            internal int Version;
        }

        private static readonly ConditionalWeakTable<Map, MapRoads> Table = new ConditionalWeakTable<Map, MapRoads>();

        internal static int Count(Map map) => map != null && Table.TryGetValue(map, out MapRoads m) ? m.Roads.Count : 0;

        internal static int Version(Map map) => map != null && Table.TryGetValue(map, out MapRoads m) ? m.Version : 0;

        internal static bool CanUndo(Map map) => map != null && Table.TryGetValue(map, out MapRoads m) && m.Before != null;

        internal static IReadOnlyList<PlayerRoad> All(Map map) =>
            map != null && Table.TryGetValue(map, out MapRoads m) ? m.Roads.ToList() : (IReadOnlyList<PlayerRoad>)Array.Empty<PlayerRoad>();

        internal static IReadOnlyList<PlayerRoad> RoadsFor(Map map) =>
            EndlessHorizonMod.Settings.horizonPainter ? All(map) : Array.Empty<PlayerRoad>();

        internal static void Add(Map map, PlayerRoad road) => Change(map, m => m.Roads.Add(road), "road added");

        internal static void Remove(Map map, PlayerRoad road) => Change(map, m => m.Roads.Remove(road), "road removed");

        internal static void Clear(Map map) => Change(map, m => m.Roads.Clear(), "roads cleared");

        internal static bool Undo(Map map)
        {
            if (map == null || !Table.TryGetValue(map, out MapRoads m) || m.Before == null) return false;
            m.Roads = m.Before;
            m.Before = null;
            m.Version++;
            Rebuild(map, "undo");
            return true;
        }

        private static void Change(Map map, Action<MapRoads> change, string why)
        {
            if (map == null) return;
            MapRoads m = Table.GetValue(map, _ => new MapRoads());
            m.Before = m.Roads.ToList();
            change(m);
            m.Version++;
            Rebuild(map, why);
        }

        private static void Rebuild(Map map, string why)
        {
            if (!EndlessHorizonMod.Settings.horizonPainter) return;
            HorizonRegistry.Peek(map)?.RequestPainterRebuild("horizon painter: " + why);
        }

        internal static void Expose(Map map)
        {
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                string text = map != null && Table.TryGetValue(map, out MapRoads m) ? PlayerRoad.Write(m.Roads) : "";
                if (text.Length == 0) return;
                Scribe_Values.Look(ref text, SaveLabel);
            }
            else if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                string text = null;
                Scribe_Values.Look(ref text, SaveLabel);
                if (string.IsNullOrEmpty(text) || map == null) return;
                List<PlayerRoad> roads;
                try
                {
                    roads = PlayerRoad.Read(text);
                }
                catch (Exception ex)
                {
                    Log.Error(EndlessHorizonMod.LogPrefix + "The outside roads of this map could not be read; the map loads without them. " + ex);
                    return;
                }
                MapRoads m = Table.GetValue(map, _ => new MapRoads());
                m.Roads = roads;
                m.Before = null;
                m.Version++;
            }
        }

        internal static bool Usable(Map map, out string reason)
        {
            reason = null;
            if (map == null || !HorizonRegistry.IsActive(map)) reason = "EH_Painter_NotActive";
            else
            {
                HorizonState state = HorizonRegistry.Peek(map);
                HorizonDomain domain = state?.Domain;
                if (domain == null) reason = "EH_Painter_NotBuilt";
                else if (!domain.RectangleOrRows) reason = "EH_Painter_NotHere";
                else if (ExtensionMaps.ExternalOwner(map) != null && !state.PlayableLevelInView) reason = "EH_Painter_GroundLevel";
            }
            return reason == null;
        }
    }

    [HarmonyPatch(typeof(Designator_HorizonPainter), nameof(Designator_HorizonPainter.CanDesignateCell))]
    internal static class Patch_PainterOutsideCells
    {
        [HarmonyPriority(Priority.Last)]
        public static void Postfix(Designator_HorizonPainter __instance, IntVec3 c, ref AcceptanceReport __result)
        {
            try
            {
                if (!__result.Accepted) __instance.KeepOwnAnswer(c, ref __result);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "Horizon Painter's check of an outside cell failed. " + ex, 0x45485043);
            }
        }
    }

    [HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.CanDesignateCell))]
    internal static class Patch_PainterEdgeFloors
    {
        public static void Postfix(Designator_Build __instance, IntVec3 c, ref AcceptanceReport __result)
        {
            if (__result.Accepted || !EndlessHorizonMod.Settings.horizonPainter) return;
            try
            {
                if (!(__instance.PlacingDef is TerrainDef floor) || !Designator_HorizonPainter.IsFloor(floor)) return;
                Map map = __instance.Map;
                if (map == null || !c.InNoBuildEdgeArea(map) || !HorizonRegistry.IsActive(map)) return;
                if (__result.Reason != "TooCloseToMapEdge".Translate().ToString()) return;
                __result = GenConstruct.CanPlaceBlueprintAt(floor, c, Rot4.North, map, DebugSettings.godMode, null, null, __instance.StuffDef,
                                                            ignoreEdgeArea: true);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "Letting a floor near the map's edge failed; vanilla's answer stays. " + ex, 0x45484546);
            }
        }
    }

    [HarmonyPatch(typeof(Map), nameof(Map.ExposeData))]
    internal static class Patch_MapExposeOutsideRoads
    {
        public static void Postfix(Map __instance)
        {
            try
            {
                HorizonPainter.Expose(__instance);
            }
            catch (Exception ex)
            {
                Log.Error(EndlessHorizonMod.LogPrefix + "Saving or loading the outside roads failed; the rest of the map is not affected. " + ex);
            }
        }
    }

    internal sealed class Designator_HorizonPainter : Designator
    {
        private readonly Map map;
        private TerrainDef floor;
        private readonly List<Vector2> points = new List<Vector2>();
        internal int Width = 3;
        internal bool RemoveMode;
        private PreviewMesh pending, existing;
        private int existingVersion = -1;
        private IntVec3 pendingMouse = IntVec3.Invalid;
        private int pendingKey = -1;

        internal static Designator_HorizonPainter Current => Find.DesignatorManager?.SelectedDesignator as Designator_HorizonPainter;

        internal Designator_HorizonPainter(Map map)
        {
            this.map = map;
            defaultLabel = "EH_Painter_Tool".Translate();
            defaultDesc = "EH_Painter_Tool_Desc".Translate();
            icon = PainterIcon.Texture;
            useMouseIcon = true;
            soundSucceeded = SoundDefOf.Designate_DragStandard_Changed;
        }

        internal bool Drawing => points.Count > 0;

        internal int PointCount => points.Count;

        internal TerrainDef Floor => floor;

        internal static void Open(Map map)
        {
            if (!HorizonPainter.Usable(map, out string reason))
            {
                Messages.Message(reason.Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }
            Find.DesignatorManager.Select(new Designator_HorizonPainter(map));
        }

        public override bool CanRemainSelected() =>
            EndlessHorizonMod.Settings.horizonPainter && Find.CurrentMap == map && HorizonPainter.Usable(map, out _);

        public override void Selected()
        {
            base.Selected();
            if (!Find.WindowStack.IsOpen<HorizonPainterWindow>()) Find.WindowStack.Add(new HorizonPainterWindow(this));
        }

        public override void Deselected()
        {
            base.Deselected();
            Find.WindowStack.TryRemove(typeof(HorizonPainterWindow), false);
        }

        private HorizonDomain Domain => HorizonRegistry.Peek(map)?.Domain;

        public override AcceptanceReport CanDesignateCell(IntVec3 c) => Check(c);

        internal void KeepOwnAnswer(IntVec3 c, ref AcceptanceReport result)
        {
            HorizonDomain domain = Domain;
            if (domain != null && domain.Outside(c) && Check(c).Accepted) result = AcceptanceReport.WasAccepted;
        }

        internal AcceptanceReport Check(IntVec3 c)
        {
            HorizonDomain domain = Domain;
            if (domain == null || !HorizonPainter.Usable(map, out string reason)) return "EH_Painter_NotBuilt".Translate();
            if (RemoveMode)
                return domain.Outside(c) && RoadAt(c) != null ? AcceptanceReport.WasAccepted : (AcceptanceReport)"EH_Painter_NoRoadHere".Translate();
            if (!Drawing) return EdgeFloor(c, out _, out _, out _) ? AcceptanceReport.WasAccepted : (AcceptanceReport)"EH_Painter_StartOnEdge".Translate();
            return domain.Outside(c) && domain.InGrid(c) ? AcceptanceReport.WasAccepted : (AcceptanceReport)"EH_Painter_PointOutside".Translate();
        }

        public override void DesignateSingleCell(IntVec3 c)
        {
            if (RemoveMode)
            {
                PlayerRoad road = RoadAt(c);
                if (road != null) HorizonPainter.Remove(map, road);
                return;
            }
            if (!Drawing)
            {
                if (!EdgeFloor(c, out TerrainDef def, out Vector2 start, out int run)) return;
                floor = def;
                Width = Mathf.Clamp(run, PlayerRoad.MinWidth, PlayerRoad.MaxWidth);
                points.Add(start);
                return;
            }
            points.Add(new Vector2(c.x + 0.5f, c.z + 0.5f));
        }

        internal const int StartReach = GenGrid.NoBuildEdgeWidth + 1;

        internal static int StepsOut(HorizonDomain domain, IntVec3 c, IntVec3 d)
        {
            for (int k = 1; k <= StartReach; k++)
            {
                int x = c.x + d.x * k, z = c.z + d.z * k;
                if (domain.Outside(x, z)) return k;
                if (!domain.Inside(x, z)) return 0;
            }
            return 0;
        }

        internal bool EdgeFloor(IntVec3 c, out TerrainDef def, out Vector2 start, out int run)
        {
            def = null; start = default; run = 0;
            HorizonDomain domain = Domain;
            if (domain == null || !domain.Inside(c)) return false;
            IntVec3 outward = IntVec3.Invalid;
            int steps = int.MaxValue;
            foreach (IntVec3 d in GenAdj.CardinalDirections)
            {
                int k = StepsOut(domain, c, d);
                if (k > 0 && k < steps) { steps = k; outward = d; }
            }
            if (!outward.IsValid) return false;
            def = map.terrainGrid.TerrainAt(c);
            if (!IsFloor(def)) { def = null; return false; }
            var along = new IntVec3(outward.z, 0, -outward.x);
            IntVec3 first = c, last = c;
            TerrainDef same = def;
            bool Same(IntVec3 x) => domain.Inside(x) && StepsOut(domain, x, outward) == steps && map.terrainGrid.TerrainAt(x) == same;
            while (Same(first - along) && (last - first).LengthManhattan < 40) first -= along;
            while (Same(last + along) && (last - first).LengthManhattan < 40) last += along;
            run = (last - first).LengthManhattan + 1;
            start = new Vector2((first.x + last.x) * 0.5f + 0.5f, (first.z + last.z) * 0.5f + 0.5f);
            return true;
        }

        internal static bool IsFloor(TerrainDef t) => t != null && !t.isFoundation && !t.bridge && (t.IsFloor || t.layerable || t.HasTag("Road"));

        internal PlayerRoad RoadAt(IntVec3 c)
        {
            foreach (PlayerRoad road in HorizonPainter.All(map))
                if (road.Cells().ContainsKey(c)) return road;
            return null;
        }

        internal bool Finish()
        {
            HorizonDomain domain = Domain;
            if (floor == null || points.Count < 2 || domain == null || !points.Skip(1).Any(p => domain.Outside(new IntVec3(Mathf.FloorToInt(p.x), 0, Mathf.FloorToInt(p.y)))))
            {
                Messages.Message("EH_Painter_NeedPoint".Translate(), MessageTypeDefOf.RejectInput, false);
                return false;
            }
            HorizonPainter.Add(map, new PlayerRoad(points, Width, floor.defName));
            points.Clear();
            floor = null;
            SoundDefOf.Designate_DragStandard_Changed.PlayOneShotOnCamera();
            return true;
        }

        internal void TakeBackPoint()
        {
            if (points.Count == 0) return;
            points.RemoveAt(points.Count - 1);
            if (points.Count == 0) floor = null;
        }

        internal void Cancel()
        {
            points.Clear();
            floor = null;
        }

        public override void SelectedProcessInput(Event ev)
        {
            base.SelectedProcessInput(ev);
            if (ev.type != EventType.KeyDown) return;
            switch (ev.keyCode)
            {
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    Finish();
                    ev.Use();
                    break;
                case KeyCode.Backspace:
                    TakeBackPoint();
                    ev.Use();
                    break;
                case KeyCode.LeftBracket:
                    Width = Mathf.Max(PlayerRoad.MinWidth, Width - 1);
                    ev.Use();
                    break;
                case KeyCode.RightBracket:
                    Width = Mathf.Min(PlayerRoad.MaxWidth, Width + 1);
                    ev.Use();
                    break;
            }
        }

        public override void DrawMouseAttachments()
        {
            string hint = RemoveMode ? "EH_Painter_HintRemove".Translate()
                : !Drawing ? "EH_Painter_HintStart".Translate()
                : "EH_Painter_HintPoint".Translate(Width);
            GenUI.DrawMouseAttachment(icon, hint);
        }

        public override void SelectedUpdate()
        {
            try
            {
                DrawPreview();
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(EndlessHorizonMod.LogPrefix + "Horizon Painter's preview failed. " + ex, 0x45485054);
            }
        }

        private void DrawPreview()
        {
            HorizonDomain domain = Domain;
            if (domain == null) return;
            int version = HorizonPainter.Version(map);
            if (existing == null || existingVersion != version)
            {
                existing ??= new PreviewMesh();
                existing.Set(HorizonPainter.All(map).SelectMany(r => r.Cells().Keys).Where(domain.Outside));
                existingVersion = version;
            }
            IntVec3 mouse = UI.MouseCell();
            if (RemoveMode)
            {
                existing.Draw(new Color(0.95f, 0.55f, 0.25f, 0.22f));
                PlayerRoad hovered = domain.Outside(mouse) ? RoadAt(mouse) : null;
                if (hovered != null) Line(hovered.Path(), SimpleColor.Red);
                return;
            }
            existing.Draw(new Color(0.55f, 0.85f, 1f, 0.12f));
            if (!Drawing) return;
            var shown = new List<Vector2>(points);
            if (domain.Outside(mouse) && domain.InGrid(mouse)) shown.Add(new Vector2(mouse.x + 0.5f, mouse.z + 0.5f));
            int key = points.Count * 31 + Width;
            if (pending == null || mouse != pendingMouse || key != pendingKey)
            {
                pending ??= new PreviewMesh();
                pending.Set(new PlayerRoad(shown, Width, floor?.defName).Cells().Keys.Where(domain.Outside));
                pendingMouse = mouse;
                pendingKey = key;
            }
            pending.Draw(new Color(0.35f, 0.95f, 0.45f, 0.35f));
            if (shown.Count > 1) Line(new PlayerRoad(shown, Width, null).Path(), SimpleColor.White);
        }

        private static void Line(List<Vector2> path, SimpleColor color)
        {
            float y = AltitudeLayer.MetaOverlays.AltitudeFor();
            for (int i = 1; i < path.Count; i += 2)
                GenDraw.DrawLineBetween(new Vector3(path[i - 1].x, y, path[i - 1].y), new Vector3(path[i].x, y, path[i].y), color, 0.12f);
        }

        private sealed class PreviewMesh
        {
            private Mesh mesh;
            private readonly List<Vector3> verts = new List<Vector3>();
            private readonly List<int> tris = new List<int>();

            internal void Set(IEnumerable<IntVec3> cells)
            {
                verts.Clear();
                tris.Clear();
                float y = AltitudeLayer.MetaOverlays.AltitudeFor();
                foreach (IntVec3 c in cells)
                {
                    int v = verts.Count;
                    verts.Add(new Vector3(c.x, y, c.z));
                    verts.Add(new Vector3(c.x, y, c.z + 1));
                    verts.Add(new Vector3(c.x + 1, y, c.z + 1));
                    verts.Add(new Vector3(c.x + 1, y, c.z));
                    tris.Add(v); tris.Add(v + 1); tris.Add(v + 2);
                    tris.Add(v); tris.Add(v + 2); tris.Add(v + 3);
                }
                mesh ??= new Mesh { name = "EH Horizon Painter preview" };
                mesh.Clear();
                if (verts.Count == 0) return;
                mesh.indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                mesh.SetVertices(verts);
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateBounds();
            }

            internal void Draw(Color color)
            {
                if (mesh == null || verts.Count == 0) return;
                Graphics.DrawMesh(mesh, Matrix4x4.identity, MaterialPool.MatFrom(BaseContent.WhiteTex, ShaderDatabase.MetaOverlay, color, 3600), 0);
            }
        }
    }

    internal sealed class HorizonPainterWindow : Window
    {
        private readonly Designator_HorizonPainter tool;

        public override Vector2 InitialSize => new Vector2(320f, 330f);

        internal HorizonPainterWindow(Designator_HorizonPainter tool)
        {
            this.tool = tool;
            layer = WindowLayer.GameUI;
            preventCameraMotion = false;
            absorbInputAroundWindow = false;
            closeOnClickedOutside = false;
            closeOnAccept = false;
            closeOnCancel = false;
            doCloseX = true;
            draggable = true;
            forcePause = false;
            onlyOneOfTypeAllowed = true;
            soundAppear = null;
            soundClose = null;
        }

        protected override void SetInitialSizeAndPosition()
        {
            windowRect = new Rect(UI.screenWidth - InitialSize.x - 12f, 110f, InitialSize.x, InitialSize.y).Rounded();
        }

        public override void DoWindowContents(Rect inRect)
        {
            var list = new Listing_Standard();
            list.Begin(inRect);
            Text.Font = GameFont.Medium;
            list.Label("EH_Painter_Tool".Translate());
            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.95f, 0.75f, 0.45f);
            list.Label("EH_Painter_Experimental".Translate());
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            list.Gap(4f);
            Map map = Find.CurrentMap;
            string state = tool.RemoveMode ? "EH_Painter_StateRemove".Translate()
                : tool.Drawing ? "EH_Painter_StateDrawing".Translate(tool.Floor?.LabelCap ?? "?", tool.PointCount - 1)
                : "EH_Painter_StateIdle".Translate();
            list.Label(state);
            list.Label("EH_Painter_Roads".Translate(HorizonPainter.Count(map)));
            Rect row = list.GetRect(28f);
            Widgets.Label(new Rect(row.x, row.y + 4f, 130f, row.height), "EH_Painter_Width".Translate(tool.Width));
            if (Widgets.ButtonText(new Rect(row.x + 140f, row.y, 40f, row.height), "−")) tool.Width = Mathf.Max(PlayerRoad.MinWidth, tool.Width - 1);
            if (Widgets.ButtonText(new Rect(row.x + 186f, row.y, 40f, row.height), "+")) tool.Width = Mathf.Min(PlayerRoad.MaxWidth, tool.Width + 1);
            list.Gap(4f);
            if (list.ButtonText("EH_Painter_Finish".Translate())) tool.Finish();
            row = list.GetRect(30f);
            if (Widgets.ButtonText(new Rect(row.x, row.y, row.width / 2f - 2f, row.height), "EH_Painter_Back".Translate())) tool.TakeBackPoint();
            if (Widgets.ButtonText(new Rect(row.x + row.width / 2f + 2f, row.y, row.width / 2f - 2f, row.height), "EH_Painter_Undo".Translate()))
            {
                if (!HorizonPainter.Undo(map)) Messages.Message("EH_Painter_NothingToUndo".Translate(), MessageTypeDefOf.RejectInput, false);
            }
            list.Gap(4f);
            bool remove = tool.RemoveMode;
            list.CheckboxLabeled("EH_Painter_Remove".Translate(), ref remove);
            if (remove != tool.RemoveMode)
            {
                tool.RemoveMode = remove;
                if (remove) tool.Cancel();
            }
            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.72f, 0.72f, 0.72f);
            list.Label("EH_Painter_Keys".Translate());
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            list.End();
        }

        public override void PostClose()
        {
            base.PostClose();
            if (Designator_HorizonPainter.Current == tool) Find.DesignatorManager.Deselect();
        }
    }

    [StaticConstructorOnStartup]
    internal static class PainterIcon
    {
        internal static readonly Texture2D Texture = ContentFinder<Texture2D>.Get("EndlessHorizon/UI/HorizonPainter", true);
    }
}
