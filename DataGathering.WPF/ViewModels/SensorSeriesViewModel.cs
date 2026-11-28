using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts.Themes;
using DataGathering.WPF.Models;
using System.Globalization;
using System.Text;
using System.Windows.Media;

namespace DataGathering.WPF.ViewModels;

public sealed partial class SensorSeriesViewModel : ObservableObject
{
    private static readonly SolidColorBrush AuthenticatedBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush MissingKeyBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush UnencryptedBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x95, 0x9E));

    private static readonly SolidColorBrush SignalStrongBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush SignalMediumBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush SignalWeakBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly SolidColorBrush SignalUnknownBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x95, 0x9E));

    private const string AuthenticatedGlyph = "M12,1L3,5V11C3,16.55 6.84,21.74 12,23C17.16,21.74 21,16.55 21,11V5L12,1M10,17L6,13L7.41,11.59L10,14.17L16.59,7.58L18,9L10,17Z";
    private const string MissingKeyGlyph = "M7,14A2,2 0 0,1 5,12A2,2 0 0,1 7,10A2,2 0 0,1 9,12A2,2 0 0,1 7,14M12.65,10C11.83,7.67 9.61,6 7,6A6,6 0 0,0 1,12A6,6 0 0,0 7,18C9.61,18 11.83,16.33 12.65,14H17V18H21V14H23V10H12.65Z";
    private const string UnencryptedGlyph = "M18,8A2,2 0 0,1 20,10V20A2,2 0 0,1 18,22H6C4.89,22 4,21.1 4,20V10A2,2 0 0,1 6,8H15V6A3,3 0 0,0 12,3A3,3 0 0,0 9,6H7A5,5 0 0,1 12,1A5,5 0 0,1 17,6V8H18M12,17A2,2 0 0,0 14,15A2,2 0 0,0 12,13A2,2 0 0,0 10,15A2,2 0 0,0 12,17Z";

    private readonly int _colorIndex;
    private readonly Action<SensorSeriesViewModel, bool> _onVisibilityChanged;
    private readonly Action<SensorSeriesViewModel>? _onSoloRequested;
    private DateTime _lastSeenAt;
    private float? _latestTemperature;
    private float? _latestHumidity;
    private ushort? _latestLux;
    private double? _latestVoltageMv;
    private string? _latestMagnet;

    public string DeviceAddress { get; }
    public string DisplayName { get; }

    [ObservableProperty] private SolidColorBrush _seriesBrush;
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isVisibleInSidebar = true;
    [ObservableProperty] private string _deviceProfile = "STM 550B";
    [ObservableProperty] private string _primaryTelemetryLine = "STM 550B";
    [ObservableProperty] private string _secondaryTelemetryLine = "0 pkts";
    [ObservableProperty] private string _fullTooltip = string.Empty;
    [ObservableProperty] private int _packetCount;
    [ObservableProperty] private string _packetCountDisplay = "0 pkts";
    [ObservableProperty] private int _lastRssi;
    [ObservableProperty] private string _rssiDisplay = "— dBm";
    [ObservableProperty] private int _rssiQualityLevel;
    [ObservableProperty] private string _rssiQualityLabel = "No RSSI";
    [ObservableProperty] private SolidColorBrush _rssiBrush = SignalUnknownBrush;
    [ObservableProperty] private string _lastPacketAgeDisplay = "—";
    [ObservableProperty] private SensorAuthStatus _authStatus = SensorAuthStatus.Unencrypted;
    [ObservableProperty] private string _authGlyphData = UnencryptedGlyph;
    [ObservableProperty] private SolidColorBrush _authBadgeBrush = UnencryptedBrush;
    [ObservableProperty] private string _authTooltip = "Unencrypted BLE telegram";

    public SensorSeriesViewModel(
        SensorSummaryInfo info,
        int colorIndex,
        DateTime now,
        Action<SensorSeriesViewModel, bool> onVisibilityChanged,
        Action<SensorSeriesViewModel>? onSoloRequested = null)
    {
        DeviceAddress = info.DeviceAddress;
        DisplayName = FormatShortId(info.DeviceAddress);
        _colorIndex = colorIndex;
        _onVisibilityChanged = onVisibilityChanged;
        _onSoloRequested = onSoloRequested;

        _seriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(colorIndex));
        UpdateTelemetry(info, now);
    }

    public void RefreshThemeBrush()
    {
        SeriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(_colorIndex));
    }

    public void UpdateTelemetry(SensorSummaryInfo info, DateTime now)
    {
        DeviceProfile = info.DeviceProfile;
        LastRssi = info.LastRssi;
        RssiDisplay = info.LastRssi != 0 ? $"{info.LastRssi} dBm" : "— dBm";
        _lastSeenAt = info.LastSeenAt;
        AuthStatus = info.AuthStatus;

        if (info.LatestTemperature.HasValue)
            _latestTemperature = info.LatestTemperature;
        if (info.LatestHumidity.HasValue)
            _latestHumidity = info.LatestHumidity;
        if (info.LatestIlluminationLux.HasValue)
            _latestLux = info.LatestIlluminationLux;
        if (info.LatestVoltageMv.HasValue)
            _latestVoltageMv = info.LatestVoltageMv;
        if (!string.IsNullOrEmpty(info.LatestMagnetState))
            _latestMagnet = info.LatestMagnetState;

        if (info.PacketCount > 0)
        {
            PacketCount += info.PacketCount;
            PacketCountDisplay = string.Create(CultureInfo.InvariantCulture, $"{PacketCount:N0} pkts");
        }

        UpdateRssiQuality(info.LastRssi);

        (AuthGlyphData, AuthBadgeBrush, AuthTooltip) = info.AuthStatus switch
        {
            SensorAuthStatus.Authenticated => (
                AuthenticatedGlyph,
                AuthenticatedBrush,
                "AES-128-CCM authenticated: Packet signature verified against provisioned sensor key."),
            SensorAuthStatus.MissingKey => (
                MissingKeyGlyph,
                MissingKeyBrush,
                "AES-128-CCM signature detected, but no decryption key is configured locally. Unencrypted fields still decode normally."),
            _ => (
                UnencryptedGlyph,
                UnencryptedBrush,
                "Unencrypted BLE advertisement: All sensor fields are broadcast in cleartext.")
        };

        PrimaryTelemetryLine = BuildPrimaryTelemetryLine(info.DeviceProfile);
        SecondaryTelemetryLine = BuildSecondaryTelemetryLine();
        FullTooltip = BuildFullTooltip();

        RefreshRelativeTime(now);
    }

    public void RefreshRelativeTime(DateTime now)
    {
        if (_lastSeenAt == default)
        {
            LastPacketAgeDisplay = "—";
            return;
        }

        TimeSpan elapsed = now - _lastSeenAt;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        if (elapsed.TotalSeconds < 60)
            LastPacketAgeDisplay = $"{(int)elapsed.TotalSeconds}s";
        else if (elapsed.TotalMinutes < 60)
            LastPacketAgeDisplay = $"{(int)elapsed.TotalMinutes}m";
        else if (elapsed.TotalHours < 24)
            LastPacketAgeDisplay = $"{(int)elapsed.TotalHours}h";
        else
            LastPacketAgeDisplay = $"{(int)elapsed.TotalDays}d";
    }

    [RelayCommand]
    private void Solo() => _onSoloRequested?.Invoke(this);

    partial void OnIsVisibleChanged(bool value) => _onVisibilityChanged(this, value);

    private void UpdateRssiQuality(int rssi)
    {
        if (rssi == 0)
        {
            RssiQualityLevel = 0;
            RssiQualityLabel = "No signal strength reading";
            RssiBrush = SignalUnknownBrush;
        }
        else if (rssi >= -70)
        {
            RssiQualityLevel = 3;
            RssiQualityLabel = $"Strong BLE signal ({rssi} dBm)";
            RssiBrush = SignalStrongBrush;
        }
        else if (rssi >= -85)
        {
            RssiQualityLevel = 2;
            RssiQualityLabel = $"Fair BLE signal ({rssi} dBm)";
            RssiBrush = SignalMediumBrush;
        }
        else
        {
            RssiQualityLevel = 1;
            RssiQualityLabel = $"Weak BLE signal ({rssi} dBm)";
            RssiBrush = SignalWeakBrush;
        }
    }

    private string BuildPrimaryTelemetryLine(string fallbackProfile)
    {
        var parts = new List<string>(3);
        if (_latestTemperature.HasValue)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_latestTemperature.Value:0.0}°C"));
        if (_latestHumidity.HasValue)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_latestHumidity.Value:0.#}%"));
        if (_latestLux.HasValue)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_latestLux.Value} lx"));

        return parts.Count > 0 ? string.Join(" · ", parts) : fallbackProfile;
    }

    private string BuildSecondaryTelemetryLine()
    {
        if (_latestVoltageMv.HasValue && !string.IsNullOrEmpty(_latestMagnet))
            return string.Create(CultureInfo.InvariantCulture, $"{_latestVoltageMv.Value:0} mV · {_latestMagnet}");
        if (_latestVoltageMv.HasValue)
            return string.Create(CultureInfo.InvariantCulture, $"{_latestVoltageMv.Value:0} mV · {PacketCountDisplay}");
        if (!string.IsNullOrEmpty(_latestMagnet))
            return $"{_latestMagnet} · {PacketCountDisplay}";
        return PacketCountDisplay;
    }

    private string BuildFullTooltip()
    {
        var sb = new StringBuilder();
        sb.Append(DeviceAddress).Append(" (").Append(DeviceProfile).AppendLine(")");
        if (_latestTemperature.HasValue)
            sb.AppendFormat(CultureInfo.InvariantCulture, "Temperature: {0:0.00} °C\n", _latestTemperature.Value);
        if (_latestHumidity.HasValue)
            sb.AppendFormat(CultureInfo.InvariantCulture, "Humidity: {0:0.0} % r.h.\n", _latestHumidity.Value);
        if (_latestLux.HasValue)
            sb.AppendFormat(CultureInfo.InvariantCulture, "Illumination: {0} lx\n", _latestLux.Value);
        if (_latestVoltageMv.HasValue)
            sb.AppendFormat(CultureInfo.InvariantCulture, "Battery / Storage: {0:0} mV\n", _latestVoltageMv.Value);
        if (!string.IsNullOrEmpty(_latestMagnet))
            sb.Append("Magnet Contact: ").AppendLine(_latestMagnet);
        sb.Append(RssiQualityLabel).Append(" · ").Append(PacketCountDisplay).AppendLine();
        sb.Append(AuthTooltip);
        return sb.ToString();
    }

    private static string FormatShortId(string address) =>
        string.IsNullOrWhiteSpace(address) ? "Unknown" : address.Trim();

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
