// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;

namespace LPChat;

internal enum Icon
{
    Near,
    Party,
    Venue,
    Group,
    Phone,
    Cog,
    Mic,
    MicOff,
    Ear,
    EarOff,
    Volume,
    VolumeOff,
    Music,
    MusicOff,
    Back,
    Go,
    Lock,
    Unlock,
    Grip,
    Pen,
    Enter,
    Leave,
    Note,
    Ban,
    Boot,
    Flag,
    Mega,
    Kofi,
    Vinyl,
    Crown,
    Key,
    Gem,
    Eye,
    EyeOff,
    Ok,
    X,
    Min,
    Mix,
    Hand,
    Pin,
    Twitch,
    Picture,
    Star,
    StarOn,
    PersonPlus,
    KeyPlus,
    Discord,
}

/// <summary>
/// The icons: SVG paths on a 24 by 24 grid, read once and then drawn as lines at any size. Discord's and the second
/// star are filled.
/// </summary>
internal static class Icons
{
    private static readonly string[] Paths =
    [
        "M12 1.9a2.8 2.8 0 1 0 0 5.6a2.8 2.8 0 0 0 0-5.6M7.900 16.800v-1.700c0-2.800 1.500-4.500 4.100-4.500s4.100 1.700 4.100 4.500v1.700M20.41 13.03C23.54 15.26 22.91 18.36 18.96 20.21C15 22.06 9 22.06 5.04 20.21C1.09 18.36 0.46 15.26 3.59 13.03",
        "M3.500 3.500L20.500 20.500M19 13.500L13.500 19M20.500 3.500L3.500 20.500M5 13.500L10.500 19",
        "M3 11l9-7 9 7M5.500 9.500V20h13V9.500M10 20v-6h4v6",
        "M12 6.6a2.7 2.7 0 1 0 0 5.4a2.7 2.7 0 0 0 0-5.4M6.500 20.700c0-3.600 2-5.300 5.500-5.300s5.500 1.700 5.500 5.300M6.06 9.28C4.76 9.43 3.54 8.63 3.16 7.37C2.79 6.12 3.37 4.77 4.54 4.19C5.71 3.6 7.13 3.94 7.92 4.99M16.08 4.99C16.87 3.94 18.29 3.6 19.46 4.19C20.63 4.77 21.21 6.12 20.84 7.37C20.46 8.63 19.24 9.43 17.94 9.28M1.400 17.800c0-3.300 1.400-5.200 4-5.200c.6 0 1.100.1 1.600.3M22.600 17.800c0-3.300-1.400-5.200-4-5.200c-.6 0-1.100.1-1.600.3",
        "M5 3h4l2 5-2.500 1.500a11 11 0 0 0 6 6L16 13l5 2v4a2 2 0 0 1-2 2C10.500 21 3 13.500 3 5a2 2 0 0 1 2-2",
        "M10.13 5.25L10.36 2.44L13.64 2.44L13.87 5.25L15.45 5.91L17.60 4.08L19.92 6.40L18.09 8.55L18.75 10.13L21.56 10.36L21.56 13.64L18.75 13.87L18.09 15.45L19.92 17.60L17.60 19.92L15.45 18.09L13.87 18.75L13.64 21.56L10.36 21.56L10.13 18.75L8.55 18.09L6.40 19.92L4.08 17.60L5.91 15.45L5.25 13.87L2.44 13.64L2.44 10.36L5.25 10.13L5.91 8.55L4.08 6.40L6.40 4.08L8.55 5.91zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6",
        "M12 3a3 3 0 0 0-3 3v6a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3M5.500 11.500a6.500 6.500 0 0 0 13 0M12 18v3",
        "M12 3a3 3 0 0 0-3 3v6a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3M5.500 11.500a6.500 6.500 0 0 0 13 0M12 18v3M4 3l16 18",
        "M4 15v-3a8 8 0 0 1 16 0v3M4 14h3v6H5a1 1 0 0 1-1-1zM20 14h-3v6h2a1 1 0 0 0 1-1z",
        "M4 15v-3a8 8 0 0 1 16 0v3M4 14h3v6H5a1 1 0 0 1-1-1zM20 14h-3v6h2a1 1 0 0 0 1-1zM3 3l18 18",
        "M4 9.500v5h4l5 4v-13l-5 4zM16.500 9a4.500 4.500 0 0 1 0 6M19 6.500a8 8 0 0 1 0 11",
        "M4 9.500v5h4l5 4v-13l-5 4zM16.500 9a4.500 4.500 0 0 1 0 6M19 6.500a8 8 0 0 1 0 11M3 3l18 18",
        "M12.500 17V3.500c.600 3.700 6.500 4 6.500 9.500M12.500 17a3.800 3.800 0 1 1-7.600 0 3.800 3.800 0 0 1 7.600 0",
        "M12.500 17V3.500c.600 3.700 6.500 4 6.500 9.500M12.500 17a3.800 3.800 0 1 1-7.600 0 3.800 3.800 0 0 1 7.600 0M3 3l18 18",
        "M15 5l-7 7 7 7",
        "M9 5l7 7-7 7",
        "M6 11h12v9H6zM8.500 11V8a3.500 3.500 0 0 1 7 0v3",
        "M6 11h12v9H6zM8.500 11V7.500a3.500 3.500 0 0 1 6.800-1.200M12 14.500v2",
        "M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01",
        "M4 20l1-4.500L16 4.500l3.500 3.500L8.500 19zM14 6.500l3.500 3.500",
        "M11 4h8v16h-8M4 12h10M10.500 8l4 4-4 4",
        "M13 4H5v16h8M10 12h10M16.500 8l4 4-4 4",
        "M6 3h9l4 4v14H6zM14 3v5h5M9 12h7M9 16h7",
        "M12 3.500a8.500 8.500 0 1 0 0 17a8.500 8.500 0 0 0 0-17M6 6l12 12",
        "M6.42 6.37L11.47 4.13L14.20 10.26C14.80 11.61 15.85 11.94 17.22 11.84L19.91 11.55C21.56 11.42 22.76 12.09 23.44 13.60L24.30 15.54L12.78 20.66L6.42 6.37M11.62 18.06L22.97 13.00M1.5 8.5h3M1.5 12.500h4M2.500 16.500h4",
        "M6 21V4M6 4.500c4-2.500 7 2 12 0v9c-5 2-8-2.500-12 0",
        "M4 9.500v5h3.500L16 19V5L7.500 9.500zM19 9a4.500 4.500 0 0 1 0 6M7.500 14.500V19h3v-2.800",
        "M4 7h12v8a4 4 0 0 1-4 4H8a4 4 0 0 1-4-4zM16 9h1.500a3 3 0 0 1 0 6H16M10 15.500l-2.300-2.300a1.500 1.500 0 0 1 2.300-1.900 1.500 1.500 0 0 1 2.300 1.900z",
        "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6M12 6a6 6 0 0 1 6 6M6 12a6 6 0 0 0 6 6",
        "M3 8l4.500 4L12 5l4.500 7L21 8l-2 11H5z",
        "M8 11a4 4 0 1 0 0 8 4 4 0 0 0 0-8M11 12l9-9M16.500 6.500l3 3M13.500 9.500l2.500 2.500",
        "M6.5 4h11L22 10 12 21 2 10zM2 10h20M9 4l-2 6 5 11 5-11-2-6",
        "M2.500 12S6 5.500 12 5.500 21.500 12 21.500 12 18 18.500 12 18.500 2.500 12 2.500 12M12 14.500a2.500 2.500 0 1 0 0-5 2.500 2.500 0 0 0 0 5",
        "M2.500 12S6 5.500 12 5.500 21.500 12 21.500 12 18 18.500 12 18.500 2.500 12 2.500 12M12 14.500a2.500 2.500 0 1 0 0-5 2.500 2.500 0 0 0 0 5M4 3l16 18",
        "M5 12.500l4.500 4.500L19 7",
        "M6 6l12 12M18 6L6 18",
        "M6 18h12",
        "M4 7h8M18 7h2M4 17h2M12 17h8M15 4.500a2.500 2.500 0 1 0 0 5a2.500 2.500 0 0 0 0-5M9 14.500a2.500 2.500 0 1 0 0 5a2.500 2.500 0 0 0 0-5",
        "M12 3.500a8.500 8.500 0 1 0 0 17a8.500 8.500 0 0 0 0-17M9.500 9.500a2.500 2.500 0 1 1 3.600 2.200c-.8.400-1.100.900-1.100 1.800M12 16.500h.01",
        "M12 21c4-4.500 7-8 7-11.500a7 7 0 0 0-14 0C5 13 8 16.500 12 21zM12 7.500a2.300 2.300 0 1 0 0 4.600a2.300 2.300 0 0 0 0-4.600",
        "M5 4h15v10l-4 4h-4l-3 3v-3H5zM11 8v4M15.500 8v4",
        "M5 3.500h14v17H5zM5 16l4.500-4.500 3.500 3.500 2-2 4 4M14.500 8h.01",
        "M12 3.10L14.53 9.22L21.13 9.73L16.09 14.03L17.64 20.47L12 17L6.36 20.47L7.91 14.03L2.87 9.73L9.47 9.22z",
        "M12 3.10L14.53 9.22L21.13 9.73L16.09 14.03L17.64 20.47L12 17L6.36 20.47L7.91 14.03L2.87 9.73L9.47 9.22z",
        "M9 4.6a3.4 3.4 0 1 0 0 6.8a3.4 3.4 0 0 0 0-6.8M2.500 20c0-3.900 2.500-5.800 6.500-5.800s6.500 1.900 6.500 5.800M19 5v6M16 8h6",
        "M8 11a4 4 0 1 0 0 8 4 4 0 0 0 0-8M11 12l9-9M16.500 6.500l3 3M13.500 9.500l2.500 2.500M18.500 15.200v6M15.500 18.200h6",
        // from simpleicons.org (CC0), as straight lines
        "M20.3 4.25L18.7 3.75L17.1 3.25L15.4 2.75L14.7 4.25L13.4 4L12 4L10.6 4L9.3 4.25L8.6 2.75L6.9 3.25L5.3 3.75L3.7 4.5L2.9 5.5L1.7 7.75L1.2 9L0.5 11.25L0.3 12.5L0 14.75L0 17L0.1 18L1.7 19.25L3.2 20L4.7 20.75L6.1 21.25L6.8 20.25L7.4 19L5.5 18L5.9 17.75L7.9 18.5L9 18.75L10 19L12 19L14 19L15.1 18.75L16.1 18.5L18.1 17.75L18.5 18L16.5 19L17.1 20.25L17.8 21.25L19.3 20.75L20.8 20L22.3 19.25L23.4 18.5L23.9 18L24 16.75L23.9 14.25L23.6 12L23.3 10.75L22.6 8.5L21.6 6.5zM8 15.25L7.2 15.25L6.5 14.5L6 13.75L5.9 13L6 12L6.5 11.25L7.2 10.75L8 10.5L8.9 10.75L9.6 11.25L10 12L10.2 13L10 13.75L9.5 14.5L8.9 15.25zM16 15.25L15.2 15.25L14.5 14.5L14 13.75L13.8 13L14 12L14.5 11.25L15.2 10.75L16 10.5L16.8 10.75L17.5 11.25L18 12L18.2 13L18 13.75L17.5 14.5L16.8 15.25z",
    ];

