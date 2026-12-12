using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class RealisticWaterBank
    {
        internal const string Owner = "realisticwater", Step = Owner + ".bank";
        private const int Block = 32, RowsPerStep = 16, WaitFrames = 600;
        private const double ReadStepMs = 0.75;

        internal static string Detail { get; private set; } = "off: not set up";
        private static bool on, broken;

        private delegate bool BlendFn(TerrainDef t, out TerrainDef a, out TerrainDef b);

        private static Type snapType, matInfoType;
        private static MethodInfo buildWorker, snapshotBlends, soft;
        private static BlendFn blend;
        private static Func<TerrainDef, TerrainDef, bool> iceOver, waterFloor;
        private static Func<TerrainDef, bool> highRiver;
        private static FieldInfo shadowY, bankMat;
        private static FieldInfo infoGraphic, infoMat, infoTex, infoColor;
        private static readonly Dictionary<string, FieldInfo> snapFields = new Dictionary<string, FieldInfo>();
        private static readonly Dictionary<string, FieldInfo> resultFields = new Dictionary<string, FieldInfo>();
        private static int fieldId, cellsId, bedId, seaId, toxId, tintId, sizeId, bandId;

        private static readonly (string name, Type type)[] SnapNeeds =
        {
            ("sx", typeof(int)), ("sz", typeof(int)), ("n", typeof(int)), ("seed", typeof(int)), ("worldSeed", typeof(int)),
            ("shadowY", typeof(float)), ("mapRiverWidth", typeof(float)), ("biomePlantDensity", typeof(float)),
            ("rockCols", typeof(Color[])), ("topT", typeof(TerrainDef[])), ("baseT", typeof(TerrainDef[])),
            ("hasFoundation", typeof(bool[])), ("hasEdifice", typeof(bool[])), ("isNaturalRock", typeof(bool[])),
            ("hasPlant", typeof(bool[])), ("isTree", typeof(bool[])), ("isFloored", typeof(bool[])),
            ("settingRocks", typeof(bool)), ("settingLogs", typeof(bool)), ("settingReeds", typeof(bool)),
            ("settingMarshPlants", typeof(bool)), ("settingLakePlants", typeof(bool)), ("settingSeaStacks", typeof(bool)),
            ("blends", null), ("matInfo", null),
        };

        private static readonly (string name, Type type)[] ResultNeeds =
        {
            ("anyWater", typeof(bool)), ("bankDef", typeof(TerrainDef)), ("kind", typeof(byte[])), ("marshC", typeof(byte[])),
            ("alien", typeof(float[])), ("bsd", typeof(float[])), ("coast", typeof(bool[])), ("seaNear", typeof(bool[])),
            ("seaRiver", typeof(bool[])), ("realSea", typeof(bool[])), ("pf", typeof(Color32[])), ("pc", typeof(Color32[])),
            ("pb", typeof(Color32[])), ("ps", typeof(Color32[])), ("pst", typeof(Color32[])),
            ("pv", typeof(Color32[])), ("plumeReach", typeof(float)),
        };

        internal static string Enable(Type compType)
        {
            on = false;
            try
            {
                string problem = Shape(compType);
                if (problem != null)
                {
                    Detail = "off: " + problem;
                    return problem;
                }
                fieldId = Shader.PropertyToID("_RRiv_Field");
                cellsId = Shader.PropertyToID("_RRiv_Cells");
                bedId = Shader.PropertyToID("_RRiv_Bed");
                seaId = Shader.PropertyToID("_RRiv_Sea");
                toxId = Shader.PropertyToID("_RRiv_Tox");
                tintId = Shader.PropertyToID("_RRiv_StoneTint");
                sizeId = Shader.PropertyToID("_RRiv_MapSize");
                bandId = Shader.PropertyToID("_RRiv_BandInfo");
                if (!HorizonExtensions.RegisterBuildStep(Owner, Step, BuildSteps, new[] { "terrain.base" })
                    || !HorizonExtensions.RegisterDraw(Owner, "afterTerrain", Draw))
                {
                    Detail = "off: registration refused";
                    return "registration refused";
                }
                HorizonInfo.Observe(Owner, Changed);
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Realistic Water's bank outside the map could not be set up and stays off. " + ex);
                Detail = "off: setup failed";
                return "setup failed: " + ex.GetType().Name;
            }
            on = true;
            Detail = "on: its bank (soil, gravel, stone) continues outside, by its own build";
            return null;
        }

        internal static string Shape(Type compType)
        {
            if (compType == null) return "Realistic Water's map component not found";
            snapType = AccessTools.Inner(compType, "BuildSnapshot");
            Type resultType = AccessTools.Inner(compType, "BuildResult");
            matInfoType = AccessTools.Inner(compType, "TerrainMatInfo");
            if (snapType == null || resultType == null || matInfoType == null) return "its build data types not found";
            buildWorker = AccessTools.Method(compType, "BuildWorker", new[] { snapType });
            if (buildWorker == null || !buildWorker.IsStatic || buildWorker.ReturnType != resultType) return "its build (BuildWorker) not as read";
            snapshotBlends = AccessTools.Method(compType, "SnapshotBlends", Type.EmptyTypes);
            if (snapshotBlends == null || !snapshotBlends.IsStatic) return "its blend table (SnapshotBlends) not as read";
            soft = AccessTools.Method(compType, "Soft", new[] { typeof(TerrainDef) });
            if (soft == null || soft.IsStatic || soft.ReturnType != typeof(bool)) return "its soft ground rule (Soft) not as read";
            MethodInfo blendMethod = AccessTools.Method(compType, "Blend", new[] { typeof(TerrainDef), typeof(TerrainDef).MakeByRefType(), typeof(TerrainDef).MakeByRefType() });
            MethodInfo ice = AccessTools.Method(compType, "IceOver", new[] { typeof(TerrainDef), typeof(TerrainDef) });
            MethodInfo floor = AccessTools.Method(compType, "WaterFloor", new[] { typeof(TerrainDef), typeof(TerrainDef) });
            MethodInfo high = AccessTools.Method(compType, "HighRiver", new[] { typeof(TerrainDef) });
            if (blendMethod == null || ice == null || floor == null || high == null
                || !blendMethod.IsStatic || !ice.IsStatic || !floor.IsStatic || !high.IsStatic)
                return "its terrain rules (Blend, IceOver, WaterFloor, HighRiver) not as read";
            blend = (BlendFn)Delegate.CreateDelegate(typeof(BlendFn), blendMethod);
            iceOver = (Func<TerrainDef, TerrainDef, bool>)Delegate.CreateDelegate(typeof(Func<TerrainDef, TerrainDef, bool>), ice);
            waterFloor = (Func<TerrainDef, TerrainDef, bool>)Delegate.CreateDelegate(typeof(Func<TerrainDef, TerrainDef, bool>), floor);
            highRiver = (Func<TerrainDef, bool>)Delegate.CreateDelegate(typeof(Func<TerrainDef, bool>), high);
            shadowY = AccessTools.Field(compType, "ShadowY");
            if (shadowY == null || !shadowY.IsStatic || shadowY.FieldType != typeof(float)) return "its shadow altitude not as read";
            Type layerType = compType.Assembly.GetType("RealisticRivers.SectionLayer_RiverBank");
            bankMat = layerType == null ? null : AccessTools.Field(layerType, "Mat");
            if (bankMat == null || !bankMat.IsStatic || bankMat.FieldType != typeof(Material)) return "its bank material not found";
            infoGraphic = AccessTools.Field(matInfoType, "hasGraphic");
            infoMat = AccessTools.Field(matInfoType, "hasMat");
            infoTex = AccessTools.Field(matInfoType, "texId");
            infoColor = AccessTools.Field(matInfoType, "color");
            if (infoGraphic?.FieldType != typeof(bool) || infoMat?.FieldType != typeof(bool) || infoTex?.FieldType != typeof(int) || infoColor?.FieldType != typeof(Color))
                return "its terrain material info not as read";
            snapFields.Clear();
            foreach ((string name, Type type) in SnapNeeds)
            {
                FieldInfo f = AccessTools.Field(snapType, name);
                if (f == null || (type != null && f.FieldType != type)) return "its build input lacks " + name;
                snapFields[name] = f;
            }
            if (!typeof(IDictionary).IsAssignableFrom(snapFields["matInfo"].FieldType)) return "its build input's matInfo is not a table";
            resultFields.Clear();
            foreach ((string name, Type type) in ResultNeeds)
            {
                FieldInfo f = AccessTools.Field(resultType, name);
                if (f == null || f.FieldType != type) return "its build result lacks " + name;
                resultFields[name] = f;
            }
            return null;
        }

        internal sealed class Bank
        {
            internal sealed class Piece
            {
                internal CellRect Rect;
                internal Mesh Mesh;
            }

            internal readonly List<Piece> Pieces = new List<Piece>();
            internal Texture2D[] Textures = new Texture2D[0];
            internal Material Material;
            internal int MinX, MinZ, Painted, Quads;
            internal int Lift, PlayMinZ;
            internal Vector4 Band = new Vector4(float.NaN, 0f, 0f, 0f);

            internal void Destroy()
            {
                foreach (Piece p in Pieces) if (p.Mesh != null) UnityEngine.Object.Destroy(p.Mesh);
                Pieces.Clear();
                foreach (Texture2D t in Textures) if (t != null) UnityEngine.Object.Destroy(t);
                Textures = new Texture2D[0];
                if (Material != null) UnityEngine.Object.Destroy(Material);
                Material = null;
            }
        }

        private static readonly StepResult<Bank> banks = new StepResult<Bank>(b => b.Destroy());

        private sealed class MapWork
        {
            internal bool WaitingForRw;
            internal Task Running;
            internal Job RunningJob;
            internal Job Done;
            internal int Generation;
        }

        private static readonly ConditionalWeakTable<Map, MapWork> works = new ConditionalWeakTable<Map, MapWork>();

        private sealed class Job
        {
            internal object Input;
            internal int Sx, Sz, MinX, MinZ, W, H, Generation;
            internal int Lift, PlayMinZ;
            internal bool[] Shown;
            internal HashSet<TerrainDef> RiverDefs;
            internal readonly List<RealisticWaterRiver.OverlayPart> Overlay = new List<RealisticWaterRiver.OverlayPart>();
            internal TerrainDef[] Top, Base;
            internal bool[] Foundation, Edifice, Polluted, Floored, Frozen;
            internal bool River, Tide;
            internal Dictionary<TerrainDef, bool> Soft, Blends;
            internal Dictionary<(TerrainDef, TerrainDef), bool> WaterLaid;
            internal float Y;
            internal double ReadMs, ReadLongestMs;
            internal int ReadSteps, ReadLongestStep, ReadLongestGc;
            internal bool AnyWater;
            internal TerrainDef BankDef;
            internal Color32[] Field, Cells, Bed, Sea, Tox, Tint;
            internal Color32[][] RiverPx;
            internal double RiverMs;
            internal readonly List<(CellRect rect, List<Vector3> verts, List<int> tris)> Pieces = new List<(CellRect, List<Vector3>, List<int>)>();
            internal int Painted, Quads;
            internal int StoneOutside, StoneInside, PaintedInside;
            internal double WorkerMs;
            internal RealisticWaterSheets.Input SheetsIn;
            internal RealisticWaterSheets.Output Sheets;
            internal Exception SheetsError;
            internal double SheetsMs;
        }

        private static IEnumerable<bool> BuildSteps(Map map)
        {
            if (!on || broken || !Compat_RealisticWater.Presenting())
            {
                Made(map, null, null, null);
                yield break;
            }
            MapComponent comp = Compat_RealisticWater.CompOf(map);
            if (comp == null)
            {
                Made(map, null, null, null);
                yield break;
            }
            RealisticWaterRiver.Adopt(map);
            MapWork w = works.GetValue(map, _ => new MapWork());
            Bank kept = banks.Latest(map);
            RealisticWaterRiver.Rivers keptRivers = RealisticWaterRiver.Results.Latest(map);
            RealisticWaterSheets.Sheets keptSheets = RealisticWaterSheets.Results.Latest(map);
            if (!Compat_RealisticWater.Built(comp))
            {
                w.WaitingForRw = true;
                Made(map, kept, keptRivers, keptSheets);
                Report(map, "waiting for Realistic Water's first build of the map");
                yield break;
            }
            w.WaitingForRw = false;
            if (!Compat_RealisticWater.HasWater(comp))
            {
                Made(map, null, null, null);
                Report(map, "Realistic Water found no water on the map: no bank of its own to continue");
                yield break;
            }
            FieldShape shape = FieldShape.Of(map);
            if (shape.W <= 0 || shape.H <= 0 || shape.Ring <= 0)
            {
                Made(map, null, null, null);
                Report(map, "left out: no ring");
                yield break;
            }
            CellRect box = shape.Bounds, playable = CellRect.Empty;
            bool region = !Compat_RealisticWater.RectangleArea(map, shape);
            if (region && !Compat_RealisticWater.RegionBox(map, shape, out box, out playable))
            {
                Made(map, null, null, null);
                Report(map, "left out: no playable area");
                yield break;
            }

            Job done = w.Done;
            w.Done = null;
            if (done != null && done.MinX == box.minX && done.MinZ == box.minZ && done.Sx == box.Width && done.Sz == box.Height
                && (done.Shown != null) == region)
            {
                foreach (bool step in Finish(map, done)) yield return step;
                yield break;
            }

            var clock = new Stopwatch();
            var holder = new Job[1];
            double longest = 0, total = 0;
            int stepNo = 0, longestNo = -1, longestGc = 0;
            using (IEnumerator<bool> read = Read(map, comp, shape, box, region ? playable.minZ : -1, holder).GetEnumerator())
            {
                while (true)
                {
                    int gcBefore = GC.CollectionCount(0);
                    clock.Restart();
                    bool more;
                    try
                    {
                        more = read.MoveNext();
                    }
                    catch (Exception ex)
                    {
                        Fail("reading the ring for its build", ex);
                        Made(map, kept, keptRivers, keptSheets);
                        yield break;
                    }
                    double ms = clock.Elapsed.TotalMilliseconds;
                    if (ms > longest)
                    {
                        longest = ms;
                        longestNo = stepNo;
                        longestGc = GC.CollectionCount(0) - gcBefore;
                    }
                    stepNo++;
                    total += ms;
                    if (!more) break;
                    yield return false;
                }
            }
            Job job = holder[0];
            job.ReadMs = total;
            job.ReadLongestMs = longest;
            job.ReadSteps = stepNo;
            job.ReadLongestStep = longestNo;
            job.ReadLongestGc = longestGc;
            job.Generation = ++w.Generation;
            w.RunningJob = job;
            w.Running = Task.Run(() => Work(job));
            Made(map, kept, keptRivers, keptSheets);
        }

        private static void Made(Map map, Bank bank, RealisticWaterRiver.Rivers rivers, RealisticWaterSheets.Sheets sheets)
        {
            banks.Made(map, bank);
            RealisticWaterRiver.Results.Made(map, rivers);
            RealisticWaterSheets.Results.Made(map, sheets);
        }

        private static IEnumerable<bool> Finish(Map map, Job job)
        {
            var clock = new Stopwatch();
            double longest = 0, total = 0;
            void Lap()
            {
                double ms = clock.Elapsed.TotalMilliseconds;
                longest = Math.Max(longest, ms);
                total += ms;
            }
            RealisticWaterRiver.Rivers rivers = null;
            if (job.AnyWater && job.RiverPx != null && RealisticWaterRiver.On)
            {
                rivers = new RealisticWaterRiver.Rivers
                {
                    W = job.W, H = job.H, Sx = job.Sx, Sz = job.Sz, Region = job.Shown != null, Lift = job.Lift, PlayMinZ = job.PlayMinZ,
                };
                bool whole = false;
                try
                {
                    for (int i = 0; i < job.RiverPx.Length; i++)
                    {
                        if (job.RiverPx[i] == null) continue;
                        clock.Restart();
                        rivers.Textures[i] = RiverTexture(i, job.Sx, job.Sz, job.RiverPx[i]);
                        rivers.Made++;
                        Lap();
                        yield return false;
                    }
                    if (rivers.Region)
                        foreach (double ms in RealisticWaterRiver.MakeOverlay(rivers, job.Overlay))
                        {
                            total += ms;
                            longest = Math.Max(longest, ms);
                            yield return false;
                        }
                    whole = true;
                }
                finally
                {
                    if (!whole) rivers.Destroy();
                }
            }
            RealisticWaterRiver.Results.Made(map, rivers);
            double riverMs = total;
            RealisticWaterSheets.Sheets sheets = null;
            if (job.SheetsError != null) RealisticWaterSheets.Fail("its sheets over the ring", job.SheetsError);
            else if (job.Sheets != null && RealisticWaterSheets.On)
            {
                var holder = new RealisticWaterSheets.Sheets[1];
                foreach (bool step in RealisticWaterSheets.Make(map, job.Sheets, job.SheetsIn, job.SheetsMs, job.ReadSteps, job.ReadLongestMs, holder))
                    yield return step;
                sheets = holder[0];
                yield return false;
            }
            RealisticWaterSheets.Results.Made(map, sheets);
            if (!job.AnyWater || job.Painted == 0)
            {
                banks.Made(map, null);
                Report(map, $"no bank outside (worker {N(job.WorkerMs)} ms)" + RiverNote(rivers, job, riverMs));
                yield break;
            }
            var bank = new Bank { MinX = job.MinX, MinZ = job.MinZ, Painted = job.Painted, Quads = job.Quads, Lift = job.Lift, PlayMinZ = job.PlayMinZ };
            bool handed = false;
            try
            {
                clock.Restart();
                var textures = new List<Texture2D>();
                var template = (Material)bankMat.GetValue(null);
                Material material = new Material(template);
                material.name = "EndlessHorizon_RW_Bank";
                material.renderQueue = template.renderQueue;
                bank.Material = material;
                material.SetVector(sizeId, new Vector4(job.Sx, job.Sz + job.Lift, 1f / job.Sx, 1f / job.Sz));
                Lap();
                yield return false;
                foreach ((int id, Color32[] px, string name, FilterMode filter) in new[]
                {
                    (fieldId, job.Field, "Field", FilterMode.Bilinear), (cellsId, job.Cells, "Cells", FilterMode.Point),
                    (bedId, job.Bed, "Bed", FilterMode.Bilinear), (seaId, job.Sea, "Sea", FilterMode.Bilinear),
                    (toxId, job.Tox, "Tox", FilterMode.Bilinear), (tintId, job.Tint, "StoneTint", FilterMode.Bilinear),
                })
                {
                    clock.Restart();
                    Texture2D t = px == null ? null : Texture(name, job.Sx, job.Sz, px, filter, job.Lift > 0);
                    if (t != null) textures.Add(t);
                    bank.Textures = textures.ToArray();
                    material.SetTexture(id, t != null ? (Texture)t : Compat_RealisticWater.Clear());
                    Lap();
                    yield return false;
                }
                clock.Restart();
                int made = 0;
                foreach ((CellRect rect, List<Vector3> verts, List<int> tris) in job.Pieces)
                {
                    var mesh = new Mesh { name = "EndlessHorizon_RW_Bank" };
                    mesh.SetVertices(verts);
                    mesh.SetIndices(tris.ToArray(), MeshTopology.Triangles, 0);
                    mesh.RecalculateBounds();
                    bank.Pieces.Add(new Bank.Piece { Rect = rect, Mesh = mesh });
                    if (++made % 16 == 0)
                    {
                        Lap();
                        yield return false;
                        clock.Restart();
                    }
                }
                Lap();
                handed = true;
                banks.Made(map, bank);
            }
            finally
            {
                if (!handed) bank.Destroy();
            }
            Report(map, $"{job.Painted} cells outside in {job.Pieces.Count} pieces ({job.Quads} quads), mostly stone {job.StoneOutside} "
                + $"(the map's side of the same build: {job.StoneInside} of {job.PaintedInside}), ring {job.Sx}x{job.Sz}; "
                + $"read {N(job.ReadMs)} ms (longest step {N(job.ReadLongestMs)}), worker {N(job.WorkerMs)} ms (its own thread), "
                + $"textures and meshes {N(total)} ms (longest step {N(longest)})"
                + (job.BankDef != null ? ", bank " + job.BankDef.defName : "") + RiverNote(rivers, job, riverMs));
#if EH_DEV
            Log.Message($"{IntegrationLog.Prefix}EH_RWBANK map={map.uniqueID} painted={job.Painted} stone={job.StoneOutside} "
                + $"insidePainted={job.PaintedInside} insideStone={job.StoneInside} pieces={job.Pieces.Count} quads={job.Quads} "
                + $"ring={job.Sx}x{job.Sz} readMs={N(job.ReadMs)} readLongestMs={N(job.ReadLongestMs)} readSteps={job.ReadSteps} "
                + $"readLongestStep={job.ReadLongestStep} readLongestGc={job.ReadLongestGc} workerMs={N(job.WorkerMs)} "
                + $"finishMs={N(total)} finishLongestMs={N(longest)} bank={job.BankDef?.defName ?? "-"} "
                + $"riverTextures={rivers?.Made ?? 0} riverWorkerMs={N(job.RiverMs)} riverFinishMs={N(riverMs)}");
#endif
        }

        private static string RiverNote(RealisticWaterRiver.Rivers rivers, Job job, double ms) => rivers == null ? ""
            : $"; river data {rivers.Made} textures (worker {N(job.RiverMs)} ms, textures {N(ms)} ms)"
            + (rivers.Region ? $"; a level band's ring: lifted {rivers.Lift} cells, its river in {rivers.Overlay.Count} pieces of its own "
                + $"({rivers.OverlayQuads} quads, {rivers.OverlayFans} fans)" : "");

        private static IEnumerable<bool> Read(Map map, MapComponent comp, FieldShape shape, CellRect b, int playMinZ, Job[] made)
        {
            int sx = b.Width, sz = b.Height, n = sx * sz;
            bool region = playMinZ >= 0;
            var job = new Job
            {
                Sx = sx, Sz = sz, MinX = b.minX, MinZ = b.minZ, W = shape.W, H = shape.H,
                Lift = region ? Compat_RealisticWater.LiftFor(shape.H, shape.Ring, sz) : 0, PlayMinZ = Math.Max(playMinZ, 0),
                Shown = region ? new bool[n] : null,
                RiverDefs = region && RealisticWaterRiver.On ? RealisticWaterRiver.RiverDefSet() : null,
                Top = new TerrainDef[n], Base = new TerrainDef[n],
                Foundation = new bool[n], Edifice = new bool[n], Polluted = new bool[n], Floored = new bool[n], Frozen = new bool[n],
                River = RealisticWaterRiver.On, Tide = RealisticWaterRiver.Tide(comp),
                Soft = new Dictionary<TerrainDef, bool>(), Blends = new Dictionary<TerrainDef, bool>(),
                WaterLaid = new Dictionary<(TerrainDef, TerrainDef), bool>(),
                Y = Altitudes.AltitudeFor((AltitudeLayer)2) + 0.01f,
            };
            var rock = new bool[n];
            var rowTop = new TerrainDef[sx];
            var rowBase = new TerrainDef[sx];
            var rowRock = new float[sx];
            var rowPol = new float[sx];
            var rowIce = new float[sx];
            float[] rowShown = region ? new float[sx] : null;
            var seen = new List<TerrainDef> { TerrainDefOf.Gravel, TerrainDefOf.Sand };
            var known = new HashSet<TerrainDef>(seen);
            RealisticWaterSheets.Input sheets = RealisticWaterSheets.Begin(sx, n);
            var rows = Stopwatch.StartNew();
            for (int z = 0; z < sz; z++)
            {
                var row = new CellRect(b.minX, b.minZ + z, sx, 1);
#if EH_DEV
                var probe = Stopwatch.StartNew();
                bool ok = HorizonWorld.CopyTerrain(map, "terrain.top", row, rowTop);
                ProbeSlow("terrain.top", z, probe);
                ok = ok && HorizonWorld.CopyTerrain(map, "terrain.base", row, rowBase);
                ProbeSlow("terrain.base", z, probe);
                ok = ok && HorizonWorld.Copy(map, "surface.rock", row, rowRock);
                ProbeSlow("surface.rock", z, probe);
                ok = ok && HorizonWorld.Copy(map, "surface.polluted", row, rowPol);
                ProbeSlow("surface.polluted", z, probe);
                ok = ok && HorizonWorld.Copy(map, "surface.frozen", row, rowIce);
                ProbeSlow("surface.frozen", z, probe);
                ok = ok && (rowShown == null || HorizonWorld.Copy(map, "space.outside", row, rowShown));
                if (!ok)
#else
                if (!HorizonWorld.CopyTerrain(map, "terrain.top", row, rowTop) || !HorizonWorld.CopyTerrain(map, "terrain.base", row, rowBase)
                    || !HorizonWorld.Copy(map, "surface.rock", row, rowRock) || !HorizonWorld.Copy(map, "surface.polluted", row, rowPol)
                    || !HorizonWorld.Copy(map, "surface.frozen", row, rowIce)
                    || rowShown != null && !HorizonWorld.Copy(map, "space.outside", row, rowShown))
#endif
                    throw new InvalidOperationException("the ring could not be read");
                ReadRow(map, job, shape, z, rowTop, rowBase, rowRock, rowPol, rowIce, rowShown, rock, known, seen);
                if (sheets != null && !RealisticWaterSheets.ReadRow(map, sheets, row, z * sx)) sheets = null;
                if (z % RowsPerStep == RowsPerStep - 1 || rows.Elapsed.TotalMilliseconds > ReadStepMs)
                {
                    yield return false;
                    rows.Restart();
                }
            }

            var info = (IDictionary)Activator.CreateInstance(snapFields["matInfo"].FieldType);
            var textureIds = new Dictionary<Texture2D, int>();
            var since = Stopwatch.StartNew();
            for (int k = 0; k < seen.Count; k++)
            {
                if (since.Elapsed.TotalMilliseconds > 0.5)
                {
                    yield return false;
                    since.Restart();
                }
                TerrainDef t = seen[k];
                if (t == null || info.Contains(t)) continue;
                bool blended = blend(t, out TerrainDef ba, out TerrainDef bb);
                job.Blends[t] = blended;
                RealisticWaterSheets.Note(sheets, t, blended, ba, bb);
                if (blended)
                {
                    if (ba != null && known.Add(ba)) seen.Add(ba);
                    if (bb != null && known.Add(bb)) seen.Add(bb);
                }
                Material mat = t.graphic != null || (t.natural && t.smoothedTerrain != null) || t == TerrainDefOf.Gravel ? t.DrawMatSingle : null;
                int tex = 0;
                if (mat != null && mat.mainTexture is Texture2D t2 && !textureIds.TryGetValue(t2, out tex))
                    textureIds[t2] = tex = textureIds.Count + 1;
                object entry = Activator.CreateInstance(matInfoType);
                infoGraphic.SetValue(entry, t.graphic != null);
                infoMat.SetValue(entry, mat != null);
                infoTex.SetValue(entry, tex);
                infoColor.SetValue(entry, mat != null ? mat.color : Color.white);
                info[t] = entry;
                job.Soft[t] = (bool)soft.Invoke(comp, new object[] { t });
            }
            foreach ((TerrainDef top, TerrainDef bas) in new List<(TerrainDef, TerrainDef)>(job.WaterLaid.Keys))
                job.WaterLaid[(top, bas)] = top == bas || iceOver(top, bas) || highRiver(top) || waterFloor(top, bas);
            if (sheets != null)
            {
                RealisticWaterSheets.Close(sheets, iceOver, waterFloor, BlendOf, job.WaterLaid.Keys);
                job.SheetsIn = sheets.Failed ? null : sheets;
            }
            yield return false;

            object input = Activator.CreateInstance(snapType);
            void Set(string name, object value) => snapFields[name].SetValue(input, value);
            Set("sx", sx);
            Set("sz", sz);
            Set("n", n);
            Set("seed", map.ConstantRandSeed);
            Set("worldSeed", map.ConstantRandSeed);
            Set("shadowY", (float)shadowY.GetValue(null));
            Set("mapRiverWidth", RiverWidth(map));
            Set("biomePlantDensity", map.Biome?.plantDensity ?? 0f);
            Set("rockCols", RockColours(map));
            Set("topT", job.Top);
            Set("baseT", job.Base);
            Set("hasFoundation", job.Foundation);
            Set("hasEdifice", job.Edifice);
            Set("isNaturalRock", rock);
            Set("hasPlant", new bool[n]);
            Set("isTree", new bool[n]);
            Set("isFloored", job.Floored);
            Set("blends", snapshotBlends.Invoke(null, null));
            Set("matInfo", info);
            job.Input = input;
            made[0] = job;
        }

        private static (bool, TerrainDef, TerrainDef) BlendOf(TerrainDef t)
        {
            bool blended = blend(t, out TerrainDef a, out TerrainDef b);
            return (blended, a, b);
        }

        private static void ReadRow(Map map, Job job, FieldShape shape, int z, TerrainDef[] rowTop, TerrainDef[] rowBase,
            float[] rowRock, float[] rowPol, float[] rowIce, float[] rowShown, bool[] rock, HashSet<TerrainDef> known, List<TerrainDef> seen)
        {
            int sx = job.Sx, mz = job.MinZ + z;
            TerrainGrid grid = map.terrainGrid;
            EdificeGrid edifices = map.edificeGrid;
            CellIndices indices = map.cellIndices;
            for (int x = 0; x < sx; x++)
            {
                int i = z * sx + x, mx = job.MinX + x;
                TerrainDef top = rowTop[x] ?? TerrainDefOf.Soil;
                TerrainDef bas = rowBase[x] ?? top;
                job.Top[i] = top;
                job.Base[i] = bas;
                if (known.Add(top)) seen.Add(top);
                if (bas != top && known.Add(bas)) seen.Add(bas);
                bool shown = rowShown != null && (job.Shown[i] = rowShown[x] >= 0.5f);
                if (mx >= 0 && mz >= 0 && mx < shape.W && mz < shape.H && !shown)
                {
                    int c = indices.CellToIndex(mx, mz);
                    job.Foundation[i] = grid.FoundationAt(c) != null;
                    Building e = edifices[c];
                    job.Edifice[i] = e != null;
                    rock[i] = e?.def.building?.isNaturalRock == true;
                }
                else job.Edifice[i] = rock[i] = rowRock[x] >= 0.5f;
                job.Polluted[i] = rowPol[x] >= 0.5f;
                job.Frozen[i] = rowIce[x] >= 0.5f;
                if (top.IsWater || bas.IsWater) job.WaterLaid[(top, bas)] = false;
            }
        }

#if EH_DEV
        private static void ProbeSlow(string what, int row, Stopwatch probe)
        {
            if (probe.Elapsed.TotalMilliseconds > 2.0)
                Log.Message($"{IntegrationLog.Prefix}EH_RWBANK slow read {what} row={row} ms={probe.Elapsed.TotalMilliseconds:0.0}");
            probe.Restart();
        }
#endif

        private static float RiverWidth(Map map)
        {
            float width = 0f;
            if (map.TileInfo is SurfaceTile surface && surface.Rivers != null)
                foreach (SurfaceTile.RiverLink link in surface.Rivers)
                    if (link.river != null) width = Mathf.Max(width, link.river.widthOnMap);
            return width;
        }

        private static Color[] RockColours(Map map)
        {
            var colours = new Color[3];
            for (int i = 0; i < 3; i++) colours[i] = new Color(0.46f, 0.44f, 0.41f);
            try
            {
                var rocks = new List<ThingDef>(Find.World.NaturalRockTypesIn(map.Tile));
                for (int i = 0; i < 3 && rocks.Count > 0; i++) colours[i] = rocks[i % rocks.Count].graphicData?.color ?? colours[i];
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "Realistic Water bank outside: the tile's rock colours could not be read: " + ex, 0x45485257);
            }
            return colours;
        }

        private static void Work(Job job)
        {
            var clock = Stopwatch.StartNew();
            int n = job.Sx * job.Sz;
            for (int i = 0; i < n; i++)
            {
                TerrainDef t = job.Top[i];
                job.Floored[i] = !job.Foundation[i] && !t.natural && !t.temporary && !t.IsWater && !(job.Blends.TryGetValue(t, out bool bl) && bl);
            }
            object result = buildWorker.Invoke(null, new[] { job.Input });
            T Get<T>(string name) => (T)resultFields[name].GetValue(result);
            job.AnyWater = Get<bool>("anyWater");
            if (!job.AnyWater)
            {
                job.WorkerMs = clock.Elapsed.TotalMilliseconds;
                return;
            }
            job.BankDef = Get<TerrainDef>("bankDef");
            byte[] kind = Get<byte[]>("kind"), marsh = Get<byte[]>("marshC");
            float[] alien = Get<float[]>("alien"), bsd = Get<float[]>("bsd");
            bool[] coast = Get<bool[]>("coast"), seaNear = Get<bool[]>("seaNear"), seaRiver = Get<bool[]>("seaRiver"), realSea = Get<bool[]>("realSea");
            job.Field = Get<Color32[]>("pf");
            job.Cells = Get<Color32[]>("pc");
            job.Bed = Get<Color32[]>("pb");
            job.Sea = Get<Color32[]>("ps");
            job.Tint = Get<Color32[]>("pst");
            if (job.Field == null || job.Cells == null || job.Bed == null || job.Tint == null || kind == null || alien == null || bsd == null)
                throw new InvalidOperationException("Realistic Water's build gave no textures");
            job.Tox = new Color32[n];
            var paint = new bool[n];
            for (int i = 0; i < n; i++)
            {
                TerrainDef top = job.Top[i], bas = job.Base[i];
                bool p;
                if (kind[i] == 0)
                {
                    TerrainDef ground = top.temporary && top.IsWater ? bas : top;
                    p = bsd[i] > -4f && alien[i] > 5f && job.Soft.TryGetValue(ground, out bool s) && s && !job.Foundation[i] && !job.Edifice[i]
                        && (coast == null || !coast[i]);
                }
                else
                {
                    bool sea = realSea != null ? realSea[i] : top.IsOcean;
                    p = alien[i] > 0f && !sea && (seaRiver == null || !seaRiver[i]) && !job.Foundation[i]
                        && job.WaterLaid.TryGetValue((top, bas), out bool laid) && laid;
                }
                paint[i] = p;
                job.Bed[i].a = (byte)((p ? 128 : 0) | (seaNear != null && seaNear[i] ? 16 : 0));
                if (p)
                {
                    bool stone = job.Bed[i].b >= 128;
                    if (Outside(job, i % job.Sx, i / job.Sx)) job.StoneOutside += stone ? 1 : 0;
                    else
                    {
                        job.PaintedInside++;
                        job.StoneInside += stone ? 1 : 0;
                    }
                }
                job.Tox[i] = new Color32(0, (byte)(job.Polluted[i] ? 255 : 0), 0, marsh != null ? marsh[i] : (byte)0);
            }
            for (int bz = 0; bz < job.Sz; bz += Block)
                for (int bx = 0; bx < job.Sx; bx += Block)
                {
                    List<Vector3> verts = null;
                    List<int> tris = null;
                    int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
                    int zEnd = Math.Min(bz + Block, job.Sz), xEnd = Math.Min(bx + Block, job.Sx);
                    for (int z = bz; z < zEnd; z++)
                    {
                        int run = -1;
                        for (int x = bx; x <= xEnd; x++)
                        {
                            bool lay = x < xEnd && paint[z * job.Sx + x] && Outside(job, x, z) && (job.Lift == 0 || z > 0);
                            if (lay)
                            {
                                if (run < 0) run = x;
                                job.Painted++;
                                continue;
                            }
                            if (run < 0) continue;
                            verts = verts ?? new List<Vector3>();
                            tris = tris ?? new List<int>();
                            int v = verts.Count;
                            int lz = z + job.Lift;
                            verts.Add(new Vector3(run, job.Y, lz));
                            verts.Add(new Vector3(run, job.Y, lz + 1));
                            verts.Add(new Vector3(x, job.Y, lz + 1));
                            verts.Add(new Vector3(x, job.Y, lz));
                            tris.AddRange(new[] { v, v + 1, v + 2, v, v + 2, v + 3 });
                            job.Quads++;
                            minX = Math.Min(minX, run);
                            maxX = Math.Max(maxX, x - 1);
                            minZ = Math.Min(minZ, z);
                            maxZ = Math.Max(maxZ, z);
                            run = -1;
                        }
                    }
                    if (verts != null)
                        job.Pieces.Add((CellRect.FromLimits(minX + job.MinX, minZ + job.MinZ, maxX + job.MinX, maxZ + job.MinZ), verts, tris));
                }
            if (job.River)
            {
                var river = Stopwatch.StartNew();
                job.RiverPx = RiverData(job, kind, Get<Color32[]>("pv"), Get<float>("plumeReach"));
                if (job.RiverDefs != null) RealisticWaterRiver.OverlayParts(job.Top, job.Shown, job.RiverDefs, job.Sx, job.Sz, job.MinX, job.MinZ, job.Lift, job.Overlay);
                job.RiverMs = river.Elapsed.TotalMilliseconds;
            }
            if (job.SheetsIn != null)
            {
                var sheets = Stopwatch.StartNew();
                try
                {
                    job.Sheets = RealisticWaterSheets.Work(job.SheetsIn, job.Top, job.Base, job.Foundation, job.Polluted, marsh,
                        job.Sx, job.Sz, job.MinX, job.MinZ, job.W, job.H, job.Lift, job.PlayMinZ);
                }
                catch (Exception ex)
                {
                    job.SheetsError = ex;
                }
                job.SheetsMs = sheets.Elapsed.TotalMilliseconds;
            }
            job.WorkerMs = clock.Elapsed.TotalMilliseconds;
        }

        private static Color32[][] RiverData(Job job, byte[] kind, Color32[] flow, float reach)
        {
            int sx = job.Sx, sz = job.Sz, n = sx * sz;
            if (flow == null || flow.Length != n || kind.Length != n) throw new InvalidOperationException("Realistic Water's build gave no flow");
            var dist = new float[n];
            bool anyRiver = false, anyStill = false;
            for (int i = 0; i < n; i++)
            {
                dist[i] = 10000f;
                anyRiver |= kind[i] == 2;
                anyStill |= kind[i] == 1;
            }
            bool mouths = anyRiver && anyStill && reach > 0f;
            if (mouths)
            {
                var queue = new PriorityQueue<int, float>();
                for (int i = 0; i < n; i++)
                {
                    if (kind[i] != 2) continue;
                    int x = i % sx, z = i / sx;
                    for (int k = 0; k < 9 && dist[i] > 0f; k++)
                    {
                        int nx = x + k % 3 - 1, nz = z + k / 3 - 1;
                        if (nx < 0 || nz < 0 || nx >= sx || nz >= sz || kind[nz * sx + nx] != 1) continue;
                        dist[i] = 0f;
                        queue.Enqueue(i, 0f);
                    }
                }
                while (queue.TryDequeue(out int e, out float p))
                {
                    if (p > dist[e] || p >= reach) continue;
                    int x = e % sx, z = e / sx;
                    for (int k = 0; k < 9; k++)
                    {
                        int nx = x + k % 3 - 1, nz = z + k / 3 - 1;
                        if (nx < 0 || nz < 0 || nx >= sx || nz >= sz) continue;
                        int o = nz * sx + nx;
                        if (kind[o] == 0) continue;
                        float d = p + (k % 2 == 0 ? 1.4142f : 1f);
                        if (d < dist[o])
                        {
                            dist[o] = d;
                            queue.Enqueue(o, d);
                        }
                    }
                }
            }
            var plume = new Color32[n];
            var tox = new Color32[n];
            Color32[] shore = job.Tide ? new Color32[n] : null;
            for (int i = 0; i < n; i++)
            {
                int x = i % sx, z = i / sx, ice = 0, around = 0;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, nz = z + dz;
                        if (nx < 0 || nz < 0 || nx >= sx || nz >= sz) continue;
                        around++;
                        if (job.Frozen[nz * sx + nx]) ice++;
                    }
                bool water = job.Top[i].IsWater;
                float r = mouths && kind[i] != 0 ? 1f - dist[i] / reach : 0f;
                plume[i] = new Color32(Byte(r), Byte(around > 0 ? ice / (float)around : 0f), 0, (byte)(water ? 255 : 0));
                tox[i] = job.Tox[i];
                if (water && job.Polluted[i]) tox[i].r = 255;
                if (shore != null) shore[i] = new Color32(job.Field[i].r, job.Field[i].r, 0, 0);
            }
            int rx = TurnOf(job.MinX, sx), rz = TurnOf(job.MinZ, sz);
            return new[]
            {
                Turn(job.Field, sx, sz, rx, rz), Turn(flow, sx, sz, rx, rz), Turn(plume, sx, sz, rx, rz), Turn(job.Sea, sx, sz, rx, rz),
                Turn(job.Tint, sx, sz, rx, rz), Turn(job.Bed, sx, sz, rx, rz), Turn(tox, sx, sz, rx, rz), Turn(shore, sx, sz, rx, rz),
            };
        }

        internal static Color32[] Turn(Color32[] src, int sx, int sz, int rx, int rz)
        {
            if (src == null) return null;
            if (src.Length != sx * sz || rx < 0 || rz < 0 || rx >= sx || rz >= sz) throw new ArgumentException("not a ring of that size");
            var dst = new Color32[src.Length];
            int head = sx - rx;
            for (int r = 0; r < sz; r++)
            {
                int from = ((r + rz) % sz) * sx, to = r * sx;
                Array.Copy(src, from + rx, dst, to, head);
                Array.Copy(src, from, dst, to + head, rx);
            }
            return dst;
        }

        internal static int TurnOf(int min, int size) => size <= 0 ? 0 : ((-min) % size + size) % size;

        private static byte Byte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        private static Texture2D RiverTexture(int i, int w, int h, Color32[] px)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, true)
            {
                name = "EndlessHorizon_RW_River" + i,
                hideFlags = HideFlags.DontSave,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
            };
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        private static bool Outside(Job job, int x, int z)
        {
            if (job.Shown != null) return job.Shown[z * job.Sx + x];
            int mx = x + job.MinX, mz = z + job.MinZ;
            return mx < 0 || mz < 0 || mx >= job.W || mz >= job.H;
        }

        private static Texture2D Texture(string name, int w, int h, Color32[] px, FilterMode filter, bool lifted)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, true)
            {
                name = "EndlessHorizon_RW_" + name,
                hideFlags = HideFlags.DontSave,
                wrapMode = lifted ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                filterMode = filter,
            };
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        private static void Draw(Map map, CellRect view)
        {
            if (!on || broken) return;
            if (works.TryGetValue(map, out MapWork w)) Follow(map, w);
            Bank bank = banks.Current(map);
            bool sheets = RealisticWaterSheets.Showing(map);
            bool river = RealisticWaterRiver.Overlaying(map);
            if (bank == null && !sheets && !river || map != Find.CurrentMap || !Compat_RealisticWater.Presenting()) return;
#if EH_DEV
            if (Compat_RealisticWater.Off) return;
            if (Hidden) bank = null;
#endif
            MapComponent comp = Compat_RealisticWater.CompOf(map);
            if (comp == null || !Compat_RealisticWater.Built(comp) || !Compat_RealisticWater.HasWater(comp)) return;
            if (river) RealisticWaterRiver.DrawOverlay(map, view, comp);
            if (bank != null)
            {
                try
                {
                    CellRect seen = view.ExpandedBy(2);
                    IntVec3 shift = HorizonView.DrawingShift;
                    if (bank.Lift > 0)
                    {
                        Vector4 band = Compat_RealisticWater.LiftedBand(comp, bank.PlayMinZ + shift.z);
                        if (band != bank.Band)
                        {
                            bank.Material.SetVector(bandId, band);
                            bank.Band = band;
                        }
                    }
                    Matrix4x4 at = Matrix4x4.Translate(new Vector3(bank.MinX + shift.x, 0f, bank.MinZ - bank.Lift + shift.z));
                    foreach (Bank.Piece p in bank.Pieces)
                        if (p.Rect.Overlaps(seen)) Graphics.DrawMesh(p.Mesh, at, bank.Material, 0);
                }
                catch (Exception ex)
                {
                    Fail("drawing its bank outside", ex);
                }
            }
            if (sheets) RealisticWaterSheets.Draw(map, view, comp);
        }

        private static void Follow(Map map, MapWork w)
        {
            if (w.Running != null && w.Running.IsCompleted)
            {
                Task task = w.Running;
                Job job = w.RunningJob;
                w.Running = null;
                w.RunningJob = null;
                if (task.IsFaulted)
                {
                    Fail("its build over the ring", task.Exception);
                    return;
                }
                if (job == null || job.Generation != w.Generation) return;
                w.Done = job;
                HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
            }
            else if (w.WaitingForRw)
            {
                MapComponent c = Compat_RealisticWater.CompOf(map);
                if (c != null && Compat_RealisticWater.Built(c))
                {
                    w.WaitingForRw = false;
                    HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
                }
            }
        }

        private static void Changed(Map map, string id, CellRect area)
        {
            if (id == Step)
            {
                RealisticWaterRiver.Shown(map);
                RealisticWaterSheets.Shown(map);
                banks.Shown(map);
            }
            else if (id == "disposed")
            {
                RealisticWaterRiver.Disposed(map);
                RealisticWaterSheets.Disposed(map);
                banks.Disposed(map);
                works.Remove(map);
            }
        }

        private static void Report(Map map, string what) => HorizonInfo.Report(Owner, "bank outside, map " + map.uniqueID, what);

        private static string N(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

        private static void Fail(string step, Exception error)
        {
            if (broken) return;
            broken = true;
            Detail = "off: failed (" + step + ")";
            Log.Error(IntegrationLog.Prefix + "Realistic Water: " + step + " failed; its bank stays off outside the map for this session. " + error);
        }

#if EH_DEV
        internal static bool Hidden;

        internal static string Summary(Map map)
        {
            Bank bank = map == null ? null : banks.Current(map);
            string head = $"on={on} broken={broken} state={HorizonExtensions.StateOf(Owner)} detail=\"{Detail}\"";
            if (bank == null) return head + " bank=none";
            CellRect view = HorizonView.ViewOf(map);
            int inView = 0;
            foreach (Bank.Piece p in bank.Pieces) if (p.Rect.Overlaps(view)) inView++;
            return head + $" painted={bank.Painted} pieces={bank.Pieces.Count} quads={bank.Quads} piecesInView={inView} textures={bank.Textures.Length}";
        }
#endif
    }
}
