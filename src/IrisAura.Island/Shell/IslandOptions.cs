namespace IrisAura.Island.Shell;

/// <summary>Reduced-motion source: follow Windows, or force on/off (debug).</summary>
public enum ReducedMotionMode
{
    FollowWindows,
    On,
    Off,
}

/// <summary>
/// Shell options (BLUEPRINT §8.3, §8.7) in memory; the persisted values come from <see cref="Engine.IslandSettings"/>
/// through <see cref="Apply"/>.
/// </summary>
public sealed class IslandOptions
{
    public MonitorMode Monitor { get; set; } = MonitorMode.Primary;

    /// <summary>"Show over full-screen video" — off by default.</summary>
    public bool ShowOverFullscreen { get; set; }

    public ReducedMotionMode ReducedMotion { get; set; } = ReducedMotionMode.FollowWindows;

    /// <summary>With nothing to show, shrink the idle pill to a 4 px lip until the cursor reaches it (§8.1, §8.7).</summary>
    public bool AutoHideWhenIdle { get; set; }

    /// <summary>Glass look (ADR 0015): translucent pill tinted with the activity's colour; off = the solid black pill.</summary>
    public bool Glass { get; set; } = true;

    /// <summary>
    /// Side island with privacy and activity icons (owner request 2026-12-01). Off in the blueprint defaults the self-test
    /// measures against; on by default in user settings.
    /// </summary>
    public bool SideIsland { get; set; }

    /// <summary>Open the notification panel when the pointer rests at the screen's right edge (user setting, default on).</summary>
    public bool NotificationEdge { get; set; }

    /// <summary>Copies the persisted user settings into these options (startup and the settings window).</summary>
    public void Apply(Engine.IslandSettings settings)
    {
        Monitor = settings.Monitor == "FollowCursor" ? MonitorMode.FollowCursor : MonitorMode.Primary;
        ShowOverFullscreen = settings.ShowOverFullscreen;
        HoverDelay = TimeSpan.FromMilliseconds(Math.Clamp(settings.HoverDelayMs, Engine.IslandSettings.MinHoverDelayMs, Engine.IslandSettings.MaxHoverDelayMs));
        ReducedMotion = settings.ReducedMotion switch
        {
            "On" => ReducedMotionMode.On,
            "Off" => ReducedMotionMode.Off,
            _ => ReducedMotionMode.FollowWindows,
        };
        AutoHideWhenIdle = settings.AutoHideWhenIdle;
        Glass = settings.GlassAppearance;
        SideIsland = settings.SideIsland;
        NotificationEdge = settings.NotificationEdge;
    }

    /// <summary>Hover delay before expanding (100–500 ms in settings; 150 ms default).</summary>
    public TimeSpan HoverDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Delay before collapsing after the cursor leaves.</summary>
    public TimeSpan LeaveDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Keyboard-focus hotkey: Ctrl+Alt+Shift+I (never uses the Windows key).</summary>
    public uint FocusHotkeyModifiers { get; set; } =
        Interop.NativeMethods.MOD_CONTROL | Interop.NativeMethods.MOD_ALT | Interop.NativeMethods.MOD_SHIFT;

    public uint FocusHotkeyKey { get; set; } = 0x49; // 'I'

    public string FocusHotkeyText => "Ctrl+Alt+Shift+I";

    /// <summary>Timer hotkey (BLUEPRINT §8.6.10): Ctrl+Alt+Shift+T starts a 5-minute timer or pauses/resumes it.</summary>
    public uint TimerHotkeyModifiers { get; set; } =
        Interop.NativeMethods.MOD_CONTROL | Interop.NativeMethods.MOD_ALT | Interop.NativeMethods.MOD_SHIFT;

    public uint TimerHotkeyKey { get; set; } = 0x54; // 'T'

    public string TimerHotkeyText => "Ctrl+Alt+Shift+T";

    /// <summary>Notification drawer hotkey (ADR 0015): Ctrl+Alt+Shift+N opens or closes it (never the Windows key).</summary>
    public uint DrawerHotkeyModifiers { get; set; } =
        Interop.NativeMethods.MOD_CONTROL | Interop.NativeMethods.MOD_ALT | Interop.NativeMethods.MOD_SHIFT;

    public uint DrawerHotkeyKey { get; set; } = 0x4E; // 'N'

    public string DrawerHotkeyText => "Ctrl+Alt+Shift+N";
}
