using System.Text;

namespace ChordLibrary.Scanner;

public sealed record ScanLine(string Text, bool Review, bool Personalized, int Top, int Height);
internal sealed record Token(int Line, string Reading, string Display, float Aspect, byte[] Features);
public sealed class ScannedSheet
{
    public required ScanLine[] Lines { get; init; }
    public required byte[] Preview { get; init; }
    internal List<Token> Tokens { get; } = [];
}

public static class SheetScanner
{
    private static int Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }

    private sealed class Row
    {
        public List<Box> Boxes { get; } = [];
        public int Top => Boxes.Min(b => b.Y);
        public int Bottom => Boxes.Max(b => b.Bottom);
        public int Center => (Top + Bottom) / 2;
    }

    private static List<Row> Rows(InkPage page, CancellationToken ct)
    {
        var boxes = page.Components(ct);
        int minHeight = Math.Max(6, Math.Max(page.Width,page.Height) / 170);
        var main = boxes.Where(b => b.Height >= minHeight).ToArray();
        int typical = Median(main.Select(b => b.Height));
        if (typical == 0) throw new InvalidDataException("No writing found. Move closer or improve the lighting.");
        int cutoff = Math.Max(minHeight, typical / 3);
        var rows = new List<Row>();
        foreach (var box in boxes.Where(b => b.Height >= cutoff).OrderBy(b => b.Y + b.Height/2))
        {
            if (rows.Count == 0 || box.Y + box.Height/2 - rows[^1].Center > typical*.62)
                rows.Add(new Row());
            rows[^1].Boxes.Add(box);
        }
        if (rows.Count is 0 or > 100)
            throw new InvalidDataException("Crop to one section with up to 100 lines and try again.");
        foreach (var b in boxes.Where(b => b.Height < cutoff && Math.Max(b.Width,b.Height) >= Math.Max(2,typical/20)))
        {
            int center = b.Y+b.Height/2;
            var row = rows.MinBy(r => Math.Abs(r.Center-center))!;
            if (Math.Abs(row.Center-center) <= typical*.7) row.Boxes.Add(b);
        }
        return rows;
    }

    private static List<Box> GroupCharacters(Row row)
    {
        var result = new List<Box>();
        foreach (var box in row.Boxes.OrderBy(b => b.X))
        {
            // Disconnected strokes on top of one another (e.g. a dot above i).
            if (result.Count > 0 && box.X < result[^1].Right &&
                (Math.Min(result[^1].Right,box.Right)-box.X > .34 * Math.Min(result[^1].Width,box.Width)
                || box.Y >= result[^1].Bottom || box.Bottom <= result[^1].Y))
                result[^1] = result[^1].Union(box);
            else result.Add(box);
        }
        return result;
    }

    public static ScannedSheet Read(Stream source, LocalExamples? examples = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var page = InkPage.Read(source,ct);
        var rows = Rows(page,ct);
        int margin = rows.Min(row => row.Boxes.Min(b => b.X));
        int height = Median(rows.Select(r => r.Bottom - r.Top));
        var lines = new List<ScanLine>();
        var tokens = new List<Token>();
        var known = examples?.Read() ?? [];
        using var ocr = new Recognition();
        int previousBottom = 0;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var chars = GroupCharacters(row);
            if (chars.Count > 400) throw new InvalidDataException("This line is too long. Scan a smaller section.");
            if (lines.Count > 0)
            {
                int skipped = Math.Clamp((int)Math.Round((row.Top - previousBottom + height)/(1.95*height))-1,0,8);
                for (int i = 0; i < skipped; i++) lines.Add(new("",false,false,0,0));
            }
            previousBottom = row.Bottom;
            int lineHeight = Math.Max(6,row.Bottom-row.Top);
            var labels = ocr.ReadGlyphs(page, chars, lineHeight);
            double pitch = Math.Max(3, height * .48);
            var text = new StringBuilder();
            bool review = false, personalized = false;
            for (int i = 0; i < chars.Count;)
            {
                ct.ThrowIfCancellationRequested();
                if (tokens.Count >= 800) throw new InvalidDataException("Scan a smaller section with fewer than 800 groups.");
                int first = i;
                var bounds = chars[i++];
                while (i < chars.Count && chars[i].X - bounds.Right < lineHeight*.31)
                    bounds = bounds.Union(chars[i++]);
                int gap = bounds.X - (first == 0 ? margin : chars[first-1].Right);
                int spaces = Math.Clamp((int)Math.Round(gap / pitch), first == 0 ? 0 : 1, 120);
                text.Append(' ', spaces);
                Reading reading = ocr.ReadToken(page, bounds, labels[first..i], lineHeight);
                var visual = new float[32*12];
                page.Sample(bounds, visual,32,12,0,false);
                var token = new Token(lines.Count, reading.Text, reading.Text,
                    (float)bounds.Width/bounds.Height, Array.ConvertAll(visual, v => (byte)Math.Round(v*255)));
                var suggestion = LocalExamples.Match(known, token);
                if (suggestion != null)
                {
                    token = token with { Display = suggestion.Stats.Correction };
                    personalized = true;
                }
                tokens.Add(token);
                text.Append(token.Display);
                review |= reading.Review || reading.Confidence < .85 || reading.Text.Contains('?');
            }
            lines.Add(new(text.ToString(), review || personalized, personalized,
                row.Top*10000/page.Height, Math.Max(1, lineHeight*10000/page.Height)));
        }
        var sheet = new ScannedSheet { Lines = lines.ToArray(), Preview = page.Preview() };
        sheet.Tokens.AddRange(tokens);
        return sheet;
    }
}
