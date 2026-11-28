using DataGathering.Charts.Themes;
using System.Windows;
using System.Windows.Media;

namespace DataGathering.Charts.Demo;

public partial class App : Application
{
    public static bool IsLightTheme { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ApplyTheme(isLight: false);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    public static void ApplyTheme(bool isLight)
    {
        IsLightTheme = isLight;
        var app = Current;
        if (app is null) return;

        app.ThemeMode = isLight ? ThemeMode.Light : ThemeMode.Dark;
        RenderResource.Instance.ApplyTheme(isLight);

        var r = app.Resources;
        if (isLight)
        {
            SetBrush(r, "SurfaceCanvasBrush", 0xF4, 0xF6, 0xFA);
            SetBrush(r, "SurfaceCardBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(r, "SurfaceElevatedBrush", 0xEE, 0xF2, 0xF8);
            SetBrush(r, "BorderSubtleBrush", 0xDA, 0xE0, 0xEA);
            SetBrush(r, "TextPrimaryBrush", 0x11, 0x18, 0x27);
            SetBrush(r, "TextMutedBrush", 0x5B, 0x65, 0x77);
            SetBrush(r, "AccentBrush", 0x02, 0x84, 0xC7);
            SetBrush(r, "AccentSoftBrush", 0xE0, 0xF2, 0xFE);
            SetBrush(r, "SuccessBrush", 0x05, 0x96, 0x69);
            SetBrush(r, "WarningBrush", 0xD9, 0x77, 0x06);
            SetBrush(r, "DangerBrush", 0xDC, 0x26, 0x26);
        }
        else
        {
            SetBrush(r, "SurfaceCanvasBrush", 0x0D, 0x10, 0x17);
            SetBrush(r, "SurfaceCardBrush", 0x14, 0x18, 0x22);
            SetBrush(r, "SurfaceElevatedBrush", 0x1B, 0x21, 0x2F);
            SetBrush(r, "BorderSubtleBrush", 0x26, 0x2E, 0x40);
            SetBrush(r, "TextPrimaryBrush", 0xF3, 0xF5, 0xFA);
            SetBrush(r, "TextMutedBrush", 0x8B, 0x95, 0xA8);
            SetBrush(r, "AccentBrush", 0x38, 0xBD, 0xF8);
            SetBrush(r, "AccentSoftBrush", 0x16, 0x2E, 0x45);
            SetBrush(r, "SuccessBrush", 0x34, 0xD3, 0x99);
            SetBrush(r, "WarningBrush", 0xFB, 0xBF, 0x24);
            SetBrush(r, "DangerBrush", 0xF8, 0x71, 0x71);
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        resources[key] = brush;
    }
}

