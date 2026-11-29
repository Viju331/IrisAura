namespace IrisAura.Face.Vision;

/// <summary>Quality gates (BLUEPRINT §7.2). Thresholds are starting points for experiments, not calibrated values.</summary>
public sealed record QualityGates
{
    public float MinFaceWidth { get; init; } = 112;

    public double MaxYawDegrees { get; init; } = 25;

    public double MaxPitchDegrees { get; init; } = 25;

    public double MinSharpness { get; init; } = 40;

    public double MinBrightness { get; init; } = 60;

    public double MaxBrightness { get; init; } = 200;

    /// <summary>A second face at least this fraction of the largest face's area rejects the frame (shoulder-surfers).</summary>
    public double SecondFaceAreaRatio { get; init; } = 0.6;
}

/// <summary>Measured quality of one face; <see cref="Problems"/> lists failed gates in plain words.</summary>
public sealed record FaceQuality(
    float FaceWidth,
    double YawDegrees,
    double PitchDegrees,
    double RollDegrees,
    double Sharpness,
    double Brightness,
    IReadOnlyList<string> Problems)
{
    public bool Passed => Problems.Count == 0;
}

/// <summary>The chosen face of a frame, its quality and its aligned crop.</summary>
public sealed record FaceObservation(DetectedFace Face, FaceQuality Quality, byte[] AlignedBgr, int FacesInFrame);

/// <summary>Result for one frame: a face to use, or why there is none.</summary>
public sealed record FrameAnalysis(FaceObservation? Face, string? Rejection);

/// <summary>
/// Chooses the face to use in a frame (BLUEPRINT §7.2): the largest face; the frame is rejected when two faces are of
/// similar size; then size, pose, sharpness and exposure gates on the aligned crop. Pose comes from the 5 landmarks
/// (heuristic, documented in ADR 0012).
/// </summary>
public static class FaceAnalyzer
{
    public static FrameAnalysis Analyze(IReadOnlyList<DetectedFace> faces, byte[] bgra, int width, int height, QualityGates? gates = null)
    {
        gates ??= new QualityGates();
        if (faces.Count == 0)
        {
            return new FrameAnalysis(null, "No face");
        }

        var ordered = faces.OrderByDescending(f => f.Box.Area).ToList();
        if (ordered.Count > 1 && ordered[1].Box.Area >= gates.SecondFaceAreaRatio * ordered[0].Box.Area)
        {
            return new FrameAnalysis(null, "More than one face");
        }

        var face = ordered[0];
        var aligned = FaceEmbedder.Align(bgra, width, height, face);
        return new FrameAnalysis(new FaceObservation(face, Measure(face, aligned, gates), aligned, faces.Count), null);
    }

    public static FaceQuality Measure(DetectedFace face, byte[] alignedBgr, QualityGates gates)
    {
        var (yaw, pitch, roll) = Pose(face.Landmarks);
        var grey = ImageOps.Grey(alignedBgr);
        var sharpness = ImageOps.LaplacianVariance(grey, FaceEmbedder.CropSize);
        var brightness = grey.Average();

        var problems = new List<string>();
        if (face.Box.Width < gates.MinFaceWidth)
        {
            problems.Add("Move closer");
        }

        if (Math.Abs(yaw) > gates.MaxYawDegrees)
        {
            problems.Add("Turn your head towards the camera");
        }

        if (Math.Abs(pitch) > gates.MaxPitchDegrees)
        {
            problems.Add("Level your head");
        }

        if (sharpness < gates.MinSharpness)
        {
            problems.Add("Hold still (blurred)");
        }

        if (brightness < gates.MinBrightness)
        {
            problems.Add("More light on your face");
        }
        else if (brightness > gates.MaxBrightness)
        {
            problems.Add("Less light (overexposed)");
        }

        return new FaceQuality(face.Box.Width, Math.Round(yaw, 1), Math.Round(pitch, 1), Math.Round(roll, 1), Math.Round(sharpness, 1), Math.Round(brightness, 1), problems);
    }

    /// <summary>
    /// Approximate yaw / pitch / roll in degrees from YuNet's 5 landmarks: roll from the eye line; yaw from the nose's
    /// sideways offset from the eye midpoint (relative to the eye distance); pitch from where the nose sits between the
    /// eye line and the mouth line (≈ 0.5 when level). Good enough for "face the camera" gates, not a pose estimator.
    /// </summary>
    public static (double Yaw, double Pitch, double Roll) Pose(IReadOnlyList<PointF> l)
    {
        var eyeMid = new PointF((l[0].X + l[1].X) / 2, (l[0].Y + l[1].Y) / 2);
        var mouthMid = new PointF((l[3].X + l[4].X) / 2, (l[3].Y + l[4].Y) / 2);
        var dx = l[1].X - l[0].X;
        var dy = l[1].Y - l[0].Y;
        var eyeDistance = Math.Sqrt((dx * dx) + (dy * dy));
        var roll = Math.Atan2(dy, dx) * 180 / Math.PI;
        if (eyeDistance < 1e-3)
        {
            return (0, 0, roll);
        }

        // Project the nose offset onto the eye axis (removes roll).
        var ux = dx / eyeDistance;
        var uy = dy / eyeDistance;
        var nx = l[2].X - eyeMid.X;
        var ny = l[2].Y - eyeMid.Y;
        var along = ((nx * ux) + (ny * uy)) / eyeDistance;
        var yaw = Math.Asin(Math.Clamp(2 * along, -1, 1)) * 180 / Math.PI;

        var faceHeight = ((mouthMid.X - eyeMid.X) * -uy) + ((mouthMid.Y - eyeMid.Y) * ux);
        var noseDown = (nx * -uy) + (ny * ux);
        var ratio = faceHeight < 1e-3 ? 0.5 : noseDown / faceHeight;
        var pitch = (ratio - 0.5) * 120;
        return (yaw, pitch, roll);
    }
}