    private static readonly Vector2[][] discord = Fill(Read(Paths[(int)Icon.Discord]));
    private static readonly Vector2[][] star = Fill(Read(Paths[(int)Icon.StarOn]));

    private static readonly (Vector2[] Points, bool Closed)[][] shapes = Array.ConvertAll(Paths, p =>
        Read(p).ToArray()
    );

    private static readonly int mostPoints = shapes.SelectMany(s => s.Select(line => line.Points.Length)).Max();

    private static readonly Vector2[][] crown =
    [
        [new(3, 8), new(7.5f, 12), new(5, 19)],
        [new(7.5f, 12), new(12, 5), new(16.5f, 12)],
        [new(16.5f, 12), new(21, 8), new(19, 19)],
        [new(7.5f, 12), new(16.5f, 12), new(19, 19), new(5, 19)],
    ];

    private static readonly Vector2[][] gem =
    [
        [new(6.5f, 4), new(17.5f, 4), new(22, 10), new(12, 21), new(2, 10)],
    ];

    /// <summary>
    /// At: the upper left corner. Turn: in radians, around the middle. The crown and the gem are filled as well.
    /// </summary>
    public static void Draw(
        ImDrawListPtr draw,
        Icon icon,
        Vector2 at,
        float size,
        Vector4 color,
        float stroke = 2,
        float turn = 0
    )
    {
        var (scale, ink) = (size / 24, ImGui.GetColorU32(color));
        var width = icon == Icon.Discord ? 1 : MathF.Max(1, stroke * scale);
        var (sin, cos) = MathF.SinCos(turn);

        Vector2 To(Vector2 p)
        {
            if (turn == 0)
                return at + p * scale;
            p -= new Vector2(12);
            return at + (new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos) + new Vector2(12)) * scale;
        }

