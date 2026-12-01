// ============================================================================
// File: SensorSeriesViewModel.cs
// Role in WPF MVVM Architecture:
//   ViewModel representing a single BLE sensor card in the left sidebar of the
//   BLE Telemetry workspace. Each instance tracks one device's MAC/address,
//   assigned chart color brush, latest sensor values, RSSI signal quality,
//   authentication badge, packet count, relative age ("5s", "3m"), and
//   visibility/solo actions.
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts.Themes;
using DataGathering.WPF.Models;
using System.Globalization;
using System.Text;
using System.Windows.Media;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Represents one BLE sensor entry in the sidebar list, exposing observable display properties
/// and commands for toggling chart visibility or soloing the sensor.
/// Inherits <see cref="ObservableObject"/> so WPF bindings update when telemetry arrives.
/// </summary>
public sealed partial class SensorSeriesViewModel : ObservableObject
{
    /// <summary>
    /// Frozen green brush for sensors whose AES-128-CCM MIC signature is verified.
    /// Frozen WPF brushes are thread-safe and faster to render.
    /// </summary>
    private static readonly SolidColorBrush AuthenticatedBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));

    /// <summary>
    /// Frozen amber brush for signed sensors without a locally configured decryption key.
    /// </summary>
    private static readonly SolidColorBrush MissingKeyBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));

    /// <summary>
    /// Frozen neutral gray brush for unencrypted cleartext BLE advertisements.
    /// </summary>
    private static readonly SolidColorBrush UnencryptedBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x95, 0x9E));

    /// <summary>
    /// Frozen green brush indicating strong BLE radio signal (&gt;= -70 dBm).
    /// </summary>
    private static readonly SolidColorBrush SignalStrongBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));

    /// <summary>
    /// Frozen amber brush indicating fair BLE radio signal (-85 to -71 dBm).
    /// </summary>
    private static readonly SolidColorBrush SignalMediumBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));

    /// <summary>
    /// Frozen red brush indicating weak BLE radio signal (&lt; -85 dBm).
    /// </summary>
    private static readonly SolidColorBrush SignalWeakBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));

    /// <summary>
    /// Frozen gray brush when no RSSI reading is available (0 dBm placeholder).
    /// </summary>
    private static readonly SolidColorBrush SignalUnknownBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x95, 0x9E));

    /// <summary>
    /// SVG path geometry data (shield-check icon) shown when the sensor is cryptographically authenticated.
    /// </summary>
    private const string AuthenticatedGlyph = "M12,1L3,5V11C3,16.55 6.84,21.74 12,23C17.16,21.74 21,16.55 21,11V5L12,1M10,17L6,13L7.41,11.59L10,14.17L16.59,7.58L18,9L10,17Z";

    /// <summary>
    /// SVG path geometry data (key icon) shown when a security signature exists but no key is configured.
    /// </summary>
    private const string MissingKeyGlyph = "M7,14A2,2 0 0,1 5,12A2,2 0 0,1 7,10A2,2 0 0,1 9,12A2,2 0 0,1 7,14M12.65,10C11.83,7.67 9.61,6 7,6A6,6 0 0,0 1,12A6,6 0 0,0 7,18C9.61,18 11.83,16.33 12.65,14H17V18H21V14H23V10H12.65Z";

    /// <summary>
    /// SVG path geometry data (open lock icon) shown for unencrypted BLE advertisements.
    /// </summary>
    private const string UnencryptedGlyph = "M18,8A2,2 0 0,1 20,10V20A2,2 0 0,1 18,22H6C4.89,22 4,21.1 4,20V10A2,2 0 0,1 6,8H15V6A3,3 0 0,0 12,3A3,3 0 0,0 9,6H7A5,5 0 0,1 12,1A5,5 0 0,1 17,6V8H18M12,17A2,2 0 0,0 14,15A2,2 0 0,0 12,13A2,2 0 0,0 10,15A2,2 0 0,0 12,17Z";

    /// <summary>
    /// Palette index assigned to this sensor so its sidebar dot and chart line always share the same color.
    /// </summary>
    private readonly int _colorIndex;

    /// <summary>
    /// Callback invoked whenever the user checks/unchecks <see cref="IsVisible"/> to show/hide this sensor's chart trace.
    /// </summary>
    private readonly Action<SensorSeriesViewModel, bool> _onVisibilityChanged;

    /// <summary>
    /// Optional callback invoked when the user clicks the "Solo" button on this sensor card.
    /// </summary>
    private readonly Action<SensorSeriesViewModel>? _onSoloRequested;

    /// <summary>
    /// Timestamp of the latest packet seen from this sensor, used to compute relative age ("12s", "4m").
    /// </summary>
    private DateTime _lastSeenAt;

    /// <summary>
    /// Cached latest temperature in °C (<c>float?</c> means nullable float, either a number or <c>null</c>).
    /// </summary>
    private float? _latestTemperature;

    /// <summary>
    /// Cached latest relative humidity percentage.
    /// </summary>
    private float? _latestHumidity;

    /// <summary>
    /// Cached latest ambient illumination in lux (<c>ushort?</c> is an unsigned 16-bit integer or null).
    /// </summary>
    private ushort? _latestLux;

    /// <summary>
    /// Cached latest energy-storage voltage in millivolts.
    /// </summary>
    private double? _latestVoltageMv;

    /// <summary>
    /// Cached latest magnet contact state text (e.g. "Open" or "Closed").
    /// </summary>
    private string? _latestMagnet;

    /// <summary>
    /// Unique BLE device address identifying this sensor (read-only after construction).
    /// </summary>
    public string DeviceAddress { get; }

    /// <summary>
    /// Formatted display name shown as the card title.
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// Color brush matching this sensor's chart series line and sidebar indicator dot.
    /// </summary>
    [ObservableProperty] private SolidColorBrush _seriesBrush;

    /// <summary>
    /// Controls whether this sensor's trace is visible in the charts (checkbox/card click in sidebar).
    /// </summary>
    [ObservableProperty] private bool _isVisible = true;

    /// <summary>
    /// Controls whether this sensor card passes the sidebar search filter.
    /// </summary>
    [ObservableProperty] private bool _isVisibleInSidebar = true;

    /// <summary>
    /// Hardware profile label (defaults to "STM 550B").
    /// </summary>
    [ObservableProperty] private string _deviceProfile = "STM 550B";

    /// <summary>
    /// First summary line on the card showing latest Temp / Humidity / Lux (or profile name if none).
    /// </summary>
    [ObservableProperty] private string _primaryTelemetryLine = "STM 550B";

    /// <summary>
    /// Second summary line showing voltage, magnet state, and/or packet count.
    /// </summary>
    [ObservableProperty] private string _secondaryTelemetryLine = "0 pkts";

    /// <summary>
    /// Multi-line tooltip showing full sensor address, profile, all latest metrics, RSSI, and auth status.
    /// </summary>
    [ObservableProperty] private string _fullTooltip = string.Empty;

    /// <summary>
    /// Cumulative number of BLE packets received from this sensor in the active view.
    /// </summary>
    [ObservableProperty] private int _packetCount;

    /// <summary>
    /// Formatted packet count text (e.g. "1,240 pkts").
    /// </summary>
    [ObservableProperty] private string _packetCountDisplay = "0 pkts";

    /// <summary>
    /// Most recent RSSI reading in dBm.
    /// </summary>
    [ObservableProperty] private int _lastRssi;

    /// <summary>
    /// Formatted RSSI text (e.g. "-64 dBm" or "— dBm").
    /// </summary>
    [ObservableProperty] private string _rssiDisplay = "— dBm";

    /// <summary>
    /// Discrete signal strength tier (0 = unknown, 1 = weak, 2 = fair, 3 = strong) for signal bar icons.
    /// </summary>
    [ObservableProperty] private int _rssiQualityLevel;

    /// <summary>
    /// Descriptive RSSI quality label used in tooltips and accessibility text.
    /// </summary>
    [ObservableProperty] private string _rssiQualityLabel = "No RSSI";

    /// <summary>
    /// Color brush reflecting RSSI quality (green/amber/red/gray).
    /// </summary>
    [ObservableProperty] private SolidColorBrush _rssiBrush = SignalUnknownBrush;

    /// <summary>
    /// Short relative age since the last packet arrived (e.g. "14s", "3m", "2h").
    /// </summary>
    [ObservableProperty] private string _lastPacketAgeDisplay = "—";

    /// <summary>
    /// Current authentication state (Authenticated, MissingKey, or Unencrypted).
    /// </summary>
    [ObservableProperty] private SensorAuthStatus _authStatus = SensorAuthStatus.Unencrypted;

    /// <summary>
    /// SVG path string for the authentication status icon.
    /// </summary>
    [ObservableProperty] private string _authGlyphData = UnencryptedGlyph;

    /// <summary>
    /// Color brush for the authentication status icon.
    /// </summary>
    [ObservableProperty] private SolidColorBrush _authBadgeBrush = UnencryptedBrush;

    /// <summary>
    /// Detailed explanation shown when hovering over the authentication badge.
    /// </summary>
    [ObservableProperty] private string _authTooltip = "Unencrypted BLE telegram";

    /// <summary>
    /// Creates a new <see cref="SensorSeriesViewModel"/> from an initial <see cref="SensorSummaryInfo"/> snapshot.
    /// </summary>
    /// <param name="info">Initial decoded telemetry summary for this device.</param>
    /// <param name="colorIndex">Palette index used to pick the sensor's chart/sidebar color.</param>
    /// <param name="now">Current local timestamp for computing packet age.</param>
    /// <param name="onVisibilityChanged">Callback fired when <see cref="IsVisible"/> changes.</param>
    /// <param name="onSoloRequested">Optional callback fired when the Solo command is invoked.</param>
    public SensorSeriesViewModel(
        SensorSummaryInfo info,
        int colorIndex,
        DateTime now,
        Action<SensorSeriesViewModel, bool> onVisibilityChanged,
        Action<SensorSeriesViewModel>? onSoloRequested = null)
    {
        // Store immutable identity fields and callbacks.
        DeviceAddress = info.DeviceAddress;
        DisplayName = FormatShortId(info.DeviceAddress);
        _colorIndex = colorIndex;
        _onVisibilityChanged = onVisibilityChanged;
        _onSoloRequested = onSoloRequested;

        // Look up the theme color for this index and wrap it in a frozen WPF brush.
        _seriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(colorIndex));
        // Populate all display fields from the initial summary info.
        UpdateTelemetry(info, now);
    }

    /// <summary>
    /// Recomputes <see cref="SeriesBrush"/> when the application theme switches between Light and Dark mode.
    /// </summary>
    public void RefreshThemeBrush()
    {
        // Fetch the updated theme-aware series color for the same palette index.
        SeriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(_colorIndex));
    }

    /// <summary>
    /// Merges newly decoded telemetry from <paramref name="info"/> into this sensor card and refreshes all display strings.
    /// </summary>
    /// <param name="info">Latest summary values for this sensor.</param>
    /// <param name="now">Current local timestamp for relative age calculation.</param>
    public void UpdateTelemetry(SensorSummaryInfo info, DateTime now)
    {
        // Copy core metadata and RSSI text.
        DeviceProfile = info.DeviceProfile;
        LastRssi = info.LastRssi;
        RssiDisplay = info.LastRssi != 0 ? $"{info.LastRssi} dBm" : "— dBm";
        _lastSeenAt = info.LastSeenAt;
        AuthStatus = info.AuthStatus;

        // Only overwrite cached metric values if the new batch actually contained a reading for that metric.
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

        // Increment cumulative packet count when new packets are reported.
        if (info.PacketCount > 0)
        {
            PacketCount += info.PacketCount;
            PacketCountDisplay = string.Create(CultureInfo.InvariantCulture, $"{PacketCount:N0} pkts");
        }

        // Update signal quality tier, label, and color brush.
        UpdateRssiQuality(info.LastRssi);

        // Tuple deconstruction with a switch expression assigns icon path, brush, and tooltip in one step.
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

        // Rebuild formatted primary, secondary, and tooltip strings.
        PrimaryTelemetryLine = BuildPrimaryTelemetryLine(info.DeviceProfile);
        SecondaryTelemetryLine = BuildSecondaryTelemetryLine();
        FullTooltip = BuildFullTooltip();

        // Update "Xs / Xm" age text against the current clock time.
        RefreshRelativeTime(now);
    }

    /// <summary>
    /// Recalculates <see cref="LastPacketAgeDisplay"/> (e.g. "42s", "5m") relative to <paramref name="now"/>.
    /// </summary>
    /// <param name="now">Current local timestamp.</param>
    public void RefreshRelativeTime(DateTime now)
    {
        // Guard against uninitialized DateTime (default value = Jan 1, 0001).
        if (_lastSeenAt == default)
        {
            LastPacketAgeDisplay = "—";
            return;
        }

        // Clamp negative durations (e.g. slight clock skew) to zero.
        TimeSpan elapsed = now - _lastSeenAt;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        // Choose the most readable unit (seconds, minutes, hours, or days).
        if (elapsed.TotalSeconds < 60)
            LastPacketAgeDisplay = $"{(int)elapsed.TotalSeconds}s";
        else if (elapsed.TotalMinutes < 60)
            LastPacketAgeDisplay = $"{(int)elapsed.TotalMinutes}m";
        else if (elapsed.TotalHours < 24)
            LastPacketAgeDisplay = $"{(int)elapsed.TotalHours}h";
        else
            LastPacketAgeDisplay = $"{(int)elapsed.TotalDays}d";
    }

    /// <summary>
    /// Command bound to the Solo button on the sensor card; asks MainViewModel to isolate (or un-solo) this sensor.
    /// </summary>
    [RelayCommand]
    private void Solo() => _onSoloRequested?.Invoke(this);

    /// <summary>
    /// Source-generated partial hook invoked automatically whenever <see cref="IsVisible"/> changes.
    /// Notifies the parent ViewModel so the chart hides or shows this sensor's trace.
    /// </summary>
    /// <param name="value">The new visibility boolean.</param>
    partial void OnIsVisibleChanged(bool value) => _onVisibilityChanged(this, value);

    /// <summary>
    /// Maps a numeric RSSI value in dBm to a 0–3 quality tier, descriptive label, and color brush.
    /// </summary>
    /// <param name="rssi">Received signal strength in dBm (0 means no reading).</param>
    private void UpdateRssiQuality(int rssi)
    {
        // Classify RSSI into Unknown (0), Strong (>= -70), Fair (>= -85), or Weak (< -85).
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

    /// <summary>
    /// Builds the compact top telemetry summary line (e.g. "22.4°C · 45% · 310 lx").
    /// </summary>
    /// <param name="fallbackProfile">Profile name returned when no sensor readings have been received yet.</param>
    /// <returns>Joined metric string or <paramref name="fallbackProfile"/>.</returns>
    private string BuildPrimaryTelemetryLine(string fallbackProfile)
    {
        // Collect available readings into a small list with capacity 3 to avoid unnecessary reallocations.
        var parts = new List<string>(3);
        if (_latestTemperature.HasValue)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_latestTemperature.Value:0.0}°C"));
        if (_latestHumidity.HasValue)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_latestHumidity.Value:0.#}%"));
        if (_latestLux.HasValue)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_latestLux.Value} lx"));

        // Join available parts with a middle dot separator, or fall back to the profile name if empty.
        return parts.Count > 0 ? string.Join(" · ", parts) : fallbackProfile;
    }

    /// <summary>
    /// Builds the secondary card line combining voltage, magnet state, and/or packet count.
    /// </summary>
    /// <returns>Formatted secondary status text.</returns>
    private string BuildSecondaryTelemetryLine()
    {
        // Prefer showing both voltage and magnet state if both exist; otherwise pair whichever exists with packet count.
        if (_latestVoltageMv.HasValue && !string.IsNullOrEmpty(_latestMagnet))
            return string.Create(CultureInfo.InvariantCulture, $"{_latestVoltageMv.Value:0} mV · {_latestMagnet}");
        if (_latestVoltageMv.HasValue)
            return string.Create(CultureInfo.InvariantCulture, $"{_latestVoltageMv.Value:0} mV · {PacketCountDisplay}");
        if (!string.IsNullOrEmpty(_latestMagnet))
            return $"{_latestMagnet} · {PacketCountDisplay}";
        return PacketCountDisplay;
    }

    /// <summary>
    /// Builds a detailed multi-line hover tooltip summarizing all known readings and security state for this sensor.
    /// </summary>
    /// <returns>Complete tooltip string.</returns>
    private string BuildFullTooltip()
    {
        // Use StringBuilder to assemble multiple lines efficiently without creating intermediate strings.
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

    /// <summary>
    /// Trims a device address or returns "Unknown" if blank.
    /// </summary>
    /// <param name="address">Raw device address string.</param>
    /// <returns>Clean address label.</returns>
    private static string FormatShortId(string address) =>
        string.IsNullOrWhiteSpace(address) ? "Unknown" : address.Trim();

    /// <summary>
    /// Helper that creates a WPF <see cref="SolidColorBrush"/> and freezes it so it can be shared
    /// safely across threads without WPF rendering overhead.
    /// </summary>
    /// <param name="color">The RGB color for the brush.</param>
    /// <returns>A frozen <see cref="SolidColorBrush"/>.</returns>
    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        // Create the brush and call Freeze() so WPF locks it as immutable and thread-safe.
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
