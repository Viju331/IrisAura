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
