using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.Noise;

namespace EndlessHorizon
{
    internal static class RealisticRainRules
    {

        internal const int NorthEast = 0, West = 1, South = 2, SouthWest = 3;

        internal static readonly string[] QuadrantNames = { "north-east", "west", "south", "south-west" };

        internal static int QuadrantOf(int x, int z) => (x < 0 ? West : 0) | (z < 0 ? South : 0);

        internal static bool OneQuadrant(CellRect r) => (r.minX >= 0 || r.maxX < 0) && (r.minZ >= 0 || r.maxZ < 0);

        internal static void TextureSize(int quadrant, int west, int south, int east, int north, out int width, out int height)
        {
            width = (quadrant & West) != 0 ? west : east;
            height = (quadrant & South) != 0 ? south : north;
        }

        internal static int TexelOf(int x, int z, int textureWidth) => (z < 0 ? -1 - z : z) * textureWidth + (x < 0 ? -1 - x : x);

        internal static Vector4 MapSizeOf(int quadrant, int width, int height) =>
            new Vector4(width, height, ((quadrant & West) != 0 ? -1f : 1f) / width, ((quadrant & South) != 0 ? -1f : 1f) / height);

        internal static void Coverage(int w, int h, int reach, int block, out int west, out int south, out int east, out int north)
        {
            west = south = -FloorTo(-reach, block);
            east = FloorTo(w + reach - 1, block) + block;
            north = FloorTo(h + reach - 1, block) + block;
        }

        internal static int FloorTo(int v, int step) => (int)Math.Floor(v / (double)step) * step;

        internal static (int x, int z) MaskCell(int x, int z) => (x < 0 ? -1 : x, z < 0 ? -1 : z);

        internal static Color32 Encode(float water, float wet, bool open, float factor) => new Color32(
            (byte)(Mathf.Clamp01(water) * 255f + 0.5f), (byte)(Mathf.Clamp01(wet) * 255f + 0.5f),
            (byte)(open && factor < 0f ? 255 : 0), (byte)(open && factor != 0f ? 255 : 0));

        internal const double BasinFrequency = 0.045, BasinLacunarity = 2.0, BasinPersistence = 0.5;
        internal const int BasinOctaves = 3;
        internal const float BasinBase = 1f, BasinAmplitude = 0.85f, BasinLow = 0.35f, BasinHigh = 1.8f;

        internal static Perlin BasinNoise(int constantRandSeed) =>
            new Perlin(BasinFrequency, BasinLacunarity, BasinPersistence, BasinOctaves, constantRandSeed, QualityMode.Medium);

        internal static float BasinAt(Perlin noise, int x, int z) =>
            Mathf.Clamp(BasinBase + BasinAmplitude * (float)noise.GetValue(x, 0.0, z), BasinLow, BasinHigh);

        internal const int Buckets = 16, SnowLevels = 3;

        internal static float BucketOf(float basin) => Mathf.Clamp((basin - BasinLow) / (BasinHigh - BasinLow), 0f, 1f) * (Buckets - 1);

        internal static int SnowLevel(float depth) => !(depth > 0.03f) ? 0 : depth < 0.15f ? 1 : 2;

        internal static float Fade(float distance, int band, int end)
        {
            if (float.IsNaN(distance) || distance > end) return 0f;
            if (distance <= band) return 1f;
            float t = (distance - band) / Math.Max(1, end - band);
            return 1f - t * t * (3f - 2f * t);
        }

        internal static readonly string[] FragmentLines =
        {
            "vec2 w = vWorld.xz;",
            "vec4 d = texture(_DataTex, vec2(w.x * u._MapSize.z, 1.0 - w.y * u._MapSize.w));",
            "ivec2 size = ivec2(u._MapSize.xy);",
            "ivec2 cell = clamp(ivec2(floor(w)), ivec2(0), size - 1);",
            "if (texelFetch(_DataTex, ivec2(cell.x, size.y - 1 - cell.y), 0).a < 0.5)",
        };

        internal static readonly string[] VertexLines =
        {
            "vec4 world = push.modelMatrix * vec4(inPosition, 1.0);",
            "vWorld = world.xyz;",
        };

