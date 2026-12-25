using System;
using System.Collections.Generic;
using UnityEngine;

namespace CsgBrush
{
    /// <summary>
    /// A floor plan: a network of walls drawn on the floor. Points are joined by walls, and a point may join any number of
    /// walls, so interior walls belong to the same plan as the outside ones. Walls that cross or end on another wall are
    /// joined there; every enclosed area is a room with its own floor and ceiling. Walls on the outside of the building
    /// stand on the side of the line set by <see cref="side"/>; every other wall is centred on its line. Everything is
    /// generated (see <see cref="BrushGenerator"/>): change the plan and the brushes follow. Door and window brushes under
    /// it ride on its walls (see <see cref="WallAnchor"/>).
    /// </summary>
    [AddComponentMenu("CSG Brush/Floor Plan")]
    [Icon("Packages/digital.dream.csgbrush/Brushes/Editor/Icons/FloorPlan.png")]
    [DisallowMultipleComponent]
    public sealed class FloorPlan : PointGraph
    {
        public enum Side
        {
            [Tooltip("Outside walls stand outside the line: the line is the rooms' inner face.")] Outside,
            [Tooltip("Outside walls are centred on the line.")] Centered,
            [Tooltip("Outside walls stand inside the line.")] Inside,
        }

        /// <summary>
        /// The floor and ceiling of one room, for rooms that differ from the plan's defaults. A room is found again by the ids
        /// of the points around it, so it keeps its settings while walls move; a room split by a new wall passes them to both
        /// halves.
        /// </summary>
        [Serializable]
        public sealed class RoomSettings
        {
            public List<int> boundary = new List<int>();
            public bool floor = true;
            public Material floorMaterial;
            public bool ceiling;
            public Material ceilingMaterial;
        }

        /// <summary>The walls, by the ids of their two points (the graph's links).</summary>
        public List<Link> walls { get => links; set => links = value; }
        /// <summary>A floor plan's points lie on its floor.</summary>
        public override bool Flat => true;
        [HideInInspector] public List<RoomSettings> rooms = new List<RoomSettings>();
        /// <summary>Plans from before wall networks were an outline through the points in order: closed joined the last to the first. Read once, when they are converted.</summary>
        [HideInInspector] public bool closed;

        [Header("Walls")]
        [Tooltip("Thickness of walls on the outside of the building, metres.")] public float wallThickness = 0.2f;
        [Tooltip("Thickness of walls between rooms and of free-standing walls, metres.")] public float interiorWallThickness = 0.1f;
        [Tooltip("Metres.")] public float wallHeight = 3f;
        [Tooltip("Where outside walls stand relative to the drawn line; other walls are centred on it.")] public Side side = Side.Outside;
        [Tooltip("Walls in one straight line share a flush face, whatever their thickness.")] public bool flushWalls;
        [Tooltip("Empty uses the project's default material.")] public Material wallMaterial;

        [Header("Floors and ceilings")]
        [Tooltip("Rooms get a floor slab unless set otherwise per room.")] public bool floor = true;
        [Tooltip("Metres, down from the bottom of the walls.")] public float floorThickness = 0.2f;
        [Tooltip("Empty uses the project's default material.")] public Material floorMaterial;
        [Tooltip("Rooms get a ceiling slab unless set otherwise per room.")] public bool ceiling;
        [Tooltip("Metres, up from the top of the walls.")] public float ceilingThickness = 0.2f;
        [Tooltip("Empty uses the project's default material.")] public Material ceilingMaterial;

        [Header("Placement and physics")]
        [Tooltip("Moving the plan snaps it to the grid and to the storey below it.")] public bool snapToGrid = true;
        [Tooltip("Friction and bounce of its colliders.")] public PhysicsMaterial physicsMaterial;
        public override PhysicsMaterial BrushPhysicsMaterial => physicsMaterial;

        /// <summary>A plan made from now on has flush walls; one saved before keeps the walls it was drawn with.</summary>
        void Reset() => flushWalls = true;

        // ------------------------------------------------------------------ points and walls

        /// <summary>An outline from before wall networks becomes walls through the points in order.</summary>
        protected override void ConvertLegacy()
        {
            if (links.Count != 0 || points.Count < 2) return;
            for (int i = 0; i + 1 < points.Count; i++) links.Add(new Link(pointIds[i], pointIds[i + 1]));
            if (closed && points.Count > 2) links.Add(new Link(pointIds[points.Count - 1], pointIds[0]));
            closed = false;
        }

        /// <summary>A wall between two points; returns its index, or -1 when they are one point or already joined.</summary>
        public int AddWall(int startId, int endId, float thickness = 0f) => AddLink(startId, endId, thickness);

        /// <summary>Split a wall with a new point (kept on the floor); both halves keep its thickness. Returns the new point's id.</summary>
        public int SplitWall(int wall, Vector3 p) => SplitLink(wall, p);

        /// <summary>The indices of a wall's two points.</summary>
        public void WallPoints(int wall, out int a, out int b) => LinkPoints(wall, out a, out b);

