using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace CsgBrush.Editor
{
    /// <summary>
    /// World-space grid enforcement, the way Unreal and TrenchBroom do it: the grid is a world grid, snapping is
    /// absolute (values are rounded to the grid, not moved by increments), sizes are grid multiples, rotation
    /// snaps to fixed angles and scale is never used. The GameObject hierarchy is not allowed to matter: a brush
    /// under a rotated or scaled parent is still snapped in world space, and the parent is reported by the lint.
    /// </summary>
    public static class BrushSnap
    {
        const float kEpsilon = 1e-4f;

        public static float Round(float value, float step) => step > 0f ? Mathf.Round(value / step) * step : value;

        public static Vector3 Round(Vector3 v, float step) => new Vector3(Round(v.x, step), Round(v.y, step), Round(v.z, step));

        /// <summary>Sizes become multiples of the grid, never smaller than one grid step.</summary>
        public static Vector3 SnapSize(Vector3 sizeMeters, float grid)
        {
            if (grid <= 0f) return sizeMeters;
            return new Vector3(Mathf.Max(grid, Round(sizeMeters.x, grid)), Mathf.Max(grid, Round(sizeMeters.y, grid)), Mathf.Max(grid, Round(sizeMeters.z, grid)));
        }

        public static Quaternion SnapRotation(Quaternion worldRotation, float degrees)
        {
            if (degrees <= 0f) return worldRotation;
            var e = worldRotation.eulerAngles;
            return Quaternion.Euler(Round(e.x, degrees), Round(e.y, degrees), Round(e.z, degrees));
        }

        /// <summary>True when the rotation maps the local axes onto world axes (multiples of 90 degrees).</summary>
        public static bool IsAxisAligned(Quaternion worldRotation)
        {
            var x = worldRotation * Vector3.right; var y = worldRotation * Vector3.up; var z = worldRotation * Vector3.forward;
            return IsAxis(x) && IsAxis(y) && IsAxis(z);
        }

        static bool IsAxis(Vector3 v)
        {
            v = new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
            return (Mathf.Abs(v.x - 1f) < 1e-3f && v.y < 1e-3f && v.z < 1e-3f) || (Mathf.Abs(v.y - 1f) < 1e-3f && v.x < 1e-3f && v.z < 1e-3f) || (Mathf.Abs(v.z - 1f) < 1e-3f && v.x < 1e-3f && v.y < 1e-3f);
        }

        /// <summary>World-space extents of a brush of the given size under an axis-aligned rotation.</summary>
        public static Vector3 WorldExtents(Vector3 size, Quaternion worldRotation)
        {
            var x = worldRotation * new Vector3(size.x, 0f, 0f); var y = worldRotation * new Vector3(0f, size.y, 0f); var z = worldRotation * new Vector3(0f, 0f, size.z);
            return new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x), Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y), Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
        }

        /// <summary>A brush's snapped size: grid multiples, except a door's or window's, which is its own.</summary>
        public static Vector3 SnapBrushSize(Brush brush, Vector3 size, float grid) => brush.IsOpening ? size : SnapSize(size, grid);

        /// <summary>
        /// The size with only the axes that differ from <paramref name="before"/> snapped: a brush drawn on a finer grid keeps
        /// its thickness when it is moved, turned or made wider on a coarser one.
        /// </summary>
        public static Vector3 SnapResized(Brush brush, Vector3 size, Vector3 before, float grid)
        {
            var snapped = SnapBrushSize(brush, size, grid);
            for (int i = 0; i < 3; i++) if (Mathf.Abs(size[i] - before[i]) < kEpsilon) snapped[i] = size[i];
            return snapped;
        }

        /// <summary>
        /// A brush's snapped position by its <see cref="Brush.gridSnap"/>: Shape puts the lowest corner of its world bounds (its
        /// outermost vertices) on the grid at any rotation, so axis-aligned faces lie on grid lines as in Hammer or TrenchBroom;
        /// Pivot puts its pivot on the grid. Curved and spiral stairs snap their axis, which is their pivot. A floor or
        /// another brush's top nearer than the grid line holds the bottom (<see cref="Brush.snapToFloors"/>).
        /// </summary>
        public static Vector3 SnapBrushPosition(Brush brush, Vector3 worldPosition, Vector3 size, Quaternion worldRotation, float grid)
        {
            if (grid <= 0f) return worldPosition;
            if (brush.gridSnap == GridSnap.Pivot || brush.HasParametricSize) return Round(worldPosition, grid);
            var min = ShapeMin(brush, size, worldRotation);
            var corner = worldPosition + min;
            var snapped = Round(corner, grid);
            if (FloorSnap.StandsOn(brush, worldPosition, worldRotation, corner.y, Mathf.Abs(snapped.y - corner.y), out float floor)) snapped.y = floor;
            return snapped - min;
        }

        /// <summary>
        /// The snapped position along the world axes the brush was moved or resized along since it was last accepted, the
        /// position it has along the others: a drag along X never shifts a brush that is off the grid along Z, which Undo,
        /// recording only what was dragged, could not put back.
        /// </summary>
        static Vector3 OnlyMoved(Brush brush, Vector3 position, Vector3 snapped, Vector3 size, Quaternion rotation)
        {
            if (!s_Accepted.TryGetValue(brush, out var last)) return snapped;
            Vector3 now = WorldExtents(size, rotation), before = WorldExtents(last.size, rotation);
            for (int i = 0; i < 3; i++)
                if (Mathf.Abs(position[i] - last.position[i]) < kEpsilon && Mathf.Abs(now[i] - before[i]) < kEpsilon) snapped[i] = position[i];
            return snapped;
        }

        /// <summary>The lowest corner of the shape's world bounds relative to its transform, for a size and a rotation.</summary>
        static Vector3 ShapeMin(Brush brush, Vector3 size, Quaternion worldRotation)
        {
            BrushPolyhedron poly;
            if (brush.shape == BrushShape.Custom) poly = BrushGeometry.Polyhedron(brush);
            else
            {
                var p = BrushGeometry.ShapeParams.From(brush);
                p.size = Vector3.Max(size, Vector3.one * 0.001f); p.shift = brush.PivotShiftFor(p.size);
                poly = BrushGeometry.ShapePolyhedron(brush.shape, p);
            }
            if (poly == null || poly.vertices == null || poly.vertices.Length == 0) return -WorldExtents(size, worldRotation) * 0.5f;
            var min = Vector3.positiveInfinity;
            foreach (var v in poly.vertices) min = Vector3.Min(min, worldRotation * v);
            return min;
        }

        // the pose each brush was last left in: its position is snapped again only when it moved or was resized since, so a
        // rotation (or an undo, or loading the scene) never moves it
        static readonly Dictionary<Brush, (Vector3 position, Quaternion rotation, Vector3 size, float rise)> s_Accepted = new Dictionary<Brush, (Vector3, Quaternion, Vector3, float)>();
        static readonly HashSet<Brush> s_Once = new HashSet<Brush>();

        /// <summary>Take the brush's pose as it is: the next snap moves it only if it is moved or resized after this.</summary>
        public static void Accept(Brush brush)
        {
            if (brush == null) return;
            if (s_Accepted.Count > 2 * Brush.Active.Count + 64) { var dead = new List<Brush>(); foreach (var b in s_Accepted.Keys) if (b == null) dead.Add(b); foreach (var b in dead) s_Accepted.Remove(b); }
            var t = brush.transform;
            s_Accepted[brush] = (t.position, t.rotation, brush.size, brush.HasParametricSize ? FloorSnap.Rise(brush) : 0f);
        }

        /// <summary>Snap the brush's position at its next snap whatever happened to it (a new brush).</summary>
        public static void SnapOnce(Brush brush) { if (brush != null) s_Once.Add(brush); }

        /// <summary>Whether the brush's position is to be snapped: forced, or moved or resized since it was last accepted. A brush seen for the first time (loaded) is accepted where it is.</summary>
        static bool ShouldSnapPosition(Brush brush, Vector3 size, bool force)
        {
            if (force) return true;
            if (!s_Accepted.TryGetValue(brush, out var last)) return false;
            return (brush.transform.position - last.position).sqrMagnitude > kEpsilon * kEpsilon || (size - last.size).sqrMagnitude > kEpsilon * kEpsilon
                || (brush.HasParametricSize && Mathf.Abs(FloorSnap.Rise(brush) - last.rise) > kEpsilon);
        }

        /// <summary>Snapped world position: the minimum corner lands on the grid for axis-aligned brushes, the pivot otherwise.</summary>
        public static Vector3 SnapPosition(Vector3 worldPosition, Vector3 size, Quaternion worldRotation, float grid)
        {
            if (grid <= 0f) return worldPosition;
            if (!IsAxisAligned(worldRotation)) return Round(worldPosition, grid);
            var half = WorldExtents(size, worldRotation) * 0.5f;
            var corner = Round(worldPosition - half, grid);
            return corner + half;
        }

        /// <summary>
        /// Clear a snapped brush's changed flag. The snap check reads that flag to notice moves, so a move it would have seen
        /// (by a script, or a parent) is passed on here: the pick shape and the rotated-parents answer are measured again.
        /// </summary>
        static void ClearChanged(Brush brush, Transform t)
        {
            if (!t.hasChanged) return;
            BrushCache.Forget(brush);
            s_ParentsVersion = -1;
            t.hasChanged = false;
        }

        /// <summary>Snap one brush in world space. Returns true when anything changed. Records nothing with Undo.</summary>
        public static bool Snap(Brush brush)
        {
            var s = BrushSettings.instance;
            bool force = brush != null && s_Once.Remove(brush);
            if (brush == null || !s.snapToGrid || brush.IsPlaced) return false; // a generator places its own brushes; doors and windows are placed on walls
            float grid = s.GridMeters;
            var t = brush.transform;
            bool changed = false;

            if (brush.shape == BrushShape.Custom) { changed = SnapCustom(brush, grid, s.rotationSnapDegrees, force); Accept(brush); return changed; }
            if (brush.HasParametricSize) { changed = SnapPivot(brush, grid, s.rotationSnapDegrees, force); Accept(brush); return changed; }

            // The Scale tool resizes the brush: any scale the user applied on top of the parent counter-scale is
            // applied to the size, then the world scale goes back to one.
            var desiredScale = CounterScale(t);
            var size = brush.size;
            if ((t.localScale - desiredScale).sqrMagnitude > kEpsilon * kEpsilon)
            {
                var user = UserScale(t, desiredScale);
                size = new Vector3(size.x * user.x, size.y * user.y, size.z * user.z);
                t.localScale = desiredScale;
                changed = true;
            }
            bool floors = FloorSnap.Applies(brush);
            bool snapPosition = ShouldSnapPosition(brush, size, force);
            float height = size.y;
            size = force ? SnapBrushSize(brush, size, grid) : SnapResized(brush, size, s_Accepted.TryGetValue(brush, out var last) ? last.size : brush.size, grid);
            if (floors && !snapPosition) size.y = height; // left where it was: it may stand between two floors
            Vector3? fitted = null;
            if (floors && snapPosition)
            {
                var turned = SnapRotation(t.rotation, s.rotationSnapDegrees);
                var at = SnapBrushPosition(brush, t.position, size, turned, grid);
                float bottom = at.y + ShapeMin(brush, size, turned).y, top = bottom + size.y;
                FloorSnap.FitEnds(brush, at, turned, grid, ref bottom, ref top);
                size.y = top - bottom; at.y = bottom - ShapeMin(brush, size, turned).y;
                fitted = at;
            }
            if ((size - brush.size).sqrMagnitude > kEpsilon * kEpsilon) { brush.size = size; changed = true; }

            var rotation = SnapRotation(t.rotation, s.rotationSnapDegrees);
            if (Quaternion.Angle(rotation, t.rotation) > 1e-3f) { t.rotation = rotation; changed = true; }

            if (floors ? snapPosition : snapPosition || ShouldSnapPosition(brush, size, false)) // a rotation alone never moves the brush
            {
                var position = fitted ?? SnapBrushPosition(brush, t.position, size, rotation, grid);
                if (!force) position = OnlyMoved(brush, t.position, position, size, rotation);
                if ((position - t.position).sqrMagnitude > kEpsilon * kEpsilon) { t.position = position; changed = true; }
            }

            if (changed) BrushSync.NotifyTransformChanged(brush);
            ClearChanged(brush, t);
            Accept(brush);
            return changed;
        }

        /// <summary>The scale the user applied, relative to the counter-scale that keeps world scale at one.</summary>
        static Vector3 UserScale(Transform t, Vector3 counter)
        {
            var l = t.localScale;
            return new Vector3(Mathf.Abs(counter.x) > 1e-6f ? Mathf.Abs(l.x / counter.x) : 1f, Mathf.Abs(counter.y) > 1e-6f ? Mathf.Abs(l.y / counter.y) : 1f, Mathf.Abs(counter.z) > 1e-6f ? Mathf.Abs(l.z / counter.z) : 1f);
        }

        /// <summary>Local scale that gives a world scale of one under the current parent.</summary>
        public static Vector3 CounterScale(Transform t)
        {
            var p = t.parent;
            if (p == null) return Vector3.one;
            var ps = p.lossyScale;
            return new Vector3(Mathf.Abs(ps.x) > 1e-6f ? 1f / ps.x : 1f, Mathf.Abs(ps.y) > 1e-6f ? 1f / ps.y : 1f, Mathf.Abs(ps.z) > 1e-6f ? 1f / ps.z : 1f);
        }

        /// <summary>Shapes built around an axis (curved and spiral stairs): the transform is the axis, so the pivot, rotation and scale snap; the parameters stay.</summary>
        static bool SnapPivot(Brush brush, float grid, float rotationStep, bool force)
        {
            var t = brush.transform;
            bool changed = false;
            bool snapPosition = ShouldSnapPosition(brush, brush.size, force);
            var rotation = SnapRotation(t.rotation, rotationStep);
            if (Quaternion.Angle(rotation, t.rotation) > 1e-3f) { t.rotation = rotation; changed = true; }
            var desiredScale = CounterScale(t);
            if ((t.localScale - desiredScale).sqrMagnitude > kEpsilon * kEpsilon) { t.localScale = desiredScale; changed = true; }
            var position = Round(t.position, grid);
            if (!force) position = OnlyMoved(brush, t.position, position, brush.size, rotation);
            if (snapPosition && FloorSnap.Applies(brush))
            {
                float bottom = position.y, top = bottom + FloorSnap.Rise(brush);
                FloorSnap.FitEnds(brush, position, rotation, grid, ref bottom, ref top);
                position.y = bottom;
                if (FloorSnap.SetRise(brush, top - bottom)) changed = true;
            }
            if (snapPosition && (position - t.position).sqrMagnitude > kEpsilon * kEpsilon) { t.position = position; changed = true; }
            if (changed) BrushSync.NotifyTransformChanged(brush);
            ClearChanged(brush, t);
            return changed;
        }

        /// <summary>
        /// A hand-edited shape has no size box. Rotation snaps as usual and the Scale tool is applied to the vertices. Moved
        /// or scaled, it snaps by its <see cref="Brush.gridSnap"/>: Shape puts its bounds on the grid and, while it is
        /// axis-aligned, every vertex too (a rotated shape is never bent onto the grid); Pivot puts its pivot on the grid
        /// and leaves the vertices to edit mode, which snaps the ones it moves.
        /// </summary>
        static bool SnapCustom(Brush brush, float grid, float rotationStep, bool force)
        {
            var t = brush.transform;
            var poly = brush.polyhedron;
            bool valid = poly != null && poly.IsValid;
            bool changed = false, scaled = false;
            var rotation = SnapRotation(t.rotation, rotationStep);
            if (Quaternion.Angle(rotation, t.rotation) > 1e-3f) { t.rotation = rotation; changed = true; }
            var desiredScale = CounterScale(t);
            if ((t.localScale - desiredScale).sqrMagnitude > kEpsilon * kEpsilon)
            {
                var user = UserScale(t, desiredScale);
                if (valid) for (int i = 0; i < poly.vertices.Length; i++) poly.vertices[i] = Vector3.Scale(poly.vertices[i], user);
                t.localScale = desiredScale; changed = scaled = true;
            }
            if (!ShouldSnapPosition(brush, brush.size, force || scaled)) { FinishCustom(brush, t, changed); return changed; } // a rotation alone never moves it
            var position = SnapBrushPosition(brush, t.position, brush.size, rotation, grid);
            if (!force && !scaled) position = OnlyMoved(brush, t.position, position, brush.size, rotation);
            if ((position - t.position).sqrMagnitude > kEpsilon * kEpsilon) { t.position = position; changed = true; }
            if (valid && brush.gridSnap == GridSnap.Shape && IsAxisAligned(rotation))
            {
                bool moved = false;
                var lift = Vector3.up * OffLevel(brush, grid);
                for (int i = 0; i < poly.vertices.Length; i++)
                {
                    var world = t.TransformPoint(poly.vertices[i]);
                    var snapped = Round(world - lift, grid) + lift;
                    if ((snapped - world).sqrMagnitude > kEpsilon * kEpsilon) { poly.vertices[i] = t.InverseTransformPoint(snapped); moved = true; }
                }
                if (moved)
                {
                    for (int i = 0; i < poly.vertices.Length; i++) poly.EnsurePlanar(i);
                    poly.WeldCoincident(grid * 0.25f);
                    changed = true;
                }
            }
            FinishCustom(brush, t, changed);
            return changed;
        }

        /// <summary>How far a brush's bottom is from the grid: not zero when it stands on a floor that is off the grid.</summary>
        static float OffLevel(Brush brush, float grid)
        {
            float bottom = brush.transform.position.y + ShapeMin(brush, brush.size, brush.transform.rotation).y;
            return bottom - Round(bottom, grid);
        }

        static void FinishCustom(Brush brush, Transform t, bool changed)
        {
            if (changed) BrushSync.NotifyTransformChanged(brush);
            ClearChanged(brush, t);
        }

        /// <summary>Snap every brush that is off the grid; used when rotated or scaled parents are reset.</summary>
        public static int SnapAll(bool recordUndo)
        {
            int count = 0;
            var active = Brush.Active;
            for (int i = active.Count - 1; i >= 0; i--) // backwards: Ensure may not add, but a snap never removes; stay safe either way
            {
                var brush = active[i];
                if (brush == null || !IsOffGrid(brush)) continue;
                if (recordUndo) Undo.RecordObjects(new Object[] { brush, brush.transform }, "Snap brushes to grid");
                SnapOnce(brush); // its parent was reset: put it on the grid wherever it was left
                if (Snap(brush)) { count++; BrushSync.Ensure(brush); }
            }
            return count;
        }

        /// <summary>
        /// True while a scene-view handle is being dragged. Unity's Rotate and Scale handles accumulate from the
        /// current value every frame, so snapping during the drag fights the hand; snapping waits for the release.
        /// </summary>
        public static bool DragInProgress => GUIUtility.hotControl != 0;

        static readonly HashSet<Brush> s_Deferred = new HashSet<Brush>();

        /// <summary>
        /// The undo group of the drag that deferred a brush through Undo (a handle): the snap on release (the Scale tool's
        /// scale becoming the size) is recorded into it, so one undo takes back the whole drag.
        /// </summary>
        static int s_DeferredGroup = -1;

        /// <summary>Snap now, or after the current drag ends.</summary>
        public static void SnapOrDefer(Brush brush)
        {
            if (brush == null) return;
            if (DragInProgress) { DeferRecorded(brush); return; }
            if (Snap(brush)) BrushSync.Ensure(brush);
        }

        /// <summary>Snap at the next update (after the drag, if one is held), recorded into the current undo step.</summary>
        public static void DeferRecorded(Brush brush)
        {
            if (brush == null) return;
            s_Deferred.Add(brush);
            int group = Undo.GetCurrentGroup();
            if (s_DeferredGroup < 0 || group < s_DeferredGroup) s_DeferredGroup = group;
        }

        static Vector3 Divide(Vector3 a, Vector3 b) => new Vector3(Mathf.Abs(b.x) > 1e-6f ? a.x / b.x : a.x, Mathf.Abs(b.y) > 1e-6f ? a.y / b.y : a.y, Mathf.Abs(b.z) > 1e-6f ? a.z / b.z : a.z);

        static readonly Dictionary<Brush, (Matrix4x4 localToWorld, Vector3 shapeScale)> s_Preview = new Dictionary<Brush, (Matrix4x4, Vector3)>();

        /// <summary>
        /// While a handle is dragged the transform (and the wire gizmo) follows the hand freely, but the geometry is
        /// shown where it will snap: the brush's geometry is built at the snapped pose and size instead of at the
        /// transform (see <see cref="TryGetPreview"/>). The release pass then snaps the transform itself.
        /// </summary>
        public static void ApplyPreview(Brush brush)
        {
            var s = BrushSettings.instance;
            float grid = s.GridMeters;
            var t = brush.transform;
            if (brush.IsPlaced) { BrushSync.NotifyTransformChanged(brush); t.hasChanged = false; return; } // no snapped preview: placed by its generator, or a door on its wall
            var R = t.rotation; var T = t.position; var lossy = t.lossyScale;
            var Rs = SnapRotation(R, s.rotationSnapDegrees);
            bool known = s_Accepted.TryGetValue(brush, out var last);
            bool moved = !known || (T - last.position).sqrMagnitude > kEpsilon * kEpsilon; // a rotation alone is shown in place
            if (brush.HasParametricSize)
            {
                s_Preview[brush] = (Matrix4x4.TRS(moved ? OnlyMoved(brush, T, Round(T, grid), brush.size, Rs) : T, Rs, Vector3.one), Vector3.one);
                BrushSync.NotifyTransformChanged(brush);
                t.hasChanged = false;
                return;
            }
            var scaledSize = Vector3.Scale(brush.size, new Vector3(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
            var sizeS = SnapResized(brush, scaledSize, known ? last.size : brush.size, grid);
            bool resized = known && (sizeS - last.size).sqrMagnitude > kEpsilon * kEpsilon;
            var Ts = moved || resized ? OnlyMoved(brush, T, SnapBrushPosition(brush, T, sizeS, Rs, grid), sizeS, Rs) : T;
            var factor = Divide(sizeS, brush.size);
            Ts += Rs * (brush.PivotShiftFor(sizeS) - Vector3.Scale(factor, brush.PivotShift)); // the geometry is scaled about the transform; a distance pivot does not scale with it
            s_Preview[brush] = (Matrix4x4.TRS(Ts, Rs, Vector3.one), factor);
            BrushSync.NotifyTransformChanged(brush);
            t.hasChanged = false;
        }

        /// <summary>The snapped pose and per-axis size factor the geometry is shown with during a drag.</summary>
        public static bool TryGetPreview(Brush brush, out Matrix4x4 localToWorld, out Vector3 shapeScale)
        {
            if (s_Preview.TryGetValue(brush, out var p)) { localToWorld = p.localToWorld; shapeScale = p.shapeScale; return true; }
            localToWorld = Matrix4x4.identity; shapeScale = Vector3.one; return false;
        }

        static void ClearPreview()
        {
            if (s_Preview.Count == 0) return;
            foreach (var b in s_Preview.Keys) if (b != null) BrushSync.NotifyTransformChanged(b);
            s_Preview.Clear();
        }

        /// <summary>Snap the brushes whose transform changed since the last check (edits made without Undo).</summary>
        public static void ProcessChanged()
        {
            bool snap = BrushSettings.instance.snapToGrid;
            if (DragInProgress)
            {
                if (!snap) return;
                // preview: geometry at the snapped pose, transform free
                var dragged = Brush.Active;
                for (int i = 0; i < dragged.Count; i++)
                {
                    var brush = dragged[i];
                    if (brush == null || (!brush.CachedTransform.hasChanged && !s_Deferred.Contains(brush))) continue;
                    s_ParentsVersion = -1;
                    s_Deferred.Add(brush);
                    ApplyPreview(brush);
                }
                return;
            }
            ClearPreview();
            if (s_Deferred.Count > 0)
            {
                // release: snap the transform and rebuild; a drag made through Undo gets the snap in its undo step
                int group = s_DeferredGroup; s_DeferredGroup = -1;
                var released = new List<Brush>(s_Deferred); released.RemoveAll(b => b == null);
                released.Sort((a, b) => a.transform.position.y.CompareTo(b.transform.position.y)); // what others stand on goes first
                foreach (var brush in released)
                {
                    if (snap)
                    {
                        if (group >= 0) Undo.RecordObjects(new Object[] { brush, brush.transform }, "Snap brush");
                        Snap(brush);
                    }
                    BrushSync.Ensure(brush);
                }
                s_Deferred.Clear();
                if (group >= 0 && snap) Undo.CollapseUndoOperations(group);
            }
            var active = Brush.Active;
            for (int i = 0; i < active.Count; i++)
            {
                var brush = active[i]; // registered brushes are alive: OnDisable always runs before a brush is destroyed
                var t = brush.CachedTransform;
                if (!t.hasChanged) continue;
                s_ParentsVersion = -1; // a brush or one of its parents moved
                // Something moved this brush outside Undo (a script, a parent, the snap itself): rebuild its model.
                if (snap && Snap(brush)) BrushSync.Ensure(brush);
                else BrushSync.NotifyTransformChanged(brush);
                t.hasChanged = false;
            }
        }

        // ------------------------------------------------------------------ lint

        public static bool IsOffGrid(Brush brush)
        {
            var s = BrushSettings.instance;
            float grid = s.GridMeters;
            var t = brush.transform;
            if (brush.IsPlaced) return false;
            bool floors = FloorSnap.Applies(brush);
            Vector3 Level(Vector3 off) { if (floors) off.y = 0f; return off; } // stairs take their height from the floors they join
            if (brush.shape == BrushShape.Custom || brush.HasParametricSize)
            {
                if (Quaternion.Angle(SnapRotation(t.rotation, s.rotationSnapDegrees), t.rotation) > 1e-3f) return true;
                if ((t.lossyScale - Vector3.one).sqrMagnitude > 1e-4f) return true;
                if (Level(SnapBrushPosition(brush, t.position, brush.size, t.rotation, grid) - t.position).sqrMagnitude > kEpsilon * kEpsilon) return true;
                if (brush.HasParametricSize || brush.gridSnap != GridSnap.Shape || !IsAxisAligned(t.rotation)) return false;
                var poly = brush.polyhedron;
                if (poly == null || !poly.IsValid) return false;
                var lift = Vector3.up * OffLevel(brush, grid);
                foreach (var v in poly.vertices) { var w = t.TransformPoint(v) - lift; if ((Round(w, grid) - w).sqrMagnitude > kEpsilon * kEpsilon) return true; }
                return false;
            }
            if (Level(SnapBrushSize(brush, brush.size, grid) - brush.size).sqrMagnitude > kEpsilon * kEpsilon) return true;
            if (Quaternion.Angle(SnapRotation(t.rotation, s.rotationSnapDegrees), t.rotation) > 1e-3f) return true;
            if ((t.lossyScale - Vector3.one).sqrMagnitude > 1e-4f) return true;
            return Level(SnapBrushPosition(brush, t.position, brush.size, t.rotation, grid) - t.position).sqrMagnitude > kEpsilon * kEpsilon;
        }

        /// <summary>An ancestor that rotates by other than 90 degrees or scales makes the grid meaningless for its brushes.</summary>
        public static Transform TransformedParent(Brush brush)
        {
            for (var p = brush.transform.parent; p != null; p = p.parent)
            {
                if ((p.lossyScale - Vector3.one).sqrMagnitude > 1e-6f) return p;
                if (!IsAxisAligned(p.rotation)) return p;
            }
            return null;
        }

        public static List<Brush> OffGridBrushes()
        {
            var list = new List<Brush>();
            var active = Brush.Active;
            for (int i = 0; i < active.Count; i++) if (active[i] != null && IsOffGrid(active[i])) list.Add(active[i]);
            return list;
        }

        static readonly List<Transform> s_Parents = new List<Transform>();
        static int s_ParentsVersion = -1;

        /// <summary>Forget the rotated or scaled parents found last time; the hierarchy changed.</summary>
        public static void InvalidateParents() => s_ParentsVersion = -1;

        /// <summary>
        /// The ancestors that rotate or scale brushes, each once. Drawn by the overlay on every GUI event, so the answer is
        /// kept until a brush joins or leaves, a brush or parent moves, or the hierarchy changes. Do not modify the list.
        /// </summary>
        public static List<Transform> TransformedParents()
        {
            if (s_ParentsVersion == Brush.ActiveVersion && !HasDestroyed(s_Parents)) return s_Parents;
            s_Parents.Clear();
            var set = new HashSet<Transform>();
            var active = Brush.Active;
            for (int i = 0; i < active.Count; i++)
            {
                var brush = active[i];
                if (brush == null || brush.IsPlaced) continue; // placed by its generator (or its wall), whatever the rotation
                var p = TransformedParent(brush);
                if (p != null && set.Add(p)) s_Parents.Add(p);
            }
            s_ParentsVersion = Brush.ActiveVersion;
            return s_Parents;
        }

        static bool HasDestroyed(List<Transform> list) { for (int i = 0; i < list.Count; i++) if (list[i] == null) return true; return false; }

        /// <summary>Reset rotation and scale of the offending parents (with Undo) and re-snap their brushes.</summary>
        public static int ResetTransformedParents()
        {
            var parents = new List<Transform>(TransformedParents());
            foreach (var p in parents)
            {
                Undo.RecordObject(p, "Reset parent transform");
                p.rotation = SnapRotation(p.rotation, 90f);
                p.localScale = Vector3.one;
            }
            if (parents.Count > 0) SnapAll(true);
            return parents.Count;
        }
    }
}
