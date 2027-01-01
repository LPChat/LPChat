// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>
/// One level of a house, divided into its rooms. What is open between two rooms makes them one if it is as wide as <see
/// cref="Opening"/>. A doorway is narrower, and a crack isn't even that. What somebody can walk around, like a pillar,
/// a shelf or a partition that stands by itself, never divides anything.
/// </summary>
internal sealed class RoomPlan
{
    /// <summary>
    /// Yalms. An opening of this size makes one room of two: so wide between two rooms, and so wide both ways between a
    /// loft and what is below it.
    /// </summary>
    public const float Opening = 3;

    private const float About = 0.2f; // so much less is still about as wide
    private const float Body = 0.6f; // how wide somebody is. What is narrower is a crack

    // two spots of a wall that are no further apart belong together, with a crack between
    private const float Linked = 0.8f;
    private const float Thing = 1.5f; // whatever stands by itself and isn't larger, like a pillar, isn't there at all
    private const float SmallestRoom = 2; // so wide at its widest place
    private const float Niche = 0.8f; // open for so much of its own width it belongs to the room before it
    private const float Beside = 2; // whoever stands in something, as in a pillar, is in the room beside it
    private const float Far = Opening / 2 + Cell;
    private const float Cell = RoomScan.Cell;

    /// <summary>Between two rooms. Window: nobody could walk through.</summary>
    internal sealed record Door(Vector2 At, float Half, Vector2 Across)
    {
        public bool Window { get; set; }
    }

    private readonly RoomScan scan;
    private readonly int left;
    private readonly int top;
    private readonly int wide;
    private readonly int[] rooms; // 0: nobody can be there
    private readonly float[] clear; // how far the next wall is, up to Far

    public IReadOnlyList<Door> Doors { get; }
    public float Feet => scan.Feet;
    public float Eyes => scan.Eyes;
    public long Made { get; }

    /// <summary>How many rooms there are, for the log.</summary>
    public int Rooms { get; }

    public RoomPlan(RoomScan scan, long now)
    {
        (this.scan, Made) = (scan, now);
        var (cells, side) = (scan.Cells, RoomScan.Side);
        var (right, bottom) = (0, 0);
        (left, top) = (side, side);
        for (var cell = 0; cell < cells.Length; cell++)
            if ((cells[cell] & RoomScan.Reached) != 0)
            {
                (left, right) = (Math.Min(left, cell % side), Math.Max(right, cell % side));
                (top, bottom) = (Math.Min(top, cell / side), Math.Max(bottom, cell / side));
            }
        // walls are up to a cell outside of that
        (left, top, right, bottom) = (left - 1, top - 1, right + 1, bottom + 1);
        wide = right - left + 1;
        var high = bottom - top + 1;
        (rooms, clear) = (new int[wide * high], new float[wide * high]);
        var nearest = new int[wide * high]; // which spot of a wall
        Array.Fill(clear, Far);
        Array.Fill(nearest, -1);

        var (walls, group) = (scan.Walls, Groups(scan.Walls));
        var reach = (int)(Far / Cell);
        for (var w = 0; w < walls.Count; w++)
        {
            if (group[w] < 0)
                continue;
            var (i, j) = Index(walls[w]);
            for (var y = Math.Max(0, j - reach); y <= Math.Min(high - 1, j + reach); y++)
            for (var x = Math.Max(0, i - reach); x <= Math.Min(wide - 1, i + reach); x++)
            {
                var (cell, apart) = (y * wide + x, Vector2.Distance(Middle(x, y), walls[w]));
                if (apart < clear[cell])
                    (clear[cell], nearest[cell]) = (apart, w);
            }
        }

        // From the widest places to the narrowest. Where two of them meet is the way from one to the other, and how
        // wide it is there says whether they are one room.
        const int Steps = 40;
        var order = new List<int>[Steps + 1];
        for (var step = 0; step <= Steps; step++)
            order[step] = [];
        for (var cell = 0; cell < clear.Length; cell++)
            if (Is(cell, RoomScan.Reached))
                order[(int)(clear[cell] / Far * Steps)].Add(cell);
        var (parent, widest, doors) = (new List<int> { 0 }, new List<float> { 0 }, new List<(Door, int, int)>());

        int Root(int room)
        {
            while (parent[room] != room)
                room = parent[room] = parent[parent[room]];
            return room;
        }

        Span<(int By, byte Open, bool Here)> beside =
        [
            (-1, RoomScan.East, false),
            (1, RoomScan.East, true),
            (-wide, RoomScan.South, false),
            (wide, RoomScan.South, true),
        ];
        for (var step = Steps; step >= 0; step--)
            foreach (var cell in order[step])
            {
                var mine = 0;
                foreach (var (by, open, here) in beside)
                {
                    if (!Is(here ? cell : cell + by, open) || rooms[cell + by] == 0)
                        continue;
                    var other = Root(rooms[cell + by]);
                    if (mine == 0)
                        mine = other;
                    if (other == mine)
                        continue;
                    if (AreOne(cell, widest[mine], widest[other], nearest, group))
                    {
                        var (keeps, goes) = widest[mine] >= widest[other] ? (mine, other) : (other, mine);
                        parent[goes] = keeps;
                        mine = keeps;
                    }
                    else
                        doors.Add((DoorAt(cell, nearest), mine, other));
                }
                if (mine == 0)
                {
                    mine = parent.Count;
                    parent.Add(mine);
                    widest.Add(clear[cell]);
                }
                rooms[cell] = mine;
            }
        for (var cell = 0; cell < rooms.Length; cell++)
            rooms[cell] = Root(rooms[cell]);
        Rooms = rooms.Where(room => room > 0 && widest[room] >= SmallestRoom / 2).Distinct().Count();
        List<Door> real = [];
        foreach (var (door, a, b) in doors)
            if (Root(a) != Root(b) && !real.Exists(d => Vector2.Distance(d.At, door.At) < 1))
                real.Add(door);
        Doors = real;
    }