        // ------------------------------------------------------------------ what the plan makes

        /// <summary>One wall of the plan, on its floor (x, z as a 2D point).</summary>
        public struct Wall
        {
            /// <summary>Index in <see cref="walls"/>.</summary>
            public int index;
            public int startId, endId;
            public Vector2 a, b;
            /// <summary>Unit direction from a to b, and the unit normal toward the wall's outside face (out of the building for an outside wall).</summary>
            public Vector2 direction, outward;
            /// <summary>Offsets of the wall's two faces from the line along <see cref="outward"/>.</summary>
            public float inner, outer;
            /// <summary>On the outside of the building: one side faces a room, the other does not.</summary>
            public bool exterior;
            /// <summary>The wall's line from a to b: the curve cut into straight pieces (just a and b for a straight wall).</summary>
            public Vector2[] path;
            /// <summary>Its length along <see cref="path"/>.</summary>
            public float length;
            /// <summary><see cref="outward"/> is the left of the direction, not the right.</summary>
            public bool outwardLeft;
            public float Length => path != null ? length : (b - a).magnitude;
            public float Thickness => outer - inner;
            public bool Curved => path != null && path.Length > 2;

            /// <summary>A place on the wall's line a distance from a (clamped), its direction there and its outward normal there.</summary>
            public void At(float distance, out Vector2 point, out Vector2 dir, out Vector2 normal)
            {
                if (!Curved) { dir = direction; normal = outward; point = a + direction * Mathf.Clamp(distance, 0f, Length); return; }
                point = path[0]; dir = (path[1] - path[0]).normalized;
                float left = Mathf.Max(0f, distance);
                for (int i = 0; i + 1 < path.Length; i++)
                {
                    var d = path[i + 1] - path[i]; float len = d.magnitude;
                    if (len < 1e-9f) continue;
                    dir = d / len;
                    if (left <= len || i + 2 == path.Length) { point = path[i] + dir * Mathf.Min(left, len); break; }
                    left -= len;
                }
                var right = new Vector2(dir.y, -dir.x);
                normal = outwardLeft ? -right : right;
            }

            /// <summary>
            /// A point's place relative to the wall's line: how far along it (before a or past b measured along the end's
            /// direction) and how far from it along the outward normal there.
            /// </summary>
            public void Project(Vector2 p, out float along, out float across)
            {
                if (!Curved) { along = Vector2.Dot(p - a, direction); across = Vector2.Dot(p - a, outward); return; }
                float best = float.MaxValue, before = 0f; along = 0f; across = 0f;
                for (int i = 0; i + 1 < path.Length; i++)
                {
                    var d = path[i + 1] - path[i]; float len = d.magnitude;
                    if (len < 1e-9f) continue;
                    var u = d / len; float t = Vector2.Dot(p - path[i], u);
                    bool first = i == 0, last = i + 2 == path.Length;
                    float tc = Mathf.Clamp(t, first ? float.NegativeInfinity : 0f, last ? float.PositiveInfinity : len); // the ends run on along their direction
                    var q = path[i] + u * tc; float dist = (p - q).sqrMagnitude;
                    if (dist < best)
                    {
                        best = dist; along = before + tc;
                        var right = new Vector2(u.y, -u.x);
                        across = Vector2.Dot(p - q, outwardLeft ? -right : right);
                    }
                    before += len;
                }
            }
        }

        /// <summary>An enclosed area of the plan.</summary>
        public struct Room
        {
            /// <summary>The room's corners on the walls' lines, counter-clockwise seen from above.</summary>
            public Vector2[] polygon;
            /// <summary>Ids of the points around it.</summary>
            public int[] boundary;
            /// <summary>Index in <see cref="rooms"/> of its settings, or -1 for the plan's defaults.</summary>
            public int settings;
            public bool floor, ceiling;
            public Material floorMaterial, ceilingMaterial;
        }

        public override int Key()
        {
            EnsureGraph();
            unchecked
            {
                int h = 17;
                h = GraphKey(h);
                foreach (var r in rooms)
                {
                    foreach (var id in r.boundary) h = h * 31 + id;
                    h = h * 31 + (r.floor ? 1 : 2) + (r.ceiling ? 4 : 8);
                    h = h * 31 + (r.floorMaterial != null ? r.floorMaterial.GetHashCode() : 0);
                    h = h * 31 + (r.ceilingMaterial != null ? r.ceilingMaterial.GetHashCode() : 0);
                }
                h = h * 31 + Mathf.RoundToInt(wallThickness * 1e5f);
                h = h * 31 + Mathf.RoundToInt(interiorWallThickness * 1e5f);
                h = h * 31 + Mathf.RoundToInt(wallHeight * 1e5f);
                h = h * 31 + (int)side;
                if (flushWalls) h = h * 31 + 71; // only when on: plans saved before it keep their key
                h = h * 31 + (floor ? 1 : 0); h = h * 31 + Mathf.RoundToInt(floorThickness * 1e5f);
                h = h * 31 + (ceiling ? 1 : 0); h = h * 31 + Mathf.RoundToInt(ceilingThickness * 1e5f);
                h = h * 31 + (wallMaterial != null ? wallMaterial.GetHashCode() : 0);
                h = h * 31 + (floorMaterial != null ? floorMaterial.GetHashCode() : 0);
                h = h * 31 + (ceilingMaterial != null ? ceilingMaterial.GetHashCode() : 0);
                return h;
            }
        }

