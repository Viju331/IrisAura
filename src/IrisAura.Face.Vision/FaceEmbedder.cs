using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace IrisAura.Face.Vision;

/// <summary>
/// Aligns a detected face to the 112 × 112 crop SFace was trained on (5-point similarity transform to the standard
/// template, as OpenCV's FaceRecognizerSF::alignCrop) and computes its 128-d, L2-normalised embedding (BLUEPRINT §7.3).
/// Embeddings are sensitive biometric data: never log them. Not thread-safe; use one per thread.
/// </summary>
public sealed class FaceEmbedder : IDisposable
{
    public const int CropSize = 112;
    public const int Dimensions = 128;

    /// <summary>Reference landmark positions in the 112 × 112 crop (YuNet landmark order).</summary>
    public static readonly PointF[] Template =
    [
        new(38.2946f, 51.6963f),
        new(73.5318f, 51.5014f),
        new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f),
        new(70.7299f, 92.2041f),
    ];

    private readonly InferenceSession _session;

    public FaceEmbedder() => _session = FaceModels.Open(FaceModels.Recognizer);

    /// <summary>The aligned 112 × 112 BGR crop (interleaved) of a face.</summary>
    public static byte[] Align(byte[] bgra, int width, int height, DetectedFace face) =>
        ImageOps.WarpToBgr(bgra, width, height, Similarity.Estimate(face.Landmarks, Template), CropSize);

    /// <summary>Embedding of an aligned BGR crop: fed as RGB float NCHW 0–255 (OpenCV swapRB), then L2-normalised.</summary>
    public float[] Embed(byte[] alignedBgr)
    {
        var input = new DenseTensor<float>([1, 3, CropSize, CropSize]);
        var span = input.Buffer.Span;
        const int plane = CropSize * CropSize;
        for (var i = 0; i < plane; i++)
        {
            span[i] = alignedBgr[(i * 3) + 2]; // R
            span[plane + i] = alignedBgr[(i * 3) + 1]; // G
            span[(2 * plane) + i] = alignedBgr[i * 3]; // B
        }

        using var results = _session.Run([NamedOnnxValue.CreateFromTensor("data", input)]);
        return Normalize(results.First().AsTensor<float>().ToArray());
    }

    public void Dispose() => _session.Dispose();

    public static float[] Normalize(float[] vector)
    {
        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        return norm < 1e-12f ? vector : vector.Select(v => v / norm).ToArray();
    }

    /// <summary>Cosine similarity of two L2-normalised embeddings (dot product).</summary>
    public static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = 0f;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }
}
