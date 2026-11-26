using DataGathering.Charts.Themes;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace DataGathering.WPF.Services;

public enum AppThemePreference
{
    System = 0,
    Dark = 1,
    Light = 2
}

/// <summary>
/// Synchronizes custom engineering typography, semantic status banners, cards, KPI accents,
/// RX/TX badges, and Vortice D3D11 chart palettes with Windows Light and Dark themes.
/// </summary>
public static class ThemePaletteManager
{
    private static Application? _app;
    private static bool _initialized;

    public static bool IsLightTheme { get; private set; }
    public static AppThemePreference CurrentPreference { get; private set; } = AppThemePreference.System;

    public static event Action<bool>? ThemeApplied;

    public static void Initialize(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _app = app;

        CurrentPreference = app.ThemeMode == ThemeMode.Light
            ? AppThemePreference.Light
            : app.ThemeMode == ThemeMode.Dark
                ? AppThemePreference.Dark
                : AppThemePreference.System;

        ApplyCurrentTheme();

        if (!_initialized)
        {
            _initialized = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    public static void Shutdown()
    {
        if (!_initialized) return;
        _initialized = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _app = null;
    }

    public static void SetThemePreference(AppThemePreference preference)
    {
        CurrentPreference = preference;
        if (_app is null)
            return;

        _app.ThemeMode = preference switch
        {
            AppThemePreference.Light => ThemeMode.Light,
            AppThemePreference.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };

        ApplyCurrentTheme();
    }

    public static void ApplyCurrentTheme()
    {
        if (_app is null) return;

        bool isLight = DetectIsLightTheme(_app);
        IsLightTheme = isLight;

        ApplyResources(_app.Resources, isLight);
        RenderResource.Instance.ApplyTheme(isLight);
        ThemeApplied?.Invoke(isLight);
    }

    public static bool DetectIsLightTheme(Application app)
    {
        if (app.ThemeMode == ThemeMode.Light)
            return true;
        if (app.ThemeMode == ThemeMode.Dark)
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value != 0;
        }
        catch
        {
            // Fall back to Dark if registry lookup is unavailable
        }

        return false;
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color)
            return;

        var app = _app;
        if (app is null) return;

        app.Dispatcher.BeginInvoke(ApplyCurrentTheme);
    }

