using System.Diagnostics;
using IrisAura.Face.Camera;
using IrisAura.Face.Core;
using IrisAura.Face.Vision;

namespace IrisAura.Face.SignIn;

/// <summary>Result of one face check (no score is kept or logged with a person, CLAUDE.md).</summary>
public enum CheckOutcome
{
    Match,
    NoMatch,
    NoFace,
    Camera,
}

/// <summary>
/// Camera + face pipeline for sign-in (ADR 0019), reusing Face Lab's models: YuNet detection, quality gates, SFace
/// embeddings. A match needs <see cref="Required"/> of the last <see cref="Window"/> good frames above
/// <see cref="Threshold"/> — stricter than Face Lab's 0.363 demo threshold. Uncalibrated (KI-055); an RGB camera can be
/// fooled by a photo (owner accepted, ADR 0019).
/// Sign-in looks at every good face in a frame (up to <see cref="MaxFacesPerFrame"/>) and counts the frame when any of
/// them is the enrolled face, so someone sitting beside the owner does not block the unlock (owner request 2026-12-01).
/// Enrolment still needs exactly one face, so nobody else can end up in the owner's templates.
/// </summary>
public static class FaceCheck
{
    public const float Threshold = 0.42f;
    public const int Required = 3;
    public const int Window = 5;

    /// <summary>Sign-in: the largest faces of a frame that are checked (keeps each frame fast).</summary>
    public const int MaxFacesPerFrame = 3;

    /// <summary>Enrolment: anchors made from this many good frames each.</summary>
    public const int FramesPerAnchor = 5;

    private static readonly QualityGates Gates = new() { MinBrightness = 45, MinFaceWidth = 96 };

    /// <summary>Looks for the enrolled face for up to <paramref name="timeout"/>.</summary>
    public static async Task<CheckOutcome> VerifyAsync(FaceGallery gallery, TimeSpan timeout, CancellationToken ct)
    {
        var matcher = new FaceMatcher(Threshold, Required, Window);
        var sawFace = false;
        var result = await RunAsync(timeout, ct, embeddings =>
        {
            sawFace = true;
            return matcher.Add(BestScore(gallery, embeddings));
        }, anyFace: true).ConfigureAwait(false);
        return result switch
        {
            null => CheckOutcome.Camera,
            true => CheckOutcome.Match,
            _ => sawFace ? CheckOutcome.NoMatch : CheckOutcome.NoFace,
        };
    }

