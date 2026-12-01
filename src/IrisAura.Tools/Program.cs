using System.Security.Cryptography;
using System.Text.Json;

// IrisAura.Tools: developer and release commands (BLUEPRINT §6).
//
//   cameras [--probe] [--seconds N] [--delay N] [--with-holder] [--label TEXT] [--out FILE]
//                                                          Phase 0B camera feasibility report (frames are never stored)
//   face models [--time] | vault-check | bench --dataset DIR [--out FILE] | pad-bench --dataset DIR [--threshold T] [--out FILE]
//                                                          Phase 6/7: model metadata, TPM key check, consented-dataset benchmarks
//
//   update-key create  [--name NAME]                       create a non-exportable ECDSA P-256 CNG key in your
//                                                          user profile and print its public key (SPKI, base64)
//   update-key public  [--name NAME]                       print the public key again
//   update-manifest write --msi FILE --version X.Y.Z --out MANIFEST
//   update-manifest sign  --manifest FILE [--name NAME]    write FILE.sig (ECDSA P-256 / SHA-256, base64)
//
// The private key never leaves the Windows key store (CNG, current user, export not allowed).

const string DefaultKey = "IrisAura Update Signing (Development)";

if (args.ElementAtOrDefault(0) == "cameras")
{
    return await IrisAura.Tools.CameraDiagnostics.RunAsync(args);
}

if (args.ElementAtOrDefault(0) == "face" && args.ElementAtOrDefault(1) == "bench")
{
    var datasetIndex = Array.IndexOf(args, "--dataset");
    var outIndex = Array.IndexOf(args, "--out");
    if (datasetIndex < 0 || datasetIndex + 1 >= args.Length)
    {
        Console.Error.WriteLine("usage: IrisAura.Tools face bench --dataset DIR [--out FILE]   (consented dataset: DIR\\<subject>\\*.jpg)");
        return 2;
    }

    return await IrisAura.Tools.FaceBench.RunAsync(args[datasetIndex + 1], outIndex >= 0 && outIndex + 1 < args.Length ? args[outIndex + 1] : null);
}