    private static void ApplyResources(ResourceDictionary resources, bool isLight)
    {
        if (isLight)
        {
            SetBrush(resources, "LiveValueBrush", 0x16, 0x19, 0x1F);
            SetBrush(resources, "MutedLabelBrush", 0x5A, 0x62, 0x70);
            SetBrush(resources, "LiveSyncDotBrush", 0x05, 0x96, 0x69);
            SetBrush(resources, "BusySyncDotBrush", 0xD9, 0x77, 0x06);
            SetBrush(resources, "ErrorAccentBrush", 0xDC, 0x26, 0x26);

            SetBrush(resources, "CardSurfaceBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "CardBorderBrush", 0xE2, 0xE6, 0xEE);
            SetBrush(resources, "CardHoverSurfaceBrush", 0xF3, 0xF6, 0xFA);
            SetBrush(resources, "AccentSoftSurfaceBrush", 0xE6, 0xF2, 0xFD);

            SetBrush(resources, "TemperatureAccentBrush", 0x02, 0x84, 0xC7);
            SetBrush(resources, "TemperatureTintBrush", 0xE8, 0xF5, 0xFD);
            SetBrush(resources, "HumidityAccentBrush", 0x05, 0x96, 0x69);
            SetBrush(resources, "HumidityTintBrush", 0xE6, 0xF8, 0xF1);
            SetBrush(resources, "DatasetAccentBrush", 0x7C, 0x3A, 0xED);
            SetBrush(resources, "DatasetTintBrush", 0xF1, 0xEB, 0xFE);

            SetBrush(resources, "DemoBadgeSurfaceBrush", 0xEE, 0xF2, 0xFF);
            SetBrush(resources, "DemoBadgeBorderBrush", 0xC7, 0xD2, 0xFE);
            SetBrush(resources, "DemoBadgeForegroundBrush", 0x43, 0x38, 0xCA);

            SetBrush(resources, "SignalStrongBrush", 0x05, 0x96, 0x69);
            SetBrush(resources, "SignalMediumBrush", 0xD9, 0x77, 0x06);
            SetBrush(resources, "SignalWeakBrush", 0xDC, 0x26, 0x26);

            SetBrush(resources, "KbdSurfaceBrush", 0xF1, 0xF4, 0xF8);
            SetBrush(resources, "KbdBorderBrush", 0xD1, 0xD8, 0xE3);

            SetBrush(resources, "ErrorSurfaceBrush", 0xFE, 0xF2, 0xF2);
            SetBrush(resources, "ErrorBorderBrush", 0xFE, 0xCA, 0xCA);
            SetBrush(resources, "WarningSurfaceBrush", 0xFF, 0xFB, 0xEB);
            SetBrush(resources, "WarningBorderBrush", 0xFD, 0xE6, 0x8A);
            SetBrush(resources, "InfoSurfaceBrush", 0xEF, 0xF6, 0xFF);
            SetBrush(resources, "InfoBorderBrush", 0xBF, 0xDB, 0xFE);

            SetBrush(resources, "RxBadgeBackgroundBrush", 0xD1, 0xFA, 0xE5);
            SetBrush(resources, "RxBadgeForegroundBrush", 0x06, 0x5F, 0x46);
            SetBrush(resources, "TxBadgeBackgroundBrush", 0xFE, 0xF3, 0xC7);
            SetBrush(resources, "TxBadgeForegroundBrush", 0x92, 0x40, 0x0E);
        }
        else
        {
            SetBrush(resources, "LiveValueBrush", 0xF3, 0xF4, 0xF6);
            SetBrush(resources, "MutedLabelBrush", 0x92, 0x9A, 0xA6);
            SetBrush(resources, "LiveSyncDotBrush", 0x34, 0xD3, 0x99);
            SetBrush(resources, "BusySyncDotBrush", 0xFB, 0xBF, 0x24);
            SetBrush(resources, "ErrorAccentBrush", 0xF8, 0x71, 0x71);

            SetBrush(resources, "CardSurfaceBrush", 0x1E, 0x22, 0x2A);
            SetBrush(resources, "CardBorderBrush", 0x2D, 0x33, 0x3F);
            SetBrush(resources, "CardHoverSurfaceBrush", 0x25, 0x2A, 0x34);
            SetBrush(resources, "AccentSoftSurfaceBrush", 0x18, 0x2B, 0x44);

            SetBrush(resources, "TemperatureAccentBrush", 0x38, 0xBD, 0xF8);
            SetBrush(resources, "TemperatureTintBrush", 0x16, 0x28, 0x3A);
            SetBrush(resources, "HumidityAccentBrush", 0x34, 0xD3, 0x99);
            SetBrush(resources, "HumidityTintBrush", 0x15, 0x2C, 0x25);
            SetBrush(resources, "DatasetAccentBrush", 0xA7, 0x8B, 0xFA);
            SetBrush(resources, "DatasetTintBrush", 0x23, 0x1E, 0x38);

            SetBrush(resources, "DemoBadgeSurfaceBrush", 0x22, 0x21, 0x42);
            SetBrush(resources, "DemoBadgeBorderBrush", 0x43, 0x38, 0xCA);
            SetBrush(resources, "DemoBadgeForegroundBrush", 0xC7, 0xD2, 0xFE);

            SetBrush(resources, "SignalStrongBrush", 0x34, 0xD3, 0x99);
            SetBrush(resources, "SignalMediumBrush", 0xFB, 0xBF, 0x24);
            SetBrush(resources, "SignalWeakBrush", 0xF8, 0x71, 0x71);

            SetBrush(resources, "KbdSurfaceBrush", 0x26, 0x2B, 0x35);
            SetBrush(resources, "KbdBorderBrush", 0x3A, 0x41, 0x50);

            SetBrush(resources, "ErrorSurfaceBrush", 0x2C, 0x1A, 0x1D);
            SetBrush(resources, "ErrorBorderBrush", 0x5C, 0x28, 0x30);
            SetBrush(resources, "WarningSurfaceBrush", 0x2C, 0x24, 0x16);
            SetBrush(resources, "WarningBorderBrush", 0x5C, 0x4A, 0x22);
            SetBrush(resources, "InfoSurfaceBrush", 0x17, 0x26, 0x38);
            SetBrush(resources, "InfoBorderBrush", 0x27, 0x46, 0x6B);

            SetBrush(resources, "RxBadgeBackgroundBrush", 0x1E, 0x3A, 0x2F);
            SetBrush(resources, "RxBadgeForegroundBrush", 0x6E, 0xE7, 0xB7);
            SetBrush(resources, "TxBadgeBackgroundBrush", 0x42, 0x2E, 0x14);
            SetBrush(resources, "TxBadgeForegroundBrush", 0xFC, 0xD3, 0x4D);
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        resources[key] = brush;
    }
}
