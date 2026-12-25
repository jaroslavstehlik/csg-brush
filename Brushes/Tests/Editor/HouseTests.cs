using System; using System.Collections; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using CsgBrush.Editor; using NUnit.Framework; using UnityEditor; using UnityEditor.EditorTools; using UnityEditor.SceneManagement; using UnityEngine; using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace CsgBrush.Tests
{
    /// <summary>
    /// A two-storey house built through the Scene view with the mouse, as a level designer builds one, then walked through,
    /// measured and photographed; after that undone and redone, reopened, grouped, made a prefab and played. Run it by name:
    /// it replaces the open scene. Leaves Assets/_House, and a log and pictures in Logs/CsgBrushHouse.
    /// </summary>
    [Explicit("Replaces the open scene and takes a minute"), Category("House")]
    public class HouseTests
    {
        const string Out = "Logs/CsgBrushHouse/", ScenePath = "Assets/_House/House.unity";
        static readonly List<string> s_Wrong = new List<string>();
        static void Log(string s) { File.AppendAllText(Out + "log.txt", s + "\n"); if (s.Contains("!!")) s_Wrong.Add(s); }
        [SetUp] public void Up() => s_Wrong.Clear();
        [TearDown] public void Down() => Assert.IsEmpty(s_Wrong, string.Join("\n", s_Wrong));
        static BrushSettings S => BrushSettings.instance;

        // ---------------------------------------------------------------- the mouse
        SceneView m_View; Vector2 m_Seen, m_TargetGui, m_Offset; Func<Vector3> m_Target;
        void Observe(SceneView v) { var e = Event.current; if (e.type == EventType.MouseMove || e.type == EventType.MouseDown) m_Seen = e.mousePosition; if (m_Target != null && (e.type == EventType.Layout || e.type == EventType.Repaint)) m_TargetGui = HandleUtility.WorldToGUIPoint(m_Target()); }
        void OpenView()
        {
            m_View = EditorWindow.GetWindow<SceneView>(); m_View.position = new Rect(0, 0, 1200, 850); m_View.showGrid = true;
            SceneView.duringSceneGui -= Observe; SceneView.duringSceneGui += Observe;
            Look(Vector3.zero, 45, 0, 5); m_View.SendEvent(new Event { type = EventType.MouseMove, mousePosition = new Vector2(300, 300) }); m_Offset = m_Seen - new Vector2(300, 300);
        }
        void Look(Vector3 at, float pitch, float yaw, float size) { m_View.LookAt(at, Quaternion.Euler(pitch, yaw, 0), size, false, true); m_View.SendEvent(new Event { type = EventType.Repaint }); }
        Vector2 Gui(Vector3 w) { m_Target = () => w; m_View.SendEvent(new Event { type = EventType.Repaint }); return m_TargetGui - m_Offset; }
        void Send(EventType t, Vector2 at, bool shift = false, int clicks = 1) { var mod = shift ? EventModifiers.Shift : 0; m_View.SendEvent(new Event { type = EventType.Layout, mousePosition = at, modifiers = mod }); m_View.SendEvent(new Event { type = t, button = 0, mousePosition = at, clickCount = clicks, modifiers = mod }); }
        void Glide(Vector2 a, Vector2 b, EventType t = EventType.MouseMove, bool shift = false) { for (int k = 1; k <= 5; k++) { var m = Vector2.Lerp(a, b, k / 5f); var mod = shift ? EventModifiers.Shift : 0; m_View.SendEvent(new Event { type = EventType.Layout, mousePosition = m, modifiers = mod }); m_View.SendEvent(new Event { type = t, button = 0, mousePosition = m, delta = (b - a) / 5, modifiers = mod }); } }
        void Click(Vector3 w, bool shift = false) { var g = Gui(w); Glide(g + new Vector2(20, 20), g, EventType.MouseMove, shift); Send(EventType.MouseDown, g, shift); Send(EventType.MouseUp, g, shift); }
        void Key(KeyCode k) { m_View.SendEvent(new Event { type = EventType.KeyDown, keyCode = k }); m_View.SendEvent(new Event { type = EventType.KeyUp, keyCode = k }); }
        static IEnumerator Frames(int n = 5) { for (int i = 0; i < n; i++) yield return null; }

        // ---------------------------------------------------------------- drawing
        static Bounds World(Brush b) { var v = BrushGeometry.Polyhedron(b).vertices; var r = new Bounds(b.transform.TransformPoint(v[0]), Vector3.zero); foreach (var p in v) r.Encapsulate(b.transform.TransformPoint(p)); return r; }
        static string F(Vector3 v) => $"({v.x:0.###}, {v.y:0.###}, {v.z:0.###})";
        Brush m_Made;
        /// base corner to corner (or low end to high end and then the width point), then the height
        IEnumerator Draw<T>(string name, Vector3 a, Vector3 b, float h, Vector3? side = null, float yaw = 0, float pitch = 89, float size = 3, Vector3? center = null, Vector3? expectMin = null, Vector3? expectMax = null) where T : BrushCreateTool
        {
            Selection.activeGameObject = null; Look(center ?? (a + b) / 2, pitch, yaw, size); yield return null;
            ToolManager.SetActiveTool<T>(); yield return null; m_View.SendEvent(new Event { type = EventType.Repaint });
            var before = new HashSet<Brush>(Brush.Active);
            var ga = Gui(a); var gb = Gui(b); Glide(ga + new Vector2(15, 15), ga); Send(EventType.MouseDown, ga); Glide(ga, gb, EventType.MouseDrag); Send(EventType.MouseUp, gb);
            var from = gb; if (!side.HasValue) { Look(center ?? (a + b) / 2, 35, yaw, size); yield return null; from = Gui(b); } // orbit, then the height
            if (side.HasValue) { var gs = Gui(side.Value); Glide(from, gs); Send(EventType.MouseDown, gs); Send(EventType.MouseUp, gs); from = gs; Look(center ?? (a + b) / 2, 35, yaw, size); yield return null; from = Gui(side.Value); }
            var gh = Gui(b + Vector3.up * h); if (typeof(T) == typeof(CreateCylinderBrushTool)) gh = Gui(a + Vector3.up * h);
            Glide(from, gh); Send(EventType.MouseDown, gh); Send(EventType.MouseUp, gh); yield return null;
            m_Made = Brush.Active.FirstOrDefault(x => !before.Contains(x) && !x.IsGenerated);
            if (m_Made == null) { Log($"!! {name}: nothing drawn"); yield break; }
            m_Made.name = name; var r = World(m_Made);
            if (expectMin == null && !side.HasValue && typeof(T) == typeof(CreateBoxBrushTool)) { expectMin = Vector3.Min(a, b + Vector3.up * h); expectMax = Vector3.Max(a, b + Vector3.up * h); }
            bool off = expectMin.HasValue && ((r.min - expectMin.Value).magnitude > 0.01f || (r.max - expectMax.Value).magnitude > 0.01f);
            Log($"{(off ? "!!" : "  ")} {name}: {F(r.min)} .. {F(r.max)}{(off ? $"  aimed at {F(expectMin.Value)} .. {F(expectMax.Value)}" : "")}{(m_Made.transform.parent ? " under " + m_Made.transform.parent.name : "")}");
            ToolManager.RestorePreviousPersistentTool(); yield return null;
        }
        /// the Scene view grid at a height, as "Move Grid To Handle" does
        void RaiseGrid(float y)
        {
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic; var g = typeof(SceneView).GetProperty("sceneViewGrids", f).GetValue(m_View);
            g.GetType().GetMethod("SetAllGridsOffsetAlongAxis", f).Invoke(g, new object[] { Vector3.up * y });
            var get = g.GetType().GetMethod("GetPivot", f); Log("  grid now at " + F((Vector3)get.Invoke(g, new[] { Enum.ToObject(get.GetParameters()[0].ParameterType, 1) })));
        }
        IEnumerator Box(string n, Vector3 a, Vector3 b, float h, float yaw = 0, float pitch = 89, float size = 3) => Draw<CreateBoxBrushTool>(n, a, b, h, null, yaw, pitch, size);
        IEnumerator Opening<T>(string name, Vector3 at, float yaw, float pitch = 15, float size = 1.3f) where T : BrushCreateTool
        {
            Selection.activeGameObject = null; Look(at, pitch, yaw, size); yield return null; ToolManager.SetActiveTool<T>(); yield return null; var before = new HashSet<Brush>(Brush.Active);
            Click(at); yield return null; m_Made = Brush.Active.FirstOrDefault(x => !before.Contains(x) && !x.IsGenerated);
            if (m_Made == null) { Log($"!! {name}: nothing placed"); yield break; }
            m_Made.name = name; var c = m_Made.transform.position; Log($"  {name}: at {F(c)} size {F(m_Made.size)} on {(m_Made.transform.parent ? m_Made.transform.parent.name : "nothing")}{((c - at).magnitude > 1.3f ? "  !! aimed at " + F(at) : "")}");
            ToolManager.RestorePreviousPersistentTool(); yield return null;
        }
        FloorPlan m_Plan;
        IEnumerator DrawPlan(string name, Vector3 first, Vector3 centre, float size, params Vector3[][] strokes)
        {
            Selection.activeGameObject = null; Look(centre, 89, 0, size); yield return null; ToolManager.SetActiveTool<CreateFloorPlanTool>(); yield return null;
            Click(first); for (double w = EditorApplication.timeSinceStartup; EditorApplication.timeSinceStartup - w < 3 && ToolManager.activeToolType != typeof(FloorPlanDrawTool); ) yield return null; yield return Frames(); m_Plan = Selection.activeGameObject ? Selection.activeGameObject.GetComponent<FloorPlan>() : null;
            if (m_Plan == null) { Log("!! " + name + ": no plan made"); yield break; }
            m_Plan.name = name; bool drawing = ToolManager.activeToolType == typeof(FloorPlanDrawTool); if (!drawing) Log("!! draw tool did not start: " + ToolManager.activeToolType);
            bool one = true;
            foreach (var stroke in strokes) { foreach (var p in one ? stroke : stroke) { Click(p, true); yield return null; } if (ToolManager.activeToolType == typeof(FloorPlanDrawTool)) { var d = Resources.FindObjectsOfTypeAll<FloorPlanDrawTool>().FirstOrDefault(t => t.LastPoint >= 0); if (d) Key(KeyCode.Escape); } one = false; }
            Key(KeyCode.Return); yield return Frames(); var rooms = new List<FloorPlan.Room>(); m_Plan.Rooms(rooms);
            Log($"  {name}: at {F(m_Plan.transform.position)}, {m_Plan.points.Count} points, {m_Plan.links.Count} walls, {rooms.Count} rooms: " + string.Join(" ", m_Plan.points.Select(p => F(m_Plan.transform.TransformPoint(p)))));
        }

        // ---------------------------------------------------------------- materials
        static Material Mat(string name, float metres, Func<float, float, Color> paint, float smooth = 0.1f)
        {
            Directory.CreateDirectory("Assets/_House"); const int n = 256; var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) t.SetPixel(x, y, paint((x + 0.5f) / n, (y + 0.5f) / n)); t.Apply();
            File.WriteAllBytes($"Assets/_House/{name}.png", t.EncodeToPNG()); AssetDatabase.ImportAsset($"Assets/_House/{name}.png");
            var m = new Material(BrushGridMaterial.GetOrCreate().shader) { name = name, mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/_House/{name}.png"), mainTextureScale = Vector2.one / metres };
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth); AssetDatabase.CreateAsset(m, $"Assets/_House/{name}.mat"); return m;
        }
        static float Noise(float x, float y, int s = 0) => Mathf.PerlinNoise(x * 9.3f + s * 7, y * 9.7f + s * 3);
        static Color C(float r, float g, float b, float k = 1) => new Color(r * k, g * k, b * k);
        Material brick, plaster, wood, tiles, roof, dark, cloth, white, stone;
        void Materials()
        {
            brick = Mat("Brick", 1, (u, v) => { float row = v * 8; int r = (int)row; float c = u * 4 + (r % 2) * 0.5f; bool mortar = row - r < 0.12f || c - Mathf.Floor(c) < 0.06f; return mortar ? C(.72f, .7f, .66f) : C(.62f, .3f, .22f, .8f + .4f * Noise(Mathf.Floor(c) % 4, r)); });
            plaster = Mat("Plaster", 2, (u, v) => C(.9f, .86f, .78f, .97f + .05f * Noise(u, v)));
            wood = Mat("Planks", 1, (u, v) => { int p = (int)(u * 4); float f = u * 4 - p; return f < .03f ? C(.2f, .12f, .07f) : C(.62f, .42f, .25f, .8f + .15f * (p % 3) + .1f * Noise(p, v * 3)); }, .35f);
            tiles = Mat("Tiles", 1, (u, v) => { float a = u * 2 % 1, b = v * 2 % 1; return a < .03f || b < .03f ? C(.45f, .45f, .45f) : ((int)(u * 2) + (int)(v * 2)) % 2 == 0 ? C(.86f, .88f, .88f) : C(.35f, .45f, .5f); }, .6f);
            roof = Mat("RoofTiles", 1, (u, v) => { float row = v * 4; float c = u * 5 + ((int)row % 2) * .5f; return C(.55f, .22f, .16f, .55f + .45f * (row % 1)) * (c % 1 < .07f ? .6f : 1); });
            dark = Mat("DarkWood", 1, (u, v) => C(.3f, .19f, .12f, .85f + .2f * Noise(u * .3f, v * 4)), .4f); cloth = Mat("Cloth", .5f, (u, v) => C(.2f, .36f, .5f, .9f + .1f * Mathf.Sin(u * 200) * Mathf.Sin(v * 200)));
            white = Mat("White", 1, (u, v) => C(.93f, .93f, .92f), .5f); stone = Mat("Stone", 1, (u, v) => C(.55f, .55f, .53f, .85f + .25f * Noise(u, v, 2)));
        }
        void Paint(Material m, params string[] names) { foreach (var n in names) foreach (var b in Brush.Active.Where(x => x.name == n && !x.IsGenerated).ToArray()) BrushMaterialDrop.Drop(b, m); }

        // ---------------------------------------------------------------- pictures
        internal static void Shot(string file, Vector3 from, Vector3 at, float fov = 65)
        {
            var go = new GameObject("cam") { hideFlags = HideFlags.DontSave }; var c = go.AddComponent<Camera>(); c.transform.position = from; c.transform.rotation = Quaternion.LookRotation(at - from); c.fieldOfView = fov; c.nearClipPlane = 0.02f; c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = new Color(.55f, .7f, .85f);
            var rt = new RenderTexture(1200, 800, 24) { antiAliasing = 4 }; c.targetTexture = rt; c.Render(); RenderTexture.active = rt; var t = new Texture2D(1200, 800, TextureFormat.RGB24, false); t.ReadPixels(new Rect(0, 0, 1200, 800), 0, 0); t.Apply();
            File.WriteAllBytes(Out + file, t.EncodeToPNG()); RenderTexture.active = null; c.targetTexture = null; Object.DestroyImmediate(go); Object.DestroyImmediate(rt); Object.DestroyImmediate(t);
        }
        internal static void Shots(string prefix = "")
        {
            Shot(prefix + "out_se.png", new Vector3(17, 6, -8), new Vector3(5, 3, 4)); Shot(prefix + "out_sw.png", new Vector3(-6, 5, -8), new Vector3(4, 3, 4)); Shot(prefix + "out_ne.png", new Vector3(16, 8, 15), new Vector3(5, 3, 5));
            Shot(prefix + "in_living.png", new Vector3(5.6f, 1.7f, 0.5f), new Vector3(1, 1.4f, 4.5f), 75); Shot(prefix + "in_kitchen.png", new Vector3(6.5f, 1.7f, 5.5f), new Vector3(10, 1.1f, 2), 75); Shot(prefix + "in_upper.png", new Vector3(5.5f, 5, 0.6f), new Vector3(1, 3.9f, 5), 75); Shot(prefix + "in_back.png", new Vector3(5.5f, 1.7f, 6.4f), new Vector3(1, 1, 8.5f), 75);
        }

        // ---------------------------------------------------------------- measuring
        static IEnumerable<MeshFilter> Meshes() => Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude).Where(m => BrushGroup.IsMeshChildName(m.name) && m.sharedMesh != null);
        static (int tris, double area, double volume, double moment) Shape()
        {
            int n = 0; double a = 0, vol = 0, mo = 0;
            foreach (var mf in Meshes()) { var v = mf.sharedMesh.vertices.Select(p => mf.transform.TransformPoint(p)).ToArray(); var t = mf.sharedMesh.triangles; n += t.Length / 3; for (int i = 0; i < t.Length; i += 3) { var p = v[t[i]]; var q = v[t[i + 1]]; var r = v[t[i + 2]]; a += Vector3.Cross(q - p, r - p).magnitude / 2; double w = Vector3.Dot(p, Vector3.Cross(q, r)) / 6; vol += w; mo += w * (p.x + 2 * p.y + 3 * p.z + q.x + 2 * q.y + 3 * q.z + r.x + 2 * r.y + 3 * r.z); } }
            return (n, a, vol, mo);
        }
        static string Same((int tris, double area, double volume, double moment) a, (int tris, double area, double volume, double moment) b) => Math.Abs(a.area - b.area) < 0.05 && Math.Abs(a.volume - b.volume) < 0.01 && Math.Abs(a.moment - b.moment) < 0.5 ? "same" : $"!! DIFFERENT: {a} against {b}";
        static void Measure()
        {
            int slivers = 0, none = 0, open = 0, tris = 0; float worst = 0;
            foreach (var mf in Meshes())
            {
                var v = mf.sharedMesh.vertices.Select(p => mf.transform.TransformPoint(p)).ToArray(); var t = mf.sharedMesh.triangles; tris += t.Length / 3;
                (int, int, int) K(Vector3 p) => (Mathf.RoundToInt(p.x * 5000), Mathf.RoundToInt(p.y * 5000), Mathf.RoundToInt(p.z * 5000));
                var edges = new Dictionary<((int, int, int), (int, int, int)), int>();
                for (int i = 0; i < t.Length; i += 3)
                {
                    float area = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude, longest = 0; for (int k = 0; k < 3; k++) longest = Mathf.Max(longest, (v[t[i + k]] - v[t[i + (k + 1) % 3]]).magnitude);
                    if (area < 1e-8f) none++; else if (area / longest < 0.002f) { slivers++; }
                    for (int k = 0; k < 3; k++) { var a = K(v[t[i + k]]); var b = K(v[t[i + (k + 1) % 3]]); if (a.Equals(b)) continue; if (edges.ContainsKey((b, a))) { if (--edges[(b, a)] == 0) edges.Remove((b, a)); } else { edges.TryGetValue((a, b), out int c); edges[(a, b)] = c + 1; } }
                }
                open += edges.Values.Sum();
            }
            Log($"mesh: {Meshes().Count()} meshes, {tris} triangles, {none} of no area, {slivers} slivers under 2 mm, {open} open edges");
            var off = BrushSnap.OffGridBrushes(); Log($"off the grid: {off.Count} {string.Join(", ", off.Select(b => b.name))}");
            var probs = Brush.Active.Where(b => !string.IsNullOrEmpty(b.problem)).ToArray(); Log($"brushes with a problem: {probs.Length} {string.Join("; ", probs.Select(b => b.name + ": " + b.problem))}");
            var cuts = Brush.Active.Where(b => b.operation == BrushOperation.Subtract).SelectMany(c => BrushCsg.UncutBelow(c).Select(u => c.name + " misses " + u.name)).ToArray(); Log($"cuts that miss a brush below them: {cuts.Length} {string.Join("; ", cuts.Take(12))}");
        }
        /// a player 1.8 m tall walking through waypoints
        static void Walk(string label, params Vector3[] way)
        {
            Physics.SyncTransforms(); var go = new GameObject("walker") { hideFlags = HideFlags.DontSave }; go.transform.position = way[0] + Vector3.up * 0.95f; var c = go.AddComponent<CharacterController>(); c.height = 1.8f; c.radius = 0.3f; c.stepOffset = 0.3f; c.skinWidth = 0.02f; Physics.SyncTransforms();
            string result = "ok";
            for (int i = 1; i < way.Length; i++)
            {
                float left = float.MaxValue; int stuck = 0;
                for (int k = 0; k < 2000; k++) { var d = way[i] - go.transform.position; d.y = 0; if (d.magnitude < 0.08f) break; if (d.magnitude > left - 1e-3f) { if (++stuck > 60) break; } else { stuck = 0; left = d.magnitude; } c.Move(Vector3.ClampMagnitude(d, 0.05f) + Vector3.down * 0.08f); }
                for (int k = 0; k < 20; k++) c.Move(Vector3.down * 0.05f);
                var feet = go.transform.position - Vector3.up * 0.9f; var miss = feet - way[i]; if (new Vector2(miss.x, miss.z).magnitude > 0.15f || Mathf.Abs(miss.y) > 0.12f) { result = $"!! stopped at {F(feet)} on the way to {F(way[i])}"; break; }
            }
            Log($"walk {label}: {result}"); Object.DestroyImmediate(go);
        }

        /// each material's area: what a build from nothing gives must be what editing gave
        static string Areas()
        {
            var sum = new SortedDictionary<string, double>();
            foreach (var mf in Meshes()) { var v = mf.sharedMesh.vertices; var mats = mf.GetComponent<MeshRenderer>().sharedMaterials; for (int m = 0; m < mats.Length; m++) { var t = mf.sharedMesh.GetTriangles(m); double a = 0; for (int i = 0; i < t.Length; i += 3) a += Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude / 2; sum.TryGetValue(mats[m].name, out var old); sum[mats[m].name] = old + a; } }
            return string.Join(", ", sum.Select(k => k.Key + " " + k.Value.ToString("0.0")));
        }

        [UnityTest, Order(1)] public IEnumerator A_Build()
        {
            if (Directory.Exists(Out)) Directory.Delete(Out, true); Directory.CreateDirectory(Out); AssetDatabase.DeleteAsset("Assets/_House");
            EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single); S.ApplyPreset(BrushSettings.Preset.Unity); S.snapToGrid = true; S.gridIndex = 1; S.newLayer = 0; Materials(); OpenView(); yield return Frames();
            var V = new Func<float, float, float, Vector3>((x, y, z) => new Vector3(x, y, z)); int start = Undo.GetCurrentGroup(); Undo.IncrementCurrentGroup();

            
            Log("== ground floor");
            yield return DrawPlan("Ground", V(0, 0, 0), V(5, 0, 4.5f), 7, new[] { V(6, 0, 0), V(10, 0, 0), V(11, 0, 3), V(10, 0, 6), V(6, 0, 6), V(6, 0, 9), V(0, 0, 9), V(0, 0, 6), V(0, 0, 0) }, new[] { V(6, 0, 0), V(6, 0, 6), }, new[] { V(0, 0, 6), V(6, 0, 6) });
            var ground = m_Plan; if (ground == null) Assert.Fail("no ground plan");
            Undo.RecordObject(ground, "Smooth"); var mid = ground.points.FindIndex(p => (p - V(11, 0, 3)).magnitude < 0.3f); if (mid >= 0) ground.SetSmooth(ground.pointIds[mid], true); else Log("!! no bay point"); BrushGenerators.MarkDirty(ground); yield return Frames();

            Log("== stairs, before there is a floor above");
            yield return Draw<CreateStairsBrushTool>("Stairs", V(0.5f, 0, 1), V(0.5f, 0, 5), 3, V(1.5f, 0, 3), 90, 89, 4); var stairs = m_Made;
            Log("== furniture, ground floor");
            yield return Box("Sofa seat", V(3, 0, 4.75f), V(5, 0, 5.5f), 0.5f); yield return Box("Sofa back", V(5, 0, 5.75f), V(3, 0, 5.5f), 1f);
            yield return Draw<CreateCylinderBrushTool>("Table leg", V(4, 0, 3), V(4.25f, 0, 3), 0.5f);
            yield return Draw<CreateCylinderBrushTool>("Table top", V(4, 0.5f, 3), V(4.75f, 0.5f, 3), 0.25f, null, 0, 89, 2);
            yield return Box("Counter", V(6.25f, 0, 5.25f), V(9, 0, 5.75f), 1f); yield return Box("Shelf", V(5.5f, 0, 0.5f), V(5.75f, 0, 2f), 2f, 90);
            yield return Box("Bath", V(0.25f, 0, 7), V(1.25f, 0, 8.75f), 0.5f);

            Log("== doors and windows, ground floor");
            yield return Opening<CreateDoorBrushTool>("Front door", V(4, 1, 0), 180); yield return Opening<CreateDoorBrushTool>("Kitchen door", V(6, 1, 3), 90); yield return Opening<CreateDoorBrushTool>("Back door", V(2.5f, 1, 6), 0);
            yield return Opening<CreateWindowBrushTool>("South window", V(2.5f, 1.5f, 0), 180); yield return Opening<CreateWindowBrushTool>("Bay window", V(10.9f, 1.5f, 3), 90, 10); yield return Opening<CreateWindowBrushTool>("Back window", V(3, 1.5f, 9), 0); yield return Opening<CreateWindowBrushTool>("Kitchen window", V(8, 1.5f, 0), 180);

            Log("== upper floor");
            Undo.RecordObject(ground, "Ceiling"); ground.ceiling = true; BrushGenerators.MarkDirty(ground); yield return Frames();
            yield return DrawPlan("Upper", V(0, 3.2f, 0), V(3, 3.2f, 4.5f), 7, new[] { V(6, 3.2f, 0), V(6, 3.2f, 9), V(0, 3.2f, 9), V(0, 3.2f, 6), V(0, 3.2f, 0) }, new[] { V(0, 3.2f, 6), V(6, 3.2f, 6) });
            var upper = m_Plan; yield return Frames(); if (stairs != null) { var r = World(stairs); Log($"  stairs now {F(r.min)} .. {F(r.max)}{(Mathf.Abs(r.max.y - 3.2f) > 1e-3f ? "  !! not at the floor above" : "")}"); }
            var well = FloorSnap.CutOpening(stairs, out var problem); Log(well ? $"  opening {F(World(well).min)} .. {F(World(well).max)}" : "!! opening: " + problem); yield return Frames();
            yield return Opening<CreateDoorBrushTool>("Terrace door", V(6, 4.2f, 3), 90); yield return Opening<CreateDoorBrushTool>("Bedroom door", V(4, 4.2f, 6), 0);
            yield return Opening<CreateWindowBrushTool>("Upper south window", V(3, 4.7f, 0), 180); yield return Opening<CreateWindowBrushTool>("Upper north window", V(3, 4.7f, 9), 0); yield return Opening<CreateWindowBrushTool>("Upper west window", V(0, 4.7f, 7.5f), 270);
            yield return Box("Bed", V(3.5f, 3.2f, 6.75f), V(5.5f, 3.2f, 8.75f), 0.5f); yield return Box("Desk", V(4.5f, 3.2f, 0.25f), V(5.75f, 3.2f, 0.75f), 0.75f, 180);

            Log("== railings");
            foreach (var (n, pts, at) in new[] { ("Terrace rail", new[] { V(6.25f, 3.2f, .25f), V(9.75f, 3.2f, .25f), V(9.75f, 3.2f, 5.75f), V(6.25f, 3.2f, 5.75f) }, V(8, 3.2f, 3)), ("Stair rail", new[] { V(1.75f, 3.2f, 5), V(1.75f, 3.2f, 1.5f), V(.25f, 3.2f, 1.5f) }, V(1, 3.2f, 3)) })
            {
                bool inside = n == "Stair rail"; Selection.activeGameObject = null; Look(at, inside ? 89 : 80, 0, inside ? 3 : 5); yield return null; ToolManager.SetActiveTool<CreateSplineTool>(); yield return null; Click(pts[0]); for (double w = EditorApplication.timeSinceStartup; EditorApplication.timeSinceStartup - w < 3 && ToolManager.activeToolType != typeof(SplineDrawTool); ) yield return null; yield return Frames();
                var s = Selection.activeGameObject ? Selection.activeGameObject.GetComponent<Spline>() : null; if (!s) { Log("!! " + n + ": no spline"); continue; }
                for (int i = 1; i < pts.Length; i++) { Click(pts[i]); Log($"    click {i}: tool {ToolManager.activeToolType?.Name}, {s.points.Count} points, seen {m_Seen}, selected {(Selection.activeGameObject ? Selection.activeGameObject.name : "-")}, nearest {HandleUtility.nearestControl} hot {GUIUtility.hotControl}"); yield return null; } Key(KeyCode.Return); s.name = n; Undo.RecordObject(s, "Rail"); s.profile = Spline.Profile.Rectangle; s.size = new Vector2(.08f, .08f); s.material = dark; BrushGenerators.MarkDirty(s); yield return Frames();
                Log($"  {n}: {string.Join(" ", s.points.Select(p => F(s.transform.TransformPoint(p))))}"); var up = s.transform.position; Undo.RecordObject(s.transform, "Raise"); s.transform.position = up + Vector3.up * .7f;
                var post = GameObject.CreatePrimitive(PrimitiveType.Cube); post.name = "Post"; post.transform.localScale = new Vector3(.05f, .95f, .05f); post.GetComponent<MeshRenderer>().sharedMaterial = dark; post.transform.position = V(0, -10, 0); Undo.RegisterCreatedObjectUndo(post, "Post");
                var rep = Undo.AddComponent<SplineRepeat>(s.gameObject); rep.source = post; rep.spacing = .5f; rep.angle = 180; rep.offset = .45f; BrushGenerators.MarkDirty(s); yield return Frames();
            }
            Log("== roof");
            RaiseGrid(6.4f);
            Undo.RecordObject(upper, "Ceiling"); upper.ceiling = true; BrushGenerators.MarkDirty(upper); yield return Frames();
            yield return Draw<CreateWedgeBrushTool>("Roof west", V(-0.5f, 6.4f, -0.5f), V(3, 6.4f, -0.5f), 2, V(3, 6.4f, 9.5f), 0, 89, 8, V(3, 6.4f, 4.5f), V(-.5f, 6.4f, -.5f), V(3, 8.4f, 9.5f));
            yield return Draw<CreateWedgeBrushTool>("Roof east", V(6.5f, 6.4f, -0.5f), V(3, 6.4f, -0.5f), 2, V(3, 6.4f, 9.5f), 0, 89, 8, V(3, 6.4f, 4.5f), V(3, 6.4f, -.5f), V(6.5f, 8.4f, 9.5f));

            RaiseGrid(0);
            Log("== on the walls");
            foreach (var (n, a, b, yaw) in new[] { ("Picture", V(3.25f, 1.5f, 6), V(4.5f, 2.25f, 6), 0f), ("Upper picture", V(1.5f, 4.5f, 6), V(2.5f, 5.25f, 6), 0f) })
            {
                Look((a + b) / 2, 10, yaw, 1.2f); Selection.activeGameObject = null; ToolManager.SetActiveTool<CreateBoxBrushTool>(); yield return null; float g = 0; { S.gridIndex = 0; }
                var before = new HashSet<Brush>(Brush.Active); var face = Vector3.zero; if (BrushHooks.PickBrushSurface(new Ray((a + b) / 2 - Vector3.forward, Vector3.forward), out var hit, out _)) face = Vector3.forward * (hit.z - a.z);
                var ga = Gui(a + face); var gb = Gui(b + face); Glide(ga + Vector2.one * 9, ga); Send(EventType.MouseDown, ga); Glide(ga, gb, EventType.MouseDrag); Send(EventType.MouseUp, gb); var gh = Gui(b + face + Vector3.back * 0.125f); Glide(gb, gh); Send(EventType.MouseDown, gh); Send(EventType.MouseUp, gh); yield return Frames(); g = 1;
                m_Made = Brush.Active.FirstOrDefault(x => !before.Contains(x) && !x.IsGenerated); S.gridIndex = (int)g; if (m_Made) { m_Made.name = n; Log($"  {n}: {F(World(m_Made).min)} .. {F(World(m_Made).max)} on {(m_Made.transform.parent ? m_Made.transform.parent.name : "!! nothing")}, wall face z {hit.z:0.###}"); } else Log("!! " + n + ": nothing drawn"); ToolManager.RestorePreviousPersistentTool();
            }
            Log("== materials");
            void Hit(Material m, Vector3 from, Vector3 dir) { var b = BrushHooks.PickBrushSurface(new Ray(from, dir), out _, out _); if (b) BrushMaterialDrop.Drop(b, m); else Log("!! nothing hit for " + m.name); }
            Hit(plaster, V(3, 1.5f, 2), Vector3.forward); Hit(brick, V(3, 4.7f, -5), new Vector3(.4f, 0, 1)); Hit(wood, V(4, 1, 2), Vector3.down); Hit(tiles, V(8, 1, 3), Vector3.down); Hit(tiles, V(4, 1, 7.5f), Vector3.down); Hit(wood, V(4, 4, 3), Vector3.down); Hit(wood, V(2, 4, 7.5f), Vector3.down);
            Paint(roof, "Roof west", "Roof east"); Paint(cloth, "Sofa seat", "Sofa back", "Bed"); Paint(dark, "Stairs", "Table leg", "Table top", "Desk", "Shelf"); Paint(white, "Counter", "Bath"); Paint(cloth, "Picture", "Upper picture"); yield return Frames();
            Selection.activeGameObject = null;
            foreach (var (p, n) in new[] { (V(3, 2.8f, 3), "Lamp living"), (V(8, 2.8f, 3), "Lamp kitchen"), (V(3, 2.8f, 7.5f), "Lamp back"), (V(3, 6, 3), "Lamp upper"), (V(3, 6, 7.5f), "Lamp bedroom") }) { var l = new GameObject(n).AddComponent<Light>(); l.type = LightType.Point; l.range = 8; l.intensity = 6; l.shadows = LightShadows.Soft; l.transform.position = p; }
            BrushApi.ForceUpdate(); EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath); AssetDatabase.SaveAssets();
            Measure(); { string edited = Areas(); BrushCsg.ClearCaches(); BrushCsg.RebuildAllNow(); string clean = Areas(); Log("materials (m2): " + (edited == clean ? edited : "!! edited: " + edited + "\n   from nothing: " + clean)); }
            Walk("front door to upstairs and out to the terrace", V(4, 0, 1), V(4, 0, 1.8f), V(2.6f, 0, 1), V(1, 0, .4f), V(1, 3.2f, 5.4f), V(3, 3.2f, 5.3f), V(5, 3.2f, 3), V(7.5f, 3.2f, 3)); Walk("in at the front door", V(4, 0, 1), V(5, 0, 2.5f), V(5.4f, 0, 3), V(7.5f, 0, 3)); Walk("back room", V(2.5f, 0, 5), V(2.5f, 0, 7.5f)); Walk("bedroom", V(4, 3.2f, 5), V(4, 3.2f, 6.4f));
            Shots(); SceneView.duringSceneGui -= Observe; GUIUtility.hotControl = 0; ToolManager.RestorePreviousPersistentTool(); Log("== built");
        }

        [UnityTest, Order(2)] public IEnumerator B_UndoRedo()
        {
            var end = Shape(); int brushes = Brush.Active.Count; int n = 0;
            while (n < 400 && (Object.FindObjectsByType<BrushGenerator>(FindObjectsInactive.Exclude).Length > 0 || Brush.Active.Count > 0)) { Undo.PerformUndo(); n++; }
            yield return Frames(); BrushApi.ForceUpdate(); Log($"== undone in {n} steps: {Brush.Active.Count} brushes, {Shape().tris} triangles left"); for (int i = 0; i < n; i++) Undo.PerformRedo(); yield return Frames(20); BrushApi.ForceUpdate();
            Log($"redone: {Brush.Active.Count} of {brushes} brushes, {Same(end, Shape())}");
        }

        [UnityTest, Order(3)] public IEnumerator C_Reopen()
        {
            EditorSceneManager.OpenScene(ScenePath); yield return Frames(20); var kept = Shape(); BrushCsg.ClearCaches(); var w = System.Diagnostics.Stopwatch.StartNew(); BrushCsg.RebuildAllNow(); Log($"== reopened; built from nothing in {w.ElapsedMilliseconds} ms: {Same(kept, Shape())}");
            foreach (var n in new[] { "Sofa seat", "South window", "Stairs" }) { var b = Brush.Active.FirstOrDefault(x => x.name == n); if (!b) continue; w.Restart(); if (b.transform.parent) { b.GetComponent<WallAnchor>().distance += .25f; BrushGenerators.MarkDirty(b.GetComponentInParent<FloorPlan>()); BrushGenerators.Flush(); } else BrushApi.Move(b, b.transform.position + Vector3.right * .25f); BrushApi.ForceUpdate(); Log($"edit of {n}: {w.ElapsedMilliseconds} ms"); }
        }

        [UnityTest, Order(4)] public IEnumerator D_GroupPrefabBlender()
        {
            EditorSceneManager.OpenScene(ScenePath); yield return Frames(20); BrushApi.ForceUpdate(); var before = Shape(); var g = BrushApi.CreateGroup("House"); foreach (var r in EditorSceneManager.GetActiveScene().GetRootGameObjects()) if (r != g.gameObject && (r.GetComponent<Brush>() || r.GetComponent<BrushGenerator>() || r.name == "Stairwell")) r.transform.SetParent(g.transform, true);
            yield return Frames(20); BrushApi.ForceUpdate(); Log("== in a group: " + Same(before, Shape()));
            var w = System.Diagnostics.Stopwatch.StartNew(); BrushLightmapUVs.Generate(g); Log($"lightmap UVs in {w.ElapsedMilliseconds} ms, missing {BrushLightmapUVs.Missing(g).Count}");
            var exe = BlenderExport.FindBlender(out var v, out var err); string path = Path.GetFullPath(Out + "house.blend"); Log($"blender {v}: {BlenderExport.Save(g, path) ?? "ok"}, {(File.Exists(path) ? new FileInfo(path).Length : 0)} bytes");
            PrefabUtility.SaveAsPrefabAsset(g.gameObject, "Assets/_House/House.prefab"); double t0 = EditorApplication.timeSinceStartup; while (EditorApplication.timeSinceStartup - t0 < 5) yield return null;
            EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single); var i = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_House/House.prefab")); t0 = EditorApplication.timeSinceStartup; while (EditorApplication.timeSinceStartup - t0 < 3) yield return null;
            Log("as a prefab in a new scene: " + Same(before, Shape()) + ", overrides: " + PrefabUtility.GetPropertyModifications(i).Length);
        }

        [UnityTest, Order(5)] public IEnumerator E_Play()
        {
            EditorSceneManager.OpenScene(ScenePath); for (int i = 0; i < 20; i++) yield return null; var s = Shape(); File.WriteAllText(Out + "play.txt", $"{s.tris} {s.area:F3} {s.volume:F3}");
            yield return new EnterPlayMode(); yield return null; yield return null; s = Shape(); Log($"== play: {s.tris} {s.area:F3} {s.volume:F3} (before: {File.ReadAllText(Out + "play.txt")})");
            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere); ball.transform.localScale = Vector3.one * .3f; ball.transform.position = new Vector3(4, 5, 4); ball.AddComponent<Rigidbody>(); float t = Time.time; double real = EditorApplication.timeSinceStartup; while (Time.time - t < 3 && EditorApplication.timeSinceStartup - real < 20) yield return null; Log($"a ball dropped upstairs lies at {F(ball.transform.position)}");
            yield return new ExitPlayMode(); for (int i = 0; i < 20; i++) yield return null; s = Shape(); Log($"after play: {s.tris} {s.area:F3} {s.volume:F3}");
        }
    }
}
