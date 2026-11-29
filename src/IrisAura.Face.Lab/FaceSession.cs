using IrisAura.Face.Camera;
using IrisAura.Face.Core;
using IrisAura.Face.Vision;

namespace IrisAura.Face.Lab;

/// <summary>What the session does with each frame.</summary>
public enum SessionMode
{
    /// <summary>Preview only: no face processing (no consent, or diagnostics).</summary>
    PreviewOnly,

    /// <summary>Detect and show quality.</summary>
    Detect,

    /// <summary>Detect and compute an embedding for every good frame (enrolment / verification).</summary>
    Embed,
}

/// <summary>Presentation-attack research signals for the current face (Phase 7). Shown, never stored, never a decision.</summary>
public sealed record PadSignals(LivenessScore? Liveness, TextureSignal Texture, MotionSignal? Motion);

/// <summary>One processed frame for the UI. The pixels are a copy owned by the receiver; nothing is stored.</summary>
public sealed record SessionFrame(CameraFrame Frame, FrameAnalysis? Analysis, float[]? Embedding, PadSignals? Pad, double ProcessMs);

/// <summary>
/// Camera → detection → (embedding) loop for Face Lab, on its own thread, always on the newest frame (older frames are
/// dropped). Frames, crops and embeddings live only in memory; nothing is logged or written (BLUEPRINT §7.6).
/// </summary>
public sealed class FaceSession : IAsyncDisposable
{
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _stop = new();
    private CameraStream? _camera;
    private Thread? _worker;
    private CameraFrame? _latest;

    public event EventHandler<SessionFrame>? FrameProcessed;

    public volatile SessionMode Mode;

    public CameraAccess? Access => _camera?.Access;

    public QualityGates Gates { get; set; } = new();

    /// <summary>Whether the MiniFASNet models loaded (set once the worker starts); null before.</summary>
    public bool? LivenessAvailable { get; private set; }

    public async Task StartAsync()
    {
        _camera = await CameraStream.OpenAsync(maxFps: 15);
        _camera.FrameArrived += (_, frame) =>
        {
            Interlocked.Exchange(ref _latest, frame);
            _signal.Set();
        };
        _worker = new Thread(Run) { IsBackground = true, Name = "IrisAura Face Lab pipeline" };
        _worker.Start();
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _signal.Set();
        _worker?.Join(TimeSpan.FromSeconds(2));
        if (_camera is not null)
        {
            await _camera.DisposeAsync(); // releases the camera
        }

        _signal.Dispose();
        _stop.Dispose();
    }

    private void Run()
    {
        using var detector = new FaceDetector();
        using var embedder = new FaceEmbedder();
        using var liveness = new FaceLiveness();
        LivenessAvailable = liveness.IsAvailable;
        var motion = new MotionTracker();
        var watch = new System.Diagnostics.Stopwatch();
        while (!_stop.IsCancellationRequested)
        {
            _signal.WaitOne();
            var frame = Interlocked.Exchange(ref _latest, null);
            if (frame is null || _stop.IsCancellationRequested)
            {
                continue;
            }

            watch.Restart();
            FrameAnalysis? analysis = null;
            float[]? embedding = null;
            PadSignals? pad = null;
            var mode = Mode;
            if (mode != SessionMode.PreviewOnly)
            {
                var faces = detector.Detect(frame.Pixels, frame.Width, frame.Height);
                analysis = FaceAnalyzer.Analyze(faces, frame.Pixels, frame.Width, frame.Height, Gates);
                if (analysis.Face is { } observed)
                {
                    motion.Add(observed.Face.Landmarks);
                    pad = new PadSignals(
                        liveness.Score(frame.Pixels, frame.Width, frame.Height, observed.Face.Box),
                        MoireAnalyzer.Analyze(observed.AlignedBgr, FaceEmbedder.CropSize),
                        motion.Measure());
                }
                else
                {
                    motion.Clear();
                }

                if (mode == SessionMode.Embed && analysis.Face is { Quality.Passed: true } face)
                {
                    embedding = embedder.Embed(face.AlignedBgr);
                }
            }

            FrameProcessed?.Invoke(this, new SessionFrame(frame, analysis, embedding, pad, watch.Elapsed.TotalMilliseconds));
        }
    }
}

/// <summary>Guided enrolment (BLUEPRINT §7.6 step 3): five poses, each captured from a few consecutive good frames.</summary>
public sealed class EnrolmentGuide
{
    public static readonly string[] Steps =
    [
        "Look straight at the camera",
        "Turn your head slightly to your left",
        "Turn your head slightly to your right",
        "Tilt your head slightly up",
        "Tilt your head slightly down",
    ];

    public const int FramesPerStep = 3;

    private readonly List<float[]> _stepEmbeddings = [];

    public int Step { get; private set; }

    public FaceGallery Gallery { get; private set; } = new();

    public bool IsComplete => Step >= Steps.Length;

    public string Prompt => IsComplete ? "Enrolment complete" : Steps[Step];

    /// <summary>Feeds one good-quality embedding; returns a message when something needs the user's attention.</summary>
    public string? Add(float[] embedding)
    {
        if (IsComplete)
        {
            return null;
        }

        // Every capture must resemble the first (same person, not a swap mid-enrolment).
        if (Gallery.Anchors.Count > 0 && FaceMatcher.Score(Gallery, embedding) < FaceMatcher.ExperimentalThreshold)
        {
            _stepEmbeddings.Clear();
            return "This doesn't look like the earlier captures. Keep the same person in front of the camera.";
        }

        _stepEmbeddings.Add(embedding);
        if (_stepEmbeddings.Count < FramesPerStep)
        {
            return null;
        }

        // The step's template is the normalised mean of its frames (less noise than a single frame).
        var mean = new float[FaceEmbedder.Dimensions];
        foreach (var e in _stepEmbeddings)
        {
            for (var i = 0; i < mean.Length; i++)
            {
                mean[i] += e[i];
            }
        }

        Gallery = Gallery.WithAnchor(new FaceTemplate(FaceEmbedder.Normalize(mean), DateTimeOffset.UtcNow, FaceGallery.CurrentModel));
        _stepEmbeddings.Clear();
        Step++;
        return null;
    }
}
