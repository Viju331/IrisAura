using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using IrisAura.Face.Core;
using Serilog;

namespace IrisAura.Face.SignIn;

/// <summary>
/// The LocalSystem face service (ADR 0019), started at boot by the "IrisAura Face Sign-in" SYSTEM scheduled task.
/// <list type="bullet">
/// <item>Verify pipe (SYSTEM only): the credential provider in LogonUI asks; the service opens the camera, checks the
/// face for up to <see cref="VerifyTimeout"/>, and on a match returns the sealed credential. After
/// <see cref="MaxFailures"/> failed checks in a row it refuses for <see cref="Cooldown"/>.</item>
/// <item>Admin pipe (SYSTEM + Administrators): status, enrol, password, test, remove.</item>
/// </list>
/// The log records events only: never the password, face images, embeddings or scores.
/// </summary>
public sealed class SignInService
{
    public static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);
    public const int MaxFailures = 5;

    private readonly SemaphoreSlim _camera = new(1, 1);
    private int _failures;
    private DateTimeOffset _coolUntil = DateTimeOffset.MinValue;

    public static async Task<int> RunAsync(CancellationToken ct)
    {
        if (!WindowsIdentity.GetCurrent().IsSystem)
        {
            Console.Error.WriteLine("serve runs only as LocalSystem (the IrisAura Face Sign-in scheduled task).");
            return 2;
        }

        SignInStore.EnsureSystemFolder(SignInStore.Folder);
        Log.Logger = new LoggerConfiguration()
            .WriteTo.File(Path.Combine(SignInStore.LogFolder, "face-signin-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7, fileSizeLimitBytes: 2_000_000)
            .CreateLogger();
        Log.Information("IrisAura face sign-in service starting, version {Version}", typeof(SignInService).Assembly.GetName().Version);
        var service = new SignInService();
        _ = Task.Run(() =>
        {
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                FaceCheck.WarmUp(); // models loaded before the first check, not during it
                Log.Information("Face models loaded in {Ms} ms", watch.ElapsedMilliseconds);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                Log.Warning("Face models could not be preloaded ({Error})", ex.GetType().Name);
            }
        }, ct);
        await Task.WhenAll(
            service.ListenAsync(Protocol.VerifyPipe, admin: false, ct),
            service.ListenAsync(Protocol.AdminPipe, admin: true, ct)).ConfigureAwait(false);
        await Log.CloseAndFlushAsync().ConfigureAwait(false);
        return 0;
    }

    private static PipeSecurity Security(bool admin)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        if (admin)
        {
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    private async Task ListenAsync(string name, bool admin, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, Security(admin));
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warning("Pipe {Pipe} could not listen ({Error}); retrying", name, ex.GetType().Name);
                await Task.Delay(1000, ct).ConfigureAwait(false);
                continue;
            }

            _ = Task.Run(() => ServeAsync(pipe, admin, ct), ct);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, bool admin, CancellationToken ct)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(admin ? 120 : 15));
                var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var command = parts.Length > 0 ? parts[0].ToUpperInvariant() : string.Empty;
                if (!admin)
                {
                    await writer.WriteLineAsync(command == Protocol.Verify ? await VerifyAsync(timeout.Token).ConfigureAwait(false) : Protocol.NoMatch("unknown")).ConfigureAwait(false);
                    return;
                }

                try
                {
                    await RunAdminAsync(command, parts, writer, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // A command failed: tell the setup window what happened (no secrets in exception messages here).
                    Log.Error(ex, "{Command} failed", command);
                    await writer.WriteLineAsync($"ERR {Describe(ex)}").ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or FormatException)
            {
                // client went away or timed out
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Request failed");
            }
        }
    }

    /// <summary>A short, user-facing reason for a failed command.</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Windows denied camera access to the face service. Check Settings > Privacy & security > Camera (camera access on). " + ex.Message,
        OperationCanceledException => "The face service ran out of time.",
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };

    private async Task RunAdminAsync(string command, string[] parts, StreamWriter writer, CancellationToken token)
    {
        {
            {
                switch (command)
                {
                    case "STATUS":
                        await writer.WriteLineAsync(Status()).ConfigureAwait(false);
                        break;
                    case "ENROL":
                        await EnrolAsync(writer, token).ConfigureAwait(false);
                        break;
                    case "PASSWORD" when parts.Length == 4:
                        await writer.WriteLineAsync(SetPassword(Protocol.Unb64(parts[1]), Protocol.Unb64(parts[2]), Protocol.Unb64(parts[3]), skipCheck: false)).ConfigureAwait(false);
                        break;
                    case "PASSWORD-UNCHECKED" when parts.Length == 4:
                        await writer.WriteLineAsync(SetPassword(Protocol.Unb64(parts[1]), Protocol.Unb64(parts[2]), Protocol.Unb64(parts[3]), skipCheck: true)).ConfigureAwait(false);
                        break;
                    case "TEST":
                        var outcome = await CheckAsync(token).ConfigureAwait(false);
                        await writer.WriteLineAsync($"RESULT {outcome}").ConfigureAwait(false);
                        break;
                    case "REMOVE":
                        await writer.WriteLineAsync(Remove()).ConfigureAwait(false);
                        break;
                    case "LOG":
                        foreach (var logLine in RecentLog(40))
                        {
                            await writer.WriteLineAsync($"LOG {logLine}").ConfigureAwait(false);
                        }

                        await writer.WriteLineAsync("OK log").ConfigureAwait(false);
                        break;
                    default:
                        await writer.WriteLineAsync("ERR unknown command").ConfigureAwait(false);
                        break;
                }
            }
        }
    }

    /// <summary>The last lines of the newest log (events only: no password, images, templates or scores).</summary>
    private static IEnumerable<string> RecentLog(int count)
    {
        var newest = Directory.Exists(SignInStore.LogFolder)
            ? new DirectoryInfo(SignInStore.LogFolder).GetFiles("face-signin-*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (newest is null)
        {
            return ["(no log yet)"];
        }

        using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } l)
        {
            lines.Add(l);
        }

        return lines.TakeLast(count);
    }

    /// <summary>A sign-in check from the credential provider.</summary>
    private async Task<string> VerifyAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow < _coolUntil)
        {
            return Protocol.NoMatch("cooldown");
        }

        var credential = SignInStore.Credential().Load();
        if (credential is null || SignInStore.Gallery().Load() is null)
        {
            return Protocol.NoMatch("not-enrolled");
        }

        var outcome = await CheckAsync(ct).ConfigureAwait(false);
        var timings = FaceCheck.LastTimings;
        Log.Information("Sign-in check: {Outcome} (camera ready {CameraMs} ms{Reused}, first face {FaceMs} ms)",
            outcome, timings?.CameraMs, timings?.CameraReused == true ? ", reused" : string.Empty, timings?.FirstFaceMs);
        if (outcome == CheckOutcome.Match)
        {
            _failures = 0;
            return Protocol.Match(credential.Domain, credential.User, credential.Password);
        }

        if (outcome == CheckOutcome.NoMatch && ++_failures >= MaxFailures)
        {
            _failures = 0;
            _coolUntil = DateTimeOffset.UtcNow + Cooldown;
            Log.Warning("Too many failed face checks; face sign-in paused for {Seconds} s", Cooldown.TotalSeconds);
        }

        return Protocol.NoMatch(outcome switch
        {
            CheckOutcome.NoFace => "no-face",
            CheckOutcome.Camera => "camera",
            _ => "no-match",
        });
    }

    private async Task<CheckOutcome> CheckAsync(CancellationToken ct)
    {
        if (!await _camera.WaitAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false))
        {
            return CheckOutcome.Camera;
        }

        try
        {
            var gallery = SignInStore.Gallery().Load();
            return gallery is null ? CheckOutcome.NoMatch : await FaceCheck.VerifyAsync(gallery, VerifyTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning("Face check failed ({Error})", ex.GetType().Name);
            return CheckOutcome.Camera;
        }
        finally
        {
            _camera.Release();
        }
    }

    private async Task EnrolAsync(StreamWriter writer, CancellationToken ct)
    {
        await _camera.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (gallery, message) = await FaceCheck.EnrolAsync(
                (done, total) => writer.WriteLine($"PROGRESS {done} {total}"),
                TimeSpan.FromSeconds(60),
                ct).ConfigureAwait(false);
            if (gallery is null)
            {
                await writer.WriteLineAsync($"ERR {message}").ConfigureAwait(false);
                return;
            }

            SignInStore.Gallery().Save(gallery);
            Log.Information("Face enrolled for sign-in");
            await writer.WriteLineAsync("OK enrolled").ConfigureAwait(false);
        }
        finally
        {
            _camera.Release();
        }
    }

    private static string SetPassword(string domain, string user, string password, bool skipCheck)
    {
        if (!skipCheck)
        {
            var error = PasswordCheck.Validate(domain, user, password);
            if (error is not null)
            {
                return $"ERR {error}";
            }
        }

        var vault = SignInStore.Credential();
        vault.Save(new StoredCredential(domain, user, password));
        Log.Information("Sign-in credential stored (TPM: {Tpm})", vault.IsHardwareBacked);
        return "OK stored";
    }

    private static string Status()
    {
        var gallery = SignInStore.Gallery();
        var credential = SignInStore.Credential();
        string Yes(bool b) => b ? "yes" : "no";
        return $"STATUS enrolled={Yes(gallery.HasGallery)} password={Yes(credential.HasCredential)} service=running";
    }

    private static string Remove()
    {
        SignInStore.Gallery().EraseAll();
        SignInStore.Credential().Erase();
        Log.Information("Face sign-in data erased");
        return "OK removed";
    }
}

/// <summary>Checks a Windows password before it is stored (documented LogonUserW; the token is closed at once).</summary>
public static partial class PasswordCheck
{
    private const int LogonInteractive = 2;
    private const int ProviderDefault = 0;
    private const int ErrorLogonFailure = 1326;

    /// <summary><see langword="null"/> when Windows accepts the password; otherwise a message without the password.</summary>
    public static string? Validate(string domain, string user, string password)
    {
        if (LogonUser(user, domain, password, LogonInteractive, ProviderDefault, out var token))
        {
            CloseHandle(token);
            return null;
        }

        var error = Marshal.GetLastPInvokeError();
        return error == ErrorLogonFailure
            ? "Windows did not accept that account name and password."
            : $"Windows could not check the password (error {error}). If 'only allow Windows Hello sign-in for Microsoft accounts' is on, turn it off in Settings → Accounts → Sign-in options, then try again.";
    }

    [LibraryImport("advapi32.dll", EntryPoint = "LogonUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LogonUser(string user, string domain, string password, int logonType, int provider, out nint token);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
