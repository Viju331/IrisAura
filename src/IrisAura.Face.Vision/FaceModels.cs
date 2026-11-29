using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;

namespace IrisAura.Face.Vision;

/// <summary>Raised when a model file is missing or does not match its recorded SHA-256 (THREAT_MODEL T-12).</summary>
public sealed class ModelIntegrityException(string message) : Exception(message);

/// <summary>
/// Loads the ONNX models shipped in <c>models\</c> next to the app, after checking each file against
/// <c>models\SHA256SUMS</c> (BLUEPRINT §13: a tampered or swapped model must not load). CPU execution only.
/// </summary>
public static class FaceModels
{
    public const string Detector = "face_detection_yunet_2026may.onnx";
    public const string Recognizer = "face_recognition_sface_2021dec.onnx";

    /// <summary>MiniFASNetV2, 80×80 crop at 2.7× the face box (Phase 7, research only; converted by
    /// <c>scripts/models/convert_minifasnet.py</c>). Optional: Face Lab runs without it.</summary>
    public const string LivenessV2 = "minifasnet_v2_2.7_80x80.onnx";

    /// <summary>MiniFASNetV1SE, 80×80 crop at 4.0× the face box (Phase 7, research only). Optional.</summary>
    public const string LivenessV1SE = "minifasnet_v1se_4.0_80x80.onnx";

    /// <summary>Folder holding the models and SHA256SUMS (default: <c>models</c> next to the app).</summary>
    public static string Folder { get; set; } = Path.Combine(AppContext.BaseDirectory, "models");

    /// <summary>Verifies a model's hash and opens an inference session.</summary>
    /// <exception cref="ModelIntegrityException">Missing file, missing hash entry or hash mismatch.</exception>
    public static InferenceSession Open(string fileName, int threads = 2)
    {
        var path = Verify(fileName);
        var options = new SessionOptions
        {
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, // SFace's old exporter lists weights as inputs (harmless warnings)
        };
        return new InferenceSession(path, options);
    }

    /// <summary>Returns the model path when its SHA-256 matches <c>SHA256SUMS</c>.</summary>
    public static string Verify(string fileName)
    {
        var path = Path.Combine(Folder, fileName);
        var sums = Path.Combine(Folder, "SHA256SUMS");
        if (!File.Exists(path) || !File.Exists(sums))
        {
            throw new ModelIntegrityException($"Model {fileName} or SHA256SUMS is missing.");
        }

        var expected = File.ReadAllLines(sums)
            .Select(l => l.Split(' ', 2, StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && p[1].TrimStart('*') == fileName)
            .Select(p => p[0])
            .FirstOrDefault() ?? throw new ModelIntegrityException($"Model {fileName} has no recorded hash.");

        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ModelIntegrityException($"Model {fileName} does not match its recorded SHA-256.");
    }

    /// <summary>Input and output names and shapes ("input: float[1,3,-1,-1]"), for diagnostics.</summary>
    public static IReadOnlyList<string> Describe(string fileName)
    {
        using var session = Open(fileName, 1);
        static string Shape(NodeMetadata m) => $"{m.ElementDataType}[{string.Join(',', m.Dimensions)}]{(m.SymbolicDimensions.Any(s => s.Length > 0) ? " (" + string.Join(',', m.SymbolicDimensions) + ")" : string.Empty)}";
        return session.InputMetadata.Select(kv => $"in  {kv.Key}: {Shape(kv.Value)}")
            .Concat(session.OutputMetadata.Select(kv => $"out {kv.Key}: {Shape(kv.Value)}"))
            .ToList();
    }
}