        internal static readonly string[] SnowFragmentLines =
        {
            "vec2 w = vWorld.xz;",
            "vec4 d = texture(_DataTex, vec2(w.x * u._MapSize.z, 1.0 - w.y * u._MapSize.w));",
            "ivec2 size = ivec2(u._MapSize.xy);",
            "ivec2 cell = clamp(ivec2(floor(w)), ivec2(0), size - 1);",
            "if (texelFetch(_DataTex, ivec2(cell.x, size.y - 1 - cell.y), 0).b < 0.5)",
        };

        internal static string FragmentProblem(string text) =>
            ReadsProblem(text, "RR_Puddle.frag.glsl", FragmentLines, "r = standing water, g = wetness, b = open natural water, a = open to the sky");

        internal static string SnowFragmentProblem(string text) =>
            ReadsProblem(text, "RR_Snow.frag.glsl", SnowFragmentLines, "r = snow depth, g = polluted, b = unroofed mask, a = shore/ice sd");

        private const string LodRead = "vec4 d = textureLod(_DataTex, ", LodLevel0 = ", 0.0);";

        internal static string AsRead(string line) =>
            line.StartsWith(LodRead, StringComparison.Ordinal) && line.EndsWith(LodLevel0, StringComparison.Ordinal) && line.Length > LodRead.Length + LodLevel0.Length
                ? "vec4 d = texture(_DataTex, " + line.Substring(LodRead.Length, line.Length - LodRead.Length - LodLevel0.Length) + ");"
                : line;

        private static string ReadsProblem(string text, string file, string[] wantedLines, string meaning)
        {
            if (string.IsNullOrEmpty(text)) return file + " not found";
            var lines = new List<string>();
            foreach (string line in text.Split('\n')) lines.Add(AsRead(line.Trim()));
            foreach (string wanted in wantedLines)
                if (!lines.Contains(wanted)) return file + " changed: " + wanted;
            if (!text.Contains(meaning)) return file + ": the data texture means something else";
            foreach (string line in lines)
            {
                if (line.StartsWith("//", StringComparison.Ordinal)) continue;
                string rest = line.Replace("u._MapSize.xy", "").Replace("vec4 _MapSize;", "");
                if (line == wantedLines[1]) rest = rest.Replace("u._MapSize.z", "").Replace("u._MapSize.w", "");
                if (rest.Contains("_MapSize")) return file + " uses _MapSize elsewhere: " + line;
                string data = line.Replace("uniform sampler2D _DataTex;", "");
                if (line == wantedLines[1] || line == wantedLines[4]) data = "";
                if (data.Contains("_DataTex")) return file + " reads _DataTex elsewhere: " + line;
            }
            return null;
        }

        internal static string VertexProblem(string text)
        {
            if (string.IsNullOrEmpty(text)) return "RR_World.vert.glsl not found";
            var lines = new List<string>();
            foreach (string line in text.Split('\n')) lines.Add(line.Trim());
            foreach (string wanted in VertexLines)
                if (!lines.Contains(wanted)) return "RR_World.vert.glsl changed: " + wanted;
            return null;
        }

