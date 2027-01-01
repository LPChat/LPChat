// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Numerics;

namespace LPChat.Core;

/// <summary>Something to look at in the game: is there a wall, a floor or a piece of furniture on this way?</summary>
public readonly record struct Ray(Vector3 From, Vector3 To);

/// <summary>
/// Goes through one level of a house at the height of a head, from where people stand to wherever nothing is in the
/// way, and finds the walls. One look reaches from one wall to the next, so a whole level takes one or two thousand of
/// them. It asks for one at a time, and whoever asks the game decides how many a frame can have.
/// </summary>
internal sealed class RoomScan(float feet, IReadOnlyList<Vector3> starts)
{
    public const float Cell = 0.25f; // yalms
    public const int Side = 384; // cells: no house is as wide

    public const byte Reached = 1;
    public const byte East = 2; // nothing is between this cell and the next one there
    public const byte South = 4;
    private const byte Row = 8; // looked along it
    private const byte Column = 16;

    private const float Head = 1.9f; // over the feet
    private const float LowestHead = 1.1f;
    private const float UnderCeiling = 0.25f;
    private const float Deepest = 12; // no floor so far below: that is outside of the house
    private const int FloorEvery = 4; // cells

    private readonly int west = (int)MathF.Round(starts[0].X / Cell) - Side / 2;
    private readonly int north = (int)MathF.Round(starts[0].Z / Cell) - Side / 2;
    private readonly Queue<int> next = [];

    public byte[] Cells { get; } = new byte[Side * Side];
    public List<Vector2> Walls { get; } = [];
    public float Feet => feet;
    public float Eyes { get; private set; } = feet + Head;

    /// <summary>How far the last look went. Null: the game had no answer.</summary>
    public float? Answer { get; set; }

    public Vector2 Middle(int cell) => new((west + cell % Side) * Cell, (north + cell / Side) * Cell);

    public int? At(float x, float z) =>
        (int)MathF.Round(x / Cell) - west is >= 1 and < Side - 1 and var i
        && (int)MathF.Round(z / Cell) - north is >= 1 and < Side - 1 and var j
            ? j * Side + i
            : null;

    private Vector3 Spot(int cell) => Middle(cell) is var at ? new(at.X, Eyes, at.Y) : default;

    /// <summary>All looks that it takes. The answer to each has to be there before the next one is asked for.</summary>
    public IEnumerable<Ray> Looks()
    {
        // under a low ceiling one's head isn't above it
        var up = new Ray(starts[0] with { Y = feet + LowestHead }, starts[0] with { Y = feet + Head + UnderCeiling });
        yield return up;
        Eyes = MathF.Max(feet + LowestHead, feet + LowestHead + (Answer ?? 1) - UnderCeiling);
        foreach (var start in starts)
        {
            if (At(start.X, start.Z) is not { } cell)
                continue;
            Reach(cell);
            while (next.TryDequeue(out var here))
            {
                var (i, j) = (here % Side, here / Side);
                if ((Cells[here] & Row) == 0)
                {
                    foreach (var look in Along(here, -1, i - 1, -Vector3.UnitX, Row))
                        yield return look;
                    foreach (var look in Along(here, 1, Side - 2 - i, Vector3.UnitX, Row))
                        yield return look;
                }
                if ((Cells[here] & Column) == 0)
                {
                    foreach (var look in Along(here, -Side, j - 1, -Vector3.UnitZ, Column))
                        yield return look;
                    foreach (var look in Along(here, Side, Side - 2 - j, Vector3.UnitZ, Column))
                        yield return look;
                }
            }
        }
    }

    private void Reach(int cell)
    {
        if ((Cells[cell] & Reached) != 0)
            return;
        Cells[cell] |= Reached;
        next.Enqueue(cell);
    }

    private IEnumerable<Ray> Along(int from, int by, int most, Vector3 way, byte done)
    {
        var (spot, far) = (Spot(from), most * Cell);
        if (most <= 0)
            yield break;
        yield return new(spot, spot + way * far);
        var free = Answer ?? far;
        var count = Math.Min(most, (int)MathF.Ceiling(free / Cell - 0.02f) - 1);
        if (free < far)
            Walls.Add(new(spot.X + way.X * free, spot.Z + way.Z * free));
        else
        {
            // No wall at all: it leads out of the house somewhere. There the floor ends, and so does the house.
            count = most;
            for (var k = FloorEvery; k <= most; k += FloorEvery)
            {
                var at = spot + way * (k * Cell);
                yield return new(at, at - Vector3.UnitY * Deepest);
                if (Answer < Deepest)
                    continue;
                count = k - FloorEvery;
                Walls.Add(new(at.X - way.X * Cell, at.Z - way.Z * Cell));
                break;
            }
        }
        var open = by is 1 or -1 ? East : South;
        for (var k = 0; k <= count; k++)
        {
            var cell = from + k * by;
            Cells[cell] |= done;
            if (k > 0)
                Cells[Math.Min(cell, cell - by)] |= open;
            Reach(cell);
        }
    }
}
