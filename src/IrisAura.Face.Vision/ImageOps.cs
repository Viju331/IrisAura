namespace IrisAura.Face.Vision;

/// <summary>Small image operations on 8-bit BGRA buffers (no OpenCV; ADR 0012). Bilinear sampling, zero padding.</summary>
public static class ImageOps
{
    /// <summary>
    /// Scales a BGRA image to <paramref name="rw"/> × <paramref name="rh"/> (bilinear) and writes it as planar BGR floats
    /// (0–255) into a <paramref name="pw"/> × <paramref name="ph"/> tensor buffer, zero padding right and bottom.
    /// </summary>
    public static void ResizeBgraToBgrPlanes(ReadOnlySpan<byte> bgra, int width, int height, int rw, int rh, int pw, int ph, Span<float> planes)
    {
        planes[..(3 * pw * ph)].Clear();
        var plane = pw * ph;
        var sx = (float)width / rw;
        var sy = (float)height / rh;
        for (var y = 0; y < rh; y++)
        {
            var fy = ((y + 0.5f) * sy) - 0.5f;
            for (var x = 0; x < rw; x++)
            {
                var fx = ((x + 0.5f) * sx) - 0.5f;
                Sample(bgra, width, height, fx, fy, out var b, out var g, out var r);
                var o = (y * pw) + x;
                planes[o] = b;
                planes[plane + o] = g;
                planes[(2 * plane) + o] = r;
            }
        }
    }

    /// <summary>
    /// Warps a BGRA image into a <paramref name="size"/> × <paramref name="size"/> BGR crop through
    /// <paramref name="toCrop"/> (image → crop), sampling the source with the inverse transform; outside pixels are 0.
    /// Returns interleaved BGR bytes.
    /// </summary>
    public static byte[] WarpToBgr(ReadOnlySpan<byte> bgra, int width, int height, Similarity toCrop, int size)
    {
        var inverse = toCrop.Inverse();
        var output = new byte[size * size * 3];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var src = inverse.Apply(new PointF(x, y));
                Sample(bgra, width, height, src.X, src.Y, out var b, out var g, out var r);
                var o = ((y * size) + x) * 3;
                output[o] = (byte)Math.Clamp(MathF.Round(b), 0, 255);
                output[o + 1] = (byte)Math.Clamp(MathF.Round(g), 0, 255);
                output[o + 2] = (byte)Math.Clamp(MathF.Round(r), 0, 255);
            }
        }

        return output;
    }

    /// <summary>Grey levels (0.114 B + 0.587 G + 0.299 R) of an interleaved BGR crop.</summary>
    public static float[] Grey(ReadOnlySpan<byte> bgr)
    {
        var grey = new float[bgr.Length / 3];
        for (var i = 0; i < grey.Length; i++)
        {
            grey[i] = (0.114f * bgr[i * 3]) + (0.587f * bgr[(i * 3) + 1]) + (0.299f * bgr[(i * 3) + 2]);
        }

        return grey;
    }

    /// <summary>Variance of the 4-neighbour Laplacian (focus measure; low = blurred).</summary>
    public static double LaplacianVariance(ReadOnlySpan<float> grey, int size)
    {
        double sum = 0, sumSq = 0;
        var n = 0;
        for (var y = 1; y < size - 1; y++)
        {
            for (var x = 1; x < size - 1; x++)
            {
                var i = (y * size) + x;
                double l = grey[i - 1] + grey[i + 1] + grey[i - size] + grey[i + size] - (4 * grey[i]);
                sum += l;
                sumSq += l * l;
                n++;
            }
        }

        if (n == 0)
        {
            return 0;
        }

        var mean = sum / n;
        return (sumSq / n) - (mean * mean);
    }

    /// <summary>
    /// Crops the inclusive pixel rectangle (<paramref name="x0"/>, <paramref name="y0"/>)–(<paramref name="x1"/>,
    /// <paramref name="y1"/>) and resizes it bilinearly (half-pixel centres, like OpenCV INTER_LINEAR) into planar BGR
    /// floats 0–255 of <paramref name="outWidth"/> × <paramref name="outHeight"/>.
    /// </summary>
    public static void CropResizeToBgrPlanes(ReadOnlySpan<byte> bgra, int width, int height, int x0, int y0, int x1, int y1, int outWidth, int outHeight, Span<float> planes)
    {
        var plane = outWidth * outHeight;
        var sx = (float)(x1 - x0 + 1) / outWidth;
        var sy = (float)(y1 - y0 + 1) / outHeight;
        for (var y = 0; y < outHeight; y++)
        {
            var fy = y0 + ((y + 0.5f) * sy) - 0.5f;
            for (var x = 0; x < outWidth; x++)
            {
                var fx = x0 + ((x + 0.5f) * sx) - 0.5f;
                SampleClamped(bgra, width, height, Math.Clamp(fx, x0, x1), Math.Clamp(fy, y0, y1), out var b, out var g, out var r);
                var o = (y * outWidth) + x;
                planes[o] = b;
                planes[plane + o] = g;
                planes[(2 * plane) + o] = r;
            }
        }
    }

    private static void SampleClamped(ReadOnlySpan<byte> bgra, int width, int height, float x, float y, out float b, out float g, out float r)
    {
        var x0 = Math.Clamp((int)MathF.Floor(x), 0, width - 1);
        var y0 = Math.Clamp((int)MathF.Floor(y), 0, height - 1);
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var ax = Math.Clamp(x - x0, 0, 1);
        var ay = Math.Clamp(y - y0, 0, 1);
        b = g = r = 0;
        Span<(int X, int Y, float W)> taps = [(x0, y0, (1 - ax) * (1 - ay)), (x1, y0, ax * (1 - ay)), (x0, y1, (1 - ax) * ay), (x1, y1, ax * ay)];
        foreach (var (px, py, w) in taps)
        {
            var o = ((py * width) + px) * 4;
            b += bgra[o] * w;
            g += bgra[o + 1] * w;
            r += bgra[o + 2] * w;
        }
    }

    private static void Sample(ReadOnlySpan<byte> bgra, int width, int height, float x, float y, out float b, out float g, out float r)
    {
        if (x < -1 || y < -1 || x > width || y > height)
        {
            b = g = r = 0;
            return;
        }

        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var ax = x - x0;
        var ay = y - y0;
        b = g = r = 0;
        for (var dy = 0; dy <= 1; dy++)
        {
            for (var dx = 0; dx <= 1; dx++)
            {
                var px = x0 + dx;
                var py = y0 + dy;
                if (px < 0 || py < 0 || px >= width || py >= height)
                {
                    continue;
                }

                var w = (dx == 0 ? 1 - ax : ax) * (dy == 0 ? 1 - ay : ay);
                var o = ((py * width) + px) * 4;
                b += bgra[o] * w;
                g += bgra[o + 1] * w;
                r += bgra[o + 2] * w;
            }
        }
    }
}