        private static bool Calls(CodeInstruction i, MethodBase m) =>
            (i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodBase called && called == m;

        internal static string RegenerateProblem(MethodBase regenerate, MethodBase clipInsideMap, MethodBase materialGetter)
        {
            if (regenerate == null || clipInsideMap == null || materialGetter == null) return "SectionLayer_Puddles members missing";
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(regenerate);
            int clips = 0, materials = 0, subMeshes = 0;
            foreach (CodeInstruction i in code)
            {
                if (Calls(i, clipInsideMap)) clips++;
                if (Calls(i, materialGetter)) materials++;
                if (i.operand is MethodBase m && m.Name == "GetSubMesh") subMeshes++;
            }
            if (clips != 1) return "Regenerate clips " + clips + " times";
            if (materials != 1 || subMeshes != 1) return "Regenerate asks its material " + materials + " times";
            return null;
        }

        private static bool InOrder(List<CodeInstruction> code, params Func<CodeInstruction, bool>[] steps)
        {
            int at = 0;
            foreach (CodeInstruction i in code)
            {
                if (at < steps.Length && steps[at](i)) at++;
            }
            return at == steps.Length;
        }

        private static Func<CodeInstruction, bool> R8(double v) => i => i.opcode == OpCodes.Ldc_R8 && i.operand is double d && d == v;
        private static Func<CodeInstruction, bool> R4(float v) => i => i.opcode == OpCodes.Ldc_R4 && i.operand is float f && f == v;
        private static Func<CodeInstruction, bool> I4(long v) => i => i.LoadsConstant(v);
        private static Func<CodeInstruction, bool> Named(string name) => i => i.operand is MethodBase m && m.Name == name;
        private static Func<CodeInstruction, bool> Made(Type type) => i => i.opcode == OpCodes.Newobj && i.operand is ConstructorInfo c && c.DeclaringType == type;

        internal static string BasinProblem(MethodBase init)
        {
            if (init == null) return "MapComponent_Puddles.Init missing";
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(init);
            bool noise = InOrder(code, R8(BasinFrequency), R8(BasinLacunarity), R8(BasinPersistence), I4(BasinOctaves),
                Named("get_ConstantRandSeed"), I4((int)QualityMode.Medium), Made(typeof(Perlin)));
            if (!noise) return "the basin noise changed";
            bool formula = InOrder(code, R4(BasinBase), R4(BasinAmplitude), Named("GetValue"), R4(BasinLow), R4(BasinHigh), Named("Clamp"),
                i => i.opcode == OpCodes.Stelem_R4);
            return formula ? null : "the basin formula changed";
        }

        internal static string EncodingProblem(MethodBase simulate)
        {
            if (simulate == null) return "MapComponent_Puddles.Simulate missing";
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(simulate);
            int colors = 0;
            foreach (CodeInstruction i in code)
                if (i.operand is ConstructorInfo c && c.DeclaringType == typeof(Color32)) colors++;
            if (colors != 1) return "Simulate makes " + colors + " pixels";
            bool encoded = InOrder(code, R4(255f), R4(0.5f), R4(255f), R4(0.5f), I4(255), I4(255),
                i => i.operand is ConstructorInfo c && c.DeclaringType == typeof(Color32), i => i.opcode == OpCodes.Stelem && Equals(i.operand, typeof(Color32)));
            if (!encoded) return "Simulate encodes its pixels differently";
            bool dirty = code.Exists(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo f && f.Name == "texDirty");
            return dirty ? null : "Simulate no longer marks its texture";
        }

        internal const float LandSd = -0.85f, WaterSd = 0.85f;

        internal static float ShoreSd(float sd, float ice, bool flooded)
        {
            if (sd > 0f && ice > 0.01f)
            {
                float iced = (0.5f - ice) * 3.2f;
                float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.18f, 0.52f, ice));
                return Mathf.Min(sd, Mathf.Lerp(sd, iced, t));
            }
            return flooded ? Mathf.Max(sd, 0.8f) : sd;
        }

        internal static byte ShoreByte(float sd) => (byte)(Mathf.Clamp01((sd + 3f) / 6f) * 255f + 0.5f);

        internal static bool ShoreTakesSnow(float sd) => sd > -0.5f && sd <= 1.6f;

        internal static bool ShoreGivesSnow(float sd) => sd <= 0.1f;

        internal static byte ShoreMean(int sum, int count) => count <= 0 ? (byte)0 : (byte)((sum + count / 2) / count);

        internal static string ShoreProblem(MethodBase updateSnow)
        {
            if (updateSnow == null) return "MapComponent_Puddles.UpdateSnow missing";
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(updateSnow);
            Func<CodeInstruction, bool> Static(string name) => i => i.opcode == OpCodes.Ldsfld && i.operand is FieldInfo f && f.Name == name;
            bool reads = InOrder(code, i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo f && f.Name == "floodComp",
                Static("RiverShoreSd"), Static("RiverIceShare"), Static("FloodCover"));
            if (!reads) return "UpdateSnow reads Realistic Water differently";
            bool formula = InOrder(code, R4(0.01f), R4(0.5f), R4(3.2f), R4(0f), R4(1f), R4(0.18f), R4(0.52f), Named("InverseLerp"),
                Named("SmoothStep"), Named("Lerp"), Named("Min"), R4(0.8f), Named("Max"));
            if (!formula) return "UpdateSnow's shore formula changed";
            bool taken = InOrder(code, R4(-0.5f), R4(1.6f), R4(0.1f), R4(LandSd), R4(WaterSd), R4(3f), R4(6f), Named("Clamp01"));
            return taken ? null : "UpdateSnow takes the snow by the shore differently";
        }

