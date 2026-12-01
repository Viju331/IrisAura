using System.Collections.ObjectModel;
using IrisAura.Island.Providers.Controls;

namespace IrisAura.Island.Views;

/// <summary>A quick control: a large pill (icon circle, name, status) or a round button (icon, short label).</summary>
public sealed class QuickTileView : ObservableObject
{
    private bool _isOn;
    private bool _isAvailable = true;
    private string _status = string.Empty;

    public QuickTileView(string id, string label, string glyph, bool isToggle, RelayCommand command, RelayCommand? more = null)
    {
        Id = id;
        Label = label;
        Glyph = glyph;
        IsToggle = isToggle;
        Command = command;
        More = more;
    }

    public string Id { get; }

    public string Label { get; }

    public string Glyph { get; }

    /// <summary>Clicking switches it (Wi-Fi, Bluetooth, hotspot); otherwise it opens a Windows page.</summary>
    public bool IsToggle { get; }

    public RelayCommand Command { get; }

    /// <summary>Opens the related Windows Settings page (pill's chevron), or <see langword="null"/>.</summary>
    public RelayCommand? More { get; }

    public bool HasMore => More is not null;

    public bool IsOn
    {
        get => _isOn;
        set => SetProperty(ref _isOn, value);
    }

    public bool IsAvailable
    {
        get => _isAvailable;
        set => SetProperty(ref _isAvailable, value);
    }

    /// <summary>"On", "Off", "Ethernet", "3 devices"…</summary>
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public string AccessibleName => string.IsNullOrEmpty(Status) ? Label : $"{Label}, {Status}";
}

/// <summary>
/// Quick controls at the top of the notification panel (owner request 2026-12-01; ADR 0018): Wi-Fi, Bluetooth and
/// mobile hotspot pills that switch the radio / hotspot; round buttons for energy saver, airplane mode, night light,
/// live captions, accessibility, nearby sharing, cast and project (Windows offers no API to switch most of these, so
/// they open the Windows page or app); brightness and volume sliders. IrisAura's own design and glyphs.
/// </summary>
public sealed class QuickControlsViewModel : ObservableObject
{
    private readonly IQuickControls _controls;
    private readonly Func<DateTimeOffset> _now;
    private QuickState _state = QuickState.Unknown;
    private DateTimeOffset _volumeTouched = DateTimeOffset.MinValue;
    private DateTimeOffset _brightnessTouched = DateTimeOffset.MinValue;
    private double _volume;
    private double _brightness;
    private bool _muted;

    public QuickControlsViewModel(IQuickControls controls, Func<DateTimeOffset>? now = null)
    {
        _controls = controls;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        RelayCommand Open(string target) => new(() => _controls.Open(target));

        WiFi = new QuickTileView("wifi", "Wi-Fi", "Aura.Glyph.Wifi", true, new RelayCommand(() => _ = ToggleRadioAsync(wifi: true)), Open("ms-settings:network-wifi"));
        Bluetooth = new QuickTileView("bluetooth", "Bluetooth", "Aura.Glyph.Link", true, new RelayCommand(() => _ = ToggleRadioAsync(wifi: false)), Open("ms-settings:bluetooth"));
        Hotspot = new QuickTileView("hotspot", "Mobile hotspot", "Aura.Glyph.Hotspot", true, new RelayCommand(() => _ = ToggleHotspotAsync()), Open("ms-settings:network-mobilehotspot"));
        Pills = [WiFi, Bluetooth, Hotspot];

        EnergySaver = new QuickTileView("energy", "Energy saver", "Aura.Glyph.Leaf", false, Open("ms-settings:batterysaver"));
        Squares =
        [
            EnergySaver,
            new("airplane", "Airplane mode", "Aura.Glyph.Airplane", false, Open("ms-settings:network-airplanemode")),
            new("night", "Night light", "Aura.Glyph.NightLight", false, Open("ms-settings:nightlight")),
            new("captions", "Live captions", "Aura.Glyph.Captions", false, Open("LiveCaptions.exe")),
        ];
        Buttons =
        [
            new("access", "Accessibility", "Aura.Glyph.Accessibility", false, Open("ms-settings:easeofaccess")),
            new("share", "Nearby sharing", "Aura.Glyph.Share", false, Open("ms-settings:crossdevice")),
            new("cast", "Cast", "Aura.Glyph.Cast", false, Open("ms-settings-connectabledevices:devicediscovery")),
            new("project", "Project", "Aura.Glyph.Project", false, Open("DisplaySwitch.exe")),
        ];
        OpenSettings = Open("ms-settings:");
        ToggleMute = new RelayCommand(() =>
        {
            IsMuted = !IsMuted;
        });
    }