    private bool AreOne(int cell, float one, float other, int[] nearest, int[] group)
    {
        var (half, smaller) = (clear[cell], MathF.Min(one, other));
        const float Wide = (Opening - About) / 2;
        if (half >= Wide || smaller < SmallestRoom / 2 || (smaller < Wide && half >= Niche * smaller))
            return true;
        // On both sides of a doorway is the same wall, all around the room. If there are two things, one of them can be
        // walked around.
        var (at, first) = (Middle(cell % wide, cell / wide), -1);
        for (var y = -2; y <= 2; y++)
        for (var x = -2; x <= 2; x++)
        {
            var near = cell + y * wide + x;
            if (near < 0 || near >= clear.Length || nearest[near] is not (>= 0 and var wall))
                continue;
            if (Vector2.Distance(at, scan.Walls[wall]) > half + 2 * Cell)
                continue;
            if (first < 0)
                first = group[wall];
            else if (group[wall] != first)
                return true;
        }
        return false;
    }

    private Door DoorAt(int cell, int[] nearest)
    {
        var at = Middle(cell % wide, cell / wide);
        var aside = nearest[cell] >= 0 ? scan.Walls[nearest[cell]] - at : Vector2.UnitX;
        aside = aside.Length() > 0.01f ? Vector2.Normalize(aside) : Vector2.UnitX;
        return new(at, clear[cell], new(-aside.Y, aside.X));
    }

    /// <summary>
    /// Which spots of walls belong together, with no more than a crack between them. -1: only a small thing that stands
    /// by itself.
    /// </summary>
    private static int[] Groups(List<Vector2> walls)
    {
        var group = new int[walls.Count];
        var places = new Dictionary<(int, int), List<int>>();
        for (var w = 0; w < walls.Count; w++)
        {
            group[w] = w;
            var place = ((int)MathF.Floor(walls[w].X / Linked), (int)MathF.Floor(walls[w].Y / Linked));
            if (!places.TryGetValue(place, out var all))
                places[place] = all = [];
            all.Add(w);
        }

        int Root(int w)
        {
            while (group[w] != w)
                w = group[w] = group[group[w]];
            return w;
        }

        foreach (var ((x, y), all) in places)
            for (var i = 0; i <= 1; i++)
            for (var j = i == 0 ? 0 : -1; j <= 1; j++)
            {
                if (!places.TryGetValue((x + i, y + j), out var others))
                    continue;
                foreach (var a in all)
                foreach (var b in others)
                    if (Vector2.Distance(walls[a], walls[b]) <= Linked)
                        group[Root(a)] = Root(b);
            }
        var reaches = new Dictionary<int, (Vector2 Min, Vector2 Max)>();
        for (var w = 0; w < walls.Count; w++)
        {
            var (root, at) = (Root(w), walls[w]);
            var known = reaches.GetValueOrDefault(root, (at, at));
            reaches[root] = (Vector2.Min(known.Item1, at), Vector2.Max(known.Item2, at));
        }
        var result = new int[walls.Count];
        for (var w = 0; w < walls.Count; w++)
        {
            var (min, max) = reaches[Root(w)];
            result[w] = MathF.Max(max.X - min.X, max.Y - min.Y) <= Thing ? -1 : Root(w);
        }
        return result;
    }

