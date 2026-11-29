using FluentAssertions;
using IrisAura.Face.Core;
using IrisAura.Face.Vision;

namespace IrisAura.Face.Tests;

/// <summary>Serialises tests that change the static <see cref="FaceModels.Folder"/>.</summary>
[CollectionDefinition(Name)]
public sealed class FaceModelsCollection
{
    public const string Name = "FaceModels folder";
}

/// <summary>Phase 7 (BLUEPRINT §7.4): PAD metrics, MiniFASNet crop and fail-closed loading, motion and texture signals.</summary>
[Collection(FaceModelsCollection.Name)]
public sealed class PresentationAttackTests
{
    // ---------------------------------------------------------------- ISO/IEC 30107-3 metrics

    private static List<PadSample> Samples(string? species, params double[] scores) =>
        [.. scores.Select(s => new PadSample(species, "cam", "indoor", s))];

    [Fact]
    public void Apcer_is_per_species_and_bpcer_counts_rejected_bona_fide()
    {
        var samples = Samples(null, 0.9, 0.8, 0.7, 0.4)               // one bona fide below 0.5
            .Concat(Samples("print", 0.1, 0.2, 0.6, 0.3))          // one print accepted
            .Concat(Samples("replay-phone", 0.55, 0.65, 0.1, 0.2)) // two replays accepted
            .ToList();

        var point = PadEvaluation.At(samples, 0.5);

        point.Apcer["print"].Should().Be(0.25);
        point.Apcer["replay-phone"].Should().Be(0.5);
        point.ApcerMax.Should().Be(0.5, "the headline is the worst species");
        point.Bpcer.Should().Be(0.25);
    }

    [Fact]
    public void Bpcer_at_a_fixed_apcer_uses_the_lowest_threshold_that_meets_it()
    {
        var samples = Samples(null, 0.9, 0.8, 0.6, 0.3).Concat(Samples("print", 0.1, 0.2, 0.5, 0.7)).ToList();

        // APCER 0 needs a threshold just above 0.7: rejects the 0.6 and 0.3 bona fide.
        PadEvaluation.BpcerAtApcer(samples, 0.0).Should().Be(0.5);

        // APCER ≤ 25 % allows accepting one attack (threshold just above 0.5): rejects only 0.3.
        PadEvaluation.BpcerAtApcer(samples, 0.25).Should().Be(0.25);
        PadEvaluation.BpcerAtApcer(Samples(null, 0.9), 0.05).Should().BeNull("no attacks");
    }

    [Fact]
    public void Reports_group_by_camera_and_condition_and_warn_about_small_samples()
    {
        var samples = Samples(null, 0.9, 0.8).Concat(Samples("print", 0.1))
            .Append(new PadSample(null, "cam", "dim", 0.7))
            .ToList();

        var groups = PadEvaluation.Report(samples, 0.5);

        groups.Select(g => (g.Camera, g.Condition)).Should().Equal(("cam", "dim"), ("cam", "indoor"), ("(all)", "(all)"));
        groups[0].Warnings.Should().Contain(w => w.Contains("No attack presentations"));
        groups[1].Warnings.Should().Contain(w => w.Contains("not meaningful"));
        groups[2].BonaFide.Should().Be(3);
    }

    // ---------------------------------------------------------------- MiniFASNet

    [Fact]
    public void Crop_box_matches_the_reference_cropper()
    {
        // Centred box, scale fits: 100×100 box at (270,130) in 640×360, ×2.7 → 270×270 around (320,180).
        FaceLiveness.CropBox(640, 360, new BoxF(270, 130, 100, 100), 2.7f).Should().Be((185, 45, 455, 315));

        // Scale reduced to fit the height ((360−1)/100 = 3.59 < 4.0), then shifted down from the top edge.
        FaceLiveness.CropBox(640, 360, new BoxF(270, 10, 100, 100), 4.0f).Should().Be((140, 0, 499, 359));

        // Box at the right edge is shifted left inside the image.
        var (x0, _, x1, _) = FaceLiveness.CropBox(640, 360, new BoxF(580, 130, 60, 60), 2.7f);
        x1.Should().Be(639);
        x0.Should().Be(477);
    }

