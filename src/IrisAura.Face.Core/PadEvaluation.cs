namespace IrisAura.Face.Core;

/// <summary>One scored presentation: bona fide (<see cref="Species"/> null) or an attack instrument ("print",
/// "replay-phone", …), with the camera and condition it was captured under. Higher score = more bona fide.</summary>
public sealed record PadSample(string? Species, string Camera, string Condition, double Score)
{
    public bool IsBonaFide => Species is null;
}

/// <summary>Error rates at one threshold (a presentation is accepted as bona fide when score ≥ threshold).</summary>
/// <param name="Threshold">Score at or above which a presentation counts as bona fide.</param>
/// <param name="Apcer">Per attack species: attacks wrongly accepted ÷ attacks of that species.</param>
/// <param name="ApcerMax">Worst species (ISO/IEC 30107-3 reports APCER per PAI species; the maximum is the headline).</param>
/// <param name="Bpcer">Bona fide presentations wrongly rejected ÷ bona fide presentations.</param>
public sealed record PadOperatingPoint(double Threshold, IReadOnlyDictionary<string, double> Apcer, double? ApcerMax, double? Bpcer);

/// <summary>Results for one group (camera × condition, or everything).</summary>
public sealed record PadGroupReport(
    string Camera,
    string Condition,
    int BonaFide,
    IReadOnlyDictionary<string, int> Attacks,
    PadOperatingPoint AtThreshold,
    double? BpcerAtApcer5,
    double? BpcerAtApcer10,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Presentation-attack detection metrics in the ISO/IEC 30107-3 vocabulary (BLUEPRINT §7.4, Phase 7). They describe
/// <i>one dataset, camera and condition</i>; they are not a certification and not a product claim (CLAUDE.md).
/// </summary>
public static class PadEvaluation
{
    /// <summary>Below this many presentations per class the rates are reported with a "too few" warning.</summary>
    public const int MinimumPerClass = 100;

    public static PadOperatingPoint At(IReadOnlyList<PadSample> samples, double threshold)
    {
        var apcer = samples.Where(s => !s.IsBonaFide).GroupBy(s => s.Species!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Math.Round(g.Count(s => s.Score >= threshold) / (double)g.Count(), 6), StringComparer.OrdinalIgnoreCase);
        var bona = samples.Where(s => s.IsBonaFide).ToList();
        return new PadOperatingPoint(
            threshold,
            apcer,
            apcer.Count == 0 ? null : apcer.Values.Max(),
            bona.Count == 0 ? null : Math.Round(bona.Count(s => s.Score < threshold) / (double)bona.Count, 6));
    }

    /// <summary>BPCER at the lowest threshold whose worst-species APCER is ≤ <paramref name="apcerLimit"/> (e.g. BPCER20 for 5 %).</summary>
    public static double? BpcerAtApcer(IReadOnlyList<PadSample> samples, double apcerLimit)
    {
        if (!samples.Any(s => s.IsBonaFide) || !samples.Any(s => !s.IsBonaFide))
        {
            return null;
        }

        // Candidate thresholds: just above each attack score (accepting nothing at or below it), plus "accept all".
        var candidates = samples.Where(s => !s.IsBonaFide).Select(s => Math.BitIncrement(s.Score)).Append(double.NegativeInfinity).Distinct().Order();
        foreach (var threshold in candidates)
        {
            var point = At(samples, threshold);
            if (point.ApcerMax <= apcerLimit)
            {
                return point.Bpcer;
            }
        }

        return null;
    }

    /// <summary>Reports every camera × condition group and an overall group.</summary>
    public static IReadOnlyList<PadGroupReport> Report(IReadOnlyList<PadSample> samples, double threshold)
    {
        var groups = samples.GroupBy(s => (s.Camera, s.Condition))
            .OrderBy(g => g.Key.Camera, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Condition, StringComparer.OrdinalIgnoreCase)
            .Select(g => Group(g.Key.Camera, g.Key.Condition, [.. g], threshold)).ToList();
        if (groups.Count > 1)
        {
            groups.Add(Group("(all)", "(all)", samples, threshold));
        }

        return groups;
    }

    private static PadGroupReport Group(string camera, string condition, IReadOnlyList<PadSample> samples, double threshold)
    {
        var attacks = samples.Where(s => !s.IsBonaFide).GroupBy(s => s.Species!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var bona = samples.Count(s => s.IsBonaFide);
        var warnings = new List<string>();
        if (bona < MinimumPerClass)
        {
            warnings.Add($"Only {bona} bona fide presentations (< {MinimumPerClass}): BPCER is not meaningful.");
        }

        foreach (var (species, count) in attacks.Where(a => a.Value < MinimumPerClass))
        {
            warnings.Add($"Only {count} '{species}' attacks (< {MinimumPerClass}): its APCER is not meaningful.");
        }

        if (attacks.Count == 0)
        {
            warnings.Add("No attack presentations: APCER cannot be measured.");
        }

        return new PadGroupReport(camera, condition, bona, attacks, At(samples, threshold), BpcerAtApcer(samples, 0.05), BpcerAtApcer(samples, 0.10), warnings);
    }
}