        if (icon is Icon.Crown or Icon.Gem)
            foreach (var part in icon == Icon.Crown ? crown : gem)
            {
                foreach (var p in part)
                    draw.PathLineTo(To(p));
                draw.PathFillConvex(
                    ImGui.GetColorU32(color with { W = color.W * (icon == Icon.Crown ? 0.33f : 0.2f) })
                );
            }
        if (icon is Icon.Discord or Icon.StarOn)
        {
            var flags = draw.Flags;
            // or a line would show between two pieces. The outline drawn below makes the edge smooth
            draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
            foreach (var p in icon == Icon.Discord ? discord : star)
                draw.AddQuadFilled(To(p[0]), To(p[1]), To(p[2]), To(p[3]), ink);
            draw.Flags = flags;
        }
        Span<Vector2> placed = stackalloc Vector2[mostPoints];
        foreach (var (points, closed) in shapes[(int)icon])
        {
            if (Vector2.DistanceSquared(points[0], points[^1]) < 0.01f && points.Length == 2) // a dot
            {
                draw.AddCircleFilled(To(points[0]), width / 2, ink, 8);
                continue;
            }
            var line = placed[..points.Length];
            for (var i = 0; i < line.Length; i++)
                line[i] = To(points[i]);
            draw.AddPolyline(ref line[0], line.Length, ink, closed ? ImDrawFlags.Closed : ImDrawFlags.None, width);
        }
    }

    /// <summary>
    /// What these outlines enclose, without their holes, as pieces with four corners. Between two heights where an
    /// outline has a corner all edges are straight, so from left to right they lead in, out, in, out.
    /// </summary>
    private static Vector2[][] Fill(List<(Vector2[] Points, bool)> lines)
    {
        static float X((Vector2 A, Vector2 B) e, float y) => e.A.X + (e.B.X - e.A.X) * (y - e.A.Y) / (e.B.Y - e.A.Y);
        var edges = lines
            .SelectMany(l => l.Points.Select((p, i) => (A: p, B: l.Points[(i + 1) % l.Points.Length])))
            .Where(e => e.A.Y != e.B.Y)
            .Select(e => e.A.Y < e.B.Y ? e : (A: e.B, B: e.A))
            .ToList();
        var heights = edges.SelectMany(e => new[] { e.A.Y, e.B.Y }).Distinct().Order().ToList();
        List<Vector2[]> all = [];
        foreach (var (top, end) in heights.Zip(heights.Skip(1)))
        {
            var across = edges.Where(e => e.A.Y <= top && e.B.Y >= end).OrderBy(e => X(e, (top + end) / 2)).ToList();
            for (var i = 0; i + 1 < across.Count; i += 2)
                all.Add([
                    new(X(across[i], top), top),
                    new(X(across[i + 1], top), top),
                    new(X(across[i + 1], end), end),
                    new(X(across[i], end), end),
                ]);
        }
        return [.. all];
    }

    private static List<(Vector2[], bool)> Read(string path)
    {
        var parts = Regex.Matches(path, @"[A-Za-z]|[-+]?(?:\d+\.\d*|\.\d+|\d+)");
        var (i, command, previous) = (0, 'M', 'M');
        var (at, start, control) = (Vector2.Zero, Vector2.Zero, Vector2.Zero);
        var (all, line) = (new List<(Vector2[], bool)>(), new List<Vector2>());
        float Number() => float.Parse(parts[i++].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);

        Vector2 Spot()
        {
            var p = new Vector2(Number(), Number());
            return char.IsLower(command) ? at + p : p;
        }

        void End(bool closed)
        {
            if (line.Count > 1)
                all.Add(([.. line], closed));
            line = [];
        }

        void Go(Vector2 to)
        {
            if (line.Count == 0)
                line.Add(at);
            line.Add(at = to);
        }

        void Curve(Vector2 first, Vector2 second, Vector2 to)
        {
            var from = at;
            for (var n = 1; n <= 8; n++)
            {
                var (t, u) = (n / 8f, 1 - n / 8f);
                Go(u * u * u * from + 3 * u * u * t * first + 3 * u * t * t * second + t * t * t * to);
            }
            control = second;
        }

        while (i < parts.Count)
        {
            if (char.IsLetter(parts[i].Value[0]))
                (previous, command) = (command, parts[i++].Value[0]);
            else
                (previous, command) = (
                    command,
                    command switch
                    {
                        'M' => 'L',
                        'm' => 'l',
                        _ => command,
                    }
                );
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    End(false);
                    at = start = Spot();
                    break;
                case 'L':
                    Go(Spot());
                    break;
                case 'H':
                    Go(new(Number() + (command == 'h' ? at.X : 0), at.Y));
                    break;
                case 'V':
                    Go(new(at.X, Number() + (command == 'v' ? at.Y : 0)));
                    break;
                case 'C':
                    Curve(Spot(), Spot(), Spot());
                    break;
                case 'S':
                    Curve(char.ToUpperInvariant(previous) is 'C' or 'S' ? 2 * at - control : at, Spot(), Spot());
                    break;
                case 'A':
                    var radius = Number();
                    i += 2; // the second radius and the rotation: all arcs here are parts of circles
                    var (large, sweep) = (Number() != 0, Number() != 0);
                    var (from, to) = (at, Spot());
                    var half = (to - from) / 2;
                    radius = MathF.Max(radius, half.Length());
                    var offset =
                        new Vector2(-half.Y, half.X)
                        / half.Length()
                        * MathF.Sqrt(MathF.Max(0, radius * radius - half.LengthSquared()));
                    var middle = from + half + (large == sweep ? -offset : offset);
                    var (startAngle, endAngle) = (
                        MathF.Atan2(from.Y - middle.Y, from.X - middle.X),
                        MathF.Atan2(to.Y - middle.Y, to.X - middle.X)
                    );
                    if (sweep && endAngle < startAngle)
                        endAngle += MathF.Tau;
                    if (!sweep && endAngle > startAngle)
                        endAngle -= MathF.Tau;
                    var steps = Math.Max(3, (int)(MathF.Abs(endAngle - startAngle) / 0.35f));
                    for (var n = 1; n <= steps; n++)
                        Go(
                            n == steps
                                ? to
                                : middle
                                    + radius
                                        * new Vector2(
                                            MathF.Cos(startAngle + (endAngle - startAngle) * n / steps),
                                            MathF.Sin(startAngle + (endAngle - startAngle) * n / steps)
                                        )
                        );
                    break;
                case 'Z':
                    End(true);
                    at = start;
                    break;
            }
        }
        End(false);
        return all;
    }
}
