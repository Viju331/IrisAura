using System.Numerics;

namespace IrisAura.Face.Vision;

/// <summary>Motion over a short window of landmark sets (BLUEPRINT §7.4 temporal checks). Research signals only.</summary>
/// <param name="Frames">Frames in the window.</param>
/// <param name="Jitter">RMS landmark movement between consecutive frames, in eye distances (0 = perfectly still).</param>
/// <param name="NonRigidity">
/// RMS residual after fitting a 2-D similarity from the first frame to each later frame, in eye distances. A flat
/// photo or screen moves (almost) as one plane, so the residual stays near the landmark noise; a real head turning
/// moves the nose against the eyes and mouth.
/// </param>
public sealed record MotionSignal(int Frames, double Jitter, double NonRigidity);

/// <summary>Keeps the last landmark sets of one face and measures <see cref="MotionSignal"/>.</summary>
public sealed class MotionTracker(int window = 15)
{
    private readonly Queue<PointF[]> _frames = new();

    public int Count => _frames.Count;

    public void Clear() => _frames.Clear();

    public void Add(IReadOnlyList<PointF> landmarks)
    {
        _frames.Enqueue([.. landmarks]);
        while (_frames.Count > window)
        {
            _frames.Dequeue();
        }
    }

    /// <summary>Null until at least three frames are in the window.</summary>
    public MotionSignal? Measure() => Measure([.. _frames]);

    public static MotionSignal? Measure(IReadOnlyList<IReadOnlyList<PointF>> frames)
    {
        if (frames.Count < 3)
        {
            return null;
        }

        var first = frames[0];
        var eye = Distance(first[0], first[1]);
        if (eye < 1e-3)
        {
            return null;
        }

        double jitter = 0, residual = 0;
        int jitterTerms = 0, residualTerms = 0;
        for (var f = 1; f < frames.Count; f++)
        {
            for (var i = 0; i < first.Count; i++)
            {
                var d = Distance(frames[f][i], frames[f - 1][i]) / eye;
                jitter += d * d;
                jitterTerms++;
            }

            var fit = Similarity.Estimate(first, frames[f]);
            for (var i = 0; i < first.Count; i++)
            {
                var d = Distance(fit.Apply(first[i]), frames[f][i]) / eye;
                residual += d * d;
                residualTerms++;
            }
        }

        return new MotionSignal(frames.Count, Math.Round(Math.Sqrt(jitter / jitterTerms), 5), Math.Round(Math.Sqrt(residual / residualTerms), 5));
    }

    private static double Distance(PointF a, PointF b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
}

/// <summary>Spectral texture of a face crop (BLUEPRINT §7.4 screen-replay check).</summary>
/// <param name="HighFrequencyRatio">Share of non-DC spectral energy in the upper half of the frequencies.</param>
/// <param name="PeakShare">Share of non-DC spectral energy in the single strongest high-frequency component; moiré
/// from a screen or a halftone print shows as isolated strong peaks, skin texture as broadband energy.</param>
public sealed record TextureSignal(double HighFrequencyRatio, double PeakShare);

/// <summary>2-D FFT of a grey face crop (no OpenCV). Research signal only; depends heavily on camera and lighting.</summary>
public static class MoireAnalyzer
{
    public const int Size = 128;

    /// <summary>Analyses an interleaved BGR square crop (Hann-windowed, zero-padded to 128 × 128; larger crops use their top-left 128 × 128).</summary>
    public static TextureSignal Analyze(ReadOnlySpan<byte> bgr, int size)
    {
        var grey = ImageOps.Grey(bgr);
        var data = new Complex[Size * Size];
        double mean = 0;
        for (var i = 0; i < grey.Length; i++)
        {
            mean += grey[i];
        }

        mean /= grey.Length;
        // Hann window at the crop's own size, zero-padded to 128 (resampling would add its own periodic pattern).
        var n = Math.Min(size, Size);
        for (var y = 0; y < n; y++)
        {
            var wy = 0.5 - (0.5 * Math.Cos(2 * Math.PI * y / (n - 1)));
            for (var x = 0; x < n; x++)
            {
                var wx = 0.5 - (0.5 * Math.Cos(2 * Math.PI * x / (n - 1)));
                data[(y * Size) + x] = new Complex((grey[(y * size) + x] - mean) * wx * wy, 0);
            }
        }

        Fft2D(data, Size);
        double total = 0, high = 0, peak = 0;
        for (var v = 0; v < Size; v++)
        {
            var fv = v <= Size / 2 ? v : v - Size;
            for (var u = 0; u < Size; u++)
            {
                var fu = u <= Size / 2 ? u : u - Size;
                if (fu == 0 && fv == 0)
                {
                    continue;
                }

                var energy = data[(v * Size) + u].Magnitude;
                energy *= energy;
                total += energy;
                var radius = Math.Sqrt((fu * fu) + (fv * fv)) / (Size / 2.0);
                if (radius >= 0.5 && radius <= 1.0)
                {
                    high += energy;
                    peak = Math.Max(peak, energy);
                }
            }
        }

        return total <= 0 ? new TextureSignal(0, 0) : new TextureSignal(Math.Round(high / total, 5), Math.Round(peak / total, 5));
    }

    internal static void Fft2D(Complex[] data, int n)
    {
        var line = new Complex[n];
        for (var y = 0; y < n; y++)
        {
            Array.Copy(data, y * n, line, 0, n);
            Fft(line);
            Array.Copy(line, 0, data, y * n, n);
        }

        for (var x = 0; x < n; x++)
        {
            for (var y = 0; y < n; y++)
            {
                line[y] = data[(y * n) + x];
            }

            Fft(line);
            for (var y = 0; y < n; y++)
            {
                data[(y * n) + x] = line[y];
            }
        }
    }

    /// <summary>In-place iterative radix-2 FFT (length must be a power of two).</summary>
    internal static void Fft(Complex[] a)
    {
        var n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (a[i], a[j]) = (a[j], a[i]);
            }
        }

        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            var wlen = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var k = 0; k < len / 2; k++)
                {
                    var u = a[i + k];
                    var v = a[i + k + (len / 2)] * w;
                    a[i + k] = u + v;
                    a[i + k + (len / 2)] = u - v;
                    w *= wlen;
                }
            }
        }
    }
}
