using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace IrisAura.Face.Camera;

/// <summary>One colour frame: 8-bit BGRA, top-down, <see cref="Stride"/> = width × 4. Owned by the receiver until returned.</summary>
public sealed class CameraFrame(int width, int height, byte[] pixels, DateTimeOffset timestamp)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    public int Stride => Width * 4;

    public byte[] Pixels { get; } = pixels;

    public DateTimeOffset Timestamp { get; } = timestamp;
}

/// <summary>How the camera was opened.</summary>
public enum CameraAccess
{
    Exclusive,

    /// <summary>Another app owns the camera; frames come at its format.</summary>
    SharedReadOnly,
}

/// <summary>
/// Colour frames from one camera for IrisAura Face Lab (BLUEPRINT §7.1 <c>ICameraSource</c>, in-session only).
/// <list type="bullet">
/// <item>Opens the camera exclusively; if <b>no frame arrives within <see cref="FirstFrameTimeout"/></b> it reopens it in
///   <c>SharedReadOnly</c> mode. Phase 0B found that exclusive mode on a busy camera initialises and then delivers
///   nothing, with no error (KNOWN_ISSUES KI-051).</item>
/// <item>Frames are converted to BGRA in memory, delivered to <see cref="FrameArrived"/> at most <see cref="MaxFps"/> per
///   second, and never written anywhere.</item>
/// <item>Dispose releases the camera.</item>
/// </list>
/// </summary>
public sealed class CameraStream : IAsyncDisposable
{
    public static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(1.5);

    private readonly object _gate = new();
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private long _lastTicks;
    private int _frames;

    private CameraStream()
    {
    }

    /// <summary>Raised on a camera thread for each delivered frame.</summary>
    public event EventHandler<CameraFrame>? FrameArrived;

    public CameraAccess Access { get; private set; }

    public int MaxFps { get; init; } = 15;

    public int FramesDelivered => Volatile.Read(ref _frames);

    /// <summary>The camera (frame source group) this stream opened; pass it to <see cref="OpenAsync"/> to skip the search.</summary>
    public string? GroupId { get; private set; }

    /// <summary>
    /// Opens the first non-virtual colour camera and starts streaming. With a known <paramref name="groupId"/> (from
    /// <see cref="GroupId"/>) the camera search is skipped.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Camera access is off in Windows privacy settings.</exception>
    /// <exception cref="InvalidOperationException">No camera, or no frames in either mode.</exception>
    public static async Task<CameraStream> OpenAsync(string? groupId = null, int maxFps = 15, CancellationToken cancellationToken = default)
    {
        groupId ??= (await new CameraDiscovery().EnumerateAsync()).FirstOrDefault(c => c.Has(CameraKind.Color) && !c.IsVirtual)?.GroupId;
        if (groupId is null)
        {
            throw new InvalidOperationException("No camera found.");
        }

        var stream = new CameraStream { MaxFps = maxFps, GroupId = groupId };
        if (await stream.StartAsync(groupId, MediaCaptureSharingMode.ExclusiveControl, cancellationToken))
        {
            stream.Access = CameraAccess.Exclusive;
            return stream;
        }

        await stream.StopAsync();
        if (await stream.StartAsync(groupId, MediaCaptureSharingMode.SharedReadOnly, cancellationToken))
        {
            stream.Access = CameraAccess.SharedReadOnly;
            return stream;
        }

        await stream.StopAsync();
        throw new InvalidOperationException("The camera delivered no frames.");
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>Starts in one mode; true once the first frame has arrived within the timeout.</summary>
    private async Task<bool> StartAsync(string groupId, MediaCaptureSharingMode mode, CancellationToken cancellationToken)
    {
        var group = await MediaFrameSourceGroup.FromIdAsync(groupId);
        var source = group?.SourceInfos.FirstOrDefault(s => s.SourceKind == MediaFrameSourceKind.Color);
        if (group is null || source is null)
        {
            return false;
        }

        var capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            SourceGroup = group,
            SharingMode = mode,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
        });
        lock (_gate)
        {
            _capture = capture;
        }

        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = await capture.CreateFrameReaderAsync(capture.FrameSources[source.Id], MediaEncodingSubtypes.Bgra8);
        reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        reader.FrameArrived += (sender, _) =>
        {
            first.TrySetResult();
            OnFrame(sender);
        };
        lock (_gate)
        {
            _reader = reader;
        }

        if (await reader.StartAsync() != MediaFrameReaderStartStatus.Success)
        {
            return false;
        }

        var arrived = await Task.WhenAny(first.Task, Task.Delay(FirstFrameTimeout, cancellationToken));
        return arrived == first.Task;
    }

    private void OnFrame(MediaFrameReader sender)
    {
        var now = Environment.TickCount64;
        if (MaxFps > 0 && now - Interlocked.Read(ref _lastTicks) < 1000 / MaxFps)
        {
            return;
        }

        using var frame = sender.TryAcquireLatestFrame();
        var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (bitmap is null)
        {
            return;
        }

        SoftwareBitmap? converted = null;
        try
        {
            var bgra = bitmap;
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            {
                converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8);
                bgra = converted;
            }

            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyToBuffer(pixels.AsBuffer());
            Interlocked.Exchange(ref _lastTicks, now);
            Interlocked.Increment(ref _frames);
            FrameArrived?.Invoke(this, new CameraFrame(bgra.PixelWidth, bgra.PixelHeight, pixels, DateTimeOffset.UtcNow));
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private async Task StopAsync()
    {
        MediaFrameReader? reader;
        MediaCapture? capture;
        lock (_gate)
        {
            reader = _reader;
            capture = _capture;
            _reader = null;
            _capture = null;
        }

        if (reader is not null)
        {
            try
            {
                await reader.StopAsync();
            }
            catch (Exception)
            {
                // Device gone.
            }

            reader.Dispose();
        }

        capture?.Dispose(); // releases the camera
    }
}
