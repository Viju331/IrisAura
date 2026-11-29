using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using IrisAura.Face.Core;
using IrisAura.Face.Vision;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace IrisAura.Tools;

/// <summary>
/// <c>face bench --dataset DIR [--out FILE]</c> (BLUEPRINT §7.3, §11.3, Phase 6 acceptance): scores every genuine pair
/// (same subject) and impostor pair (different subjects) of a <b>consented, access-controlled</b> dataset laid out as
/// <c>DIR\&lt;subject&gt;\*.jpg|png</c>, and reports score distributions and FMR/FNMR per threshold.
/// <list type="bullet">
/// <item>Images are read in memory only; no image, crop or embedding is written. Subjects appear as S01, S02, …</item>
/// <item>The report is about <i>this dataset, camera and conditions</i> only. It is not a product accuracy claim and must
///   not be quoted as FAR/FRR for IrisAura (CLAUDE.md).</item>
/// </list>
/// </summary>
internal static class FaceBench
{
    public static async Task<int> RunAsync(string dataset, string? output)
    {
        if (!Directory.Exists(dataset))
        {
            Console.Error.WriteLine("Dataset folder not found.");
            return 2;
        }

        using var detector = new FaceDetector();
        using var embedder = new FaceEmbedder();
        var subjects = Directory.GetDirectories(dataset).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        var embeddings = new List<(int Subject, float[] Embedding)>();
        int images = 0, noFace = 0, rejected = 0;
        for (var s = 0; s < subjects.Count; s++)
        {
            foreach (var file in Directory.EnumerateFiles(subjects[s]).Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            {
                images++;
                var (pixels, width, height) = await DecodeAsync(file);
                var analysis = FaceAnalyzer.Analyze(detector.Detect(pixels, width, height), pixels, width, height);
                if (analysis.Face is not { } face)
                {
                    if (analysis.Rejection == "No face")
                    {
                        noFace++;
                    }
                    else
                    {
                        rejected++;
                    }

                    continue;
                }

                embeddings.Add((s, embedder.Embed(face.AlignedBgr)));
            }
        }

        var genuine = new List<float>();
        var impostor = new List<float>();
        for (var i = 0; i < embeddings.Count; i++)
        {
            for (var j = i + 1; j < embeddings.Count; j++)
            {
                var score = FaceEmbedder.Cosine(embeddings[i].Embedding, embeddings[j].Embedding);
                (embeddings[i].Subject == embeddings[j].Subject ? genuine : impostor).Add(score);
            }
        }

        var thresholds = Enumerable.Range(0, 101).Select(t => t / 100f).ToList();
        var curve = thresholds.Select(t => new
        {
            threshold = t,
            fmr = impostor.Count == 0 ? (double?)null : Math.Round(impostor.Count(s => s >= t) / (double)impostor.Count, 6),
            fnmr = genuine.Count == 0 ? (double?)null : Math.Round(genuine.Count(s => s < t) / (double)genuine.Count, 6),
        }).ToList();
        var eer = curve.Where(c => c.fmr is not null && c.fnmr is not null).OrderBy(c => Math.Abs(c.fmr!.Value - c.fnmr!.Value)).FirstOrDefault();

        var report = new
        {
            tool = "IrisAura.Tools face bench",
            notice = "Dataset-specific measurement for experiments. Not a product accuracy claim; do not quote as FAR/FRR.",
            model = FaceGallery.CurrentModel,
            timestamp = DateTimeOffset.Now.ToString("O"),
            subjects = subjects.Count,
            images,
            imagesWithoutFace = noFace,
            imagesRejected = rejected,
            embedded = embeddings.Count,
            genuinePairs = genuine.Count,
            impostorPairs = impostor.Count,
            genuine = Summary(genuine),
            impostor = Summary(impostor),
            histogram = Enumerable.Range(-4, 25).Select(b => new
            {
                from = b / 20.0,
                genuine = genuine.Count(s => s >= b / 20.0 && s < (b + 1) / 20.0),
                impostor = impostor.Count(s => s >= b / 20.0 && s < (b + 1) / 20.0),
            }),
            atExperimentalThreshold = new
            {
                threshold = FaceMatcher.ExperimentalThreshold,
                fmr = impostor.Count == 0 ? (double?)null : impostor.Count(s => s >= FaceMatcher.ExperimentalThreshold) / (double)impostor.Count,
                fnmr = genuine.Count == 0 ? (double?)null : genuine.Count(s => s < FaceMatcher.ExperimentalThreshold) / (double)genuine.Count,
            },
            approximateEer = eer,
            curve,
        };

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        if (output is null)
        {
            Console.WriteLine(json);
        }
        else
        {
            await File.WriteAllTextAsync(output, json);
            Console.WriteLine($"Wrote {output} ({embeddings.Count} faces, {genuine.Count} genuine and {impostor.Count} impostor pairs)");
        }

        return 0;
    }

    private static object? Summary(List<float> scores) => scores.Count == 0 ? null : new
    {
        count = scores.Count,
        min = Math.Round(scores.Min(), 4),
        mean = Math.Round(scores.Average(), 4),
        max = Math.Round(scores.Max(), 4),
    };

    internal static async Task<(byte[] Pixels, int Width, int Height)> DecodeAsync(string path)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync((await File.ReadAllBytesAsync(path)).AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        return (pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    }
}
