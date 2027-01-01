// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LPChat.Core;

/// <summary>A picture on the voice server: what to ask it for.</summary>
public sealed partial record ServerPicture(string Id, int Width, int Height, int Bytes)
{
    [GeneratedRegex(@"^[A-Za-z0-9_-]{22}\z")]
    private static partial Regex IdRule();

    /// <summary>From a message, under this name. Null if there is none, or what is there can't be one.</summary>
    internal static ServerPicture? Read(JsonElement json, string name) =>
        LineUser.Part(json, name) is { } picture
        && LineUser.Str(picture, "id") is var id
        && IdRule().IsMatch(id)
        && LineUser.Number(picture, "w", 1, 1080) is { } width
        && LineUser.Number(picture, "h", 1, 1080) is { } height
        && LineUser.Number(picture, "bytes", 1, 400_000) is { } bytes
            ? new(id, width, height, bytes)
            : null;
}

/// <summary>
/// Where the star of a custom ID stands. There always is one, so that an ID can't be taken for a character name.
/// </summary>
public enum Stars
{
    Left,
    Right,
    Both,
}

/// <summary>
/// The light colors for custom IDs and for the names of venues and groups. Messages say their number.
/// </summary>
public static class LightColors
{
    public static readonly IReadOnlyList<(string Name, int Rgb)> All =
    [
        ("Cream", 0xF4F0E6),
        ("Gold", 0xECC26A),
        ("Pink", 0xFF9FD6),
        ("Blue", 0x8FC4FF),
        ("Green", 0x8FE6B8),
        ("Purple", 0xCBA6FF),
    ];

    /// <summary>The highest number of an exact color, which is 0xRRGGBB.</summary>
    internal const int Exact = 0xFFFFFF;

    /// <summary>
    /// The number of the one that is most like an exact color, and that color, or null if it is one of these. How
    /// bright it is doesn't count, because all of these are.
    /// </summary>
    internal static (int Number, int? Exact) Of(int rgb)
    {
        var number = Enumerable.Range(0, All.Count).MinBy(i => Apart(rgb, All[i].Rgb));
        return (number, All[number].Rgb == rgb ? null : rgb);
    }

    private static int Apart(int a, int b)
    {
        var sum = 0;
        for (var shift = 16; shift >= 0; shift -= 8)
        {
            var apart = Lean(a, shift) - Lean(b, shift);
            sum += apart * apart;
        }
        return sum;
    }

    /// <summary>
    /// How much more of red, green or blue there is in it than of the three on average, times three.
    /// </summary>
    private static int Lean(int rgb, int shift) =>
        3 * (rgb >> shift & 255) - (rgb >> 16 & 255) - (rgb >> 8 & 255) - (rgb & 255);
}

/// <summary>
/// How the letters of a custom ID look, or those in the name of a supporter's venue or group. Color and Into: numbers
/// of <see cref="LightColors"/>, and Into is null for one color alone. Down: the second color is below the first one,
/// not to the right of it. Glow and Blur: 0 to 100. Rgb and IntoRgb: an exact color in place of one of those, 0xRRGGBB.
/// Then the number is that of the nearest one, for whoever doesn't know exact colors.
/// </summary>
public sealed record NameLook(
    int Color,
    int? Into = null,
    bool Down = false,
    int Glow = 0,
    int Blur = NameLook.UsualBlur,
    int? Rgb = null,
    int? IntoRgb = null
)
{
    public const int UsualBlur = 50;

    /// <summary>One color and nothing else.</summary>
    public bool IsPlain => Into == null && Glow == 0;

    /// <summary>The colors as 0xRRGGBB, whichever way they were chosen.</summary>
    public int First => Rgb ?? LightColors.All[Color].Rgb;
    public int? Second => Into is { } into ? IntoRgb ?? LightColors.All[into].Rgb : null;

    /// <summary>The same in this color, 0xRRGGBB.</summary>
    public NameLook In(int rgb)
    {
        var (number, exact) = LightColors.Of(rgb);
        return this with { Color = number, Rgb = exact };
    }

    /// <summary>The same with this second color.</summary>
    public NameLook Fading(int rgb)
    {
        var (number, exact) = LightColors.Of(rgb);
        return this with { Into = number, IntoRgb = exact };
    }

    /// <summary>
    /// The same without exact colors, for a server without <see cref="ServerFeatures.AnyColor"/>. No property: whoever
    /// writes a look out writes all of those, and this one would never end.
    /// </summary>
    public NameLook OnlyListed() => this with { Rgb = null, IntoRgb = null };

    /// <summary>
    /// From a message. Null without a color. More: where everything else stands, or null if it has only a color.
    /// </summary>
    internal static NameLook? Read(JsonElement json, JsonElement? more)
    {
        var most = LightColors.All.Count - 1;
        if (LineUser.Number(json, "color", 0, most) is not { } color)
            return null;
        if (more is not { } look)
            return new(color);
        var read = new NameLook(
            color,
            LineUser.Number(look, "into", 0, most),
            LineUser.Yes(look, "down"),
            LineUser.Number(look, "glow", 0, 100) ?? 0,
            LineUser.Number(look, "blur", 0, 100) ?? UsualBlur
        );
        if (LineUser.Number(look, "rgb", 0, LightColors.Exact) is { } rgb)
            read = read.In(rgb);
        if (read.Into != null && LineUser.Number(look, "intoRgb", 0, LightColors.Exact) is { } into)
            read = read.Fading(into);
        return read;
    }

    /// <summary>
    /// What a message to the voice server says of a look, beside what is in it already. Null: like any other name. The
    /// exact colors are only in it if there are any.
    /// </summary>
    internal static Dictionary<string, object?> Tell(NameLook? look, Dictionary<string, object?> message)
    {
        message["color"] = look?.Color;
        message["into"] = look?.Into;
        message["down"] = look?.Down ?? false;
        message["glow"] = look?.Glow ?? 0;
        message["blur"] = look?.Blur ?? UsualBlur;
        if (look?.Rgb is { } rgb)
            message["rgb"] = rgb;
        if (look?.IntoRgb is { } into)
            message["intoRgb"] = into;
        return message;
    }
}

