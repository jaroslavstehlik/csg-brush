using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace CsgBrush.Editor
{
    /// <summary>
    /// Joins storeys: stairs take their height from the floors they stand on and lead to, the way a stair in a building
    /// program runs from one level to the next (the rise decides the height of each step, not the grid), and a floor plan
    /// that is moved lands on the storey below it. Off per object: <see cref="Brush.snapToFloors"/>, <see cref="FloorPlan.snapToGrid"/>.
    /// </summary>
    [InitializeOnLoad]
    public static class FloorSnap
    {
        /// <summary>How far past its outline a flight looks for the floor it leads to, metres.</summary>
        const float ReachMeters = 0.6f;
        const float Eps = 1e-4f;

        static FloorSnap()
        {
            BrushGenerators.Rebuilt += g => { if (g is FloorPlan plan) RefitStairs(plan); };
            EditorApplication.update += FlushMoved;
        }

        /// <summary>How far a floor may be from the grid height it replaces: half a grid step (what rounding can lose), at least 0.25 m.</summary>
        static float Tolerance(float grid) => Mathf.Max(0.25f, grid * 0.5f) + 0.01f;

        /// <summary>A level face to stand on, in the world: its height, its outline's box, the brush it is on.</summary>
        struct Surface { public float y; public Rect area; public Brush brush; }

        /// <summary>The level faces wide enough to stand on that lie over an area; walls' tops only when asked for.</summary>
        static List<Surface> Surfaces(Rect over, UnityEngine.SceneManagement.Scene scene, System.Predicate<Brush> skip, bool wallTops)
        {
            var found = new List<Surface>();
            var active = Brush.Active;
            for (int i = 0; i < active.Count; i++)
            {
                var b = active[i];
                if (b == null || b.operation != BrushOperation.Add || b.collision != Colliders.ColliderKind.Solid || b.gameObject.scene != scene || skip(b)) continue;
                bool wall = b.generatedBy is FloorPlan && (b.name.StartsWith("Wall") || b.name.StartsWith("Junction"));
                if (wall && !wallTops) continue;
                var poly = BrushGeometry.Polyhedron(b);
                if (poly == null || !poly.IsValid) continue;
                var m = BrushGeometry.LocalToWorld(b);
                foreach (var f in poly.faces)
                {
                    int n = f.indices.Length;
                    var p = new Vector3[n]; var min = Vector3.positiveInfinity; var max = Vector3.negativeInfinity;
                    for (int k = 0; k < n; k++) { p[k] = m.MultiplyPoint3x4(poly.vertices[f.indices[k]]); min = Vector3.Min(min, p[k]); max = Vector3.Max(max, p[k]); }
                    if (max.y - min.y > 1e-3f) continue; // not level
                    var area = Rect.MinMaxRect(min.x, min.z, max.x, max.z);
                    if (!area.Overlaps(over)) continue;
                    var normal = Vector3.zero; float around = 0f;
                    for (int k = 0; k < n; k++) { var a = p[k] - p[0]; var c = p[(k + 1) % n] - p[0]; normal += Vector3.Cross(a, c); around += (p[(k + 1) % n] - p[k]).magnitude; }
                    if (normal.y <= 0f) continue; // an underside
                    if (!wall && normal.y / Mathf.Max(1e-6f, around) < 0.24f) continue; // twice the area by the outline: a tread or a wall's top is a strip
                    found.Add(new Surface { y = max.y, area = area, brush = b });
                }
            }
            return found;
        }

        static bool Nearest(List<Surface> surfaces, float y, float tolerance, out Surface best)
        {
            best = default; float d = tolerance;
            foreach (var s in surfaces)
            {
                float own = Mathf.Abs(s.y - y);
                if (own < d - Eps || (own <= d + Eps && best.brush != null && s.y > best.y)) { d = Mathf.Min(d, own); best = s; }
            }
            return best.brush != null;
        }

        // ------------------------------------------------------------------ stairs

        static bool IsStairs(BrushShape shape) => shape == BrushShape.Stairs || shape == BrushShape.CurvedStairs || shape == BrushShape.SpiralStairs;

        /// <summary>Do the brush's ends snap to floors: stairs with the setting on, upright, on the grid themselves?</summary>
        public static bool Applies(Brush brush) => brush != null && brush.snapToFloors && IsStairs(brush.shape) && !brush.IsPlaced
            && Vector3.Dot(brush.transform.up, Vector3.up) > 0.9999f;

        /// <summary>The stairs' outline from above, at a pose.</summary>
        static Rect Outline(Brush brush, Vector3 position, Quaternion rotation)
        {
            var min = new Vector2(float.MaxValue, float.MaxValue); var max = -min;
            var poly = BrushGeometry.Polyhedron(brush);
            foreach (var v in poly.vertices) { var w = position + rotation * v; min = Vector2.Min(min, new Vector2(w.x, w.z)); max = Vector2.Max(max, new Vector2(w.x, w.z)); }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        static Rect Grow(Rect r, float by) => Rect.MinMaxRect(r.xMin - by, r.yMin - by, r.xMax + by, r.yMax + by);

        /// <summary>
        /// The heights of the floors a flight from <paramref name="bottom"/> to <paramref name="top"/> joins: the one under
        /// it, and the one at its top. An end with no floor near keeps its height.
        /// </summary>
        public static void FitEnds(Brush brush, Vector3 position, Quaternion rotation, float grid, ref float bottom, ref float top)
        {
            var outline = Outline(brush, position, rotation);
            var surfaces = Surfaces(Grow(outline, ReachMeters), brush.gameObject.scene, b => b == brush, false);
            float tolerance = Tolerance(grid), newBottom = bottom, newTop = top;
            var under = surfaces.FindAll(s => s.area.Overlaps(outline));
            if (Nearest(under, bottom, tolerance, out var below)) newBottom = below.y;
            if (Nearest(surfaces, top, tolerance, out var above)) newTop = above.y;
            if (newTop - newBottom < BrushPolyhedron.MinStepHeight) return;
            bottom = newBottom; top = newTop;
        }

        /// <summary>The height curved or spiral stairs climb, from their axis' foot.</summary>
        public static float Rise(Brush brush) => brush.addToFirstStep + brush.numSteps * Mathf.Max(BrushPolyhedron.MinStepHeight, brush.stepHeight);

        /// <summary>Curved or spiral stairs that climb a height: the steps nearest the step height that fill it exactly.</summary>
        public static bool SetRise(Brush brush, float rise)
        {
            if (Mathf.Abs(Rise(brush) - rise) < Eps) return false;
            float climb = rise - brush.addToFirstStep;
            if (climb < BrushPolyhedron.MinStepHeight) return false;
            int n = BrushPolyhedron.StepCount(climb, brush.stepHeight);
            while (n > 1 && climb / n < BrushPolyhedron.MinStepHeight) n--;
            brush.numSteps = n; brush.stepHeight = climb / n;
            return true;
        }

        /// <summary>A floor plan was edited or moved: the stairs at its floor meet it again (undoable with the edit).</summary>
        public static void RefitStairs(FloorPlan plan)
        {
            var s = BrushSettings.instance;
            if (!s.snapToGrid || plan == null) return;
            var active = Brush.Active;
            for (int i = 0; i < active.Count; i++)
            {
                var b = active[i];
                if (!Applies(b) || b.gameObject.scene != plan.gameObject.scene) continue;
                Ends(b, out float bottom, out float top);
                float newBottom = bottom, newTop = top;
                FitEnds(b, b.transform.position, b.transform.rotation, s.GridMeters, ref newBottom, ref newTop);
                if (Mathf.Abs(newBottom - bottom) < Eps && Mathf.Abs(newTop - top) < Eps) continue;
                BrushSnap.SnapOnce(b); BrushSnap.DeferRecorded(b);
            }
        }

        static void Ends(Brush b, out float bottom, out float top)
        {
            bottom = float.MaxValue; top = float.MinValue;
            foreach (var v in BrushGeometry.Polyhedron(b).vertices) { float y = b.transform.TransformPoint(v).y; bottom = Mathf.Min(bottom, y); top = Mathf.Max(top, y); }
            if (b.HasParametricSize) bottom = b.transform.position.y; // spiral treads hang above the foot
        }

        // ------------------------------------------------------------------ the opening over the stairs

        /// <summary>Clear height over a tread, metres: the floor above is opened from where there would be less. A door's 2 m, and the step a character is lifted by as it climbs.</summary>
        const float HeadroomMeters = 2.3f;

        /// <summary>
        /// Cut the floor (and a ceiling right under it) over a flight, from where the headroom ends to its top: a subtract
        /// brush after the floor in the Hierarchy. Undoable. Null with the reason when there is nothing to cut, or when the
        /// cut would carve the stairs too.
        /// </summary>
        public static Brush CutOpening(Brush stairs, out string problem)
        {
            problem = null;
            if (stairs == null || !IsStairs(stairs.shape)) { problem = "Select stairs."; return null; }
            Ends(stairs, out float bottom, out float top);
            var t = stairs.transform;
            var outline = Outline(stairs, t.position, t.rotation);
            var slabs = Surfaces(outline, stairs.gameObject.scene, b => b == stairs, false).FindAll(s => s.y > bottom + 0.5f && s.y < top + 0.05f && s.y > top - 1f);
            if (slabs.Count == 0) { problem = "No floor over these stairs."; return null; }
            // the object each slab belongs to in the Hierarchy: its floor plan, or itself; the cut goes after the last of them
            Transform last = null; var layers = new HashSet<int>(); float under = float.MaxValue;
            var group = BrushCsg.ModelOf(slabs[0].brush);
            foreach (var s in slabs)
            {
                if (BrushCsg.ModelOf(s.brush) != group) { problem = "The floors over these stairs are in different brush groups."; return null; }
                var owner = s.brush.generatedBy != null ? s.brush.generatedBy.transform : s.brush.transform;
                if (last == null || Order(owner, last) > 0) last = owner;
                layers.Add(s.brush.gameObject.layer);
                foreach (var v in BrushGeometry.Polyhedron(s.brush).vertices) under = Mathf.Min(under, BrushGeometry.LocalToWorld(s.brush).MultiplyPoint3x4(v).y);
            }
            // the stairs must come after the cut where they are combined with it
            bool shared = BrushCsg.ModelOf(stairs) == group && layers.Contains(stairs.gameObject.layer);
            if (shared && t.IsChildOf(last)) { problem = "Take the stairs out of the floor plan first."; return null; }
            bool before = shared && Order(t, last) < 0;
            if (before && t.parent != last.parent) { problem = "Put the stairs below the floor in the Hierarchy first."; return null; }

            // the box in the stairs' own axes
            var local = new Bounds(); bool any = false;
            foreach (var v in BrushGeometry.Polyhedron(stairs).vertices) { if (!any) { local = new Bounds(v, Vector3.zero); any = true; } else local.Encapsulate(v); }
            float z0 = local.min.z;
            if (stairs.shape == BrushShape.Stairs)
            {
                int steps = BrushPolyhedron.StepCount(local.size.y, stairs.stepHeight); float rise = local.size.y / steps, run = local.size.z / steps;
                int open = Mathf.Clamp(Mathf.CeilToInt((under - HeadroomMeters - bottom) / rise - 1e-3f) - 1, 0, steps - 1); // the first tread with too little room
                z0 += open * run;
            }
            const float margin = BrushSettings.OpeningMarginMeters;
            float y0 = under - margin, y1 = top + margin;
            var size = new Vector3(local.size.x, y1 - y0, local.max.z - z0);
            var centre = t.TransformPoint(new Vector3(local.center.x, 0f, (z0 + local.max.z) * 0.5f)); centre.y = (y0 + y1) * 0.5f;

            int undo = Undo.GetCurrentGroup();
            Brush made = null; int index = last.GetSiblingIndex();
            foreach (int layer in layers)
            {
                made = BrushApi.Create(BrushShape.Box, centre, size, t.rotation, last.parent, "Stairwell", false);
                BrushApi.SetOperation(made, BrushOperation.Subtract);
                made.cutFaces = CutFaces.CutSolidMaterial;
                made.gameObject.layer = layer;
                Undo.SetSiblingIndex(made.transform, ++index, "Cut stairwell");
            }
            if (before) Undo.SetSiblingIndex(t, made.transform.GetSiblingIndex(), "Cut stairwell");
            Undo.CollapseUndoOperations(undo);
            BrushSync.Ensure(made);
            BrushCsg.InvalidateGrouping(); BrushCsg.MarkAllDirty();
            return made;
        }

        // ------------------------------------------------------------------ standing on a floor

        /// <summary>
        /// The level top (a floor, a table) a solid brush's bottom is at, when one under it is nearer than
        /// <paramref name="within"/>, the way to the nearest grid line: a storey is seldom a whole number of grid steps, and
        /// furniture rounded to the grid would float over its floor or sink into it.
        /// </summary>
        public static bool StandsOn(Brush brush, Vector3 position, Quaternion rotation, float bottom, float within, out float floor)
        {
            floor = 0f;
            if (within < Eps || !brush.snapToFloors || IsStairs(brush.shape) || brush.operation != BrushOperation.Add || brush.IsPlaced) return false;
            Rect? outline = null; bool found = false; float best = within;
            var scene = brush.gameObject.scene; var active = Brush.Active;
            for (int i = 0; i < active.Count; i++)
            {
                var b = active[i];
                if (b == null || b == brush || b.operation != BrushOperation.Add || b.collision != Colliders.ColliderKind.Solid) continue;
                BrushHooks.WorldBox(b, out var min, out var max);
                float d = Mathf.Abs(max.y - bottom);
                if (d > best + Eps || found && d >= best || b.gameObject.scene != scene) continue; // most brushes end here
                outline ??= Outline(brush, position, rotation);
                if (!outline.Value.Overlaps(Rect.MinMaxRect(min.x, min.z, max.x, max.z)) || !HasLevelTop(b, max.y, outline.Value)) continue;
                best = d; floor = max.y; found = true;
            }
            return found;
        }

        static bool HasLevelTop(Brush b, float y, Rect over)
        {
            var poly = BrushGeometry.Polyhedron(b); var m = BrushGeometry.LocalToWorld(b);
            if (poly == null || !poly.IsValid) return false;
            foreach (var f in poly.faces)
            {
                var min = Vector3.positiveInfinity; var max = Vector3.negativeInfinity;
                foreach (int k in f.indices) { var p = m.MultiplyPoint3x4(poly.vertices[k]); min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                if (min.y > y - 1e-3f && Rect.MinMaxRect(min.x, min.z, max.x, max.z).Overlaps(over)) return true;
            }
            return false;
        }

        /// <summary>Which of two objects comes first in the Hierarchy (depth first, the order brushes are combined in): negative for a.</summary>
        static int Order(Transform a, Transform b)
        {
            if (a == b) return 0;
            List<int> Path(Transform t) { var p = new List<int>(); for (; t != null; t = t.parent) p.Insert(0, t.GetSiblingIndex()); return p; }
            var pa = Path(a); var pb = Path(b);
            for (int i = 0; i < pa.Count && i < pb.Count; i++) if (pa[i] != pb[i]) return pa[i] - pb[i];
            return pa.Count - pb.Count;
        }

        // ------------------------------------------------------------------ floor plans

        static readonly HashSet<FloorPlan> s_Moved = new HashSet<FloorPlan>();
        static int s_MovedGroup = -1;

        /// <summary>A floor plan was moved by hand: it snaps when the drag ends, in the same undo step.</summary>
        public static void Moved(FloorPlan plan)
        {
            if (plan == null || !plan.snapToGrid) return;
            s_Moved.Add(plan);
            int group = Undo.GetCurrentGroup();
            if (s_MovedGroup < 0 || group < s_MovedGroup) s_MovedGroup = group;
        }

        /// <summary>Snap the plans moved since the last call, unless one is still being dragged (the editor loop does this every update).</summary>
        public static void FlushMoved()
        {
            if (s_Moved.Count == 0 || BrushSnap.DragInProgress || Application.isPlaying) return;
            var list = new List<FloorPlan>(s_Moved); s_Moved.Clear();
            int group = s_MovedGroup; s_MovedGroup = -1;
            if (!BrushSettings.instance.snapToGrid) return;
            foreach (var plan in list)
            {
                if (plan == null) continue;
                var p = SnapPosition(plan, BrushSettings.instance.GridMeters);
                if ((p - plan.transform.position).sqrMagnitude > Eps * Eps)
                {
                    Undo.RecordObject(plan.transform, "Move floor plan");
                    plan.transform.position = p;
                }
                RefitStairs(plan);
            }
            if (group >= 0) Undo.CollapseUndoOperations(group);
        }

        /// <summary>
        /// A plan's snapped position: x and z on the grid; its floor level with a floor or ceiling under it, or its slab
        /// standing on one or on walls, when one is within half a grid step; else on the grid.
        /// </summary>
        public static Vector3 SnapPosition(FloorPlan plan, float grid)
        {
            var at = plan.transform.position;
            if (grid <= 0f) return at;
            var p = BrushSnap.Round(at, grid);
            if (plan.points.Count == 0) return p;
            var min = new Vector2(float.MaxValue, float.MaxValue); var max = -min;
            foreach (var q in plan.points) { var w = plan.transform.TransformPoint(q); min = Vector2.Min(min, new Vector2(w.x, w.z)); max = Vector2.Max(max, new Vector2(w.x, w.z)); }
            float best = grid * 0.5f + Eps; // a storey this near wins over the grid, however fine: a plan a centimetre off its storey is never meant
            void Try(float y) { float d = Mathf.Abs(y - at.y); if (d < best) { best = d; p.y = y; } }
            foreach (var s in Surfaces(Rect.MinMaxRect(min.x, min.y, max.x, max.y), plan.gameObject.scene, b => b.transform.IsChildOf(plan.transform), true))
            {
                Try(s.y);
                if (plan.floor) Try(s.y + plan.floorThickness);
            }
            return p;
        }
    }
}
