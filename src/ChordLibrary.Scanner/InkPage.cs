using SkiaSharp;

namespace ChordLibrary.Scanner;

internal readonly record struct Box(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public Box Union(Box other)
    {
        int x = Math.Min(X, other.X), y = Math.Min(Y, other.Y);
        return new(x, y, Math.Max(Right, other.Right) - x, Math.Max(Bottom, other.Bottom) - y);
    }
}

// All coordinates are in the oriented, deskewed page. The review image is freshly
// encoded and never includes EXIF, location, filename or the original color photograph.
internal sealed class InkPage(int width, int height, byte[] ink)
{
    // Review retains faint ink and ruled lines even if segmentation discards them.
    private byte[] paper = (byte[])ink.Clone();
    internal int Width => width;
    internal int Height => height;
    internal byte[] Ink => ink;

    public static InkPage Read(Stream source, CancellationToken ct)
    {
        using var codec = SKCodec.Create(source) ?? throw new InvalidDataException("Choose a readable JPEG or PNG image.");
        var info = codec.Info;
        if (info.Width < 16 || info.Height < 16 || (long)info.Width * info.Height > 52_000_000 ||
            Math.Max(info.Width, info.Height) > 16000)
            throw new InvalidDataException("Choose an image up to 52 megapixels, with the entire page visible.");
        const int limit = 2300;
        var size = codec.GetScaledDimensions(Math.Min(1f, (float)limit / Math.Max(info.Width, info.Height)));
        if ((long)size.Width * size.Height > 16_000_000)
            throw new InvalidDataException("Reduce the image size or use a JPEG photo.");
        using var bitmap = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("The picture could not be decoded. Try saving it as JPEG.");
        ct.ThrowIfCancellationRequested();
        var orientation = (int)codec.EncodedOrigin;
        var scale = Math.Min(1d, (double)limit / Math.Max(size.Width, size.Height));
        int w = (int)(size.Width * scale), h = (int)(size.Height * scale);
        if (Math.Min(w, h) < 16) throw new InvalidDataException("Choose a wider crop.");
        int columns = orientation >= 5 ? h : w, rows = orientation >= 5 ? w : h;
        var gray = new byte[columns * rows];
        var pixels = bitmap.GetPixelSpan();
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int pos = (int)(y / scale) * bitmap.RowBytes + (int)(x / scale) * 4;
                int luminance = (pixels[pos] * 29 + pixels[pos+1] * 150 + pixels[pos+2] * 77) >> 8;
                int u = orientation is 2 or 3 or 7 or 8 ? w - 1 - x : x;
                int v = orientation is 3 or 4 or 6 or 7 ? h - 1 - y : y;
                gray[orientation >= 5 ? u * columns + v : v * columns + u] =
                    (byte)Math.Min(255, luminance + 255 - pixels[pos+3]);
            }
        }
        var page = new InkPage(columns, rows, gray);
        page.Threshold(ct);
        page.Deskew(ct);
        return page;
    }

    // Local paper brightness compensates for uneven illumination and mild shadows.
    private void Threshold(CancellationToken ct)
    {
        int stride = width + 1, radius = Math.Clamp(Math.Max(height, width) / 39, 12, 50);
        var sums = new int[stride * (height + 1)];
        for (int y = 0; y < height; y++)
        {
            int running = 0;
            for (int x = 0; x < width; x++)
            {
                running += ink[y * width + x];
                sums[(y+1)*stride+x+1] = running + sums[y*stride+x+1];
            }
        }
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int top = Math.Max(0, y - radius), bottom = Math.Min(height, y + radius + 1);
            for (int x = 0; x < width; x++)
            {
                int left = Math.Max(0, x-radius), right = Math.Min(width, x+radius+1);
                int total = sums[bottom*stride+right] - sums[top*stride+right] -
                            sums[bottom*stride+left] + sums[top*stride+left];
                int mean = total / ((right-left)*(bottom-top));
                int i = y*width+x;
                ink[i] = ink[i] + Math.Max(14, mean/8) < mean ? (byte)255 : (byte)0;
            }
        }
    }

    private void Deskew(CancellationToken ct)
    {
        var points = new List<(int X, int Y)>();
        int step = Math.Max(width, height) / 950 + 1;
        for (int y = 0; y < height; y += step)
            for (int x = 0; x < width; x += step)
                if (ink[y*width+x] != 0) points.Add((x - width/2, y));
        if (points.Count < 30) return;
        if (points.Count > (width/step + 1) * (height/step + 1) / 3)
            throw new InvalidDataException("Use dark ink on plain, light paper. Crop out the background and try again.");
        var bins = new int[height + width + 2];
        long Score(double slope)
        {
            ct.ThrowIfCancellationRequested();
            Array.Clear(bins);
            foreach (var (x, y) in points) bins[(int)(y - x*slope + width/2)/3]++;
            long score = 0;
            foreach (int n in bins) score += (long)n*n;
            return score;
        }
        double best = 0, baseline = Score(0), bestScore = baseline;
        for (int angle = -24; angle <= 24; angle++)
        {
            double slope = Math.Tan(angle * Math.PI / 360);
            var score = Score(slope);
            if (score > bestScore) { bestScore = score; best = slope; }
        }
        if (bestScore < baseline * 1.08) return;
        // Pad to avoid losing marginal annotations when straightening a tilted photo.
        int pad = (int)Math.Ceiling(width * Math.Abs(best) / 2);
        var result = new byte[(height + pad*2)*width];
        var preview = new byte[result.Length];
        Array.Fill(preview, (byte)255);
        for (int x = 0; x < width; x++)
        {
            int offset = pad - (int)Math.Round((x-width/2)*best);
            for (int y = 0; y < height; y++)
            {
                result[(y+offset)*width+x] = ink[y*width+x];
                preview[(y+offset)*width+x] = paper[y*width+x];
            }
        }
        paper = preview;
        ink = result;
        height += 2*pad;
    }

    public byte[] Preview()
    {
        using var image = new SKBitmap(width, height, SKColorType.Gray8, SKAlphaType.Opaque);
        var pixels = image.GetPixelSpan();
        for (int y = 0; y < height; y++)
            paper.AsSpan(y*width,width).CopyTo(pixels.Slice(y*image.RowBytes,width));
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 78);
        return encoded.ToArray();
    }

    // Reject flecks and long ruled lines, keeping small dots near larger notes.
    public List<Box> Components(CancellationToken ct)
    {
        var boxes = new List<Box>();
        var queue = new List<int>();
        int minArea = Math.Max(3, width * height / 850_000);
        for (int start = 0; start < ink.Length; start++)
        {
            if (ink[start] != 255) continue;
            ct.ThrowIfCancellationRequested();
            queue.Clear();
            queue.Add(start);
            ink[start] = 1;
            int left = width, right = 0, top = height, bottom = 0;
            for (int i = 0; i < queue.Count; i++)
            {
                int y = Math.DivRem(queue[i], width, out int x);
                left = Math.Min(x,left); right = Math.Max(x,right);
                top = Math.Min(y,top); bottom = Math.Max(y,bottom);
                for (int v = Math.Max(0,y-1); v <= Math.Min(height-1,y+1); v++)
                    for (int u = Math.Max(0,x-1); u <= Math.Min(width-1,x+1); u++)
                    {
                        int index = v*width+u;
                        if (ink[index] != 255) continue;
                        ink[index] = 1;
                        queue.Add(index);
                    }
            }
            var box = new Box(left,top,right-left+1,bottom-top+1);
            if (queue.Count < minArea || box.Width > width * .45 && box.Width > 16 * box.Height)
            {
                foreach (var index in queue) ink[index] = 0;
                continue;
            }
            boxes.Add(box);
            if (boxes.Count > 6000) throw new InvalidDataException("Too much background detail. Crop to the sheet and retry.");
        }
        for (int i = 0; i < ink.Length; i++) if (ink[i] == 1) ink[i] = 255;
        return boxes;
    }

    // Area average in the source coordinate system. Small marks expand, large marks
    // shrink without losing thin strokes. The same sampler is used for local examples.
    public void Sample(Box box, Span<float> target, int columns, int rows, int margin, bool preserveAspect)
    {
        target.Clear();
        double sx = (double)(columns-2*margin)/box.Width, sy = (double)(rows-2*margin)/box.Height;
        if (preserveAspect) sx = sy = Math.Min(sx,sy);
        int w = Math.Max(1, (int)Math.Round(box.Width*sx)), h = Math.Max(1, (int)Math.Round(box.Height*sy));
        for (int y = 0; y < h; y++)
        {
            int y1 = box.Y + y * box.Height / h, y2 = box.Y + ((y+1)*box.Height+h-1)/h;
            for (int x = 0; x < w; x++)
            {
                int x1 = box.X + x*box.Width/w, x2 = box.X + ((x+1)*box.Width+w-1)/w;
                int value = 0;
                for (int v = y1; v < y2; v++)
                    for (int u = x1; u < x2; u++) value += ink[v*width+u];
                target[(y+(rows-h)/2)*columns+x+(columns-w)/2] = value/(255f*(x2-x1)*(y2-y1));
            }
        }
    }
}
