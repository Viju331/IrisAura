using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace IrisAura.Face.Vision;

/// <summary>
/// YuNet face detector (BLUEPRINT §7.2) on ONNX Runtime: the frame is scaled to fit 320 × 240 (aspect kept), padded to
/// multiples of 32, fed as BGR float NCHW (0–255), decoded per stride (8, 16, 32) exactly as OpenCV's FaceDetectorYN
/// does, filtered at <see cref="ScoreThreshold"/> and NMS <see cref="NmsThreshold"/>. Boxes and landmarks are returned
/// in the original frame's pixels. Not thread-safe; use one per thread.
/// </summary>
public sealed class FaceDetector : IDisposable
{
    public const int InputWidth = 320;
    public const int InputHeight = 240;
    private static readonly int[] Strides = [8, 16, 32];

    private readonly InferenceSession _session;

    public FaceDetector() => _session = FaceModels.Open(FaceModels.Detector);

    public float ScoreThreshold { get; init; } = 0.8f;

    public float NmsThreshold { get; init; } = 0.3f;

    public int TopK { get; init; } = 20;

    /// <summary>Faces in a BGRA frame, best score first.</summary>
    public IReadOnlyList<DetectedFace> Detect(byte[] bgra, int width, int height)
    {
        var scale = Math.Min((float)InputWidth / width, (float)InputHeight / height);
        var rw = Math.Max(1, (int)Math.Round(width * scale));
        var rh = Math.Max(1, (int)Math.Round(height * scale));
        var pw = ((rw + 31) / 32) * 32;
        var ph = ((rh + 31) / 32) * 32;

        var input = new DenseTensor<float>([1, 3, ph, pw]);
        ImageOps.ResizeBgraToBgrPlanes(bgra, width, height, rw, rh, pw, ph, input.Buffer.Span);

        using var results = _session.Run([NamedOnnxValue.CreateFromTensor("input", input)]);
        var outputs = results.ToDictionary(r => r.Name, r => r.AsTensor<float>().ToArray());
        var faces = Decode(outputs, pw, ph, ScoreThreshold);
        return Nms(faces, NmsThreshold, TopK)
            .Select(f => Rescale(f, 1 / scale))
            .ToList();
    }

    public void Dispose() => _session.Dispose();

    /// <summary>YuNet output decoding (OpenCV FaceDetectorYN::postProcess), in padded-input pixels.</summary>
    internal static List<DetectedFace> Decode(IReadOnlyDictionary<string, float[]> outputs, int paddedWidth, int paddedHeight, float threshold)
    {
        var faces = new List<DetectedFace>();
        foreach (var stride in Strides)
        {
            var cols = paddedWidth / stride;
            var rows = paddedHeight / stride;
            var cls = outputs[$"cls_{stride}"];
            var obj = outputs[$"obj_{stride}"];
            var bbox = outputs[$"bbox_{stride}"];
            var kps = outputs[$"kps_{stride}"];
            var count = Math.Min(rows * cols, cls.Length);
            for (var i = 0; i < count; i++)
            {
                var score = MathF.Sqrt(Math.Clamp(cls[i], 0f, 1f) * Math.Clamp(obj[i], 0f, 1f));
                if (score < threshold)
                {
                    continue;
                }

                var r = i / cols;
                var c = i % cols;
                var cx = (c + bbox[(i * 4) + 0]) * stride;
                var cy = (r + bbox[(i * 4) + 1]) * stride;
                var w = MathF.Exp(bbox[(i * 4) + 2]) * stride;
                var h = MathF.Exp(bbox[(i * 4) + 3]) * stride;
                var landmarks = new PointF[5];
                for (var k = 0; k < 5; k++)
                {
                    landmarks[k] = new PointF((kps[(i * 10) + (2 * k)] + c) * stride, (kps[(i * 10) + (2 * k) + 1] + r) * stride);
                }

                faces.Add(new DetectedFace(new BoxF(cx - (w / 2), cy - (h / 2), w, h), score, landmarks));
            }
        }

        return faces;
    }

    internal static List<DetectedFace> Nms(List<DetectedFace> faces, float iouThreshold, int topK)
    {
        var kept = new List<DetectedFace>();
        foreach (var face in faces.OrderByDescending(f => f.Score))
        {
            if (kept.All(k => k.Box.IoU(face.Box) <= iouThreshold))
            {
                kept.Add(face);
                if (kept.Count >= topK)
                {
                    break;
                }
            }
        }

        return kept;
    }

    private static DetectedFace Rescale(DetectedFace f, float s) => new(
        new BoxF(f.Box.X * s, f.Box.Y * s, f.Box.Width * s, f.Box.Height * s),
        f.Score,
        f.Landmarks.Select(p => new PointF(p.X * s, p.Y * s)).ToList());
}