    [Fact]
    public void Missing_liveness_models_are_skipped_without_throwing()
    {
        var folder = Directory.CreateTempSubdirectory("irisaura-nomodels-").FullName;
        var original = FaceModels.Folder;
        try
        {
            File.WriteAllText(Path.Combine(folder, "SHA256SUMS"), string.Empty);
            FaceModels.Folder = folder;
            using var liveness = new FaceLiveness();

            liveness.IsAvailable.Should().BeFalse();
            liveness.Unavailable.Should().HaveCount(2);
            liveness.Score(new byte[64 * 64 * 4], 64, 64, new BoxF(10, 10, 20, 20)).Should().BeNull();
        }
        finally
        {
            FaceModels.Folder = original;
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Crop_resize_copies_a_uniform_region_exactly()
    {
        var bgra = new byte[100 * 50 * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = ((byte)10, (byte)20, (byte)30, (byte)255);
        }

        var planes = new float[3 * 80 * 80];
        ImageOps.CropResizeToBgrPlanes(bgra, 100, 50, 0, 0, 99, 49, 80, 80, planes);

        planes[0].Should().BeApproximately(10, 1e-3f);
        planes[6400 + 3000].Should().BeApproximately(20, 1e-3f);
        planes[^1].Should().BeApproximately(30, 1e-3f);
    }

    // ---------------------------------------------------------------- motion

    private static PointF[] Face(double dx = 0, double dy = 0, double scale = 1, double noseShift = 0)
    {
        PointF[] basis = [new(100, 100), new(160, 100), new(130, 130), new(108, 160), new(152, 160)];
        return [.. basis.Select((p, i) => new PointF(
            (float)((p.X * scale) + dx + (i == 2 ? noseShift : 0)),
            (float)((p.Y * scale) + dy)))];
    }

    [Fact]
    public void A_still_face_has_no_motion_and_a_rigid_move_has_no_non_rigidity()
    {
        MotionTracker.Measure([Face(), Face(), Face()])!.Jitter.Should().Be(0);

        // A photo moved and scaled as a plane: jitter > 0 but the similarity fit explains everything.
        var planar = MotionTracker.Measure([Face(), Face(5, 2, 1.02), Face(9, 4, 1.05), Face(12, 3, 1.04)])!;
        planar.Jitter.Should().BeGreaterThan(0.01);
        planar.NonRigidity.Should().BeLessThan(1e-3);

        // A head turning: the nose moves against the eyes and mouth.
        var turning = MotionTracker.Measure([Face(), Face(noseShift: 3), Face(noseShift: 6), Face(noseShift: 9)])!;
        turning.NonRigidity.Should().BeGreaterThan(0.02);
        MotionTracker.Measure([Face(), Face()]).Should().BeNull("three frames are needed");
    }

    [Fact]
    public void Tracker_keeps_only_its_window()
    {
        var tracker = new MotionTracker(window: 4);
        for (var i = 0; i < 10; i++)
        {
            tracker.Add(Face(i));
        }

        tracker.Count.Should().Be(4);
        tracker.Measure()!.Frames.Should().Be(4);
    }

    // ---------------------------------------------------------------- texture

    [Fact]
    public void Fine_stripes_show_a_moire_peak_and_a_smooth_gradient_does_not()
    {
        const int size = 112;
        var stripes = new byte[size * size * 3];
        var gradient = new byte[size * size * 3];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var o = ((y * size) + x) * 3;
                var s = (byte)(128 + (60 * Math.Sin(2 * Math.PI * x / 3.1)) + (20 * Math.Sin(2 * Math.PI * y / 40.0)));
                stripes[o] = stripes[o + 1] = stripes[o + 2] = s;
                gradient[o] = gradient[o + 1] = gradient[o + 2] = (byte)(60 + x + (y / 2));
            }
        }

        var striped = MoireAnalyzer.Analyze(stripes, size);
        var smooth = MoireAnalyzer.Analyze(gradient, size);

        striped.HighFrequencyRatio.Should().BeGreaterThan(smooth.HighFrequencyRatio);
        striped.PeakShare.Should().BeGreaterThan(0.05);
        smooth.PeakShare.Should().BeLessThan(0.01);
    }

    [Fact]
    public void Fft_of_an_impulse_is_flat()
    {
        var data = new System.Numerics.Complex[8];
        data[0] = 1;
        MoireAnalyzer.Fft(data);
        data.Should().AllSatisfy(c => c.Magnitude.Should().BeApproximately(1, 1e-12));
    }
}
