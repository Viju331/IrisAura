using System.Security.Cryptography;
using FluentAssertions;
using IrisAura.Face.Core;
using IrisAura.Face.Security;
using IrisAura.Face.Vision;

namespace IrisAura.Face.Tests;

/// <summary>Face Lab pipeline (BLUEPRINT §7.2–§7.6, §13; Phase 6): geometry, decoding, quality, models, matching, vault.</summary>
[Collection(FaceModelsCollection.Name)] // tests change the static FaceModels.Folder
public sealed class FacePipelineTests
{
    // ---------------------------------------------------------------- alignment geometry

    [Fact]
    public void Similarity_estimate_recovers_a_known_transform_and_inverts()
    {
        var truth = new Similarity(1.3 * Math.Cos(0.2), 1.3 * Math.Sin(0.2), 12.5, -7.25);
        var source = FaceEmbedder.Template;
        var target = source.Select(truth.Apply).ToList();

        var estimated = Similarity.Estimate(source, target);

        estimated.A.Should().BeApproximately(truth.A, 1e-4);
        estimated.B.Should().BeApproximately(truth.B, 1e-4);
        estimated.Tx.Should().BeApproximately(truth.Tx, 1e-3);
        estimated.Ty.Should().BeApproximately(truth.Ty, 1e-3);
        var back = estimated.Inverse().Apply(estimated.Apply(new PointF(10, 20)));
        back.X.Should().BeApproximately(10, 1e-3f);
        back.Y.Should().BeApproximately(20, 1e-3f);
    }

    [Fact]
    public void Aligning_a_face_already_at_the_template_keeps_the_pixels()
    {
        const int size = 112;
        var bgra = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            bgra[i * 4] = (byte)(i % 251); // B
            bgra[(i * 4) + 1] = 100; // G
            bgra[(i * 4) + 2] = 200; // R
            bgra[(i * 4) + 3] = 255;
        }

        var face = new DetectedFace(new BoxF(0, 0, size, size), 0.99f, FaceEmbedder.Template);
        var crop = FaceEmbedder.Align(bgra, size, size, face);