        protected override void OnValidate()
        {
            if (wallThickness < 0.001f) wallThickness = 0.001f;
            if (interiorWallThickness < 0.001f) interiorWallThickness = 0.001f;
            if (wallHeight < 0.001f) wallHeight = 0.001f;
            if (floorThickness < 0.001f) floorThickness = 0.001f;
            if (ceilingThickness < 0.001f) ceilingThickness = 0.001f;
            base.OnValidate();
        }

        /// <summary>The walls, in the order of <see cref="walls"/>.</summary>
        public void Walls(List<Wall> into) { into.Clear(); into.AddRange(Analyze().walls); }

        /// <summary>The rooms: every area the walls enclose.</summary>
        public void Rooms(List<Room> into) { into.Clear(); into.AddRange(Analyze().rooms); }

        /// <summary>The settings of a room, made from the plan's defaults when the room has none yet.</summary>
        public RoomSettings SettingsOf(Room room)
        {
            if (room.settings >= 0 && room.settings < rooms.Count)
            {
                var s = rooms[room.settings];
                // a room split off another one gets settings of its own
                if (new HashSet<int>(s.boundary).SetEquals(room.boundary)) return s;
                var copy = new RoomSettings { boundary = new List<int>(room.boundary), floor = s.floor, floorMaterial = s.floorMaterial, ceiling = s.ceiling, ceilingMaterial = s.ceilingMaterial };
                rooms.Add(copy);
                return copy;
            }
            var made = new RoomSettings { boundary = new List<int>(room.boundary), floor = floor, floorMaterial = floorMaterial, ceiling = ceiling, ceilingMaterial = ceilingMaterial };
            rooms.Add(made);
            return made;
        }

        public override void Describe(List<BrushSpec> into)
        {
            var an = Analyze();
            float h = wallHeight;
            // wall pieces: their ends meet at the points, cut where they meet another wall
            var corners = EndCorners(an, out var caps);
            for (int p = 0; p < an.pieces.Count; p++)
            {
                var pc = an.pieces[p];
                var ea = corners[2 * p]; var eb = corners[2 * p + 1];
                var poly = Slab(new[] { ea.left, eb.right, eb.left, ea.right }, 0f, h);
                if (poly == null) // a cut corner folded the wall: plain square ends
                {
                    var n = Normal(pc.b - pc.a);
                    poly = Slab(new[] { pc.a + n * pc.lo, pc.b + n * pc.lo, pc.b + n * pc.hi, pc.a + n * pc.hi }, 0f, h);
                }
                if (poly == null) continue;
                string name = "Wall " + (pc.wall + 1) + (an.piecesOfWall[pc.wall] > 1 ? "." + (pc.part + 1) : "");
                into.Add(new BrushSpec { name = name, operation = BrushOperation.Add, polyhedron = poly, material = wallMaterial });
            }
            int junction = 0;
            foreach (var cap in caps)
            {
                var poly = Slab(cap, 0f, h);
                if (poly != null) into.Add(new BrushSpec { name = "Junction " + (++junction), operation = BrushOperation.Add, polyhedron = poly, material = wallMaterial });
            }
            // floors and ceilings: per room, out to the outer face of outside walls and to the middle of the others
            for (int r = 0; r < an.rooms.Count; r++)
            {
                var room = an.rooms[r];
                if (!room.floor && !room.ceiling) continue;
                var outline = RoomOutline(an, r);
                if (room.floor)
                {
                    var slab = Slab(outline, -floorThickness, 0f) ?? Slab(room.polygon, -floorThickness, 0f);
                    if (slab != null) into.Add(new BrushSpec { name = "Floor " + (r + 1), operation = BrushOperation.Add, polyhedron = slab, material = room.floorMaterial });
                }
                if (room.ceiling)
                {
                    var slab = Slab(outline, h, h + ceilingThickness) ?? Slab(room.polygon, h, h + ceilingThickness);
                    if (slab != null) into.Add(new BrushSpec { name = "Ceiling " + (r + 1), operation = BrushOperation.Add, polyhedron = slab, material = room.ceilingMaterial });
                }
            }
        }

        // ------------------------------------------------------------------ analysis

        const float Eps = 1e-4f;

        /// <summary>A straight run of one wall between two nodes (a wall is cut where other walls cross or touch it).</summary>
        sealed class Piece
        {
            public int wall, part, na, nb;
            public Vector2 a, b;
            /// <summary>Offsets of its two faces from the line along its right normal (lo below hi).</summary>
            public float lo, hi;
            public bool exterior;
            /// <summary>For an outside wall: the outside of the building is on the right of a to b.</summary>
            public bool outsideRight;
        }

