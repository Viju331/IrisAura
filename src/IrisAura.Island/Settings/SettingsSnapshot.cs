using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Calls;
using IrisAura.Island.Providers.Sdk;

namespace IrisAura.Island.Settings;

/// <summary><c>--settings-snapshot FILE</c>: renders the settings window with sample data (no real settings) to a PNG.</summary>
internal static class SettingsSnapshot
{
    public static void Render(string path)
    {
        var settings = new IslandSettings { AutoHideWhenIdle = true };
        ProviderStatus[] providers =
        [
            new("media", "Media", ProviderState.Running, null),
            new("volume", "Volume and brightness", ProviderState.Running, null),
            new("bluetooth", "Bluetooth devices", ProviderState.Unavailable, null),
            new(CallProvider.ProviderId, "Call detection (beta)", ProviderState.Stopped, null, IsEnabled: false),
        ];
        var window = new SettingsWindow(new SettingsContext
        {
            Get = () => settings,
            SaveAndApply = change => settings = change(settings),
            Providers = () => providers,
            SetProviderEnabled = (_, _) => { },
            SdkApps = () => [new SdkAppInfo("sample", "Build script (sample)", Connected: true, Blocked: false, Activities: 1)],
            SetSdkAppBlocked = (_, _) => { },
            SetCallApps = _ => { },
            DataFolder = Path.Combine(Path.GetTempPath(), "irisaura-settings-snapshot"),
            NoticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt"),
            Notifications = new NotificationSettingsContext
            {
                Status = () => new NotificationStatus(true, true, true, Providers.Notifications.NotificationAccess.Allowed, true),
                TurnOnAsync = () => Task.FromResult(new IdentityResult(true, string.Empty)),
                RequestAccessAsync = () => Task.FromResult(Providers.Notifications.NotificationAccess.Allowed),
                TurnOffAsync = () => Task.FromResult(new IdentityResult(true, string.Empty)),
                IsShown = () => true,
                SetShown = _ => { },
                Apps = () => [new NotificationAppSetting("sample.chat!App", "Chat (sample)"), new NotificationAppSetting("sample.mail!App", "Mail (sample)")],
                OpenDrawer = () => { },
            },
        })
        {
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            Height = 2500,
        };
        window.Show();
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        window.Close();
    }
}