if (args.ElementAtOrDefault(0) == "face" && args.ElementAtOrDefault(1) == "pad-bench")
{
    var datasetIndex = Array.IndexOf(args, "--dataset");
    var outIndex = Array.IndexOf(args, "--out");
    var thresholdIndex = Array.IndexOf(args, "--threshold");
    if (datasetIndex < 0 || datasetIndex + 1 >= args.Length)
    {
        Console.Error.WriteLine("usage: IrisAura.Tools face pad-bench --dataset DIR [--threshold T] [--out FILE]   (DIR\\<camera>\\<condition>\\bona-fide|attack-<instrument>\\<image or frame folder>)");
        return 2;
    }

    double? threshold = thresholdIndex >= 0 && thresholdIndex + 1 < args.Length
        && double.TryParse(args[thresholdIndex + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;
    return await IrisAura.Tools.PadBench.RunAsync(args[datasetIndex + 1], threshold, outIndex >= 0 && outIndex + 1 < args.Length ? args[outIndex + 1] : null);
}

if (args.ElementAtOrDefault(0) == "face" && args.ElementAtOrDefault(1) == "provider-check")
{
    // ADR 0019: exercise the face sign-in credential provider DLL outside LogonUI, without registering it.
    var dllIndex = Array.IndexOf(args, "--dll");
    return IrisAura.Tools.ProviderCheck.Run(dllIndex >= 0 && dllIndex + 1 < args.Length ? args[dllIndex + 1] : Path.Combine("artifacts", "native", "x64", "Release", "IrisAura.Face.CredentialProvider.dll"));
}

if (args.ElementAtOrDefault(0) == "face" && args.ElementAtOrDefault(1) == "vault-check")
{
    // Saves and loads a dummy gallery (random vector, not a face) under a throwaway key, then erases it: shows whether
    // the template key can live in the TPM on this device.
    var folder = Path.Combine(Path.GetTempPath(), "irisaura-vault-check-" + Guid.NewGuid().ToString("N"));
    var vault = new IrisAura.Face.Security.TemplateVault(folder, "IrisAura Vault Check " + Guid.NewGuid().ToString("N"));
    var vector = new float[128];
    vector[0] = 1;
    vault.Save(new IrisAura.Face.Core.FaceGallery().WithAnchor(new IrisAura.Face.Core.FaceTemplate(vector, DateTimeOffset.UtcNow, IrisAura.Face.Core.FaceGallery.CurrentModel)));
    var roundTrip = vault.Load()?.Anchors.Count == 1;
    var hardware = vault.IsHardwareBacked;
    var erased = vault.EraseAll();
    Directory.Delete(folder, recursive: true);
    Console.WriteLine($"hardwareBacked={hardware} roundTrip={roundTrip} erasedKey={erased.KeyDeleted} erasedFile={erased.GalleryDeleted}");
    return roundTrip ? 0 : 1;
}

if (args.ElementAtOrDefault(0) == "face" && args.ElementAtOrDefault(1) == "models")
{
    foreach (var model in new[] { IrisAura.Face.Vision.FaceModels.Detector, IrisAura.Face.Vision.FaceModels.Recognizer })
    {
        Console.WriteLine(model);
        foreach (var line in IrisAura.Face.Vision.FaceModels.Describe(model))
        {
            Console.WriteLine("  " + line);
        }
    }

    if (args.Contains("--time"))
    {
        // CPU latency on synthetic input (a 640×360 grey gradient and a blank 112×112 crop): no camera, no face.
        var frame = new byte[640 * 360 * 4];
        for (var i = 0; i < frame.Length; i += 4)
        {
            frame[i] = frame[i + 1] = frame[i + 2] = (byte)(i / 4 % 640 * 255 / 639);
            frame[i + 3] = 255;
        }

        using var detector = new IrisAura.Face.Vision.FaceDetector();
        using var embedder = new IrisAura.Face.Vision.FaceEmbedder();
        var crop = new byte[112 * 112 * 3];
        static double Median(Action run)
        {
            for (var i = 0; i < 5; i++)
            {
                run(); // warm-up
            }

            var times = new List<double>();
            for (var i = 0; i < 50; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                run();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            times.Sort();
            return Math.Round(times[times.Count / 2], 2);
        }

        Console.WriteLine($"timing (median of 50, CPU, 2 threads): detect 640x360 {Median(() => detector.Detect(frame, 640, 360))} ms; embed 112x112 {Median(() => embedder.Embed(crop))} ms");
    }

    return 0;
}

try
{
    return (args.ElementAtOrDefault(0), args.ElementAtOrDefault(1)) switch
    {
        ("update-key", "create") => CreateKey(Option("name") ?? DefaultKey),
        ("update-key", "public") => PrintPublic(Option("name") ?? DefaultKey),
        ("update-manifest", "write") => WriteManifest(Required("msi"), Required("version"), Required("out")),
        ("update-manifest", "sign") => SignManifest(Required("manifest"), Option("name") ?? DefaultKey),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"IrisAura.Tools: {ex.Message}");
    return 1;
}

int Usage()
{
    Console.Error.WriteLine("usage: IrisAura.Tools cameras [--probe] [--seconds N] [--delay N] [--with-holder] [--label T] [--out F] | face models [--time]|vault-check|bench --dataset DIR [--out F]|pad-bench --dataset DIR [--threshold T] [--out F] | update-key create|public [--name NAME] | update-manifest write --msi F --version V --out M | update-manifest sign --manifest M [--name NAME]");
    return 2;
}

string? Option(string name)
{
    var i = Array.IndexOf(args, "--" + name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

string Required(string name) => Option(name) ?? throw new ArgumentException($"--{name} is required");

int CreateKey(string name)
{
    if (CngKey.Exists(name))
    {
        Console.Error.WriteLine($"Key '{name}' already exists; printing its public key.");
        return PrintPublic(name);
    }

    using var key = CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters
    {
        ExportPolicy = CngExportPolicies.None,
        KeyCreationOptions = CngKeyCreationOptions.None,
        Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
    });
    return PrintPublic(name);
}

int PrintPublic(string name)
{
    using var key = new ECDsaCng(CngKey.Open(name));
    Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    return 0;
}

int WriteManifest(string msi, string version, string output)
{
    if (!Version.TryParse(version, out _))
    {
        throw new ArgumentException("--version must look like 1.2.3");
    }

    using var stream = File.OpenRead(msi);
    var manifest = new
    {
        product = "IrisAura.Island",
        version,
        file = Path.GetFileName(msi),
        sha256 = Convert.ToHexStringLower(SHA256.HashData(stream)),
        size = new FileInfo(msi).Length,
    };
    File.WriteAllText(output, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Wrote {output}");
    return 0;
}

int SignManifest(string manifest, string name)
{
    using var key = new ECDsaCng(CngKey.Open(name));
    var signature = key.SignData(File.ReadAllBytes(manifest), HashAlgorithmName.SHA256);
    File.WriteAllText(manifest + ".sig", Convert.ToBase64String(signature));
    Console.WriteLine($"Wrote {manifest}.sig");
    return 0;
}
