namespace IrisAura.Face.Core;

/// <summary>One stored template: an L2-normalised embedding plus non-identifying capture metadata.</summary>
/// <param name="Embedding">128 floats (sensitive biometric data: never log).</param>
/// <param name="CreatedAt">When it was enrolled.</param>
/// <param name="Model">Model and preprocessing version that produced it (embeddings from other versions do not compare).</param>
public sealed record FaceTemplate(float[] Embedding, DateTimeOffset CreatedAt, string Model);

/// <summary>
/// A user's gallery (BLUEPRINT §7.3): up to <see cref="MaxAnchors"/> enrolment anchors, an optional alternate-appearance
/// set, and a reserved field for adaptive templates, which stay disabled (§7.7) and must be empty in this version.
/// </summary>
public sealed record FaceGallery
{
    public const int MaxAnchors = 5;
    public const int MaxAlternates = 5;
    public const int FormatVersion = 1;
    public const string CurrentModel = "sface_2021dec+yunet_2026may/align5pt-112/v1";

    public int Version { get; init; } = FormatVersion;

    public string Model { get; init; } = CurrentModel;

    public IReadOnlyList<FaceTemplate> Anchors { get; init; } = [];

    public IReadOnlyList<FaceTemplate> AlternateAppearance { get; init; } = [];

    /// <summary>Reserved for adaptive templates after an independent review (§7.7). Always empty in v1.</summary>
    public IReadOnlyList<FaceTemplate> Adaptive { get; init; } = [];

    public bool IsEnrolled => Anchors.Count > 0;

    public FaceGallery WithAnchor(FaceTemplate template) => Anchors.Count >= MaxAnchors
        ? throw new InvalidOperationException($"At most {MaxAnchors} enrolment templates.")
        : this with { Anchors = [.. Anchors, template] };

    /// <summary>Checks invariants after loading (unknown version, foreign model, adaptive templates present → invalid).</summary>
    public string? Validate() =>
        Version != FormatVersion ? $"Unsupported gallery version {Version}."
        : Model != CurrentModel ? "The gallery was made with a different model; enrol again."
        : Anchors.Count > MaxAnchors || AlternateAppearance.Count > MaxAlternates ? "Too many templates."
        : Adaptive.Count > 0 ? "Adaptive templates are disabled in this version."
        : Anchors.Concat(AlternateAppearance).Any(t => t.Embedding.Length != 128) ? "Malformed template."
        : null;
}

/// <summary>
/// Matching policy (BLUEPRINT §7.3): the score of a frame is the best cosine similarity against all anchors and
/// alternates; a decision needs <see cref="Required"/> of the last <see cref="Window"/> frames at or above
/// <see cref="Threshold"/>. The default threshold (0.363) is OpenCV's published SFace sample value — an experiment
/// starting point only, not a calibrated or claimed operating point.
/// </summary>
public sealed class FaceMatcher(float threshold = FaceMatcher.ExperimentalThreshold, int required = 3, int window = 5)
{
    public const float ExperimentalThreshold = 0.363f;

    private readonly Queue<float> _recent = new();

    public float Threshold => threshold;

    public int Required => required;

    public int Window => window;

    public static float Score(FaceGallery gallery, ReadOnlySpan<float> probe)
    {
        var best = float.MinValue;
        foreach (var t in gallery.Anchors.Concat(gallery.AlternateAppearance))
        {
            var s = 0f;
            for (var i = 0; i < Math.Min(probe.Length, t.Embedding.Length); i++)
            {
                s += probe[i] * t.Embedding[i];
            }

            best = Math.Max(best, s);
        }

        return best;
    }

    /// <summary>Adds a frame score; returns true once k of the last n frames passed.</summary>
    public bool Add(float score)
    {
        _recent.Enqueue(score);
        while (_recent.Count > window)
        {
            _recent.Dequeue();
        }

        return _recent.Count(s => s >= threshold) >= required;
    }

    public void Reset() => _recent.Clear();

    public int Passing => _recent.Count(s => s >= threshold);
}
