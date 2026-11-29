using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts.Themes;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

public sealed partial class EnOceanSenderViewModel : ObservableObject
{
    private static readonly SolidColorBrush SignalStrongBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush SignalMediumBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush SignalWeakBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly SolidColorBrush SignalUnknownBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x95, 0x9E));

    private static readonly TimeSpan ActivityPulseThrottle = TimeSpan.FromMilliseconds(950);

    private readonly Action<EnOceanSenderViewModel, bool> _onSelectionChanged;
    private readonly Action<EnOceanSenderViewModel>? _onSoloRequested;
    private readonly Action<EnOceanSenderViewModel>? _onConfigureRequested;
    private DateTime _lastActivityPulseUtc = DateTime.MinValue;
    private bool _suppressSelectionCallback;

    public string SenderId { get; }
    public int ColorIndex { get; }

    public ObservableCollection<string> AvailableMetricChips { get; } = new();

    [ObservableProperty] private SolidColorBrush _seriesBrush;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlias))]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(SubtitleId))]
    [NotifyPropertyChangedFor(nameof(ChartSeriesLabel))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _alias = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubtitleId))]
    [NotifyPropertyChangedFor(nameof(EepBadgeText))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _eepProfileId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _eepProfileTitle = string.Empty;

    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private bool _isVisibleInSidebar = true;
    [ObservableProperty] private bool _isVisibleInDirectory = true;
    [ObservableProperty] private bool _isSolo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _lastDongleSerial = string.Empty;

    [ObservableProperty] private string _lastRorgDisplay = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private string _lastSummary = string.Empty;

    [ObservableProperty] private int? _lastRssiDbm;
    [ObservableProperty] private string _rssiDisplay = "—";
    [ObservableProperty] private SolidColorBrush _rssiBrush = SignalUnknownBrush;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PacketCountDisplay))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private int _packetCount;

    [ObservableProperty] private DateTime _lastSeenLocal;
    [ObservableProperty] private string _lastSeenAgeDisplay = "—";
    [ObservableProperty] private bool _isRecentlyActive;
    [ObservableProperty] private int _activityPulseVersion;
    [ObservableProperty] private int _locatePulseVersion;

    public bool HasAlias => !string.IsNullOrWhiteSpace(Alias);
    public string DisplayName => HasAlias ? Alias : SenderId;
    public string SubtitleId => HasAlias ? SenderId : (string.IsNullOrWhiteSpace(EepProfileId) ? "Unnamed sender" : EepProfileId);
    public string ChartSeriesLabel => HasAlias ? Alias : SenderId;
    public string EepBadgeText => string.IsNullOrWhiteSpace(EepProfileId) ? "Unassigned" : EepProfileId;
    public string PacketCountDisplay => $"{PacketCount:N0} pkts";

    public string FullTooltip
    {
        get
        {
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

    public EnOceanSenderViewModel(
        string senderId,
        int colorIndex,
        Action<EnOceanSenderViewModel, bool> onSelectionChanged,
        Action<EnOceanSenderViewModel>? onSoloRequested = null,
        Action<EnOceanSenderViewModel>? onConfigureRequested = null)
    {
        SenderId = EnOceanIdNormalizer.Normalize(senderId);
        ColorIndex = colorIndex;
        _onSelectionChanged = onSelectionChanged ?? throw new ArgumentNullException(nameof(onSelectionChanged));
        _onSoloRequested = onSoloRequested;
        _onConfigureRequested = onConfigureRequested;
        _seriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(colorIndex));
    }

    public void ApplyConfig(EnOceanSenderConfigRecord config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Alias = config.Alias ?? string.Empty;
        Notes = config.Notes ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(config.EepProfileId))
            EepProfileId = config.EepProfileId;
        SetIsSelectedSilently(config.IsSelected);
    }

    public void SetIsSelectedSilently(bool value)
    {
        if (IsSelected == value)
            return;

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

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppressSelectionCallback)
            _onSelectionChanged(this, value);
    }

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
        if (packetIncrement > 0)
            PacketCount += packetIncrement;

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

        if (metrics is not null)
            MergeMetricChips(metrics);

        RefreshRelativeTime(nowLocal);
    }

    public void MergeMetricChips(IReadOnlyList<EnOceanMetricPoint> metrics)
    {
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

    public void ReplaceMetricChips(IEnumerable<string> metricNames)
    {
        AvailableMetricChips.Clear();
        foreach (string name in metricNames.Distinct(StringComparer.OrdinalIgnoreCase))
            AvailableMetricChips.Add(name);
    }

    public void TriggerActivityPulse(DateTime nowUtc)
    {
        if (nowUtc - _lastActivityPulseUtc < ActivityPulseThrottle)
            return;

        _lastActivityPulseUtc = nowUtc;
        ActivityPulseVersion++;
    }

    public void TriggerLocatePulse()
    {
        LocatePulseVersion++;
    }

    public void RefreshRelativeTime(DateTime nowLocal)
    {
        if (LastSeenLocal == default)
        {
            LastSeenAgeDisplay = "—";
            IsRecentlyActive = false;
            return;
        }

        TimeSpan elapsed = nowLocal - LastSeenLocal;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        IsRecentlyActive = elapsed.TotalMinutes <= 5.0;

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

    public void RefreshThemeBrush()
    {
        SeriesBrush = CreateFrozenBrush(RenderResource.Instance.GetSeriesMediaColor(ColorIndex));
    }

    [RelayCommand]
    private void Solo() => _onSoloRequested?.Invoke(this);

    [RelayCommand]
    private void Configure() => _onConfigureRequested?.Invoke(this);

    private void UpdateRssiDisplay(int rssi)
    {
        RssiDisplay = string.Create(CultureInfo.InvariantCulture, $"{rssi} dBm");
        RssiBrush = rssi >= -70
            ? SignalStrongBrush
            : rssi >= -85
                ? SignalMediumBrush
                : SignalWeakBrush;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

