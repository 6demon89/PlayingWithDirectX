// ============================================================================
// File: EnOceanSenderViewModel.cs
// Role in WPF MVVM Architecture:
//   ViewModel representing a single EnOcean radio sender device (e.g. rocker
//   switch, temperature sensor, or window contact) in the EnOcean Live
//   workspace's sidebar and Sender Directory. Tracks its normalized 32-bit
//   Sender ID, user-assigned alias/notes/EEP profile, color brush, RSSI signal
//   quality, packet count, discovered metric chips, and live activity pulse.
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts.Themes;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// ViewModel for one EnOcean radio sender device shown in the sidebar list and sender directory.
/// Inherits <see cref="ObservableObject"/> for automatic WPF UI updates; <c>sealed partial</c>
/// prevents subclassing and allows CommunityToolkit source generation.
/// </summary>
public sealed partial class EnOceanSenderViewModel : ObservableObject
{
    /// <summary>
    /// Frozen green brush indicating strong EnOcean radio signal (&gt;= -70 dBm).
    /// </summary>
    private static readonly SolidColorBrush SignalStrongBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));

    /// <summary>
    /// Frozen amber brush indicating fair EnOcean radio signal (-85 to -71 dBm).
    /// </summary>
    private static readonly SolidColorBrush SignalMediumBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));

    /// <summary>
    /// Frozen red brush indicating weak EnOcean radio signal (&lt; -85 dBm).
    /// </summary>
    private static readonly SolidColorBrush SignalWeakBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));

    /// <summary>
    /// Frozen gray brush used before any RSSI reading has been received.
    /// </summary>
    private static readonly SolidColorBrush SignalUnknownBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x95, 0x9E));

    /// <summary>
    /// Minimum cooldown between visual "activity pulse" animations on a sender card (950 ms)
    /// so rapid telegram bursts do not overwhelm WPF animations.
    /// </summary>
    private static readonly TimeSpan ActivityPulseThrottle = TimeSpan.FromMilliseconds(950);

    /// <summary>
    /// Callback invoked when <see cref="IsSelected"/> changes, telling the workbench to update charts/filters.
    /// </summary>
    private readonly Action<EnOceanSenderViewModel, bool> _onSelectionChanged;

    /// <summary>
    /// Optional callback invoked when the user clicks "Solo" on this sender card.
    /// </summary>
    private readonly Action<EnOceanSenderViewModel>? _onSoloRequested;

    /// <summary>
    /// Optional callback invoked when the user clicks "Configure" to edit this sender's alias/EEP.
    /// </summary>
    private readonly Action<EnOceanSenderViewModel>? _onConfigureRequested;

    /// <summary>
    /// UTC timestamp of the most recent activity pulse animation, used for throttling.
    /// </summary>
    private DateTime _lastActivityPulseUtc = DateTime.MinValue;

    /// <summary>
    /// Guard flag used by <see cref="SetIsSelectedSilently"/> so programmatic selection updates
    /// do not re-trigger <see cref="_onSelectionChanged"/>.
    /// </summary>
    private bool _suppressSelectionCallback;

    /// <summary>
    /// Normalized EnOcean Sender ID (e.g. "01:9A:2B:3C"), immutable after construction.
    /// </summary>
    public string SenderId { get; }

    /// <summary>
    /// Palette index used to assign a consistent chart/sidebar color across theme switches.
    /// </summary>
    public int ColorIndex { get; }

    /// <summary>
    /// Observable list of metric names decoded for this sender (e.g. "Temperature", "Humidity"),
    /// displayed as small chip badges in the UI.
    /// </summary>
    public ObservableCollection<string> AvailableMetricChips { get; } = new();

    /// <summary>
    /// Color brush matching this sender's chart line and sidebar badge.
    /// </summary>
    [ObservableProperty] private SolidColorBrush _seriesBrush;

    /// <summary>
    /// User-assigned friendly name (e.g. "Living Room Window").
    /// Notifies dependent computed properties (<see cref="HasAlias"/>, <see cref="DisplayName"/>, etc.).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlias))]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(SubtitleId))]
    [NotifyPropertyChangedFor(nameof(ChartSeriesLabel))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _alias = string.Empty;

    /// <summary>
    /// Assigned EnOcean Equipment Profile code (e.g. "A5-04-01" or "F6-02-01").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubtitleId))]
    [NotifyPropertyChangedFor(nameof(EepBadgeText))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _eepProfileId = string.Empty;

    /// <summary>
    /// Human-readable description of the assigned EEP profile (e.g. "Temperature and Humidity Sensor").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _eepProfileTitle = string.Empty;

    /// <summary>
    /// Optional user notes saved in the sender configuration database.
    /// </summary>
    [ObservableProperty] private string _notes = string.Empty;

    /// <summary>
    /// Whether this sender is checked/included in charts and filtered views.
    /// </summary>
    [ObservableProperty] private bool _isSelected = true;

    /// <summary>
    /// Whether this sender card matches the sidebar search filter.
    /// </summary>
    [ObservableProperty] private bool _isVisibleInSidebar = true;

    /// <summary>
    /// Whether this sender row matches the Sender Directory search/filter criteria.
    /// </summary>
    [ObservableProperty] private bool _isVisibleInDirectory = true;

    /// <summary>
    /// True when this sender is currently isolated ("soloed") as the sole selected sender.
    /// </summary>
    [ObservableProperty] private bool _isSolo;

    /// <summary>
    /// Serial number of the USB dongle that most recently received a packet from this sender.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _lastDongleSerial = string.Empty;

    /// <summary>
    /// Formatted RORG family label from the latest telegram (e.g. "4BS (0xA5)").
    /// </summary>
    [ObservableProperty] private string _lastRorgDisplay = string.Empty;

    /// <summary>
    /// Decoded summary text from the latest telegram (e.g. "21.8 °C · 46%").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _lastSummary = string.Empty;

    /// <summary>
    /// Most recent signal strength in dBm, or <c>null</c> if none recorded yet.
    /// </summary>
    [ObservableProperty] private int? _lastRssiDbm;

    /// <summary>
    /// Formatted RSSI text (e.g. "-68 dBm", or "—" when unknown).
    /// </summary>
    [ObservableProperty] private string _rssiDisplay = "—";

    /// <summary>
    /// Color brush corresponding to <see cref="LastRssiDbm"/> signal quality.
    /// </summary>
    [ObservableProperty] private SolidColorBrush _rssiBrush = SignalUnknownBrush;

    /// <summary>
    /// Total number of packets observed from this sender.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PacketCountDisplay))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private int _packetCount;

    /// <summary>
    /// Local timestamp of the latest received telegram from this sender.
    /// </summary>
    [ObservableProperty] private DateTime _lastSeenLocal;

    /// <summary>
    /// Human-readable relative age since <see cref="LastSeenLocal"/> (e.g. "now", "15s", "4m").
    /// </summary>
    [ObservableProperty] private string _lastSeenAgeDisplay = "—";

    /// <summary>
    /// True if a packet arrived within the last 5 minutes (drives active status dot in UI).
    /// </summary>
    [ObservableProperty] private bool _isRecentlyActive;

    /// <summary>
    /// Incrementing counter bound to a XAML DataTrigger/Storyboard to flash an activity pulse when live packets arrive.
    /// </summary>
    [ObservableProperty] private int _activityPulseVersion;

    /// <summary>
    /// Incrementing counter bound to a XAML animation to highlight this card when "Locate in Sidebar" is clicked.
    /// </summary>
    [ObservableProperty] private int _locatePulseVersion;

    /// <summary>
    /// True if the user has configured a non-empty friendly alias for this sender.
    /// </summary>
    public bool HasAlias => !string.IsNullOrWhiteSpace(Alias);

    /// <summary>
    /// Primary display title: uses <see cref="Alias"/> if set, otherwise <see cref="SenderId"/>.
    /// </summary>
    public string DisplayName => HasAlias ? Alias : SenderId;

    /// <summary>
    /// Secondary subtitle: shows the raw <see cref="SenderId"/> when an alias is set, or the EEP/placeholder otherwise.
    /// </summary>
    public string SubtitleId => HasAlias ? SenderId : (string.IsNullOrWhiteSpace(EepProfileId) ? "Unnamed sender" : EepProfileId);

    /// <summary>
    /// Series label used in charts and legends (alias if available, otherwise Sender ID).
    /// </summary>
    public string ChartSeriesLabel => HasAlias ? Alias : SenderId;

    /// <summary>
    /// Text shown in the EEP badge pill ("Unassigned" if no profile is set).
    /// </summary>
    public string EepBadgeText => string.IsNullOrWhiteSpace(EepProfileId) ? "Unassigned" : EepProfileId;

    /// <summary>
    /// Formatted packet count string (e.g. "245 pkts").
    /// </summary>
    public string PacketCountDisplay => $"{PacketCount:N0} pkts";

    /// <summary>
    /// Dynamically builds a multi-line tooltip summarizing alias, Sender ID, EEP, latest reading, dongle, and RSSI.
    /// </summary>
    public string FullTooltip
    {
        get
        {
            // Assemble tooltip lines using StringBuilder for clean formatting.
            var sb = new StringBuilder();
            if (HasAlias)
                sb.Append(Alias).Append(" (").Append(SenderId).AppendLine(")");
            else
                sb.AppendLine(SenderId);

            if (!string.IsNullOrWhiteSpace(EepProfileId))
            {
                sb.Append("EEP: ").Append(EepProfileId);
                if (!string.IsNullOrWhiteSpace(EepProfileTitle))
                    sb.Append(" — ").Append(EepProfileTitle);
                sb.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(LastSummary))
                sb.Append("Latest: ").AppendLine(LastSummary);

            if (!string.IsNullOrWhiteSpace(LastDongleSerial))
                sb.Append("Dongle: ").AppendLine(LastDongleSerial);

            sb.Append("Packets: ").Append(PacketCountDisplay);
            if (LastRssiDbm.HasValue)
                sb.Append(" · RSSI: ").Append(LastRssiDbm.Value).Append(" dBm");

            return sb.ToString();
        }
    }

    /// <summary>
    /// Initializes a new <see cref="EnOceanSenderViewModel"/> with normalized ID, palette color, and callbacks.
    /// </summary>
    /// <param name="senderId">Raw sender address string (normalized via <see cref="EnOceanIdNormalizer"/>).</param>
    /// <param name="colorIndex">Palette index for consistent color assignment.</param>
    /// <param name="onSelectionChanged">Required callback invoked when <see cref="IsSelected"/> changes.</param>
    /// <param name="onSoloRequested">Optional callback invoked when Solo is clicked.</param>
    /// <param name="onConfigureRequested">Optional callback invoked when Configure is clicked.</param>
    public EnOceanSenderViewModel(
        string senderId,
        int colorIndex,
        Action<EnOceanSenderViewModel, bool> onSelectionChanged,
        Action<EnOceanSenderViewModel>? onSoloRequested = null,
        Action<EnOceanSenderViewModel>? onConfigureRequested = null)
    {
        // Normalize the hex sender ID so lookups and display are consistent (e.g. uppercase with colons).
        SenderId = EnOceanIdNormalizer.Normalize(senderId);
        ColorIndex = colorIndex;
        // Validate required callback using null-coalescing throw expression (?? throw).
        _onSelectionChanged = onSelectionChanged ?? throw new ArgumentNullException(nameof(onSelectionChanged));
        _onSoloRequested = onSoloRequested;
        _onConfigureRequested = onConfigureRequested;
        _seriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(colorIndex));
    }

    /// <summary>
    /// Applies persisted user configuration (alias, notes, EEP profile, and selection state)
    /// without firing the selection-changed callback.
    /// </summary>
    /// <param name="config">Saved sender configuration record from SQLite.</param>
    public void ApplyConfig(EnOceanSenderConfigRecord config)
    {
        // Ensure config argument is non-null.
        ArgumentNullException.ThrowIfNull(config);
        Alias = config.Alias ?? string.Empty;
        Notes = config.Notes ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(config.EepProfileId))
            EepProfileId = config.EepProfileId;
        // Apply saved IsSelected quietly so we don't trigger a redundant chart rebuild/save loop.
        SetIsSelectedSilently(config.IsSelected);
    }

    /// <summary>
    /// Updates <see cref="IsSelected"/> without invoking <see cref="_onSelectionChanged"/>.
    /// Useful during bulk operations like Solo, Select All, or loading config from disk.
    /// </summary>
    /// <param name="value">Desired selection state.</param>
    public void SetIsSelectedSilently(bool value)
    {
        // Short-circuit if the state is already equal.
        if (IsSelected == value)
            return;

        // Set the suppression flag inside a try/finally block so it is always reset even if an exception occurs.
        _suppressSelectionCallback = true;
        try
        {
            IsSelected = value;
        }
        finally
        {
            _suppressSelectionCallback = false;
        }
    }

    /// <summary>
    /// Source-generated partial hook executed whenever <see cref="IsSelected"/> changes.
    /// Forwards the change to <see cref="_onSelectionChanged"/> unless suppressed.
    /// </summary>
    /// <param name="value">The new selection state.</param>
    partial void OnIsSelectedChanged(bool value)
    {
        // Only notify the workbench when the change came from user interaction (not silent bulk updates).
        if (!_suppressSelectionCallback)
            _onSelectionChanged(this, value);
    }

    /// <summary>
    /// Records newly received or loaded telemetry metadata for this sender, updating latest values,
    /// packet count, metric chips, RSSI badge, and relative timestamp.
    /// </summary>
    /// <param name="timestampLocal">Local timestamp of the telegram.</param>
    /// <param name="nowLocal">Current local clock time for age formatting.</param>
    /// <param name="dongleSerial">USB dongle serial number that captured the packet.</param>
    /// <param name="rorgDisplay">Formatted RORG label.</param>
    /// <param name="profileId">Decoded or assigned EEP ID.</param>
    /// <param name="profileTitle">Human-readable EEP title.</param>
    /// <param name="rssiDbm">Signal strength in dBm, if available.</param>
    /// <param name="summary">Human-readable decoded payload summary.</param>
    /// <param name="metrics">Extracted numeric/discrete metric points to add as chips.</param>
    /// <param name="packetIncrement">How many packets this update represents (default 1).</param>
    public void RecordTelemetry(
        DateTime timestampLocal,
        DateTime nowLocal,
        string? dongleSerial,
        string? rorgDisplay,
        string? profileId,
        string? profileTitle,
        int? rssiDbm,
        string? summary,
        IReadOnlyList<EnOceanMetricPoint>? metrics,
        int packetIncrement = 1)
    {
        // Add to the cumulative packet count if positive.
        if (packetIncrement > 0)
            PacketCount += packetIncrement;

        // Only overwrite "latest" snapshot fields if this sample is at least as new as LastSeenLocal
        // (avoids older historical rows overwriting newer live readings).
        if (timestampLocal >= LastSeenLocal)
        {
            LastSeenLocal = timestampLocal;
            if (!string.IsNullOrWhiteSpace(dongleSerial))
                LastDongleSerial = dongleSerial;
            if (!string.IsNullOrWhiteSpace(rorgDisplay))
                LastRorgDisplay = rorgDisplay;
            if (!string.IsNullOrWhiteSpace(profileId))
                EepProfileId = profileId;
            if (!string.IsNullOrWhiteSpace(profileTitle))
                EepProfileTitle = profileTitle;
            if (!string.IsNullOrWhiteSpace(summary))
                LastSummary = summary;
            if (rssiDbm.HasValue)
            {
                LastRssiDbm = rssiDbm.Value;
                UpdateRssiDisplay(rssiDbm.Value);
            }
        }

        // Merge any newly discovered metric names into the sender's chip list.
        if (metrics is not null)
            MergeMetricChips(metrics);

        // Refresh the "last seen" relative age label.
        RefreshRelativeTime(nowLocal);
    }

    /// <summary>
    /// Adds any metric display names from <paramref name="metrics"/> that are not already present
    /// in <see cref="AvailableMetricChips"/> (case-insensitive deduplication).
    /// </summary>
    /// <param name="metrics">List of metric points extracted from a telegram.</param>
    public void MergeMetricChips(IReadOnlyList<EnOceanMetricPoint> metrics)
    {
        // Check each incoming metric label against the existing collection to avoid duplicates.
        for (int i = 0; i < metrics.Count; i++)
        {
            string label = metrics[i].DisplayName;
            if (string.IsNullOrWhiteSpace(label))
                continue;

            bool exists = false;
            for (int j = 0; j < AvailableMetricChips.Count; j++)
            {
                if (string.Equals(AvailableMetricChips[j], label, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
                AvailableMetricChips.Add(label);
        }
    }

    /// <summary>
    /// Replaces all metric chips on this sender with the distinct names in <paramref name="metricNames"/>.
    /// </summary>
    /// <param name="metricNames">Sequence of metric display names.</param>
    public void ReplaceMetricChips(IEnumerable<string> metricNames)
    {
        // Clear current chips and repopulate using LINQ Distinct with case-insensitive comparison.
        AvailableMetricChips.Clear();
        foreach (string name in metricNames.Distinct(StringComparer.OrdinalIgnoreCase))
            AvailableMetricChips.Add(name);
    }

    /// <summary>
    /// Triggers a live activity pulse animation on the sender card, throttled to at most once every 950 ms.
    /// </summary>
    /// <param name="nowUtc">Current UTC timestamp.</param>
    public void TriggerActivityPulse(DateTime nowUtc)
    {
        // Skip if a pulse happened too recently.
        if (nowUtc - _lastActivityPulseUtc < ActivityPulseThrottle)
            return;

        // Record the pulse timestamp and increment the version counter to fire the UI animation trigger.
        _lastActivityPulseUtc = nowUtc;
        ActivityPulseVersion++;
    }

    /// <summary>
    /// Increments <see cref="LocatePulseVersion"/> to visually highlight this card in the sidebar.
    /// </summary>
    public void TriggerLocatePulse()
    {
        // Incrementing the bound integer causes XAML triggers listening to value changes to replay the highlight animation.
        LocatePulseVersion++;
    }

    /// <summary>
    /// Updates <see cref="LastSeenAgeDisplay"/> and <see cref="IsRecentlyActive"/> relative to <paramref name="nowLocal"/>.
    /// </summary>
    /// <param name="nowLocal">Current local timestamp.</param>
    public void RefreshRelativeTime(DateTime nowLocal)
    {
        // If no packet has ever been recorded, show placeholder dash and mark inactive.
        if (LastSeenLocal == default)
        {
            LastSeenAgeDisplay = "—";
            IsRecentlyActive = false;
            return;
        }

        // Clamp negative elapsed times (due to minor clock differences) to zero.
        TimeSpan elapsed = nowLocal - LastSeenLocal;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        // Consider a sender "recently active" if heard from within the past 5 minutes.
        IsRecentlyActive = elapsed.TotalMinutes <= 5.0;

        // Format compact relative age ("now", "12s", "5m", "2h", "3d").
        if (elapsed.TotalSeconds < 5)
            LastSeenAgeDisplay = "now";
        else if (elapsed.TotalSeconds < 60)
            LastSeenAgeDisplay = $"{(int)elapsed.TotalSeconds}s";
        else if (elapsed.TotalMinutes < 60)
            LastSeenAgeDisplay = $"{(int)elapsed.TotalMinutes}m";
        else if (elapsed.TotalHours < 24)
            LastSeenAgeDisplay = $"{(int)elapsed.TotalHours}h";
        else
            LastSeenAgeDisplay = $"{(int)elapsed.TotalDays}d";
    }

    /// <summary>
    /// Refreshes <see cref="SeriesBrush"/> when the application theme switches between Light and Dark mode.
    /// </summary>
    public void RefreshThemeBrush()
    {
        // Re-fetch the theme-adjusted color for ColorIndex and freeze the new brush.
        SeriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(ColorIndex));
    }

    /// <summary>
    /// Command bound to the Solo button on the sender card.
    /// </summary>
    [RelayCommand]
    private void Solo() => _onSoloRequested?.Invoke(this);

    /// <summary>
    /// Command bound to the Configure/Edit button on the sender card.
    /// </summary>
    [RelayCommand]
    private void Configure() => _onConfigureRequested?.Invoke(this);

    /// <summary>
    /// Formats the numeric RSSI value in dBm and selects the matching quality color brush.
    /// </summary>
    /// <param name="rssi">Signal strength in dBm.</param>
    private void UpdateRssiDisplay(int rssi)
    {
        // Format text with invariant culture and choose green (>= -70), amber (>= -85), or red (< -85).
        RssiDisplay = string.Create(CultureInfo.InvariantCulture, $"{rssi} dBm");
        RssiBrush = rssi >= -70
            ? SignalStrongBrush
            : rssi >= -85
                ? SignalMediumBrush
                : SignalWeakBrush;
    }

    /// <summary>
    /// Creates an immutable, thread-safe WPF <see cref="SolidColorBrush"/> from a <see cref="Color"/>.
    /// </summary>
    /// <param name="color">RGB color value.</param>
    /// <returns>A frozen <see cref="SolidColorBrush"/>.</returns>
    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        // Freeze() prevents further modification so WPF can share the brush safely across threads.
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

