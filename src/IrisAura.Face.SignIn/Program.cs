using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using IrisAura.Face.SignIn;

// IrisAura face sign-in (ADR 0019).
//   serve                     LocalSystem face service (the scheduled task runs this)
//   setup                     enrol your face and store your Windows password (administrator terminal)
//   status | test | remove    show state, try a face check now, erase face and password

Console.OutputEncoding = Encoding.UTF8; // bullets and arrows show correctly in Windows PowerShell
var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
if (command == "serve")
{
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };
    return await SignInService.RunAsync(stop.Token);
}

if (command is "msi-install" or "msi-uninstall")
{
    // Face sign-in MSI custom actions (run as SYSTEM): the SYSTEM task, and complete removal on uninstall.
    try
    {
        return command == "msi-install" ? Installation.InstallTask() : Installation.Uninstall();
    }
    catch (Exception)
    {
        return 1; // the MSI ignores the result: a failure never blocks install or removal
    }
}

if (command == "timing")
{
    // Diagnostic (KI-089): how fast a check gets going, as this user. Two 6 s checks against a random non-face
    // template (never a match), the second reusing the camera; prints timings only, stores nothing.
    var watch = System.Diagnostics.Stopwatch.StartNew();
    FaceCheck.WarmUp();
    Console.WriteLine($"warm-up (models loaded, camera looked up, camera off): {watch.ElapsedMilliseconds} ms");
    var random = new Random(1);
    var noise = IrisAura.Face.Vision.FaceEmbedder.Normalize([.. Enumerable.Range(0, IrisAura.Face.Vision.FaceEmbedder.Dimensions).Select(_ => (float)random.NextDouble() - 0.5f)]);
    var gallery = new IrisAura.Face.Core.FaceGallery().WithAnchor(new IrisAura.Face.Core.FaceTemplate(noise, DateTimeOffset.UtcNow, IrisAura.Face.Core.FaceGallery.CurrentModel));
    for (var i = 1; i <= 2; i++)
    {
        var outcome = await FaceCheck.VerifyAsync(gallery, TimeSpan.FromSeconds(6), CancellationToken.None);
        var t = FaceCheck.LastTimings;
        Console.WriteLine($"check {i}: {outcome}; camera ready {t?.CameraMs} ms{(t?.CameraReused == true ? " (reused)" : string.Empty)}; first face {t?.FirstFaceMs?.ToString() ?? "none"} ms");
    }

    await Task.Delay(FaceCheck.CameraLinger + TimeSpan.FromSeconds(1)); // let the lingering camera close
    return 0;
}

if (command is "help" or "-h" or "--help")
{
    Console.WriteLine("IrisAura face sign-in: setup | status | test | remove | log   (run from an administrator terminal)");
    return 0;
}

if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
{
    Console.Error.WriteLine("Run this from an administrator terminal (right-click Terminal → Run as administrator).");
    return 2;
}

return command switch
{
    "status" => await SignInAdminClient.PrintAsync("STATUS"),
    "test" => await SignInAdminClient.TestAsync(),
    "remove" => await SignInAdminClient.PrintAsync("REMOVE"),
    "log" => await SignInAdminClient.PrintAsync("LOG"),
    "setup" => await SignInAdminClient.SetupAsync(args.Contains("--skip-password-check")),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: IrisAura.Face.SignIn setup [--skip-password-check] | status | test | remove");
    return 1;
}