    private (int X, int Y) Index(Vector2 at) => Index(at.X, at.Y);

    private (int X, int Y) Index(float x, float z)
    {
        var first = scan.Middle(top * RoomScan.Side + left);
        return ((int)MathF.Round((x - first.X) / Cell), (int)MathF.Round((z - first.Y) / Cell));
    }

    private Vector2 Middle(int x, int y) => scan.Middle((top + y) * RoomScan.Side + left + x);

    private bool Is(int cell, byte what) =>
        (scan.Cells[(top + cell / wide) * RoomScan.Side + left + cell % wide] & what) != 0;

    private int? CellAt(float x, float z) =>
        Index(x, z) is (>= 0 and var i, >= 0 and var j) && i < wide && j * wide + i < rooms.Length
            ? j * wide + i
            : null;

    /// <summary>The room of exactly this spot, or 0.</summary>
    public int Exactly(float x, float z) => CellAt(x, z) is { } cell ? rooms[cell] : 0;

    /// <summary>
    /// The room somebody is in, or 0 if nobody has looked there. Sure: they stand in it themselves, and not in
    /// something beside it.
    /// </summary>
    public int Of(Vector3 at, out bool sure)
    {
        sure = true;
        if (Exactly(at.X, at.Z) is > 0 and var here)
            return here;
        sure = false;
        var (room, best) = (0, Beside);
        var (x, y) = Index(at.X, at.Z);
        const int Around = (int)(Beside / Cell);
        for (var j = Math.Max(0, y - Around); j <= Math.Min(rooms.Length / wide - 1, y + Around); j++)
        for (var i = Math.Max(0, x - Around); i <= Math.Min(wide - 1, x + Around); i++)
            if (rooms[j * wide + i] > 0 && Vector2.Distance(Middle(i, j), new(at.X, at.Z)) is var far && far < best)
                (room, best) = (rooms[j * wide + i], far);
        return room;
    }

    /// <summary>
    /// Whether one can see the other straight through doorways, with room for a body all the way. Not through a window.
    /// </summary>
    public bool Sees(Vector3 one, Vector3 other)
    {
        if (FromWall(one) is not { } from || FromWall(other) is not { } to)
            return false;
        var way = to - from;
        var steps = (int)(way.Length() / (Cell / 2)) + 1;
        for (var step = 0; step <= steps; step++)
        {
            var at = from + way * step / steps;
            if (CellAt(at.X, at.Y) is not { } cell || clear[cell] < Body / 2)
                return false;
        }
        foreach (var door in Doors)
            if (door.Window && Apart(door.At, from, way) < door.Half + Cell)
                return false;
        return true;
    }

    private static float Apart(Vector2 spot, Vector2 from, Vector2 way)
    {
        var along = way.LengthSquared() is > 0 and var length ? Vector2.Dot(spot - from, way) / length : 0;
        return Vector2.Distance(spot, from + way * Math.Clamp(along, 0, 1));
    }

    /// <summary>A little away from the wall that somebody leans at, in the same room.</summary>
    private Vector2? FromWall(Vector3 at)
    {
        var (room, (x, y)) = (Of(at, out _), Index(at.X, at.Z));
        var (best, spot) = (-1f, (Vector2?)null);
        for (var j = Math.Max(0, y - 2); j <= Math.Min(rooms.Length / wide - 1, y + 2); j++)
        for (var i = Math.Max(0, x - 2); i <= Math.Min(wide - 1, x + 2); i++)
        {
            var cell = j * wide + i;
            // the nearest one that is far enough away, else the one that is furthest
            var worth =
                MathF.Min(clear[cell], Body / 2 + Cell) - 0.1f * Vector2.Distance(Middle(i, j), new(at.X, at.Z));
            if (rooms[cell] == room && room > 0 && worth > best)
                (best, spot) = (worth, Middle(i, j));
        }
        return spot;
    }

