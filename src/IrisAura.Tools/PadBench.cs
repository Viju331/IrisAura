using System.Text.Json;
using IrisAura.Face.Core;
using IrisAura.Face.Vision;

namespace IrisAura.Tools;

/// <summary>
/// <c>face pad-bench --dataset DIR [--threshold T] [--out FILE]</c> (BLUEPRINT §7.4, Phase 7): a reproducible
/// presentation-attack evaluation over a <b>consented, access-controlled</b> dataset laid out as
/// <c>DIR\&lt;camera&gt;\&lt;condition&gt;\&lt;class&gt;\&lt;item&gt;</c>, where class is <c>bona-fide</c> or
/// <c>attack-&lt;instrument&gt;</c> (print, replay-phone, replay-monitor, mask, virtual-camera, synthetic, …) and an
/// item is one image or a folder of consecutive frames (needed for the motion signal).
/// <list type="bullet">
/// <item>Signals are reported separately: <c>minifasnet</c> (when the models are installed), <c>texture</c>
///   (−moiré peak share) and <c>motion</c> (non-rigidity, frame folders only). Higher = more bona fide.</item>
/// <item>Items in which no usable face is found are counted as "not processed", per class, and left out of the rates.</item>
/// <item>Images are read in memory only; no image, crop or score per person is written. The report states that it is
///   a dataset-specific measurement, not a certification (ISO/IEC 30107-3 vocabulary only).</item>
/// </list>
/// </summary>
internal static class PadBench
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp"];

    public static async Task<int> RunAsync(string dataset, double? threshold, string? output)
    {
        if (!Directory.Exists(dataset))
        {
            Console.Error.WriteLine("Dataset folder not found.");
            return 2;
        }

        using var detector = new FaceDetector();
        using var liveness = new FaceLiveness();
        var samples = new Dictionary<string, List<PadSample>> { ["minifasnet"] = [], ["texture"] = [], ["motion"] = [] };
        var notProcessed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var items = 0;
        foreach (var cameraDir in Directory.GetDirectories(dataset).Order(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var conditionDir in Directory.GetDirectories(cameraDir).Order(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var classDir in Directory.GetDirectories(conditionDir).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var className = Path.GetFileName(classDir);
                    string? species;
                    if (className.Equals("bona-fide", StringComparison.OrdinalIgnoreCase))
                    {
                        species = null;
                    }
                    else if (className.StartsWith("attack-", StringComparison.OrdinalIgnoreCase) && className.Length > 7)
                    {
                        species = className[7..].ToLowerInvariant();
                    }
                    else
                    {
                        Console.Error.WriteLine($"Skipping folder '{className}': expected 'bona-fide' or 'attack-<instrument>'.");
                        continue;
                    }

                    var camera = Path.GetFileName(cameraDir);
                    var condition = Path.GetFileName(conditionDir);
                    var entries = Directory.GetFiles(classDir).Where(IsImage).Select(f => new[] { f })
                        .Concat(Directory.GetDirectories(classDir).Select(d => Directory.GetFiles(d).Where(IsImage).Order(StringComparer.OrdinalIgnoreCase).ToArray()))
                        .Where(frames => frames.Length > 0);
                    foreach (var frames in entries)
                    {
                        items++;
                        var result = await ScoreItemAsync(frames, detector, liveness);
                        if (result is null)
                        {
                            notProcessed[className] = notProcessed.GetValueOrDefault(className) + 1;
                            continue;
                        }

                        if (result.Value.Liveness is { } live)
                        {
                            samples["minifasnet"].Add(new PadSample(species, camera, condition, live));
                        }

                        samples["texture"].Add(new PadSample(species, camera, condition, result.Value.Texture));
                        if (result.Value.Motion is { } motion)
                        {
                            samples["motion"].Add(new PadSample(species, camera, condition, motion));
                        }
                    }
                }
            }
        }

        var report = new
        {
            tool = "IrisAura.Tools face pad-bench",
            notice = "Dataset-specific presentation-attack measurement for research (ISO/IEC 30107-3 vocabulary). Not a certification, not a product security claim.",
            timestamp = DateTimeOffset.Now.ToString("O"),
            models = new
            {
                detector = FaceModels.Detector,
                liveness = liveness.IsAvailable ? FaceLiveness.Models.Select(m => m.FileName).ToArray() : [],
                livenessUnavailable = liveness.Unavailable,
            },
            items,
            notProcessed,
            signals = samples.Where(s => s.Value.Count > 0).ToDictionary(s => s.Key, s =>
            {
                var t = threshold ?? DefaultThreshold(s.Key);
                return new
                {
                    threshold = t,
                    thresholdNote = threshold is null ? "default starting point, not calibrated" : "set on the command line",
                    groups = PadEvaluation.Report(s.Value, t),
                };
            }),
        };

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        if (output is null)
        {
            Console.WriteLine(json);
        }
        else
        {
            await File.WriteAllTextAsync(output, json);
            Console.WriteLine($"Wrote {output} ({items} items, {notProcessed.Values.Sum()} not processed)");
        }

        return 0;
    }

    /// <summary>Uncalibrated starting points, chosen only so that a first report has an operating point.</summary>
    private static double DefaultThreshold(string signal) => signal switch
    {
        "minifasnet" => 0.5,
        "texture" => -0.02,
        _ => 0.01,
    };

    private static bool IsImage(string path) => ImageExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static async Task<(double? Liveness, double Texture, double? Motion)?> ScoreItemAsync(string[] frames, FaceDetector detector, FaceLiveness liveness)
    {
        var tracker = new MotionTracker(window: Math.Max(3, frames.Length));
        var live = new List<double>();
        var texture = new List<double>();
        foreach (var file in frames)
        {
            var (pixels, width, height) = await FaceBench.DecodeAsync(file);
            var analysis = FaceAnalyzer.Analyze(detector.Detect(pixels, width, height), pixels, width, height);
            if (analysis.Face is not { } face)
            {
                continue;
            }

            tracker.Add(face.Face.Landmarks);
            texture.Add(-MoireAnalyzer.Analyze(face.AlignedBgr, FaceEmbedder.CropSize).PeakShare);
            if (liveness.Score(pixels, width, height, face.Face.Box) is { } score)
            {
                live.Add(score.BonaFide);
            }
        }

        if (texture.Count == 0)
        {
            return null;
        }

        return (live.Count == 0 ? null : live.Average(), texture.Average(), tracker.Measure()?.NonRigidity);
    }
}
