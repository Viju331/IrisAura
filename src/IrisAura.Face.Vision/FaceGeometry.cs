namespace IrisAura.Face.Vision;

/// <summary>A 2-D point in image pixels.</summary>
public readonly record struct PointF(float X, float Y);

/// <summary>Axis-aligned box in image pixels.</summary>
public readonly record struct BoxF(float X, float Y, float Width, float Height)
{
    public float Area => Math.Max(0, Width) * Math.Max(0, Height);

    public float IoU(BoxF other)
    {
        var x1 = Math.Max(X, other.X);
        var y1 = Math.Max(Y, other.Y);
        var x2 = Math.Min(X + Width, other.X + other.Width);
        var y2 = Math.Min(Y + Height, other.Y + other.Height);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = Area + other.Area - inter;
        return union <= 0 ? 0 : inter / union;
    }
}

/// <summary>
/// A detected face: box, score and YuNet's 5 landmarks in its order (right eye, left eye, nose tip, right mouth corner,
/// left mouth corner — "right" as the person's right, which appears on the image's left).
/// </summary>
public sealed record DetectedFace(BoxF Box, float Score, IReadOnlyList<PointF> Landmarks);

/// <summary>2×3 affine transform [a, -b, tx; b, a, ty] (rotation + uniform scale + translation).</summary>
public readonly record struct Similarity(double A, double B, double Tx, double Ty)
{
    public double Scale => Math.Sqrt((A * A) + (B * B));

    public PointF Apply(PointF p) => new((float)((A * p.X) - (B * p.Y) + Tx), (float)((B * p.X) + (A * p.Y) + Ty));

    public Similarity Inverse()
    {
        var d = (A * A) + (B * B);
        var ia = A / d;
        var ib = -B / d;
        return new Similarity(ia, ib, -((ia * Tx) - (ib * Ty)), -((ib * Tx) + (ia * Ty)));
    }

    /// <summary>
    /// Least-squares similarity mapping <paramref name="source"/> onto <paramref name="target"/> (Umeyama without
    /// reflection; the transform OpenCV's FaceRecognizerSF uses to align faces).
    /// </summary>
    public static Similarity Estimate(IReadOnlyList<PointF> source, IReadOnlyList<PointF> target)
    {
        if (source.Count != target.Count || source.Count < 2)
        {
            throw new ArgumentException("Need at least two matching point pairs.");
        }

        double msx = 0, msy = 0, mtx = 0, mty = 0;
        for (var i = 0; i < source.Count; i++)
        {
            msx += source[i].X;
            msy += source[i].Y;
            mtx += target[i].X;
            mty += target[i].Y;
        }

        var n = source.Count;
        msx /= n;
        msy /= n;
        mtx /= n;
        mty /= n;

        double num1 = 0, num2 = 0, den = 0;
        for (var i = 0; i < n; i++)
        {
            var sx = source[i].X - msx;
            var sy = source[i].Y - msy;
            var tx = target[i].X - mtx;
            var ty = target[i].Y - mty;
            num1 += (sx * tx) + (sy * ty);
            num2 += (sx * ty) - (sy * tx);
            den += (sx * sx) + (sy * sy);
        }

        if (den < 1e-9)
        {
            throw new ArgumentException("Source points are degenerate.");
        }

        var a = num1 / den;
        var b = num2 / den;
        return new Similarity(a, b, mtx - ((a * msx) - (b * msy)), mty - ((b * msx) + (a * msy)));
    }
}