        internal static readonly string[] ReflectionLines =
        {
            "vec2 thingsUv = iso3D ? (gl_FragCoord.xy * u._RR_Refl.zw) : (0.5 + (w - u._RR_ReflCam.xy) * thingsPerWorld);",
            "vec3 feet = texelFetch(_RR_BaseTex, ivec2(cell.x, size.y - 1 - cell.y), 0).rgb * 255.0;",
            "ivec2 a = clamp(i, ivec2(0), size - 1), b = clamp(i + 1, ivec2(0), size - 1);",
            "int y0 = size.y - 1 - a.y, y1 = size.y - 1 - b.y;",
            "int hPack = int(feet.z + 0.5);",
            "float tall1 = float(hPack & 15) * 0.4;",
            "float tall2 = float(hPack >> 4) * 0.4;",
            "float foot = d + float(cell.y) - w.y;",
            "vec4 _RR_Refl; // global: x = how strongly the things picture shows (0 = none; fades out zoomed out)",
            "vec4 _RR_ReflCam; // global: where that picture was taken: xy = its centre (world xz), zw = uv per world unit",
        };

        internal static string ReflectionProblem(string text)
        {
            if (string.IsNullOrEmpty(text)) return "RR_Puddle.frag.glsl not found";
            var lines = new List<string>();
            foreach (string line in text.Split('\n')) lines.Add(line.Trim());
            foreach (string wanted in ReflectionLines)
                if (!lines.Contains(wanted)) return "RR_Puddle.frag.glsl reflects differently: " + wanted;
            int baseReads = 0;
            foreach (string line in lines)
                if (!line.StartsWith("//", StringComparison.Ordinal) && line.Contains("texelFetch(_RR_BaseTex")) baseReads += line.Split("texelFetch(_RR_BaseTex").Length - 1;
            return baseReads == 5 ? null : "RR_Puddle.frag.glsl reads its tree feet " + baseReads + " times";
        }

        internal static string BaseProblem(MethodBase updateBases, MethodBase stampTall)
        {
            if (updateBases == null || stampTall == null) return "ReflectionCapture.UpdateBases or StampTall missing";
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(updateBases);
            Func<CodeInstruction, bool> Field(string name) => i => i.operand is FieldInfo f && f.Name == name;
            bool plants = InOrder(code, I4(27), Named("ThingsInGroup"), Field("maxMeshCount"), I4(2), Named("get_IsTree"), R4(2.2f), R4(1.6f),
                Named("LerpThroughRange"), R4(0.55f), Named("get_Position"), Field("drawOffset"), Named("RoundToInt"), R4(0.5f),
                Named("FloorToInt"), Named("FloorToInt"), R4(0.65f), R4(0.85f), I4(-1), i => Calls(i, stampTall));
            if (!plants) return "UpdateBases stamps its plants differently";
            bool stamp = InOrder(PatchProcessor.GetOriginalInstructions(stampTall), I4(255), Named("CeilToInt"), R4(0.4f), Named("RoundToInt"),
                I4(1), I4(15), Named("Clamp"));
            return stamp ? null : "StampTall changed";
        }