        sealed class Node { public Vector2 p; public int id = -1; public readonly List<(int piece, bool atStart, float angle)> ends = new List<(int, bool, float)>(); }

        sealed class Analysis
        {
            public int key;
            public readonly List<Node> nodes = new List<Node>();
            public readonly List<Piece> pieces = new List<Piece>();
            public int[] piecesOfWall = new int[0];
            public readonly List<Wall> walls = new List<Wall>();
            public readonly List<Room> rooms = new List<Room>();
            /// <summary>Per room: its boundary as (piece, along a to b) in order, the room on the left.</summary>
            public readonly List<List<(int piece, bool forward)>> roomEdges = new List<List<(int, bool)>>();
        }

        [NonSerialized] Analysis m_Analysis;

        static Vector2 Normal(Vector2 d) { d.Normalize(); return new Vector2(d.y, -d.x); } // right of the direction, seen from above
        static Vector2 P2(Vector3 p) => new Vector2(p.x, p.z);

        Analysis Analyze()
        {
            int key = Key();
            if (m_Analysis != null && m_Analysis.key == key) return m_Analysis;
            var an = new Analysis { key = key };
            m_Analysis = an;

            // nodes: points, merged where they lie on one spot, and the crossings of walls
            var byCell = new Dictionary<(long, long), int>();
            int NodeAt(Vector2 p, int id)
            {
                var cell = ((long)Mathf.Round(p.x / Eps), (long)Mathf.Round(p.y / Eps));
                if (byCell.TryGetValue(cell, out int n)) { if (an.nodes[n].id < 0) an.nodes[n].id = id; return n; }
                an.nodes.Add(new Node { p = p, id = id });
                byCell[cell] = an.nodes.Count - 1;
                return an.nodes.Count - 1;
            }
            var segs = new List<(int wall, Vector2 a, Vector2 b, int ida, int idb)>();
            for (int i = 0; i < walls.Count; i++)
            {
                var path = Curve(i); // a curved wall stands as its straight pieces, joined at points without ids
                for (int k = 0; k + 1 < path.Length; k++)
                {
                    var a = P2(path[k]); var b = P2(path[k + 1]);
                    if ((b - a).sqrMagnitude < Eps * Eps) continue;
                    segs.Add((i, a, b, k == 0 ? walls[i].start : -1, k + 2 == path.Length ? walls[i].end : -1));
                }
            }
            var partsOfWall = new int[walls.Count];
            an.piecesOfWall = new int[walls.Count];
            var pieceAt = new Dictionary<(int, int), int>();
            for (int s = 0; s < segs.Count; s++)
            {
                var (wall, a, b, ida, idb) = segs[s];
                var ab = b - a; float len2 = ab.sqrMagnitude;
                var cuts = new List<float> { 0f, 1f };
                for (int o = 0; o < segs.Count; o++)
                {
                    if (o == s) continue;
                    var c = segs[o].a; var d = segs[o].b;
                    foreach (var q in new[] { c, d }) // an end of another wall on this one
                    {
                        float t = Vector2.Dot(q - a, ab) / len2;
                        if (t > Eps && t < 1f - Eps && (a + ab * t - q).sqrMagnitude < Eps * Eps * 4f) cuts.Add(t);
                    }
                    var cd = d - c; float den = ab.x * cd.y - ab.y * cd.x;
                    if (Mathf.Abs(den) < 1e-9f) continue; // parallel
                    var ac = c - a;
                    float ts = (ac.x * cd.y - ac.y * cd.x) / den, to = (ac.x * ab.y - ac.y * ab.x) / den;
                    if (ts > Eps && ts < 1f - Eps && to > -Eps && to < 1f + Eps) cuts.Add(ts); // crossing
                }
                cuts.Sort();
                var thickness = walls[wall].thickness;
                for (int k = 0; k + 1 < cuts.Count; k++)
                {
                    float t0 = cuts[k], t1 = cuts[k + 1];
                    if ((t1 - t0) * Mathf.Sqrt(len2) < Eps) continue;
                    var pa = a + ab * t0; var pb = a + ab * t1;
                    int na = NodeAt(pa, t0 == 0f ? ida : -1), nb = NodeAt(pb, t1 == 1f ? idb : -1);
                    if (na == nb) continue;
                    var pairKey = (Mathf.Min(na, nb), Mathf.Max(na, nb));
                    if (pieceAt.TryGetValue(pairKey, out int existing))
                    {
                        // two walls over one stretch: the thicker one stands there
                        if (thickness > walls[an.pieces[existing].wall].thickness) an.pieces[existing].wall = wall;
                        continue;
                    }
                    pieceAt[pairKey] = an.pieces.Count;
                    an.pieces.Add(new Piece { wall = wall, part = partsOfWall[wall]++, na = na, nb = nb, a = an.nodes[na].p, b = an.nodes[nb].p });
                }
            }
            foreach (var pc in an.pieces) an.piecesOfWall[pc.wall]++;
            for (int p = 0; p < an.pieces.Count; p++)
            {
                var pc = an.pieces[p]; var d = pc.b - pc.a;
                an.nodes[pc.na].ends.Add((p, true, Mathf.Atan2(d.y, d.x)));
                an.nodes[pc.nb].ends.Add((p, false, Mathf.Atan2(-d.y, -d.x)));
            }
            foreach (var n in an.nodes) n.ends.Sort((x, y) => x.angle.CompareTo(y.angle)); // counter-clockwise

            FindRooms(an);

            // which walls are outside walls, and where their faces are
            for (int p = 0; p < an.pieces.Count; p++)
            {
                var pc = an.pieces[p];
                var n = Normal(pc.b - pc.a); var mid = (pc.a + pc.b) * 0.5f;
                bool right = InRoom(an, mid + n * 1e-3f), left = InRoom(an, mid - n * 1e-3f);
                pc.exterior = right != left;
                pc.outsideRight = !right;
                float t = walls[pc.wall].thickness > 0f ? walls[pc.wall].thickness : pc.exterior ? wallThickness : interiorWallThickness;
                if (!pc.exterior || side == Side.Centered) { pc.lo = -0.5f * t; pc.hi = 0.5f * t; }
                else
                {
                    bool towardOutside = side == Side.Outside;
                    if (pc.outsideRight == towardOutside) { pc.lo = 0f; pc.hi = t; } else { pc.lo = -t; pc.hi = 0f; }
                }
            }

            if (flushWalls) AlignRuns(an);

            // the walls as the user drew them, each standing as its longest piece does
            for (int i = 0; i < walls.Count; i++)
            {
                int ia = PointIndex(walls[i].start), ib = PointIndex(walls[i].end);
                var a = P2(points[ia]); var b = P2(points[ib]);
                Piece longest = null;
                foreach (var pc in an.pieces) if (pc.wall == i && (longest == null || (pc.b - pc.a).sqrMagnitude > (longest.b - longest.a).sqrMagnitude)) longest = pc;
                var dir = (b - a).sqrMagnitude > 0f ? (b - a).normalized : Vector2.right;
                var n = new Vector2(dir.y, -dir.x);
                float t0 = walls[i].thickness > 0f ? walls[i].thickness : interiorWallThickness;
                float lo = -0.5f * t0, hi = 0.5f * t0; bool exterior = false, outsideAlongN = false;
                if (longest != null)
                {
                    // the piece may run the other way: compared with the wall's path where the piece lies (a curve turns away from its chord)
                    var curveHere = Curve(i); var mid = (longest.a + longest.b) * 0.5f; var along = b - a; float nearest = float.MaxValue;
                    for (int k = 0; k + 1 < curveHere.Length; k++)
                    {
                        var p0 = P2(curveHere[k]); var p1 = P2(curveHere[k + 1]); var seg = p1 - p0;
                        float t = seg.sqrMagnitude < 1e-12f ? 0f : Mathf.Clamp01(Vector2.Dot(mid - p0, seg) / seg.sqrMagnitude);
                        float dist = (p0 + seg * t - mid).sqrMagnitude;
                        if (dist < nearest) { nearest = dist; along = seg; }
                    }
                    bool same = Vector2.Dot(longest.b - longest.a, along) >= 0f;
                    lo = same ? longest.lo : -longest.hi; hi = same ? longest.hi : -longest.lo;
                    exterior = longest.exterior; outsideAlongN = same ? longest.outsideRight : !longest.outsideRight;
                }
                // outward: toward the face away from the rooms for an outside wall, the right of a to b otherwise
                bool flip = exterior && !outsideAlongN;
                var outward = flip ? -n : n;
                float inner = flip ? -hi : lo, outer = flip ? -lo : hi;
                var curve = Curve(i); var path2 = new Vector2[curve.Length];
                float length = 0f;
                for (int k = 0; k < curve.Length; k++) { path2[k] = P2(curve[k]); if (k > 0) length += (path2[k] - path2[k - 1]).magnitude; }
                an.walls.Add(new Wall { index = i, startId = walls[i].start, endId = walls[i].end, a = a, b = b, direction = dir, outward = outward, inner = inner, outer = outer, exterior = exterior, path = path2, length = length, outwardLeft = flip });
            }
            return an;
        }

