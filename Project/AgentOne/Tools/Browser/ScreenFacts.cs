using System.Text;

namespace AgentOne.Tools.Browser;

/// <summary>A rectangle in image pixels.</summary>
public readonly record struct PixelBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>
/// What a screenshot shows, as numbers a model without eyes can reason from: the background, how much is drawn and
/// where, a coarse map, each canvas's drawn area against its own size, and what changed since the look before.
///
/// Measured (2026-12-18, PDSA cycle 5): agent-one opened its 3D Tetris in a real window, pressed keys and reported
/// it working — every piece was drawn inside a 25-pixel dot in the middle of an 800-pixel canvas, with no board.
/// The element tree and the page text it could read hold nothing a canvas draws. These are facts, not a verdict:
/// "the drawn area is 25×25 px, 0.1 % of the canvas" is for the model to judge against what it meant to draw.
/// </summary>
public static class ScreenFacts
{
    /// <summary>A channel must differ from the background by more than this to count as drawn (or as changed).</summary>
    public const int Tolerance = 28;

    private const int MapColumns = 32;
    private const int MapRows = 16;

    public static string Describe(PngImage now, PngImage? before, IReadOnlyList<PixelBox> canvases)
    {
        var sb = new StringBuilder();
        var whole = new PixelBox(0, 0, now.Width, now.Height);
        var view = Region(now, whole);

        sb.AppendLine($"screen: {now.Width}×{now.Height} px (the visible page, as a person sees it)");
        sb.AppendLine($"background: {Hex(view.Background)} covers {Percent(view.BackgroundPixels, view.Pixels)} of it");
        if (view.Drawn == 0)
            sb.AppendLine("drawn: NOTHING — every pixel is the background colour. The page is blank.");
        else
        {
            sb.AppendLine($"drawn (everything that is not background): {Percent(view.Drawn, view.Pixels)} of the screen, " +
                          $"all of it inside x {view.Box.X}–{view.Box.Right}, y {view.Box.Y}–{view.Box.Bottom} " +
                          $"({view.Box.Width}×{view.Box.Height} px)");
            foreach (var colour in Colours(now, whole, view.Background))
                sb.AppendLine($"  {Hex(colour.Rgb)}  {Percent(colour.Count, view.Pixels),7}  x {colour.Box.X}–{colour.Box.Right}, " +
                              $"y {colour.Box.Y}–{colour.Box.Bottom} ({colour.Box.Width}×{colour.Box.Height} px)");

            sb.AppendLine($"map ({MapColumns}×{MapRows} cells of about {now.Width / MapColumns}×{now.Height / MapRows} px; " +
                          "'.' background, ':' a little drawn, '+' partly, '#' mostly):");
            foreach (var row in Map(now, view.Background)) sb.Append("  ").AppendLine(row);
        }

        for (var i = 0; i < canvases.Count; i++)
        {
            var box = Clip(canvases[i], now);
            var name = canvases.Count == 1 ? "canvas" : $"canvas {i + 1}";
            if (box.Width < 2 || box.Height < 2)
            {
                sb.AppendLine($"{name}: {canvases[i].Width}×{canvases[i].Height} px at x {canvases[i].X}, y {canvases[i].Y} — outside the visible page");
                continue;
            }

            var inside = Region(now, box);
            sb.Append($"{name}: {box.Width}×{box.Height} px at x {box.X}, y {box.Y}; its background {Hex(inside.Background)}. ");
            if (inside.Drawn == 0)
                sb.AppendLine("NOTHING is drawn on it — one flat colour.");
            else
                sb.AppendLine($"Drawn on it: {Percent(inside.Drawn, inside.Pixels)} of its area, all inside a " +
                              $"{inside.Box.Width}×{inside.Box.Height} px box at x {inside.Box.X - box.X}, y {inside.Box.Y - box.Y} of the canvas — " +
                              $"{Share(inside.Box.Width, box.Width)} of its width, {Share(inside.Box.Height, box.Height)} of its height.");
        }

        if (before is not null)
        {
            if (before.Width != now.Width || before.Height != now.Height)
                sb.AppendLine($"since the last look: the page is a different size (was {before.Width}×{before.Height}).");
            else
            {
                var (changed, where) = Changed(before, now);
                sb.AppendLine(changed == 0
                    ? "since the last look: NOTHING changed — not one pixel."
                    : $"since the last look: {Percent(changed, view.Pixels)} of the pixels changed, all inside x {where.X}–{where.Right}, " +
                      $"y {where.Y}–{where.Bottom} ({where.Width}×{where.Height} px)");
            }
        }

        return sb.ToString().TrimEnd();
    }

    // ------------------------------------------------------------ measuring

    private readonly record struct Measured(int Background, long BackgroundPixels, long Pixels, long Drawn, PixelBox Box);

    private readonly record struct Colour(int Rgb, long Count, PixelBox Box);