        internal static void StampTall(Color32[] dst, int sx, int sz, int x0, int x1, int footZ, int trunkX, float h)
        {
            int rows = Mathf.Min(footZ, Mathf.Min(255, Mathf.CeilToInt(h)));
            byte tall = (byte)Mathf.Clamp(Mathf.RoundToInt(h / 0.4f), 1, 15);
            if (trunkX >= 0) dst[footZ * sx + trunkX].a = 255;
            else
                for (int x = x0; x <= x1; x++) dst[footZ * sx + x].a = 255;
            int top = Mathf.Min(sz - 1, Mathf.FloorToInt(footZ + h));
            for (int z = footZ + 1; z <= top; z++)
                for (int x = x0; x <= x1; x++) dst[z * sx + x].a = 255;
            for (int l = 1; l <= rows; l++)
            {
                int row = (footZ - l) * sx;
                for (int x = x0; x <= x1; x++)
                {
                    ref Color32 c = ref dst[row + x];
                    if (c.r == 0 || l < c.r)
                    {
                        c.g = c.r;
                        c.r = (byte)l;
                        c.b = (byte)((c.b << 4) | tall);
                    }
                    else if (l == c.r)
                    {
                        if (tall > (c.b & 0xF)) c.b = (byte)((c.b & 0xF0) | tall);
                    }
                    else if (c.g == 0 || l < c.g)
                    {
                        c.g = (byte)l;
                        c.b = (byte)((c.b & 0xF) | (tall << 4));
                    }
                    else if (l == c.g && tall > c.b >> 4) c.b = (byte)((c.b & 0xF) | (tall << 4));
                }
            }
        }

