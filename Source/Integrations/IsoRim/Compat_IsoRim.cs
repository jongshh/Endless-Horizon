using System.Collections.Generic;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_IsoRim
    {
        internal const string Owner = "isorim";
        private const string Things = "terrain.things";

        internal const int MinimumApi = 68;

        internal static string Detail { get; private set; } = "";

        private static bool on;
        private static int shownFrame = -1;
        private static bool shown;
        private static float squash = 0.003f, wallHeight = 1.2f;
        private static bool perspective;
        private static bool distanceFog = true;
        private static float viewDistance = 160f;
        private static bool waterStyle = true, effects = true, bridges3D = true;
        private static int optionsFrame = -1000;
        private static bool builtHidden;
        private static float builtWall = -1f;
        private static int builtWater = -1;
        private static int builtBridges = -1;

        internal static string Enable()
        {
            int api = IsoRim.Api.Version;
            if (api < MinimumApi) return "IsoRim Api " + api + " is older than " + MinimumApi;
            if (!HorizonExtensions.RegisterLayer(Owner, typeof(SectionLayer_IsoRimOutside), null, null, false, true))
                return "EH refused the 3D layer";
            if (!HorizonExtensions.ReplaceWithLayer(Owner, Things, typeof(SectionLayer_IsoRimOutside)))
                return Things + " is " + HorizonExtensions.StateOf(Things);
            if (!HorizonExtensions.RegisterDraw(Owner, "before", IsoRimModels.Clear)
                || !HorizonExtensions.RegisterDraw(Owner, "beforeLighting", IsoRimModels.Flush)
                || !HorizonExtensions.RegisterDraw(Owner, "after", IsoRimPlate.Draw))
                return "EH refused the draw stages";
            HorizonInfo.Observe(Owner, (map, id, area) =>
            {
                if (id == "settings" && shown && HorizonInfo.IsActive(map)) HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
            });
            on = true;
            Detail = "IsoRim Api " + api;
            return null;
        }

        internal static bool Shown
        {
            get
            {
                Tick();
                return shown;
            }
        }

        internal static float Squash
        {
            get
            {
                Tick();
                return squash;
            }
        }

        internal static bool Perspective
        {
            get
            {
                Tick();
                return perspective;
            }
        }

        internal static bool DistanceFog
        {
            get
            {
                Tick();
                return distanceFog;
            }
        }

        internal static float ViewDistance
        {
            get
            {
                Tick();
                return viewDistance;
            }
        }

        internal static float WallHeight
        {
            get
            {
                Tick();
                return wallHeight;
            }
        }

        internal static bool WaterStyle
        {
            get
            {
                Tick();
                return waterStyle;
            }
        }

        internal static bool Effects
        {
            get
            {
                Tick();
                return effects;
            }
        }

        internal static bool Bridges3D
        {
            get
            {
                Tick();
                return bridges3D;
            }
        }

        internal static bool BuiltWaterStyle()
        {
            Tick();
            builtWater = waterStyle ? 1 : 0;
            builtBridges = bridges3D ? 1 : 0;
            return waterStyle;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool DrawnWater(TerrainDef terrain) => IsoRim.Api.IsDrawnWater(terrain);

        internal static bool OwnsThings => HorizonExtensions.StateOf(Things) == "replaced:" + Owner;

        internal static bool ModelsOn() => ModelsOption();

        internal static float CardSize() => CardSizeOption() is float f ? Mathf.Clamp(f, 0.3f, 1.5f) : 1f;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool GroundModel(Thing thing, out IsoRim.ThingModelInfo info) =>
            IsoRim.Api.ReadThingModel(thing, IsoRim.ThingModelUse.Ground, out info);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Parts(IsoRim.ModelHandle model, Color tint, string swatch, List<IsoRim.FigureMeshPart> into) =>
            IsoRim.Api.ModelParts(model, tint, swatch, into);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static Color32[] SpritePixels(Texture texture, int size) => IsoRim.Api.ReadSpritePixels(texture, size);

        internal static bool OnScreen(Bounds box) => FigureVisible(box);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool FigureVisible(Bounds box) => IsoRim.Api.FigureVisible(box, Matrix4x4.identity);

        private static object CardSizeOption() => Option("plantCardSize");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Option(string name) => IsoRim.Api.GetOption(name);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ModelsOption() => IsoRim.Api.ModelsOn;

        internal static void BuiltHidden() => builtHidden = true;

        internal static float BuiltWallHeight()
        {
            Tick();
            builtWall = wallHeight;
            return wallHeight;
        }

        private static void Tick()
        {
            if (!on) return;
            int frame = Time.frameCount;
            if (frame == shownFrame) return;
            shownFrame = frame;
            shown = View3DActive();
#if EH_DEV
            if (IsoRimDev.Off) shown = false;
            IsoRimDev.Frame(shown);
#endif
            if (!shown) return;
            squash = Mathf.Max(HeightSquash(), 0.0001f);
            wallHeight = Mathf.Max(WallHeightOption(), 0.01f);
            perspective = ViewPerspective();
            if (frame - optionsFrame >= 30)
            {
                optionsFrame = frame;
                waterStyle = !(Option("waterStyle") is bool styled) || styled;
                effects = !(Option("effects3D") is bool fx) || fx;
                bridges3D = !(Option("bridges3D") is bool raised) || raised;
                if (perspective)
                {
                    distanceFog = !(Option("distanceFog") is bool fog) || fog;
                    viewDistance = Option("viewDistance") is float d ? Mathf.Clamp(d, 40f, 400f) : 160f;
                }
            }
            bool wall = builtWall >= 0f && Mathf.Abs(builtWall - wallHeight) > 0.0001f;
            bool water = builtWater >= 0 && ((builtWater == 1) != waterStyle || waterStyle && (builtBridges == 1) != bridges3D);
            if (!builtHidden && !wall && !water) return;
            builtHidden = false;
            builtWall = wallHeight;
            if (water) builtWater = builtBridges = -1;
            List<Map> maps = Current.Game?.Maps;
            if (maps == null) return;
            for (int i = 0; i < maps.Count; i++)
                if (HorizonInfo.IsActive(maps[i])) HorizonInfo.RequestRefresh(maps[i], Owner, HorizonSpace.Bounds(maps[i]));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool View3DActive() => IsoRim.Api.View3DActive;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float HeightSquash() => IsoRim.Api.HeightSquash;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ViewPerspective() => IsoRim.Api.ViewPerspective;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float WallHeightOption() => IsoRim.Api.WallHeight;
    }
}