        /// <summary>
        /// Walls that run on in one line join face to face whatever their thickness: an inside wall that continues an outside
        /// one stands against the line of that wall's room face instead of about its own middle, along the whole run, so the
        /// wall seen from the room is one plane. A run between outside walls that disagree follows the longer ones. A run of
        /// inside walls alone stays centred.
        /// </summary>
        void AlignRuns(Analysis an)
        {
            // each piece's straightest neighbour at each end, when both agree: the wall goes on there
            int n = an.pieces.Count;
            var next = new int[n * 2]; for (int i = 0; i < next.Length; i++) next[i] = -1; // by end: 2p at a, 2p + 1 at b; the end it goes on at
            Vector2 Away(int end) { var pc = an.pieces[end >> 1]; var d = (pc.b - pc.a).normalized; return (end & 1) == 0 ? d : -d; }
            foreach (var node in an.nodes)
            {
                int k = node.ends.Count;
                int Best(int i)
                {
                    int e = node.ends[i].piece << 1 | (node.ends[i].atStart ? 0 : 1); int best = -1; float straight = -StraightCos;
                    for (int j = 0; j < k; j++)
                    {
                        if (j == i) continue;
                        float dot = Vector2.Dot(Away(e), Away(node.ends[j].piece << 1 | (node.ends[j].atStart ? 0 : 1)));
                        if (dot < straight) { straight = dot; best = j; }
                    }
                    return best;
                }
                for (int i = 0; i < k; i++)
                {
                    int j = Best(i);
                    if (j < 0 || Best(j) != i) continue;
                    next[node.ends[i].piece << 1 | (node.ends[i].atStart ? 0 : 1)] = node.ends[j].piece << 1 | (node.ends[j].atStart ? 0 : 1);
                }
            }
            var done = new bool[n];
            var run = new List<(int piece, bool forward)>();
            for (int p = 0; p < n; p++)
            {
                if (done[p]) continue;
                // back to where the run starts (or once around a ring), then along it
                int start = p << 1; // walking out at b, having come in at a
                for (int guard = 0; guard < n && next[start] >= 0; guard++) { int before = next[start] ^ 1; if (before >> 1 == p) break; start = before; }
                run.Clear();
                for (int enter = start; enter >= 0 && !done[enter >> 1]; enter = next[enter ^ 1]) { done[enter >> 1] = true; run.Add((enter >> 1, (enter & 1) == 0)); }
                // the outside walls' room faces, as (offset, which way the wall stands from it) along the run's right normal
                float right = 0f, left = 0f, rightFace = 0f, leftFace = 0f; bool inside = false;
                foreach (var (piece, forward) in run)
                {
                    var pc = an.pieces[piece];
                    if (!pc.exterior) { inside = true; continue; }
                    float length = (pc.b - pc.a).magnitude;
                    bool standsRight = pc.outsideRight == forward;
                    float face = pc.outsideRight ? pc.lo : pc.hi; if (!forward) face = -face;
                    if (standsRight) { if (right == 0f) rightFace = face; right += length; } else { if (left == 0f) leftFace = face; left += length; }
                }
                if (!inside || (right == 0f && left == 0f)) continue;
                bool toRight = right >= left; float at = toRight ? rightFace : leftFace;
                foreach (var (piece, forward) in run)
                {
                    var pc = an.pieces[piece];
                    if (pc.exterior) continue;
                    float t = pc.hi - pc.lo, lo = toRight ? at : at - t, hi = lo + t;
                    if (forward) { pc.lo = lo; pc.hi = hi; } else { pc.lo = -hi; pc.hi = -lo; }
                }
            }
        }

