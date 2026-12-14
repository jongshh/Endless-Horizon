#if EH_DEV
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class IsoRimProbe
    {
        private const string Tag = "EH_ISORIM ";
        private static readonly object Owner = new object();
        private static Type api, viewPose;
        private static IDisposable held;
        private static object pose;
        private static string poseName = "player";

        private static bool Bind()
        {
            if (api != null) return true;
            api = GenTypes.GetTypeInAnyAssembly("IsoRim.Api");
            viewPose = GenTypes.GetTypeInAnyAssembly("IsoRim.ViewPose");
            if (api == null || viewPose == null)
            {
                Log.Message(HorizonLog.Prefix + Tag + "IsoRim is not loaded");
                api = null;
                return false;
            }
            return true;
        }

        private static object Get(string name) =>
            api.GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? api.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

        private static object Call(string name, params object[] args) =>
            api.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?.Invoke(null, args);

        private static object PoseNow() => pose;

        private static void Hold(string name, float yaw, float pitch, bool perspective)
        {
            if (!Bind()) return;
            MethodInfo orbit = viewPose.GetMethod("Orbit", BindingFlags.Public | BindingFlags.Static);
            pose = orbit.Invoke(null, new object[] { null, yaw, pitch, perspective, 0f, 0f });
            poseName = name;
            if (held == null)
            {
                Type nullable = typeof(Nullable<>).MakeGenericType(viewPose);
                Type func = typeof(Func<>).MakeGenericType(nullable);
                MethodInfo now = typeof(IsoRimProbe).GetMethod(nameof(PoseNow), BindingFlags.NonPublic | BindingFlags.Static);
                Delegate asked = Expression.Lambda(func, Expression.Convert(Expression.Call(now), nullable)).Compile();
                held = (IDisposable)Call("PushViewPose", Owner, asked, null);
            }
            Log.Message(HorizonLog.Prefix + Tag + "pose " + name);
        }

        [DebugAction("Endless Horizon", "IsoRim: 3D view on", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ViewOn()
        {
            if (!Bind()) return;
            api.GetProperty("View3DActive", BindingFlags.Public | BindingFlags.Static).SetValue(null, true);
            Log.Message(HorizonLog.Prefix + Tag + "3D view on");
        }

        [DebugAction("Endless Horizon", "IsoRim: 3D view off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ViewOff()
        {
            if (!Bind()) return;
            api.GetProperty("View3DActive", BindingFlags.Public | BindingFlags.Static).SetValue(null, false);
            Log.Message(HorizonLog.Prefix + Tag + "3D view off");
        }

        [DebugAction("Endless Horizon", "IsoRim: pose ortho N 35", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OrthoN() => Hold("ortho N 35", 0f, 35f, false);

        [DebugAction("Endless Horizon", "IsoRim: pose ortho E 35", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OrthoE() => Hold("ortho E 35", 90f, 35f, false);

        [DebugAction("Endless Horizon", "IsoRim: pose ortho S 35", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OrthoS() => Hold("ortho S 35", 180f, 35f, false);

        [DebugAction("Endless Horizon", "IsoRim: pose ortho W 35", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OrthoW() => Hold("ortho W 35", 270f, 35f, false);

        [DebugAction("Endless Horizon", "IsoRim: pose ortho N 12 (low)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OrthoLow() => Hold("ortho N 12", 0f, 12f, false);

        [DebugAction("Endless Horizon", "IsoRim: pose ortho NE 35", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OrthoNE() => Hold("ortho NE 35", 45f, 35f, false);

        [DebugAction("Endless Horizon", "IsoRim: pose perspective N 25", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PerspN() => Hold("perspective N 25", 0f, 25f, true);

        [DebugAction("Endless Horizon", "IsoRim: pose perspective N 8 (low)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PerspLow() => Hold("perspective N 8", 0f, 8f, true);

        [DebugAction("Endless Horizon", "IsoRim: pose off (player view)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PoseOff()
        {
            held?.Dispose();
            held = null;
            pose = null;
            poseName = "player";
            Log.Message(HorizonLog.Prefix + Tag + "pose off");
        }

        [DebugAction("Endless Horizon", "IsoRim: report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Report()
        {
            if (!Bind()) return;
            var b = new StringBuilder(HorizonLog.Prefix + Tag + "report");
            void Add(string key, object value) => b.Append(' ').Append(key).Append('=').Append(Format(value));
            Add("version", Get("Version"));
            Add("active", Get("View3DActive"));
            Add("ready", Get("ViewReady"));
            Add("perspective", Get("ViewPerspective"));
            Add("pitch", Get("ViewPitch"));
            Add("yaw", Get("ViewYaw"));
            Add("squash", Get("HeightSquash"));
            Add("wallHeight", Get("WallHeight"));
            Add("viewVersion", Get("ViewVersion"));
            Add("pose", poseName);
            object now = Get("CurrentViewPose");
            if (now != null)
            {
                foreach (string field in new[] { "Eye", "Focus", "Fov", "OrthoSize", "FocusDistance", "Near", "Far" })
                {
                    Add(field, viewPose.GetField(field)?.GetValue(now));
                }
            }
            foreach (string option in new[] { "sky", "distanceFog", "fogStrength", "viewDistance", "mapEdge3D", "trees3D", "ambientOcclusion", "screenSunShadows" })
            {
                Add("opt." + option, Call("GetOption", option));
            }
            Camera camera = Find.Camera;
            if (camera != null)
            {
                Add("camera.ortho", camera.orthographic);
                Add("camera.near", camera.nearClipPlane);
                Add("camera.far", camera.farClipPlane);
                Add("camera.pos", camera.transform.position);
            }
            Add("viewRect", Find.CameraDriver.CurrentViewRect);
            Log.Message(b.ToString());
        }

        private static bool boxes, redBoxes, trees, isoRimTreeMaterial, depthPlate;
        private static Material solidMat, redMat, depthMat;
        private static object distanceFogBefore;
        private static Mesh box, plate;
        private static Map builtFor;
        private static Matrix4x4[] treeMatrices;
        private static int treeCount;
        private static Thing treeSource;
        private static object treeInfo;
        private static IList parts;
        private static readonly Dictionary<Material, Material> ehMaterials = new Dictionary<Material, Material>();
        private static readonly Stopwatch watch = new Stopwatch();
        private static double submitMs, frameMs;
        private static int frames;
        private static float lastFrameAt;

        private static ShaderDef Def(string name) => DefDatabase<ShaderDef>.GetNamedSilentFail(name);

        [DebugAction("Endless Horizon", "IsoRim: shaders report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Shaders()
        {
            var b = new StringBuilder(HorizonLog.Prefix + Tag + "shaders");
            foreach (string name in new[] { "EH_IsoSolid", "EH_IsoDepth" })
            {
                ShaderDef def = Def(name);
                Shader shader = null;
                string error = "";
                try { shader = def?.Shader; }
                catch (Exception ex) { error = " error=" + ex.GetType().Name + ": " + ex.Message; }
                b.Append($" {name}: def={(def != null)} shader={(shader != null ? shader.name : "null")}{error};");
            }
            Log.Message(b.ToString());
        }

        [DebugAction("Endless Horizon", "IsoRim: test boxes (toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleBoxes() { boxes = !boxes; Log.Message(HorizonLog.Prefix + Tag + "boxes=" + boxes); }

        [DebugAction("Endless Horizon", "IsoRim: test trees (toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleTrees() { trees = !trees; Log.Message(HorizonLog.Prefix + Tag + "trees=" + trees); }

        [DebugAction("Endless Horizon", "IsoRim: test trees with IsoRim's material (toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleTreeMaterial() { isoRimTreeMaterial = !isoRimTreeMaterial; Log.Message(HorizonLog.Prefix + Tag + "isoRimTreeMaterial=" + isoRimTreeMaterial); }

        [DebugAction("Endless Horizon", "IsoRim: tall red boxes (toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleRed() { redBoxes = !redBoxes; Log.Message(HorizonLog.Prefix + Tag + "redBoxes=" + redBoxes); }

        [DebugAction("Endless Horizon", "IsoRim: distance fog off (test profile)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DistanceFogOff()
        {
            if (!Bind()) return;
            object old = Call("SetOption", "distanceFog", false);
            if (distanceFogBefore == null) distanceFogBefore = old;
            Log.Message(HorizonLog.Prefix + Tag + "distanceFog off (was " + Format(old) + ")");
        }

        [DebugAction("Endless Horizon", "IsoRim: distance fog back (test profile)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DistanceFogBack()
        {
            if (!Bind() || distanceFogBefore == null) return;
            Call("SetOption", "distanceFog", distanceFogBefore);
            Log.Message(HorizonLog.Prefix + Tag + "distanceFog back to " + Format(distanceFogBefore));
            distanceFogBefore = null;
        }

        private static object waterStyleBefore;

        [DebugAction("Endless Horizon", "IsoRim: stylised water off (test profile)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WaterStyleOff()
        {
            if (!Bind()) return;
            object old = Call("SetOption", "waterStyle", false);
            if (waterStyleBefore == null) waterStyleBefore = old;
            Log.Message(HorizonLog.Prefix + Tag + "waterStyle off (was " + Format(old) + ")");
        }

        [DebugAction("Endless Horizon", "IsoRim: stylised water back (test profile)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void WaterStyleBack()
        {
            if (!Bind() || waterStyleBefore == null) return;
            Call("SetOption", "waterStyle", waterStyleBefore);
            Log.Message(HorizonLog.Prefix + Tag + "waterStyle back to " + Format(waterStyleBefore));
            waterStyleBefore = null;
        }

        [DebugAction("Endless Horizon", "IsoRim: log river crossings", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void RiverCrossings()
        {
            Map map = Find.CurrentMap;
            int n = EndlessHorizon.Api.HorizonWorld.RiverCount(map);
            var sb = new StringBuilder(HorizonLog.Prefix + Tag + "rivers=" + n);
            for (int i = 0; i < n; i++)
            {
                if (!EndlessHorizon.Api.HorizonWorld.TryGetRiver(map, i, out Vector2 start, out Vector2 outward, out float width)) continue;
                sb.Append(string.Format(CultureInfo.InvariantCulture, " river{0} at={1:0},{2:0} out={3:0.00},{4:0.00} width={5:0.0}", i, start.x, start.y, outward.x, outward.y, width));
            }
            Log.Message(sb.ToString());
        }

        [DebugAction("Endless Horizon", "IsoRim: depth plate (toggle)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TogglePlate() { depthPlate = !depthPlate; Log.Message(HorizonLog.Prefix + Tag + "depthPlate=" + depthPlate); }

        [DebugAction("Endless Horizon", "IsoRim: cost report (and reset)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void CostReport()
        {
            Log.Message(HorizonLog.Prefix + Tag + $"cost frames={frames} submitMs={(frames > 0 ? submitMs / frames : 0):0.000} frameMs={(frames > 0 ? frameMs / frames : 0):0.00} trees={treeCount} parts={parts?.Count ?? 0} boxes={boxes} treesOn={trees} isoRimMat={isoRimTreeMaterial} plate={depthPlate}");
            frames = 0;
            submitMs = frameMs = 0;
        }

        internal static void OnFrame(Map map, HorizonState s)
        {
            if (!boxes && !redBoxes && !trees && !depthPlate) return;
            if (api == null || !(Get("ViewReady") is bool ready) || !ready) return;
            float now = Time.realtimeSinceStartup;
            if (lastFrameAt > 0f)
            {
                frameMs += (now - lastFrameAt) * 1000.0;
                frames++;
            }
            lastFrameAt = now;
            watch.Restart();
            try
            {
                if (builtFor != map) Build(map);
                float squash = Get("HeightSquash") is float sq && sq > 0f ? sq : 0.003f;
                if (boxes && solidMat != null) DrawBoxes(map, squash);
                if (redBoxes && redMat != null) DrawRed(map, squash);
                if (trees) DrawTrees(squash);
                if (depthPlate && depthMat != null) Graphics.DrawMesh(plate, Matrix4x4.identity, depthMat, 0);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(HorizonLog.Prefix + Tag + "frame failed: " + ex, 0x15071);
                boxes = redBoxes = trees = depthPlate = false;
            }
            watch.Stop();
            submitMs += watch.Elapsed.TotalMilliseconds;
        }

        private static T Field<T>(object of, string name) =>
            (T)of.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(of);

        private static void Build(Map map)
        {
            builtFor = map;
            Shader solid = Def("EH_IsoSolid")?.Shader, depth = Def("EH_IsoDepth")?.Shader;
            solidMat = solid != null ? new Material(solid) { mainTexture = BaseContent.WhiteTex, color = new Color(0.85f, 0.85f, 0.85f) } : null;
            depthMat = depth != null ? new Material(depth) : null;
            redMat = solid != null ? new Material(solid) { mainTexture = BaseContent.WhiteTex, color = new Color(0.85f, 0.12f, 0.1f) } : null;
            box = Cube();
            float far = FrameMesh.Far;
            plate = new Mesh();
            plate.SetVertices(new List<Vector3> { new Vector3(-far, 0f, -far), new Vector3(-far, 0f, map.Size.z + far), new Vector3(map.Size.x + far, 0f, map.Size.z + far), new Vector3(map.Size.x + far, 0f, -far) });
            plate.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            plate.RecalculateBounds();
            treeSource = map.listerThings.ThingsInGroup(ThingRequestGroup.Plant).OfType<Plant>()
                .Where(p => p.def.plant.IsTree && p.Growth > 0.9f).OrderBy(p => p.thingIDNumber).FirstOrDefault();
            treeInfo = null;
            parts = null;
            treeCount = 0;
            ehMaterials.Clear();
            if (treeSource != null)
            {
                Type use = GenTypes.GetTypeInAnyAssembly("IsoRim.ThingModelUse");
                var args = new object[] { treeSource, Enum.Parse(use, "Ground"), null };
                bool found = Call("ReadThingModel", args) is bool ok && ok;
                treeInfo = found ? args[2] : null;
                Type part = GenTypes.GetTypeInAnyAssembly("IsoRim.FigureMeshPart");
                parts = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(part));
                float scale = treeInfo != null ? Field<float>(treeInfo, "Scale") : 1f;
                var rng = new System.Random(1234);
                treeMatrices = new Matrix4x4[1000];
                for (int i = 0; i < treeMatrices.Length; i++)
                {
                    float x = (float)(rng.NextDouble() * (map.Size.x + 40) - 20);
                    float z = map.Size.z + 1 + (float)(rng.NextDouble() * 50);
                    treeMatrices[i] = Matrix4x4.TRS(new Vector3(x, 0f, z), Quaternion.Euler(0f, (float)(rng.NextDouble() * 360), 0f), Vector3.one * scale);
                }
                treeCount = treeMatrices.Length;
                Log.Message(HorizonLog.Prefix + Tag + $"tree source={treeSource.def.defName} at {treeSource.Position} model={found} scale={scale:0.###} how={(treeInfo != null ? Field<string>(treeInfo, "HowBound") : "-")}");
            }
            Log.Message(HorizonLog.Prefix + Tag + $"built solid={(solidMat != null)} depth={(depthMat != null)}");
        }

        private static readonly Matrix4x4[] squashed = new Matrix4x4[1000];

        private static void DrawTrees(float squash)
        {
            if (treeInfo == null || parts == null) return;
            Call("ModelParts", Field<object>(treeInfo, "Model"), Field<Color>(treeInfo, "Tint"), Field<string>(treeInfo, "Swatch"), parts);
            Matrix4x4 lift = Matrix4x4.Scale(new Vector3(1f, 1f / squash, 1f));
            for (int i = 0; i < treeCount; i++)
            {
                Matrix4x4 m = treeMatrices[i];
                Vector3 at = m.GetColumn(3);
                squashed[i] = Matrix4x4.Translate(at) * lift * Matrix4x4.Translate(-at) * m;
            }
            foreach (object p in parts)
            {
                if (Field<bool>(p, "Outline")) continue;
                var mesh = Field<Mesh>(p, "Mesh");
                var mat = Field<Material>(p, "Material");
                if (mesh == null || mat == null) continue;
                Material use = mat;
                if (!isoRimTreeMaterial)
                {
                    if (!ehMaterials.TryGetValue(mat, out use))
                    {
                        use = solidMat != null ? new Material(solidMat.shader) { mainTexture = mat.mainTexture ?? BaseContent.WhiteTex, color = mat.color } : mat;
                        ehMaterials[mat] = use;
                    }
                }
                Graphics.DrawMeshInstanced(mesh, 0, use, squashed, treeCount, null, UnityEngine.Rendering.ShadowCastingMode.Off, false, 0);
            }
        }

        private static void DrawBoxes(Map map, float squash)
        {
            int w = map.Size.x, h = map.Size.z;
            foreach (int d in new[] { 2, 10, 18, 26, 34, 42, 50 })
            {
                for (int k = -4; k <= 4; k++)
                {
                    var at = new Vector3(w / 2 + k * 6, 0f, h + d);
                    Graphics.DrawMesh(box, Matrix4x4.TRS(at, Quaternion.identity, new Vector3(1.6f, 3f / squash, 1.6f)), solidMat, 0);
                    var east = new Vector3(w + d, 0f, h / 2 + k * 6);
                    Graphics.DrawMesh(box, Matrix4x4.TRS(east, Quaternion.identity, new Vector3(1.6f, 3f / squash, 1.6f)), solidMat, 0);
                }
            }
        }

        private static void DrawRed(Map map, float squash)
        {
            int w = map.Size.x, h = map.Size.z;
            foreach (int k in new[] { -30, 0, 30 })
                Graphics.DrawMesh(box, Matrix4x4.TRS(new Vector3(w / 2 + k, 0f, h + 4), Quaternion.identity, new Vector3(3f, 20f / squash, 3f)), redMat, 0);
            for (int d = 16; d <= 56; d += 2)
                Graphics.DrawMesh(box, Matrix4x4.TRS(new Vector3(w / 2 + 12, 0f, h + d), Quaternion.identity, new Vector3(1.5f, 0.6f / squash, 0.8f)), redMat, 0);
        }

        private static Mesh Cube()
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var tris = new List<int>();
            void Face(Vector3 normal, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int i = v.Count;
                v.AddRange(new[] { a, b, c, d });
                n.AddRange(new[] { normal, normal, normal, normal });
                tris.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }
            Vector3 P(float x, float y, float z) => new Vector3(x - 0.5f, y, z - 0.5f);
            Face(Vector3.up, P(0, 1, 0), P(0, 1, 1), P(1, 1, 1), P(1, 1, 0));
            Face(Vector3.back, P(0, 0, 0), P(0, 1, 0), P(1, 1, 0), P(1, 0, 0));
            Face(Vector3.forward, P(1, 0, 1), P(1, 1, 1), P(0, 1, 1), P(0, 0, 1));
            Face(Vector3.left, P(0, 0, 1), P(0, 1, 1), P(0, 1, 0), P(0, 0, 0));
            Face(Vector3.right, P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1));
            var mesh = new Mesh();
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetColors(Enumerable.Repeat(Color.white, v.Count).ToList());
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static string Format(object value) => value switch
        {
            null => "null",
            float f => f.ToString("0.####", CultureInfo.InvariantCulture),
            Vector3 v => $"({v.x:0.##},{v.y:0.##},{v.z:0.##})",
            _ => value.ToString(),
        };
    }
}
#endif