/// <summary>A name that a supporter has chosen, and how it looks, see <see cref="NameLook"/>.</summary>
public sealed partial record CustomId(
    string Text,
    int Color,
    int? Into,
    bool Down,
    int Glow,
    int Blur,
    Stars Stars,
    int? Rgb = null,
    int? IntoRgb = null
)
{
    public const int Shortest = 2;
    public const int Longest = 15;

    public CustomId(string text, NameLook look, Stars stars)
        : this(text, look.Color, look.Into, look.Down, look.Glow, look.Blur, stars, look.Rgb, look.IntoRgb) { }

    public NameLook Look => new(Color, Into, Down, Glow, Blur, Rgb, IntoRgb);

    [GeneratedRegex(@"^[A-Za-z0-9]+(?:[ -][A-Za-z0-9]+)*\z")]
    private static partial Regex Rule();

    /// <summary>Plain letters, digits, and single spaces and dashes between them.</summary>
    public static bool IsGood(string text) => text.Length is >= Shortest and <= Longest && Rule().IsMatch(text);

    /// <summary>What somebody types, without spaces at the ends and without two in a row.</summary>
    public static string Tidy(string typed) =>
        string.Join(' ', typed.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    internal static CustomId? Read(JsonElement json) =>
        LineUser.Str(json, "id") is var text && IsGood(text) && NameLook.Read(json, json) is { } look
            ? new(text, look, (Stars)(LineUser.Number(json, "star", 0, 2) ?? 0))
            : null;
}

/// <summary>What stands beside a character name in a message: a custom ID, a picture, or both.</summary>
public sealed record PersonLook(CustomId? Id, ServerPicture? Face)
{
    /// <summary>Of a person in a message. Null for most of them.</summary>
    internal static PersonLook? Read(JsonElement person) =>
        LineUser.Part(person, "look") is { } look
        && (CustomId.Read(look), ServerPicture.Read(look, "face")) is var (id, face)
        && (id != null || face != null)
            ? new(id, face)
            : null;
}

/// <summary>
/// What a contact showed when we last saw them, so that they still look like that while they are offline. It stays on
/// this PC, and is written like a message and read with the same checks.
/// </summary>
/// <param name="Texts">The rest of their card, see <see cref="Profiles.TextsOf"/>, or "".</param>
internal sealed record LastLook(PersonLook? Look, ServerPicture? Banner, string Texts = "")
{
    public static readonly LastLook None = new(null, null);

    public string Write()
    {
        static object? Told(ServerPicture? p) =>
            p == null
                ? null
                : new
                {
                    id = p.Id,
                    w = p.Width,
                    h = p.Height,
                    bytes = p.Bytes,
                };

        var look = new Dictionary<string, object?> { ["face"] = Told(Look?.Face) };
        if (Look?.Id is { } id)
        {
            NameLook.Tell(id.Look, look);
            look["id"] = id.Text;
            look["star"] = (int)id.Stars;
        }
        return JsonSerializer.Serialize(new
            {
                look,
                banner = Told(Banner),
                texts = Texts,
            });
    }

    public static LastLook Read(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return None;
        try
        {
            using var json = JsonDocument.Parse(text);
            return new(
                PersonLook.Read(json.RootElement),
                ServerPicture.Read(json.RootElement, "banner"),
                LineUser.Str(json.RootElement, "texts")
            );
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return None;
        }
    }
}

/// <summary>Our own custom ID. Shown: others see it. Left: how often it can still be changed for now.</summary>
public sealed record OwnId(CustomId Id, bool Shown, int Left)
{
    internal static OwnId? Read(JsonElement card) =>
        LineUser.Part(card, "customId") is { } own && CustomId.Read(own) is { } id
            ? new(id, LineUser.Yes(own, "shown"), LineUser.Number(own, "left", 0, 100) ?? 0)
            : null;
}