        /// <summary>Walls turning less than this (20 degrees, as its cosine) at a point run on: a curve's pieces, a slight bend.</summary>
        const float StraightCos = 0.94f;

        /// <summary>The faces the walls enclose: walk every wall side keeping the room on the left; counter-clockwise loops are rooms.</summary>
        void FindRooms(Analysis an)
        {
            int halfCount = an.pieces.Count * 2; // half-edge 2p runs a to b, 2p+1 runs b to a
            var visited = new bool[halfCount];
            int From(int h) => (h & 1) == 0 ? an.pieces[h >> 1].na : an.pieces[h >> 1].nb;
            int To(int h) => (h & 1) == 0 ? an.pieces[h >> 1].nb : an.pieces[h >> 1].na;
            int Next(int h)
            {
                var node = an.nodes[To(h)];
                int twin = h ^ 1, k = -1;
                for (int i = 0; i < node.ends.Count; i++)
                {
                    var e = node.ends[i];
                    if ((e.piece << 1 | (e.atStart ? 0 : 1)) == twin) { k = i; break; }
                }
                var prev = node.ends[(k - 1 + node.ends.Count) % node.ends.Count];
                return prev.piece << 1 | (prev.atStart ? 0 : 1);
            }
            for (int start = 0; start < halfCount; start++)
            {
                if (visited[start]) continue;
                var loop = new List<int>();
                int h = start;
                for (int guard = 0; guard <= halfCount && !visited[h]; guard++) { visited[h] = true; loop.Add(h); h = Next(h); }
                // walls walked both ways (a wall ending inside a room, a wall to an island) are not part of the room's outline
                bool removed = true;
                while (removed)
                {
                    removed = false;
                    for (int i = 0; i < loop.Count && !removed; i++)
                        for (int j = i + 1; j < loop.Count && !removed; j++)
                        {
                            if (loop[j] != (loop[i] ^ 1)) continue;
                            var inside = loop.GetRange(i + 1, j - i - 1);
                            var outside = new List<int>(loop.GetRange(0, i)); outside.AddRange(loop.GetRange(j + 1, loop.Count - j - 1));
                            loop = Area(an, outside, From) >= Area(an, inside, From) ? outside : inside;
                            removed = true;
                        }
                }
                if (loop.Count < 3 || Area(an, loop, From) < 1e-6f) continue;
                var poly = new Vector2[loop.Count]; var ids = new List<int>(); var edges = new List<(int, bool)>();
                for (int i = 0; i < loop.Count; i++)
                {
                    var node = an.nodes[From(loop[i])];
                    poly[i] = node.p;
                    if (node.id >= 0) ids.Add(node.id);
                    edges.Add((loop[i] >> 1, (loop[i] & 1) == 0));
                }
                an.rooms.Add(new Room { polygon = poly, boundary = ids.ToArray(), settings = -1 });
                an.roomEdges.Add(edges);
            }
            AssignSettings(an);
        }

