using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace IrisAura.Face.Vision;

/// <summary>One MiniFASNet model: file, crop scale around the face box and input size.</summary>
public sealed record LivenessModelSpec(string FileName, float Scale, int Size);

/// <summary>Per-model and averaged "bona fide" probability for one frame. A research signal, never a decision.</summary>
public sealed record LivenessScore(double BonaFide, IReadOnlyDictionary<string, double> PerModel);

/// <summary>
/// MiniFASNet presentation-attack scores (BLUEPRINT §7.4, Phase 7). <b>Research only</b>: candidate models with no
/// assumed universal threshold; scores must be calibrated per model version and evaluated on held-out attack instruments
/// (<c>IrisAura.Tools face pad-bench</c>) before anyone interprets them. The models are optional: when a file is
/// missing or fails its hash check the model is skipped and <see cref="IsAvailable"/> says so (fail closed: no score is
/// better than an unverified one).
/// </summary>
public sealed class FaceLiveness : IDisposable
{
    public static readonly IReadOnlyList<LivenessModelSpec> Models =
    [
        new(FaceModels.LivenessV2, 2.7f, 80),
        new(FaceModels.LivenessV1SE, 4.0f, 80),
    ];

    private readonly List<(LivenessModelSpec Spec, InferenceSession Session)> _sessions = [];

    public FaceLiveness()
    {
        var problems = new List<string>();
        foreach (var spec in Models)
        {
            try
            {
                _sessions.Add((spec, FaceModels.Open(spec.FileName, 1)));
            }
            catch (ModelIntegrityException ex)
            {
                problems.Add(ex.Message);
            }
            catch (OnnxRuntimeException ex)
            {
                problems.Add($"{spec.FileName}: {ex.GetType().Name}");
            }
        }

        Unavailable = problems;
    }

    /// <summary>True when at least one liveness model loaded.</summary>
    public bool IsAvailable => _sessions.Count > 0;

    /// <summary>Why models were skipped (missing file, hash mismatch).</summary>
    public IReadOnlyList<string> Unavailable { get; }

    /// <summary>Scores a face; null when no model is available.</summary>
    public LivenessScore? Score(byte[] bgra, int width, int height, BoxF box)
    {
        if (_sessions.Count == 0)
        {
            return null;
        }

        var perModel = new Dictionary<string, double>();
        foreach (var (spec, session) in _sessions)
        {
            var input = new DenseTensor<float>([1, 3, spec.Size, spec.Size]);
            var (x0, y0, x1, y1) = CropBox(width, height, box, spec.Scale);
            ImageOps.CropResizeToBgrPlanes(bgra, width, height, x0, y0, x1, y1, spec.Size, spec.Size, input.Buffer.Span);
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input)]);
            var prob = results.First().AsTensor<float>().ToArray();
            perModel[spec.FileName] = prob.Length > 1 ? prob[1] : 0; // classes: 0 and 2 = attack types, 1 = bona fide
        }

        return new LivenessScore(perModel.Values.Average(), perModel);
    }

    public void Dispose()
    {
        foreach (var (_, session) in _sessions)
        {
            session.Dispose();
        }
    }

    /// <summary>
    /// The crop the models were trained on (Silent-Face-Anti-Spoofing <c>CropImage._get_new_box</c>): the face box scaled
    /// by <paramref name="scale"/> (reduced so it fits the image) around its centre, shifted back inside the image.
    /// Returns inclusive pixel coordinates.
    /// </summary>
    public static (int X0, int Y0, int X1, int Y1) CropBox(int width, int height, BoxF box, float scale)
    {
        var bw = Math.Max(1f, box.Width);
        var bh = Math.Max(1f, box.Height);
        scale = Math.Min((height - 1) / bh, Math.Min((width - 1) / bw, scale));
        var newWidth = bw * scale;
        var newHeight = bh * scale;
        var cx = (bw / 2) + box.X;
        var cy = (bh / 2) + box.Y;
        var left = cx - (newWidth / 2);
        var top = cy - (newHeight / 2);
        var right = cx + (newWidth / 2);
        var bottom = cy + (newHeight / 2);
        if (left < 0)
        {
            right -= left;
            left = 0;
        }

        if (top < 0)
        {
            bottom -= top;
            top = 0;
        }

        if (right > width - 1)
        {
            left -= right - width + 1;
            right = width - 1;
        }

        if (bottom > height - 1)
        {
            top -= bottom - height + 1;
            bottom = height - 1;
        }

        return ((int)Math.Max(0, left), (int)Math.Max(0, top), (int)right, (int)bottom);
    }
}