        internal static bool StampPlant(Color32[] dst, int sx, int sz, int x, int z, bool tree, int maxMeshCount, FloatRange visualSize,
            float growth, Vector2 drawSize, Vector3 drawOffset)
        {
            if (maxMeshCount > 2 && !tree) return false;
            float least = tree ? 1.6f : 2.2f;
            if (visualSize.max * drawSize.y < least) return false;
            float size = visualSize.LerpThroughRange(growth);
            float tall = size * drawSize.y;
            if (tall < least) return false;
            float half = size * drawSize.x * 0.55f;
            int footZ = Mathf.Clamp(Mathf.RoundToInt(z + drawOffset.z), 0, sz - 1);
            float centre = x + 0.5f + drawOffset.x;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(centre - half)), x1 = Mathf.Min(sx - 1, Mathf.FloorToInt(centre + half));
            StampTall(dst, sx, sz, x0, x1, footZ, tree ? Mathf.Clamp(x, 0, sx - 1) : -1, tree ? tall * 0.85f : tall * 0.65f);
            return true;
        }
    }

    internal sealed class RealisticRainTable
    {
        private int kinds;
        private double[] waterSum = new double[0], waterWeight = new double[0], wetSum = new double[0], wetCount = new double[0];
        private float[] water = new float[0], wet = new float[0];
        private bool[] filled = new bool[0];
        private int[] use = new int[0];
        private float[] factors = new float[0];

        private const int Slots = RealisticRainRules.SnowLevels + 1;

        internal int Samples { get; private set; }

        internal void Start(IReadOnlyList<float> kindFactors)
        {
            kinds = kindFactors.Count;
            int slots = kinds * Slots, cells = slots * RealisticRainRules.Buckets;
            if (waterSum.Length < cells)
            {
                waterSum = new double[cells];
                waterWeight = new double[cells];
                water = new float[cells];
            }
            else
            {
                Array.Clear(waterSum, 0, cells);
                Array.Clear(waterWeight, 0, cells);
            }
            if (wetSum.Length < slots)
            {
                wetSum = new double[slots];
                wetCount = new double[slots];
                wet = new float[slots];
                filled = new bool[slots];
                use = new int[kinds * RealisticRainRules.SnowLevels];
            }
            else
            {
                Array.Clear(wetSum, 0, slots);
                Array.Clear(wetCount, 0, slots);
            }
            if (use.Length < kinds * RealisticRainRules.SnowLevels) use = new int[kinds * RealisticRainRules.SnowLevels];
            if (factors.Length < kinds) factors = new float[kinds];
            for (int k = 0; k < kinds; k++) factors[k] = kindFactors[k];
            Samples = 0;
        }

        internal void Add(int kind, int snow, float bucket, float waterNow, float wetNow)
        {
            if ((uint)kind >= (uint)kinds || (uint)snow >= RealisticRainRules.SnowLevels) return;
            bucket = !(bucket >= 0f) ? 0f : Math.Min(bucket, RealisticRainRules.Buckets - 1);
            int k0 = Math.Min((int)bucket, RealisticRainRules.Buckets - 2);
            float t = bucket - k0;
            int b =(kind * Slots + snow) * RealisticRainRules.Buckets + k0;
            waterSum[b] += waterNow * (1f - t);
            waterWeight[b] += 1f - t;
            waterSum[b + 1] += waterNow * t;
            waterWeight[b + 1] += t;
            int s = kind * Slots + snow;
            wetSum[s] += wetNow;
            wetCount[s] += 1f;
            Samples++;
        }

        internal void Finish()
        {
            const int n = RealisticRainRules.Buckets;
            for (int kind = 0; kind < kinds; kind++)
            {
                int all = kind * Slots + RealisticRainRules.SnowLevels;
                for (int snow = 0; snow < RealisticRainRules.SnowLevels; snow++)
                {
                    int from = (kind * Slots + snow) * n, to = all * n;
                    for (int k = 0; k < n; k++)
                    {
                        waterSum[to + k] += waterSum[from + k];
                        waterWeight[to + k] += waterWeight[from + k];
                    }
                    wetSum[all] += wetSum[kind * Slots + snow];
                    wetCount[all] += wetCount[kind * Slots + snow];
                }
                for (int s = 0; s < Slots; s++) Settle(kind * Slots + s);
            }
            for (int kind = 0; kind < kinds; kind++)
            {
                for (int snow = 0; snow < RealisticRainRules.SnowLevels; snow++)
                {
                    int found = Pick(kind, snow);
                    if (found < 0)
                    {
                        int best = -1;
                        float gap = float.MaxValue;
                        for (int other = 0; other < kinds; other++)
                        {
                            if (other == kind || Pick(other, snow) < 0) continue;
                            float d = Math.Abs(factors[other] - factors[kind]);
                            if (d < gap) { gap = d; best = other; }
                        }
                        found = best < 0 ? -1 : Pick(best, snow);
                    }
                    use[kind * RealisticRainRules.SnowLevels + snow] = found;
                }
            }
        }

        private int Pick(int kind, int snow)
        {
            int own = kind * Slots + snow, all = kind * Slots + RealisticRainRules.SnowLevels;
            return filled[own] ? own : filled[all] ? all : -1;
        }

        private void Settle(int slot)
        {
            const int n = RealisticRainRules.Buckets;
            int at = slot * n;
            filled[slot] = wetCount[slot] > 0f;
            wet[slot] = filled[slot] ? (float)(wetSum[slot] / wetCount[slot]) : 0f;
            int last = -1;
            for (int k = 0; k < n; k++)
            {
                if (waterWeight[at + k] <= 1e-4) continue;
                water[at + k] = (float)(waterSum[at + k] / waterWeight[at + k]);
                if (last < 0) for (int j = 0; j < k; j++) water[at + j] = water[at + k];
                else
                    for (int j = last + 1; j < k; j++) water[at + j] = water[at + last] + (water[at + k] - water[at + last]) * (j - last) / (k - last);
                last = k;
            }
            if (last < 0) for (int k = 0; k < n; k++) water[at + k] = 0f;
            else for (int k = last + 1; k < n; k++) water[at + k] = water[at + last];
        }

        internal int SlotFor(int kind, int snow) =>
            (uint)kind < (uint)kinds && (uint)snow < RealisticRainRules.SnowLevels ? use[kind * RealisticRainRules.SnowLevels + snow] : -1;

        internal float Water(int slot, float bucket)
        {
            if (slot < 0) return 0f;
            bucket = !(bucket >= 0f) ? 0f : Math.Min(bucket, RealisticRainRules.Buckets - 1);
            int k0 = Math.Min((int)bucket, RealisticRainRules.Buckets - 2), at = slot * RealisticRainRules.Buckets + k0;
            float t = bucket - k0;
            return water[at] + (water[at + 1] - water[at]) * t;
        }

        internal float Wet(int slot) => slot < 0 ? 0f : wet[slot];
    }
}