        /// <summary>
        /// Which settings each room takes. A settings entry belongs to the room whose points match it best (the same points,
        /// or the room it was before walls moved or a point was added). A room split by a new wall: its pieces share the old
        /// room's points about equally, and each takes the settings. Every other room uses the plan's defaults.
        /// </summary>
        void AssignSettings(Analysis an)
        {
            var score = new float[an.rooms.Count, rooms.Count];
            for (int r = 0; r < an.rooms.Count; r++)
            {
                var set = new HashSet<int>(an.rooms[r].boundary);
                for (int s = 0; s < rooms.Count; s++)
                {
                    var b = rooms[s].boundary;
                    if (b == null || b.Count == 0) continue;
                    int shared = 0; foreach (var id in b) if (set.Contains(id)) shared++;
                    // Jaccard: 1 for the same points, low when only a wall's two ends are shared
                    score[r, s] = shared < 2 ? 0f : shared / (float)(set.Count + b.Count - shared);
                }
            }
            for (int s = 0; s < rooms.Count; s++)
            {
                float best = 0f; for (int r = 0; r < an.rooms.Count; r++) best = Mathf.Max(best, score[r, s]);
                if (best < 0.25f) continue;
                // the best room owns it; a room scoring nearly as well is the other half of a split
                for (int r = 0; r < an.rooms.Count; r++)
                    if (score[r, s] >= best * 0.8f && (an.rooms[r].settings < 0 || score[r, s] > score[r, an.rooms[r].settings]))
                    { var room = an.rooms[r]; room.settings = s; an.rooms[r] = room; }
            }
            for (int r = 0; r < an.rooms.Count; r++)
            {
                var room = an.rooms[r];
                if (room.settings >= 0)
                {
                    var st = rooms[room.settings];
                    room.floor = st.floor; room.floorMaterial = st.floorMaterial; room.ceiling = st.ceiling; room.ceilingMaterial = st.ceilingMaterial;
                }
                else { room.floor = floor; room.floorMaterial = floorMaterial; room.ceiling = ceiling; room.ceilingMaterial = ceilingMaterial; }
                an.rooms[r] = room;
            }
        }

        static float Area(Analysis an, List<int> loop, Func<int, int> from)
        {
            float a = 0f;
            for (int i = 0; i < loop.Count; i++) { var p = an.nodes[from(loop[i])].p; var q = an.nodes[from(loop[(i + 1) % loop.Count])].p; a += p.x * q.y - q.x * p.y; }
            return a * 0.5f;
        }

        static bool InRoom(Analysis an, Vector2 p)
        {
            foreach (var r in an.rooms) if (Contains(r.polygon, p)) return true;
            return false;
        }

        /// <summary>Is a point inside a polygon (even-odd rule)?</summary>
        public static bool Contains(Vector2[] poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                if ((poly[i].y > p.y) != (poly[j].y > p.y) && p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x) inside = !inside;
            return inside;
        }

        // ------------------------------------------------------------------ geometry

        struct EndCorner { public Vector2 left, right; }