    /// <summary>
    /// Enrolment: collects <see cref="FaceGallery.MaxAnchors"/> × <see cref="FramesPerAnchor"/> good frames and averages
    /// each group into one anchor. All anchors must look like the same face (a second person stepping in is refused).
    /// </summary>
    public static async Task<(FaceGallery? Gallery, string Message)> EnrolAsync(Action<int, int> progress, TimeSpan timeout, CancellationToken ct)
    {
        var needed = FaceGallery.MaxAnchors * FramesPerAnchor;
        var collected = new List<float[]>();
        var ok = await RunAsync(timeout, ct, embeddings =>
        {
            collected.Add(embeddings[0]);
            progress(collected.Count, needed);
            return collected.Count >= needed;
        }, minInterval: TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        if (ok is null)
        {
            return (null, "The camera could not be opened.");
        }

        if (collected.Count < needed)
        {
            return (null, $"Only {collected.Count} of {needed} good views in time: sit in good light, face the camera, and try again.");
        }

        var gallery = new FaceGallery();
        for (var i = 0; i < FaceGallery.MaxAnchors; i++)
        {
            var mean = new float[FaceEmbedder.Dimensions];
            foreach (var e in collected.Skip(i * FramesPerAnchor).Take(FramesPerAnchor))
            {
                for (var d = 0; d < mean.Length; d++)
                {
                    mean[d] += e[d];
                }
            }

            gallery = gallery.WithAnchor(new FaceTemplate(FaceEmbedder.Normalize(mean), DateTimeOffset.UtcNow, FaceGallery.CurrentModel));
        }

        var anchors = gallery.Anchors;
        for (var a = 0; a < anchors.Count; a++)
        {
            for (var b = a + 1; b < anchors.Count; b++)
            {
                if (FaceEmbedder.Cosine(anchors[a].Embedding, anchors[b].Embedding) < 0.5f)
                {
                    return (null, "The views do not look like one person (someone else in view?). Try again alone in front of the camera.");
                }
            }
        }

        return (gallery, "Enrolled.");
    }

    /// <summary>The best gallery score among the faces of one frame (any face may be the owner's).</summary>
    internal static float BestScore(FaceGallery gallery, IReadOnlyList<float[]> embeddings)
    {
        var best = float.MinValue;
        foreach (var embedding in embeddings)
        {
            best = Math.Max(best, FaceMatcher.Score(gallery, embedding));
        }

        return best;
    }

    /// <summary>
    /// Whether a frame must wait for the minimum gap since the last used one. No frame used yet → never too soon.
    /// (Owner report 2026-12-01: starting from TimeSpan.MinValue made "elapsed − last" overflow on the first frame.)
    /// </summary>
    internal static bool TooSoon(TimeSpan elapsed, TimeSpan? lastUsed, TimeSpan? minInterval) =>
        minInterval is { } gap && lastUsed is { } used && elapsed - used < gap;

    /// <summary>
    /// Opens the camera and feeds the embeddings of each good frame to <paramref name="onEmbeddings"/> until it returns true
    /// or the time is up. With <paramref name="anyFace"/> every good face of a frame is embedded (sign-in); otherwise a
    /// frame counts only with exactly one face (enrolment). Returns true/false, or <see langword="null"/> when the camera
    /// could not be opened.
    /// </summary>
    private static async Task<bool?> RunAsync(TimeSpan timeout, CancellationToken ct, Func<IReadOnlyList<float[]>, bool> onEmbeddings, TimeSpan? minInterval = null, bool anyFace = false)
    {
        CameraStream camera;
        try
        {
            camera = await CameraStream.OpenAsync(maxFps: 15, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        await using (camera.ConfigureAwait(false))
        {
            CameraFrame? latest = null;
            camera.FrameArrived += (_, frame) => Volatile.Write(ref latest, frame);
            using var detector = new FaceDetector();
            using var embedder = new FaceEmbedder();
            var clock = Stopwatch.StartNew();
            CameraFrame? last = null;
            TimeSpan? lastUsed = null;
            var skipUntil = TimeSpan.FromMilliseconds(300); // auto-exposure settles over the first frames (Phase 0B)
            while (clock.Elapsed < timeout && !ct.IsCancellationRequested)
            {
                var frame = Volatile.Read(ref latest);
                if (frame is null || ReferenceEquals(frame, last) || clock.Elapsed < skipUntil
                    || TooSoon(clock.Elapsed, lastUsed, minInterval))
                {
                    await Task.Delay(15, ct).ConfigureAwait(false);
                    continue;
                }

                last = frame;
                var faces = detector.Detect(frame.Pixels, frame.Width, frame.Height);
                var embeddings = new List<float[]>();
                if (anyFace)
                {
                    foreach (var detected in faces.OrderByDescending(f => f.Box.Area).Take(MaxFacesPerFrame))
                    {
                        var aligned = FaceEmbedder.Align(frame.Pixels, frame.Width, frame.Height, detected);
                        if (FaceAnalyzer.Measure(detected, aligned, Gates).Passed)
                        {
                            embeddings.Add(embedder.Embed(aligned));
                        }
                    }
                }
                else if (FaceAnalyzer.Analyze(faces, frame.Pixels, frame.Width, frame.Height, Gates).Face is { } face
                    && face.Quality.Passed && face.FacesInFrame == 1)
                {
                    embeddings.Add(embedder.Embed(face.AlignedBgr));
                }

                if (embeddings.Count > 0)
                {
                    lastUsed = clock.Elapsed;
                    if (onEmbeddings(embeddings))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