    /// <summary>The commonest colour of a region (5 bits a channel) is its background; the rest is drawn.</summary>
    private static Measured Region(PngImage image, PixelBox box)
    {
        var bins = new int[1 << 15];
        for (var y = box.Y; y < box.Bottom; y++)
            for (var x = box.X; x < box.Right; x++)
            {
                var o = (y * image.Width + x) * 4;
                bins[(image.Rgba[o] >> 3 << 10) | (image.Rgba[o + 1] >> 3 << 5) | (image.Rgba[o + 2] >> 3)]++;
            }

        var top = 0;
        for (var i = 1; i < bins.Length; i++) if (bins[i] > bins[top]) top = i;
        var background = ((top >> 10 & 31) << 19 | 4 << 16) | ((top >> 5 & 31) << 11 | 4 << 8) | ((top & 31) << 3 | 4);

        long drawn = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = box.Y; y < box.Bottom; y++)
            for (var x = box.X; x < box.Right; x++)
            {
                if (!Differs(image, x, y, background)) continue;
                drawn++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

        long pixels = (long)box.Width * box.Height;
        return new Measured(background, pixels - drawn, pixels, drawn,
            drawn == 0 ? default : new PixelBox(minX, minY, maxX - minX + 1, maxY - minY + 1));
    }

    private static bool Differs(PngImage image, int x, int y, int rgb)
    {
        var o = (y * image.Width + x) * 4;
        return Math.Abs(image.Rgba[o] - (rgb >> 16 & 255)) > Tolerance
            || Math.Abs(image.Rgba[o + 1] - (rgb >> 8 & 255)) > Tolerance
            || Math.Abs(image.Rgba[o + 2] - (rgb & 255)) > Tolerance;
    }

    /// <summary>The six most used drawn colours (4 bits a channel), each with where it lies.</summary>
    private static IEnumerable<Colour> Colours(PngImage image, PixelBox box, int background)
    {
        var found = new Dictionary<int, (long Count, int MinX, int MinY, int MaxX, int MaxY)>();
        for (var y = box.Y; y < box.Bottom; y++)
            for (var x = box.X; x < box.Right; x++)
            {
                if (!Differs(image, x, y, background)) continue;
                var o = (y * image.Width + x) * 4;
                var key = (image.Rgba[o] >> 4 << 8) | (image.Rgba[o + 1] >> 4 << 4) | (image.Rgba[o + 2] >> 4);
                found[key] = found.TryGetValue(key, out var c)
                    ? (c.Count + 1, Math.Min(c.MinX, x), Math.Min(c.MinY, y), Math.Max(c.MaxX, x), Math.Max(c.MaxY, y))
                    : (1, x, y, x, y);
            }

        long floor = Math.Max(4, (long)box.Width * box.Height / 20_000);
        return found.Where(f => f.Value.Count >= floor)
            .OrderByDescending(f => f.Value.Count)
            .Take(6)
            .Select(f => new Colour(
                ((f.Key >> 8 & 15) * 17 << 16) | ((f.Key >> 4 & 15) * 17 << 8) | ((f.Key & 15) * 17),
                f.Value.Count,
                new PixelBox(f.Value.MinX, f.Value.MinY, f.Value.MaxX - f.Value.MinX + 1, f.Value.MaxY - f.Value.MinY + 1)));
    }

    private static IEnumerable<string> Map(PngImage image, int background)
    {
        for (var row = 0; row < MapRows; row++)
        {
            var line = new char[MapColumns];
            int y0 = row * image.Height / MapRows, y1 = Math.Max(y0 + 1, (row + 1) * image.Height / MapRows);
            for (var column = 0; column < MapColumns; column++)
            {
                int x0 = column * image.Width / MapColumns, x1 = Math.Max(x0 + 1, (column + 1) * image.Width / MapColumns);
                int drawn = 0, total = 0;
                for (var y = y0; y < y1 && y < image.Height; y++)
                    for (var x = x0; x < x1 && x < image.Width; x++)
                    {
                        total++;
                        if (Differs(image, x, y, background)) drawn++;
                    }
                var share = total == 0 ? 0 : drawn * 100.0 / total;
                line[column] = drawn == 0 ? '.' : share < 25 ? ':' : share < 60 ? '+' : '#';
            }
            yield return new string(line);
        }
    }

    private static (long Count, PixelBox Box) Changed(PngImage before, PngImage now)
    {
        long count = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < now.Height; y++)
            for (var x = 0; x < now.Width; x++)
            {
                var o = (y * now.Width + x) * 4;
                if (Math.Abs(now.Rgba[o] - before.Rgba[o]) <= Tolerance && Math.Abs(now.Rgba[o + 1] - before.Rgba[o + 1]) <= Tolerance
                    && Math.Abs(now.Rgba[o + 2] - before.Rgba[o + 2]) <= Tolerance) continue;
                count++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        return (count, count == 0 ? default : new PixelBox(minX, minY, maxX - minX + 1, maxY - minY + 1));
    }

    private static PixelBox Clip(PixelBox box, PngImage image)
    {
        int x = Math.Clamp(box.X, 0, image.Width), y = Math.Clamp(box.Y, 0, image.Height);
        int right = Math.Clamp(box.Right, 0, image.Width), bottom = Math.Clamp(box.Bottom, 0, image.Height);
        return new PixelBox(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    private static string Hex(int rgb) => $"#{rgb & 0xFFFFFF:x6}";

    private static string Percent(long part, long whole)
    {
        if (whole == 0 || part == 0) return "0 %";
        var p = part * 100.0 / whole;
        return p < 0.1 ? "under 0.1 %" : p < 10 ? $"{p:0.0} %" : $"{p:0} %";
    }

    private static string Share(int part, int whole) => whole == 0 ? "0 %" : $"{part * 100.0 / whole:0} %";
}