        /// <summary>
        /// Where each piece's faces end at its two nodes (index 2p: at a, 2p + 1: at b), left and right seen walking out of
        /// the node. Neighbouring walls around a node meet where their facing faces cross; where they do not (parallel, or too
        /// sharp), the faces end square. Every node joining three or more walls, or with a square end among two, gets a cap
        /// filling the space between the ends.
        /// </summary>
        EndCorner[] EndCorners(Analysis an, out List<Vector2[]> caps)
        {
            var result = new EndCorner[an.pieces.Count * 2];
            caps = new List<Vector2[]>();
            foreach (var node in an.nodes)
            {
                int k = node.ends.Count;
                if (k == 0) continue;
                var dir = new Vector2[k]; var offL = new float[k]; var offR = new float[k];
                for (int i = 0; i < k; i++)
                {
                    var (piece, atStart, _) = node.ends[i];
                    var pc = an.pieces[piece];
                    var d = (pc.b - pc.a).normalized;
                    if (atStart) { dir[i] = d; offR[i] = pc.hi; offL[i] = -pc.lo; } else { dir[i] = -d; offR[i] = -pc.lo; offL[i] = pc.hi; }
                }
                var left = new Vector2[k]; var right = new Vector2[k];
                for (int i = 0; i < k; i++) { var n = new Vector2(dir[i].y, -dir[i].x); right[i] = node.p + n * offR[i]; left[i] = node.p - n * offL[i]; }
                bool square = false;
                if (k >= 2)
                    for (int i = 0; i < k; i++)
                    {
                        int j = (i + 1) % k;
                        var c = Cross(left[i], dir[i], right[j], dir[j], out bool ok);
                        float limit = 4f * Mathf.Max(Mathf.Abs(offL[i]), Mathf.Abs(offR[j]), 1e-3f);
                        if (ok && (c - node.p).magnitude <= limit + Eps) { left[i] = c; right[j] = c; }
                        else square = true;
                    }
                for (int i = 0; i < k; i++)
                {
                    var (piece, atStart, _) = node.ends[i];
                    result[2 * piece + (atStart ? 0 : 1)] = new EndCorner { left = left[i], right = right[i] };
                }
                if (k >= 3 || (k == 2 && square))
                {
                    var cap = new List<Vector2>();
                    for (int i = 0; i < k; i++)
                        foreach (var q in new[] { right[i], left[i] })
                            if (cap.Count == 0 || (cap[cap.Count - 1] - q).sqrMagnitude > Eps * Eps) cap.Add(q);
                    if (cap.Count > 1 && (cap[0] - cap[cap.Count - 1]).sqrMagnitude <= Eps * Eps) cap.RemoveAt(cap.Count - 1);
                    if (cap.Count >= 3) caps.Add(cap.ToArray());
                }
            }
            return result;
        }

        /// <summary>Where two lines cross (each a point and a direction); not ok when they are parallel.</summary>
        static Vector2 Cross(Vector2 p, Vector2 d, Vector2 q, Vector2 e, out bool ok)
        {
            float den = d.x * e.y - d.y * e.x;
            ok = Mathf.Abs(den) > 1e-6f;
            if (!ok) return p;
            var w = q - p;
            float t = (w.x * e.y - w.y * e.x) / den;
            return p + d * t;
        }

        /// <summary>A room's floor outline: its corners moved out to the far face of outside walls; inside walls are split down their middle.</summary>
        Vector2[] RoomOutline(Analysis an, int room)
        {
            var edges = an.roomEdges[room];
            int n = edges.Count;
            var from = new Vector2[n]; var dir = new Vector2[n]; var off = new float[n];
            for (int i = 0; i < n; i++)
            {
                var (piece, forward) = edges[i];
                var pc = an.pieces[piece];
                from[i] = forward ? pc.a : pc.b;
                dir[i] = forward ? (pc.b - pc.a).normalized : (pc.a - pc.b).normalized;
                // the room is on the left; the far face of an outside wall is on the right
                off[i] = pc.exterior ? (forward ? pc.hi : -pc.lo) : (forward ? 0.5f : -0.5f) * (pc.lo + pc.hi); // the middle: 0 for a centred wall
            }
            var outline = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                int prev = (i - 1 + n) % n;
                var np = new Vector2(dir[prev].y, -dir[prev].x); var ni = new Vector2(dir[i].y, -dir[i].x);
                var c = Cross(from[prev] + np * off[prev], dir[prev], from[i] + ni * off[i], dir[i], out bool ok);
                outline[i] = ok && (c - from[i]).magnitude <= 4f * Mathf.Max(Mathf.Abs(off[prev]), Mathf.Abs(off[i]), 1e-3f) + Eps ? c : from[i] + ni * off[i];
            }
            return outline;
        }

        /// <summary>A slab over a floor outline (x, z; convex or not) from one height to another; null when the outline crosses itself.</summary>
        public static BrushPolyhedron Slab(Vector2[] outline, float bottom, float top)
        {
            int n = outline.Length;
            if (n < 3 || top - bottom < 1e-5f) return null;
            var v = new Vector3[n * 2];
            for (int i = 0; i < n; i++) { v[i] = new Vector3(outline[i].x, bottom, outline[i].y); v[i + n] = new Vector3(outline[i].x, top, outline[i].y); }
            var faces = new List<BrushPolyhedron.Face>();
            var under = new int[n]; var over = new int[n];
            for (int i = 0; i < n; i++) { under[i] = n - 1 - i; over[i] = n + i; }
            faces.Add(new BrushPolyhedron.Face(under)); faces.Add(new BrushPolyhedron.Face(over));
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; faces.Add(new BrushPolyhedron.Face(new[] { i, j, n + j, n + i })); }
            var poly = new BrushPolyhedron { vertices = v, faces = faces.ToArray() };
            poly.EnsureOutward();
            return poly.IsSound(out _) ? poly : null;
        }
    }
}
