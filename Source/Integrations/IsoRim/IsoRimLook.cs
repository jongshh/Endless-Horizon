using System.Collections.Generic;
using UnityEngine;
using Verse;
using Object = UnityEngine.Object;

namespace EndlessHorizon
{
    internal static class IsoRimLook
    {
        internal const string SolidShader = "EH_IsoSolid";
        internal const string CardShader = "EH_IsoCard";

        internal const float PlantCut = 0.5f;

        internal const float SideCellsHigh = 1.25f;

        internal const float TerrainTileCells = 16f;

        private static Shader shader, cardShader;
        private static bool shaderTried;
        private static readonly int paramsId = Shader.PropertyToID("_EHParams");
        private static readonly Dictionary<Material, Material> cards = new Dictionary<Material, Material>();
        private static readonly Dictionary<Material, Material> models = new Dictionary<Material, Material>();
        private static readonly List<KeyValuePair<Material, Material>> keep = new List<KeyValuePair<Material, Material>>();
        private static int sweptFrame;
        private static Material fog;
        private static readonly Dictionary<ThingDef, Material> caps = new Dictionary<ThingDef, Material>();
        private static readonly Dictionary<ThingDef, Material> sides = new Dictionary<ThingDef, Material>();
        private static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();

        internal static bool Ready
        {
            get
            {
                if (!shaderTried)
                {
                    shaderTried = true;
                    shader = DefDatabase<ShaderDef>.GetNamedSilentFail(SolidShader)?.Shader;
                    cardShader = DefDatabase<ShaderDef>.GetNamedSilentFail(CardShader)?.Shader;
                    if (shader == null || cardShader == null)
                    {
                        Log.ErrorOnce("[Endless Horizon] IsoRim: the shaders " + SolidShader + " and " + CardShader + " did not load; nothing 3D outside.", 0x45484953);
                        shader = null;
                    }
                }
                return shader != null;
            }
        }

        internal static Material Cap(ThingDef rock)
        {
            if (caps.TryGetValue(rock, out Material m)) return m;
            TerrainDef terrain = rock.building?.naturalTerrain;
            Texture tex = terrain?.graphic?.MatSingle?.mainTexture;
            m = tex != null
                ? Make(tex, terrain.DrawColor, "EH_IsoRim_RockCap_" + rock.defName)
                : Make(IsoRimTexture(Ore(rock) ? "IsoRim/Walls/RockOreTop" : "IsoRim/Walls/RockTop"), Shade(RockColor(rock), 1.12f), "EH_IsoRim_RockTop_" + rock.defName);
            caps[rock] = m;
            return m;
        }

        internal static Material Side(ThingDef rock)
        {
            if (sides.TryGetValue(rock, out Material m)) return m;
            m = Make(IsoRimTexture(Ore(rock) ? "IsoRim/Walls/RockOreSide" : "IsoRim/Walls/RockSide"), RockColor(rock), "EH_IsoRim_RockSide_" + rock.defName);
            sides[rock] = m;
            return m;
        }

        internal static bool IsOurs(Material m) => m.shader != null && (m.shader == shader || m.shader == cardShader);

        internal static bool IsCard(Material m) => m != null && m.shader == cardShader;

        internal static Material Card(Material plant)
        {
            if (cards.TryGetValue(plant, out Material m)) return m;
            m = new Material(cardShader);
            m.CopyPropertiesFromMaterial(plant);
            m.name = plant.name + "_EHCard";
            m.SetVector(paramsId, new Vector4(0f, PlantCut, 0f, 0f));
            WindManager.Notify_PlantMaterialCreated(m);
            cards[plant] = m;
            return m;
        }

        internal static Material Model(Material isoRim)
        {
            if (models.TryGetValue(isoRim, out Material m)) return m;
            m = new Material(shader) { mainTexture = isoRim.mainTexture != null ? isoRim.mainTexture : BaseContent.WhiteTex, color = isoRim.color, name = isoRim.name + "_EH" };
            m.SetVector(paramsId, new Vector4(1f, 0.5f, 0f, 0f));
            models[isoRim] = m;
            return m;
        }

        internal static void Sweep()
        {
            int frame = Time.frameCount;
            if (frame - sweptFrame < 600) return;
            sweptFrame = frame;
            keep.Clear();
            foreach (KeyValuePair<Material, Material> kv in models)
            {
                if (kv.Key == null) Object.Destroy(kv.Value);
                else keep.Add(kv);
            }
            if (keep.Count == models.Count) return;
            models.Clear();
            foreach (KeyValuePair<Material, Material> kv in keep) models[kv.Key] = kv.Value;
        }

        internal static Material Fog => fog ??= Make(BaseContent.WhiteTex, FogColor(), "EH_IsoRim_RockFog");

        private static bool Ore(ThingDef rock) => rock.building != null && rock.building.isResourceRock;

        private static Color RockColor(ThingDef rock) => rock.graphicData?.color ?? Color.white;

        private static Color Shade(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);

        private static Color FogColor()
        {
            Color c = MatBases.FogOfWar != null ? MatBases.FogOfWar.color : new Color(0.1f, 0.1f, 0.1f);
            return new Color(c.r, c.g, c.b, 1f);
        }

        private static Texture IsoRimTexture(string path)
        {
            if (!textures.TryGetValue(path, out Texture2D tex))
            {
                tex = ContentFinder<Texture2D>.Get(path, false);
                if (tex == null) Log.Error("[Endless Horizon] IsoRim: its texture " + path + " is gone; outside rock keeps the colour only.");
                textures[path] = tex;
            }
            return tex != null ? tex : BaseContent.WhiteTex;
        }

        private static Material Make(Texture tex, Color color, string name)
        {
            var m = new Material(shader) { mainTexture = tex, color = color, name = name };
            m.SetVector(paramsId, new Vector4(0f, 0.5f, 0f, 0f));
            return m;
        }
    }
}