    public QuickTileView WiFi { get; }

    public QuickTileView Bluetooth { get; }

    public QuickTileView Hotspot { get; }

    public QuickTileView EnergySaver { get; }

    /// <summary>Large pills (left column).</summary>
    public ObservableCollection<QuickTileView> Pills { get; }

    /// <summary>Square buttons, 2 × 2 (right column).</summary>
    public ObservableCollection<QuickTileView> Squares { get; }

    /// <summary>Round buttons (row below).</summary>
    public ObservableCollection<QuickTileView> Buttons { get; }

    public RelayCommand OpenSettings { get; }

    public RelayCommand ToggleMute { get; }

    public bool HasVolume => _state.Volume is not null;

    public bool HasBrightness => _state.Brightness is not null;

    /// <summary>Volume 0–100 (two-way: dragging the slider sets Windows' volume).</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            if (SetProperty(ref _volume, Math.Clamp(value, 0, 100)))
            {
                _volumeTouched = _now();
                _controls.SetVolume(_volume / 100.0);
            }
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            if (SetProperty(ref _muted, value))
            {
                _controls.SetMuted(value);
            }
        }
    }

    /// <summary>Brightness 0–100 (laptop panels).</summary>
    public double Brightness
    {
        get => _brightness;
        set
        {
            if (SetProperty(ref _brightness, Math.Clamp(value, 0, 100)))
            {
                _brightnessTouched = _now();
                _controls.SetBrightness((int)Math.Round(_brightness));
            }
        }
    }

    /// <summary>Reads Windows again; values the user changed within the last second are kept (no slider jump-back).</summary>
    public async Task RefreshAsync()
    {
        Apply(await _controls.ReadAsync().ConfigureAwait(true));
    }

    /// <summary>Applies a state (UI thread; test hook).</summary>
    public void Apply(QuickState state)
    {
        _state = state;
        SetTile(WiFi, state.WiFi, state.WiFi == true ? "On" : "Off");
        SetTile(Bluetooth, state.Bluetooth, state.Bluetooth == true ? "On" : "Off");
        SetTile(Hotspot, state.Hotspot, state.Hotspot == true ? "On" : "Off");
        EnergySaver.IsOn = state.EnergySaver == true;
        EnergySaver.Status = state.EnergySaver switch { true => "On", false => "Off", _ => string.Empty };

        var now = _now();
        if (state.Volume is { } v && now - _volumeTouched > TimeSpan.FromSeconds(1))
        {
            SetProperty(ref _volume, Math.Round(v * 100), nameof(Volume));
        }

        if (state.Brightness is { } b && now - _brightnessTouched > TimeSpan.FromSeconds(1))
        {
            SetProperty(ref _brightness, b, nameof(Brightness));
        }

        SetProperty(ref _muted, state.Muted, nameof(IsMuted));
        OnPropertyChanged(nameof(HasVolume));
        OnPropertyChanged(nameof(HasBrightness));
    }

    private static void SetTile(QuickTileView tile, bool? on, string status)
    {
        tile.IsAvailable = on is not null;
        tile.IsOn = on == true;
        tile.Status = on is null ? "Not available" : status;
    }

    private async Task ToggleRadioAsync(bool wifi)
    {
        var tile = wifi ? WiFi : Bluetooth;
        if (!tile.IsAvailable)
        {
            tile.More?.Execute(null);
            return;
        }

        var target = !tile.IsOn;
        tile.IsOn = target; // immediate feedback; corrected by the refresh below if Windows refused
        tile.Status = target ? "On" : "Off";
        await _controls.SetRadioAsync(wifi, target).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    private async Task ToggleHotspotAsync()
    {
        if (!Hotspot.IsAvailable)
        {
            Hotspot.More?.Execute(null);
            return;
        }

        var target = !Hotspot.IsOn;
        Hotspot.IsOn = target;
        Hotspot.Status = target ? "Turning on…" : "Off";
        await _controls.SetHotspotAsync(target).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }
}
