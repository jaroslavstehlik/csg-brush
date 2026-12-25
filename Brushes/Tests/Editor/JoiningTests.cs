using System.Collections;
using System.Collections.Generic;
using System.Linq;
using CsgBrush.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace CsgBrush.Tests
{
    /// <summary>Parts that have to meet: stairs and storeys, walls of different thickness, objects and openings on walls, textures.</summary>
    public class JoiningTests
    {
        int m_Grid; bool m_Snap; float m_Units; float[] m_Sizes;
        static BrushSettings S => BrushSettings.instance;

        [SetUp] public void Up() { EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); m_Grid = S.gridIndex; m_Snap = S.snapToGrid; m_Units = S.unitsPerMeter; m_Sizes = S.gridSizes; S.unitsPerMeter = 1f; S.gridSizes = new[] { 0.125f, 0.25f, 0.5f, 1f, 2f, 4f }; S.snapToGrid = true; S.gridIndex = 1; }
        [TearDown] public void Down() { S.gridIndex = m_Grid; S.snapToGrid = m_Snap; S.unitsPerMeter = m_Units; S.gridSizes = m_Sizes; EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); }

        static FloorPlan Plan(Vector3 at, bool ceiling = false, bool curved = false, Transform parent = null)
        {
            var go = new GameObject("Floor Plan"); if (parent != null) go.transform.SetParent(parent, false); go.transform.position = at;
            var p = go.AddComponent<FloorPlan>(); p.flushWalls = true; p.ceiling = ceiling;
            p.points = new List<Vector3> { new Vector3(0, 0, 0), new Vector3(6, 0, 0), new Vector3(6, 0, 4), new Vector3(0, 0, 4) }; p.closed = true; p.EnsureGraph();
            if (curved) foreach (var id in p.pointIds.ToArray()) p.SetSmooth(id, true);
            Build(p); return p;
        }
        static void Build(FloorPlan p) { p.EnsureGraph(); BrushGenerators.Update(p, true); BrushApi.ForceUpdate(); Physics.SyncTransforms(); }
        static void Settle() { for (int i = 0; i < 3; i++) { FloorSnap.FlushMoved(); BrushGenerators.Flush(); BrushSnap.ProcessChanged(); } BrushApi.ForceUpdate(); Physics.SyncTransforms(); }
        static float Top(Brush b) => BrushGeometry.Polyhedron(b).vertices.Max(v => b.transform.TransformPoint(v).y);
        static float Bottom(Brush b) => BrushGeometry.Polyhedron(b).vertices.Min(v => b.transform.TransformPoint(v).y);
        static Brush Stairs(float height) { var b = BrushApi.Create(BrushShape.Stairs, new Vector3(2, height / 2, 2), new Vector3(1, height, 3), Quaternion.identity); BrushSnap.SnapOnce(b); BrushSnap.Snap(b); BrushApi.ForceUpdate(); return b; }
        static void Move(Transform t, Vector3 to) { Undo.IncrementCurrentGroup(); Undo.RecordObject(t, "Move"); t.position = to; Undo.FlushUndoRecordObjects(); }

        [Test] public void Stairs_ReachTheFloorAbove_OnEveryGrid([Values(0, 1, 2, 3)] int grid)
        {
            S.gridIndex = grid;
            Plan(Vector3.zero, true); Plan(new Vector3(0, 3.2f, 0));
            var stairs = Stairs(3.2f);
            Assert.AreEqual(0f, Bottom(stairs), 1e-4f); Assert.AreEqual(3.2f, Top(stairs), 1e-4f);
            Assert.IsFalse(BrushSnap.IsOffGrid(stairs), "a floor's height is not off the grid");
        }

        [Test] public void Stairs_WithTheSettingOff_StayOnTheGrid()
        {
            Plan(Vector3.zero, true); Plan(new Vector3(0, 3.2f, 0));
            var stairs = Stairs(3.2f); stairs.snapToFloors = false; stairs.size.y = 3.2f; BrushSnap.SnapOnce(stairs); BrushSnap.Snap(stairs);
            Assert.AreEqual(3.25f, stairs.size.y, 1e-4f);
        }

        [Test] public void Stairs_SecondFlight_StartsOnTheMiddleFloor()
        {
            Plan(Vector3.zero, true); Plan(new Vector3(0, 3.2f, 0), true); Plan(new Vector3(0, 6.4f, 0));
            var b = BrushApi.Create(BrushShape.Stairs, new Vector3(2, 4.8f, 2), new Vector3(1, 3.2f, 3), Quaternion.identity); BrushSnap.SnapOnce(b); BrushSnap.Snap(b);
            Assert.AreEqual(3.2f, Bottom(b), 1e-4f); Assert.AreEqual(6.4f, Top(b), 1e-4f);
        }

        [Test] public void RoundStairs_ReachTheFloorAbove([Values(BrushShape.CurvedStairs, BrushShape.SpiralStairs)] BrushShape shape)
        {
            Plan(Vector3.zero, true); Plan(new Vector3(0, 3.2f, 0));
            var b = BrushApi.Create(shape, new Vector3(3, 0, 2), Vector3.one, Quaternion.identity); b.stepHeight = 0.18f; b.numSteps = 18; BrushSnap.SnapOnce(b); BrushSnap.Snap(b); BrushSync.Ensure(b);
            Assert.AreEqual(3.2f, Top(b), 1e-3f); Assert.AreEqual(18, b.numSteps);
        }

        [Test] public void Stairs_FollowAPlanMovedAbove_InOneUndo()
        {
            Plan(Vector3.zero, true); var upper = Plan(new Vector3(0, 3f, 0)); var stairs = Stairs(3f);
            Assert.AreEqual(3f, stairs.size.y, 1e-4f);
            Move(upper.transform, new Vector3(0.11f, 3.17f, 0)); Settle();
            Assert.AreEqual(0f, (upper.transform.position - new Vector3(0, 3.2f, 0)).magnitude, 1e-4f, "the plan stands on the ceiling below: " + upper.transform.position.ToString("F3"));
            Assert.AreEqual(3.2f, Top(stairs), 1e-4f);
            Undo.PerformUndo(); Settle();
            Assert.AreEqual(3f, upper.transform.position.y, 1e-4f); Assert.AreEqual(3f, Top(stairs), 1e-4f);
        }

        [Test] public void Plan_MovedByHand_SnapsUnlessSetOff()
        {
            var p = Plan(Vector3.zero);
            Move(p.transform, new Vector3(1.11f, 3.07f, 0.4f)); Settle();
            Assert.AreEqual(0f, (p.transform.position - new Vector3(1f, 3f, 0.5f)).magnitude, 1e-4f, p.transform.position.ToString("F3"));
            p.snapToGrid = false; Move(p.transform, new Vector3(1.11f, 3.07f, 0.4f)); Settle();
            Assert.AreEqual(1.11f, p.transform.position.x, 1e-4f);
        }

        [Test] public void Plan_NearAStorey_StandsOnIt_OnAFineGrid()
        {
            S.gridSizes = new[] { 0.0625f, 0.125f }; S.gridIndex = 0; Plan(Vector3.zero, true); var upper = Plan(new Vector3(0, 4f, 0));
            Move(upper.transform, new Vector3(0, 3.18f, 0)); Settle(); // the grid line at 3.1875 is nearer than the storey at 3.2
            Assert.AreEqual(3.2f, upper.transform.position.y, 1e-4f);
        }

        [Test] public void Opening_ClearsTheFloorAndKeepsTheStairs([Values(false, true)] bool stairsFirst)
        {
            var stairs = stairsFirst ? Stairs(3.2f) : null; Plan(Vector3.zero, true); Plan(new Vector3(0, 3.2f, 0));
            if (stairs == null) stairs = Stairs(3.2f); else { BrushSnap.SnapOnce(stairs); BrushSnap.Snap(stairs); }
            BrushApi.ForceUpdate(); Physics.SyncTransforms();
            Assert.IsTrue(Physics.Raycast(new Vector3(2, 2.7f, 2.9f), Vector3.up, 2f), "closed before");
            Assert.IsNotNull(FloorSnap.CutOpening(stairs, out var problem), problem); Settle();
            for (float z = 0.6f; z < 3.4f; z += 0.1f)
            {
                Assert.IsTrue(Physics.Raycast(new Vector3(2, 6f, z), Vector3.down, out var _, 10f));
                float tread = stairs.transform.position.y - 1.6f + 3.2f * (z - 0.5f) / 3f;
                Assert.IsFalse(Physics.Raycast(new Vector3(2, tread + 0.3f, z), Vector3.up, 1.6f), "headroom at z " + z);
                Assert.IsTrue(Physics.Raycast(new Vector3(2, tread + 0.3f, z), Vector3.down, 0.6f), "a tread at z " + z);
            }
            Assert.IsTrue(Physics.Raycast(new Vector3(4, 4f, 2f), Vector3.down, out var hit, 2f)); Assert.AreEqual(3.2f, hit.point.y, 1e-3f, "the floor beside it stays");
        }

        // an L-shaped house of three rooms: the outside walls at the inner corner run on as inside walls
        static FloorPlan House(FloorPlan.Side side, bool flush)
        {
            var p = new GameObject("House").AddComponent<FloorPlan>(); p.flushWalls = flush; p.side = side;
            int I(float x, float z) => p.AddPoint(new Vector3(x, 0, z));
            int a = I(0, 0), b = I(4, 0), c = I(8, 0), d = I(8, 4), e = I(4, 4), f = I(4, 8), g = I(0, 8), h = I(0, 4);
            foreach (var (s, t) in new[] { (a, b), (b, c), (c, d), (d, e), (e, f), (f, g), (g, h), (h, a), (b, e), (h, e) }) p.AddWall(s, t);
            Build(p); return p;
        }
        static float Face(Vector3 from, Vector3 dir) { Assert.IsTrue(Physics.Raycast(from, dir, out var hit, 10f)); return Vector3.Dot(hit.point, dir); }

        [Test] public void WallsInLine_ShareAFace([Values] FloorPlan.Side side, [Values(0.1f, 0.35f)] float interior)
        {
            var p = House(side, true); p.interiorWallThickness = interior; Build(p);
            Assert.AreEqual(Face(new Vector3(2, 1.5f, 6), Vector3.right), Face(new Vector3(2, 1.5f, 2), Vector3.right), 1e-3f, "the wall along x = 4");
            Assert.AreEqual(Face(new Vector3(6, 1.5f, 2), Vector3.forward), Face(new Vector3(2, 1.5f, 2), Vector3.forward), 1e-3f, "the wall along z = 4");
            // no hole where they join
            for (float z = 3.7f; z <= 4.3f; z += 0.05f) Assert.IsTrue(Physics.Raycast(new Vector3(2, 1.5f, 3f), new Vector3(2f, 0, z - 3f).normalized, 3f), "closed at z " + z);
        }

        [Test] public void PlansSavedBefore_KeepTheirWalls()
        {
            var p = House(FloorPlan.Side.Outside, false);
            Assert.AreEqual(3.95f, Face(new Vector3(2, 1.5f, 2), Vector3.right), 1e-3f);
        }

        static WallAnchor Picture(FloorPlan p, Vector3 at, out Transform t)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube); go.transform.localScale = new Vector3(0.5f, 0.5f, 0.04f); go.transform.position = at; t = go.transform;
            return WallAnchors.Attach(go, p);
        }

        [Test] public void WallObject_LandsOnTheWorldGrid()
        {
            var p = Plan(new Vector3(0.1f, 0.05f, 0)); // nothing about the plan is on the grid
            var a = Picture(p, new Vector3(2.13f, 1.37f, 0.02f), out var t);
            Assert.AreEqual(2.25f, t.position.x, 1e-4f); Assert.AreEqual(1.25f, t.position.y, 0.126f); Assert.AreEqual(0f, Mathf.Repeat(t.position.y + 1e-4f, 0.25f), 2e-4f);
            Move(t, t.position + new Vector3(0.33f, 0.17f, 0)); Settle();
            Assert.AreEqual(0f, Mathf.Repeat(t.position.x + 1e-4f, 0.25f), 2e-4f); Assert.AreEqual(0f, Mathf.Repeat(t.position.y + 1e-4f, 0.25f), 2e-4f);
            a.snapToGrid = false; var to = t.position + new Vector3(0.07f, 0.03f, 0); Move(t, to); Settle();
            Assert.AreEqual(0f, (t.position - to).magnitude, 1e-3f, "off: it stays where it is put");
        }

        [Test] public void Window_SnapsByItsSide_AndKeepsATypedSill()
        {
            var p = Plan(Vector3.zero); var w = WallAnchors.Place(p, BrushShape.Window, 0, 2f); var a = w.GetComponent<WallAnchor>(); a.height = 0.9f; WallAnchors.Layout(p);
            Move(w.transform, w.transform.position + new Vector3(0.3f, 0, 0)); Settle();
            float side = w.transform.position.x - w.size.x * 0.5f;
            Assert.AreEqual(0f, Mathf.Repeat(side + 1e-4f, 0.25f), 2e-4f, "its side"); Assert.AreEqual(0.9f, a.height, 1e-4f, "only moved along the wall");
        }

        [Test] public void Window_GoesThroughACurvedWall([Values(0, 1, 2, 3)] int wall, [Values(1.2f, 2f)] float width)
        {
            var p = Plan(Vector3.zero, false, true); var walls = new List<FloorPlan.Wall>(); p.Walls(walls);
            var w = WallAnchors.Place(p, BrushShape.Window, wall, walls[wall].Length * 0.5f); w.size = new Vector3(width, w.size.y, w.size.z); WallAnchors.Layout(p); Settle();
            var t = w.transform; int blocked = 0;
            for (int i = 0; i <= 40; i++) if (Physics.Raycast(t.position + t.right * (width * 0.49f * (i / 20f - 1f)) + t.forward * 2f, -t.forward, 3f)) blocked++;
            Assert.AreEqual(0, blocked, "rays blocked of 41");
            Assert.Less(w.size.z, 1.2f, "no deeper than the wall's bend needs");
        }

        static IEnumerable<(Vector3 p, Vector3 n, Vector2 uv)> Corners()
        {
            foreach (var mf in Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude))
            {
                if (!BrushGroup.IsMeshChildName(mf.name) || mf.sharedMesh == null) continue;
                var m = mf.sharedMesh; var v = m.vertices; var n = m.normals; var uv = m.uv;
                for (int i = 0; i < v.Length; i++) yield return (mf.transform.TransformPoint(v[i]), mf.transform.TransformDirection(n[i]), uv[i]);
            }
        }
        static float WorstOffset()
        {
            float worst = 0f; int count = 0;
            foreach (var (p, n, uv) in Corners())
            {
                float x = Mathf.Abs(n.x), y = Mathf.Abs(n.y), z = Mathf.Abs(n.z); if (Mathf.Max(x, y, z) < 0.999f) continue;
                var world = x > 0.9f ? new Vector2(p.z, p.y) : y > 0.9f ? new Vector2(p.x, p.z) : new Vector2(p.x, p.y); worst = Mathf.Max(worst, (uv - world).magnitude); count++;
            }
            Assert.Greater(count, 0); return worst;
        }

        [Test] public void Textures_LineUpWithTheWorld_WhereverTheGroupIs()
        {
            var g = BrushApi.CreateGroup("House"); Assert.IsTrue(g.worldTextures, "on for a new group");
            g.transform.position = new Vector3(0.5f, 0, 0.5f); Plan(Vector3.zero, false, false, g.transform);
            BrushCsg.CheckTextureSpaces(); BrushApi.ForceUpdate(); Assert.Less(WorstOffset(), 1e-3f);
            g.transform.position = new Vector3(0.75f, 1f, 0); BrushCsg.CheckTextureSpaces(); BrushApi.ForceUpdate(); Assert.Less(WorstOffset(), 1e-3f, "moved");
            g.transform.rotation = Quaternion.Euler(0, 90, 0); BrushCsg.CheckTextureSpaces(); BrushApi.ForceUpdate(); Assert.Less(WorstOffset(), 1e-3f, "turned a quarter");
            g.worldTextures = false; BrushCsg.MarkDirty(g); BrushApi.ForceUpdate(); Assert.Greater(WorstOffset(), 0.2f, "off: the group's own");
        }

        [Test] public void PhysicsMaterial_OfAGenerator_IsOnItsColliders([Values(false, true)] bool spline)
        {
            var material = new PhysicsMaterial("Ice"); BrushGenerator g;
            if (spline) { var s = new GameObject("Spline").AddComponent<Spline>(); int a = s.AddPoint(Vector3.zero), b = s.AddPoint(new Vector3(4, 0, 0)); s.AddLink(a, b); g = s; BrushGenerators.Update(s, true); BrushApi.ForceUpdate(); s.physicsMaterial = material; }
            else { var p = Plan(Vector3.zero); p.physicsMaterial = material; g = p; }
            BrushGenerators.Update(g); BrushApi.ForceUpdate();
            var colliders = Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude);
            Assert.Greater(colliders.Length, 0); foreach (var c in colliders) Assert.AreEqual(material, c.sharedMaterial, c.name);
        }
    }
}