/// <summary>Administrator client of the face service (also used by the setup window).</summary>
public static class SignInAdminClient
{
    public static async Task<int> PrintAsync(string request)
    {
        foreach (var line in await SendAsync(request, _ => { }))
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    public static async Task<int> TestAsync()
    {
        Console.WriteLine("Look at the camera…");
        var lines = await SendAsync("TEST", _ => { });
        var result = lines.LastOrDefault() ?? "RESULT none";
        Console.WriteLine(result switch
        {
            "RESULT Match" => "✓ Recognised.",
            "RESULT NoMatch" => "✗ A face was seen but not recognised.",
            "RESULT NoFace" => "✗ No usable face was seen (light, distance, angle).",
            _ => "✗ The camera could not be used.",
        });
        return result == "RESULT Match" ? 0 : 1;
    }

    public static async Task<int> SetupAsync(bool skipPasswordCheck)
    {
        Console.WriteLine("""
            IrisAura face sign-in — setup

            • Your face becomes one more way to sign in. Your password, PIN and every other option stay available;
              if the face check fails, nothing happens and you sign in as usual.
            • With a normal webcam a photo or video of you may be able to sign in (you accepted this, ADR 0019).
            • Your face templates (numbers, no pictures) and your Windows password are stored encrypted with this PC's
              TPM, readable only by the IrisAura face service. "remove" erases them.

            Step 1 of 2: face. Sit in good light, look at the camera, and turn your head a little now and then.
            """);
        Console.Write("Press Enter to start… ");
        Console.ReadLine();
        var enrol = await SendAsync("ENROL", line =>
        {
            if (line.StartsWith("PROGRESS ", StringComparison.Ordinal))
            {
                var p = line.Split(' ');
                Console.Write($"\r  {p[1]}/{p[2]} views   ");
            }
        });
        Console.WriteLine();
        if (enrol.LastOrDefault() is not { } done || !done.StartsWith("OK", StringComparison.Ordinal))
        {
            Console.Error.WriteLine(enrol.LastOrDefault()?.Replace("ERR ", string.Empty, StringComparison.Ordinal) ?? "The service did not answer.");
            return 1;
        }

        Console.WriteLine("  Face enrolled.\n\nStep 2 of 2: Windows account.");
        var (domain, user) = SuggestAccount();
        Console.Write($"  Account [{(domain == "MicrosoftAccount" ? user : $"{domain}\\{user}")}]: ");
        var typed = Console.ReadLine()?.Trim();
        if (!string.IsNullOrEmpty(typed))
        {
            (domain, user) = typed.Contains('@', StringComparison.Ordinal) ? ("MicrosoftAccount", typed)
                : typed.Contains('\\', StringComparison.Ordinal) ? (typed.Split('\\')[0], typed.Split('\\')[1])
                : (Environment.MachineName, typed);
        }

        Console.Write("  Password (hidden): ");
        var password = ReadHidden();
        var stored = await SendAsync(
            $"{(skipPasswordCheck ? "PASSWORD-UNCHECKED" : "PASSWORD")} {Protocol.B64(domain)} {Protocol.B64(user)} {Protocol.B64(password)}", _ => { });
        password = string.Empty;
        var answer = stored.LastOrDefault() ?? "ERR no answer";
        Console.WriteLine(answer.StartsWith("OK", StringComparison.Ordinal) ? "  Password stored (TPM-encrypted)." : $"  {answer.Replace("ERR ", string.Empty, StringComparison.Ordinal)}");
        if (!answer.StartsWith("OK", StringComparison.Ordinal))
        {
            return 1;
        }

        Console.WriteLine("\nDone. Try it: run 'IrisAura.Face.SignIn test', then lock the PC (Win+L) and choose the IrisAura Face tile.");
        return 0;
    }

    /// <summary>The signed-in account: a Microsoft account's email from the user's identity cache, else the local name.</summary>
    public static (string Domain, string User) SuggestAccount()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\IdentityCRL\UserExtendedProperties");
            var email = key?.GetSubKeyNames().FirstOrDefault(n => n.Contains('@', StringComparison.Ordinal));
            if (email is not null)
            {
                return ("MicrosoftAccount", email);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }

        return (Environment.MachineName, Environment.UserName);
    }

    private static string ReadHidden()
    {
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return sb.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0)
                {
                    sb.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                sb.Append(key.KeyChar);
            }
        }
    }

    public static async Task<List<string>> SendAsync(string request, Action<string> onLine)
    {
        var lines = new List<string>();
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Protocol.AdminPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(3000);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false));
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            await writer.WriteLineAsync(request);
            while (await reader.ReadLineAsync() is { } line)
            {
                onLine(line);
                lines.Add(line);
                if (!line.StartsWith("PROGRESS ", StringComparison.Ordinal) && !line.StartsWith("LOG ", StringComparison.Ordinal))
                {
                    break;
                }
            }
        }
        catch (TimeoutException)
        {
            lines.Add("ERR The IrisAura face service is not running (install it with scripts/face-signin/install.ps1).");
        }
        catch (IOException)
        {
            lines.Add("ERR The connection to the face service was lost.");
        }

        return lines;
    }
}