    /// <summary>
    /// Three looks down for each doorway: in the middle of a window something is higher than on both sides of it.
    /// </summary>
    public IEnumerable<Ray> LookForWindows(Func<float?> answer)
    {
        const float Sill = 0.7f;
        const float Aside = 0.8f;
        var tall = Eyes - Feet + 1;
        var down = new float[3];
        foreach (var door in Doors)
        {
            for (var i = 0; i < 3; i++)
            {
                var at = door.At + door.Across * ((i - 1) * Aside);
                var from = new Vector3(at.X, Eyes, at.Y);
                yield return new(from, from - Vector3.UnitY * tall);
                down[i] = answer() ?? tall;
            }
            door.Window = down[1] < MathF.Min(down[0], down[2]) - Sill;
        }
    }

    /// <summary>
    /// Looks straight down from a room into one below it, for an opening of <see cref="Opening"/> both ways. A stair
    /// hole or cracks are smaller. Whatever stands below, no higher than somebody's head, doesn't close it. First at
    /// every yalm, and only where that isn't enough to say it at every half one.
    /// </summary>
    public static IEnumerable<Ray> LookDown(
        RoomPlan above,
        int room,
        RoomPlan below,
        int lower,
        Vector3 from,
        Func<float?> answer,
        Action<bool> found
    )
    {
        const float Step = 0.5f;
        const int Size = (int)(Opening / Step);
        const int Block = Size / 2;
        var known = new Dictionary<(int X, int Y), bool>();

        bool Both(int x, int y) =>
            above.Exactly(x * Step, y * Step) == room && below.Exactly(x * Step, y * Step) == lower;

        Ray Down(int x, int y) => new(new(x * Step, above.Eyes, y * Step), new(x * Step, below.Feet - 1, y * Step));

        // outside of the house there is nothing below
        bool Open(float? went) =>
            went is { } far && far < above.Eyes - below.Feet + 1 - 0.01f && above.Eyes - far < below.Eyes;

        var points = new List<(int X, int Y)>();
        for (var cell = 0; cell < above.rooms.Length; cell++)
            if (above.rooms[cell] == room)
            {
                var at = above.Middle(cell % above.wide, cell / above.wide);
                var (x, y) = ((int)MathF.Round(at.X / Step), (int)MathF.Round(at.Y / Step));
                if (x % 2 == 0 && y % 2 == 0 && at == new Vector2(x, y) * Step && Both(x, y))
                    points.Add((x, y));
            }
        points = [.. points.OrderBy(p => Vector2.DistanceSquared(new Vector2(p.X, p.Y) * Step, new(from.X, from.Z)))];
        foreach (var (x, y) in points)
        {
            yield return Down(x, y);
            if (!(known[(x, y)] = Open(answer())))
                continue;
            for (var firstX = x - 2 * (Block - 1); firstX <= x; firstX += 2)
            for (var firstY = y - 2 * (Block - 1); firstY <= y; firstY += 2)
            {
                if (!All(firstX, firstY, Block, 2, known))
                    continue;
                // what lies between and around these
                for (var shiftX = Block * 2 - 1 - Size; shiftX <= 0; shiftX++)
                for (var shiftY = Block * 2 - 1 - Size; shiftY <= 0; shiftY++)
                {
                    var closed = false;
                    for (var i = 0; i < Size * Size && !closed; i++)
                    {
                        var spot = (X: firstX + shiftX + i % Size, Y: firstY + shiftY + i / Size);
                        if (!known.TryGetValue(spot, out var open))
                        {
                            open = Both(spot.X, spot.Y);
                            if (open)
                            {
                                yield return Down(spot.X, spot.Y);
                                open = Open(answer());
                            }
                            known[spot] = open;
                        }
                        closed = !open;
                    }
                    if (closed)
                        continue;
                    found(true);
                    yield break;
                }
            }
        }
        found(false);
    }

    private static bool All(int x, int y, int many, int apart, Dictionary<(int X, int Y), bool> known)
    {
        for (var i = 0; i < many * many; i++)
            if (!known.GetValueOrDefault((x + i % many * apart, y + i / many * apart)))
                return false;
        return true;
    }
}