        crop.Length.Should().Be(size * size * 3);
        crop[(50 * size * 3) + (60 * 3)].Should().Be(bgra[((50 * size) + 60) * 4]);
        crop[(50 * size * 3) + (60 * 3) + 2].Should().Be(200);
    }

    // ---------------------------------------------------------------- YuNet decoding and NMS

    private static Dictionary<string, float[]> EmptyOutputs(int pw, int ph)
    {
        var outputs = new Dictionary<string, float[]>();
        foreach (var s in new[] { 8, 16, 32 })
        {
            var n = (pw / s) * (ph / s);
            outputs[$"cls_{s}"] = new float[n];
            outputs[$"obj_{s}"] = new float[n];
            outputs[$"bbox_{s}"] = new float[n * 4];
            outputs[$"kps_{s}"] = new float[n * 10];
        }

        return outputs;
    }

    [Fact]
    public void YuNet_outputs_decode_like_OpenCV()
    {
        var outputs = EmptyOutputs(320, 256);
        const int cols = 320 / 8;
        var i = (10 * cols) + 20; // row 10, column 20 at stride 8
        outputs["cls_8"][i] = 0.81f;
        outputs["obj_8"][i] = 1.0f;
        outputs["bbox_8"][(i * 4) + 0] = 0.5f;
        outputs["bbox_8"][(i * 4) + 1] = 0.5f;
        outputs["bbox_8"][(i * 4) + 2] = MathF.Log(4);
        outputs["bbox_8"][(i * 4) + 3] = MathF.Log(5);
        outputs["kps_8"][(i * 10) + 0] = -1f; // first landmark x offset
        outputs["kps_8"][(i * 10) + 1] = 2f;

        var faces = FaceDetector.Decode(outputs, 320, 256, 0.8f);

        faces.Should().ContainSingle();
        var f = faces[0];
        f.Score.Should().BeApproximately(0.9f, 1e-4f); // sqrt(0.81 × 1)
        f.Box.X.Should().BeApproximately(164 - 16, 1e-3f);
        f.Box.Y.Should().BeApproximately(84 - 20, 1e-3f);
        f.Box.Width.Should().BeApproximately(32, 1e-3f);
        f.Box.Height.Should().BeApproximately(40, 1e-3f);
        f.Landmarks[0].Should().Be(new PointF(19 * 8, 12 * 8));

        FaceDetector.Decode(outputs, 320, 256, 0.95f).Should().BeEmpty("below the score threshold");
    }

    [Fact]
    public void Nms_keeps_the_best_of_overlapping_boxes()
    {
        var l = FaceEmbedder.Template;
        var faces = new List<DetectedFace>
        {
            new(new BoxF(0, 0, 100, 100), 0.9f, l),
            new(new BoxF(5, 5, 100, 100), 0.95f, l),
            new(new BoxF(300, 0, 100, 100), 0.85f, l),
        };

        var kept = FaceDetector.Nms(faces, 0.3f, 10);

        kept.Select(f => f.Score).Should().Equal(0.95f, 0.85f);
    }

    // ---------------------------------------------------------------- quality

    [Fact]
    public void Pose_is_level_for_a_frontal_face_and_signed_when_turned()
    {
        var (yaw, pitch, roll) = FaceAnalyzer.Pose(FaceEmbedder.Template);
        Math.Abs(yaw).Should().BeLessThan(3);
        Math.Abs(roll).Should().BeLessThan(1);
        Math.Abs(pitch).Should().BeLessThan(15);

        var turned = FaceEmbedder.Template.ToArray();
        turned[2] = new PointF(turned[2].X + 12, turned[2].Y);
        FaceAnalyzer.Pose(turned).Yaw.Should().BeGreaterThan(25, "nose far to one side");
    }

    [Fact]
    public void Two_similar_faces_reject_the_frame_and_small_faces_ask_to_move_closer()
    {
        var bgra = Grey(640, 480, 128);
        var landmarks = FaceEmbedder.Template.Select(p => new PointF(p.X + 100, p.Y + 100)).ToList();
        var a = new DetectedFace(new BoxF(100, 100, 120, 120), 0.9f, landmarks);
        var b = new DetectedFace(new BoxF(400, 100, 110, 110), 0.9f, landmarks);
        FaceAnalyzer.Analyze([a, b], bgra, 640, 480).Rejection.Should().Be("More than one face");

        var small = a with { Box = new BoxF(100, 100, 60, 60) };
        var result = FaceAnalyzer.Analyze([small], bgra, 640, 480);
        result.Face!.Quality.Problems.Should().Contain("Move closer");
        result.Face.Quality.Problems.Should().Contain("Hold still (blurred)", "a flat grey crop has no detail");
        FaceAnalyzer.Analyze([], bgra, 640, 480).Rejection.Should().Be("No face");
    }

    [Fact]
    public void Laplacian_variance_separates_flat_and_detailed_images()
    {
        var flat = Enumerable.Repeat(100f, 112 * 112).ToArray();
        var checker = Enumerable.Range(0, 112 * 112).Select(i => ((i % 112) + (i / 112)) % 2 == 0 ? 0f : 255f).ToArray();
        ImageOps.LaplacianVariance(flat, 112).Should().Be(0);
        ImageOps.LaplacianVariance(checker, 112).Should().BeGreaterThan(1000);
    }

    // ---------------------------------------------------------------- models (real files)

    [Fact]
    public void Shipped_models_match_their_recorded_hashes_and_a_changed_model_is_refused()
    {
        FaceModels.Verify(FaceModels.Detector).Should().EndWith(FaceModels.Detector);
        FaceModels.Verify(FaceModels.Recognizer).Should().EndWith(FaceModels.Recognizer);

        var folder = Directory.CreateTempSubdirectory("irisaura-models-").FullName;
        var original = FaceModels.Folder;
        try
        {
            File.Copy(Path.Combine(original, "SHA256SUMS"), Path.Combine(folder, "SHA256SUMS"));
            var bytes = File.ReadAllBytes(Path.Combine(original, FaceModels.Detector));
            bytes[^10] ^= 0xFF;
            File.WriteAllBytes(Path.Combine(folder, FaceModels.Detector), bytes);
            FaceModels.Folder = folder;

            var open = () => FaceModels.Verify(FaceModels.Detector);
            open.Should().Throw<ModelIntegrityException>().WithMessage("*does not match*");
            var missing = () => FaceModels.Verify(FaceModels.Recognizer);
            missing.Should().Throw<ModelIntegrityException>().WithMessage("*missing*");
        }
        finally
        {
            FaceModels.Folder = original;
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Detector_finds_no_face_in_a_blank_frame()
    {
        using var detector = new FaceDetector();
        detector.Detect(Grey(640, 360, 120), 640, 360).Should().BeEmpty();
        detector.Detect(Grey(1280, 720, 30), 1280, 720).Should().BeEmpty();
    }

    [Fact]
    public void Embedder_returns_a_deterministic_unit_vector()
    {
        using var embedder = new FaceEmbedder();
        var crop = Enumerable.Range(0, 112 * 112 * 3).Select(i => (byte)(i * 7 % 256)).ToArray();

        var a = embedder.Embed(crop);
        var b = embedder.Embed(crop);

        a.Should().HaveCount(FaceEmbedder.Dimensions);
        MathF.Sqrt(a.Sum(v => v * v)).Should().BeApproximately(1f, 1e-4f);
        FaceEmbedder.Cosine(a, b).Should().BeApproximately(1f, 1e-5f);
    }

    // ---------------------------------------------------------------- gallery and matching

    private static float[] Unit(params float[] head)
    {
        var v = new float[128];
        head.CopyTo(v, 0);
        return FaceEmbedder.Normalize(v);
    }

    [Fact]
    public void Score_is_the_best_template_and_decisions_need_k_of_n_frames()
    {
        var gallery = new FaceGallery()
            .WithAnchor(new FaceTemplate(Unit(1, 0), DateTimeOffset.UnixEpoch, FaceGallery.CurrentModel))
            .WithAnchor(new FaceTemplate(Unit(0, 1), DateTimeOffset.UnixEpoch, FaceGallery.CurrentModel));
        FaceMatcher.Score(gallery, Unit(0, 1)).Should().BeApproximately(1, 1e-5f);
        FaceMatcher.Score(gallery, Unit(-1, 0)).Should().BeApproximately(0, 1e-5f);

        var matcher = new FaceMatcher(threshold: 0.5f, required: 3, window: 5);
        matcher.Add(0.9f).Should().BeFalse();
        matcher.Add(0.1f).Should().BeFalse();
        matcher.Add(0.8f).Should().BeFalse();
        matcher.Add(0.7f).Should().BeTrue("3 of the last 5 passed");
        matcher.Add(0.1f).Should().BeTrue();
        matcher.Add(0.1f).Should().BeFalse("the first pass left the window");
    }

    [Fact]
    public void Gallery_keeps_its_invariants()
    {
        var t = new FaceTemplate(Unit(1), DateTimeOffset.UnixEpoch, FaceGallery.CurrentModel);
        var full = Enumerable.Range(0, FaceGallery.MaxAnchors).Aggregate(new FaceGallery(), (g, _) => g.WithAnchor(t));
        var sixth = () => full.WithAnchor(t);
        sixth.Should().Throw<InvalidOperationException>();

        full.Validate().Should().BeNull();
        (full with { Adaptive = [t] }).Validate().Should().Contain("Adaptive templates are disabled");
        (full with { Model = "other" }).Validate().Should().Contain("different model");
        (full with { Version = 2 }).Validate().Should().Contain("version");
    }

    // ---------------------------------------------------------------- template vault

    [Fact]
    public void Vault_round_trips_detects_tampering_and_erases_the_key()
    {
        var folder = Path.Combine(Path.GetTempPath(), "irisaura-vault-" + Guid.NewGuid().ToString("N"));
        var vault = new TemplateVault(folder, keyName: "IrisAura Test Key " + Guid.NewGuid().ToString("N"), tryTpm: false);
        try
        {
            vault.Load().Should().BeNull();
            var gallery = new FaceGallery().WithAnchor(new FaceTemplate(Unit(1, 2, 3), DateTimeOffset.UnixEpoch, FaceGallery.CurrentModel));
            vault.Save(gallery);
            vault.IsHardwareBacked.Should().BeFalse();
            File.ReadAllText(vault.FilePath).Should().NotContain("0.26", "the embedding is not stored in clear");

            var loaded = vault.Load()!;
            loaded.Anchors.Single().Embedding.Should().Equal(gallery.Anchors[0].Embedding);

            var copy = vault.FilePath + ".bak-copy";
            File.Copy(vault.FilePath, copy);
            var text = File.ReadAllText(vault.FilePath);
            var ciphertextStart = text.IndexOf("\"Ciphertext\":\"", StringComparison.Ordinal) + 14;
            var flipped = text[ciphertextStart] == 'A' ? 'B' : 'A';
            File.WriteAllText(vault.FilePath, text[..ciphertextStart] + flipped + text[(ciphertextStart + 1)..]);
            var tampered = () => vault.Load();
            tampered.Should().Throw<VaultException>();

            File.Copy(copy, vault.FilePath, overwrite: true);
            File.Delete(copy);
            var report = vault.EraseAll();
            report.GalleryDeleted.Should().BeTrue();
            report.KeyDeleted.Should().BeTrue();
            report.FolderEmpty.Should().BeTrue();
            vault.Load().Should().BeNull();

            // A copy taken before erasing can no longer be read: the key is gone.
            File.WriteAllText(vault.FilePath, text);
            var afterErase = () => vault.Load();
            afterErase.Should().Throw<VaultException>().WithMessage("*key is gone*");
        }
        finally
        {
            vault.EraseAll();
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void Vault_refuses_to_store_an_invalid_gallery()
    {
        var vault = new TemplateVault(Path.Combine(Path.GetTempPath(), "irisaura-vault-" + Guid.NewGuid().ToString("N")), "IrisAura Test Key " + Guid.NewGuid().ToString("N"), tryTpm: false);
        var bad = new FaceGallery { Adaptive = [new FaceTemplate(Unit(1), DateTimeOffset.UnixEpoch, FaceGallery.CurrentModel)] };
        var save = () => vault.Save(bad);
        save.Should().Throw<VaultException>();
    }

    private static byte[] Grey(int width, int height, byte level)
    {
        var bytes = new byte[width * height * 4];
        Array.Fill(bytes, level);
        return bytes;
    }
}
