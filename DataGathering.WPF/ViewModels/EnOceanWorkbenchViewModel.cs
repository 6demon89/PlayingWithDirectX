using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using Microsoft.Win32;
using UARTLib;
using UARTLib.Protocols;

namespace DataGathering.WPF.ViewModels;

public enum NotificationSeverity
{
    Info,
    Warning,
    Error
}

public sealed partial class DongleCardViewModel : ObservableObject
{
    public string SerialNumber { get; }

    [ObservableProperty] private string _appName = string.Empty;
    [ObservableProperty] private string _deviceFamily = string.Empty;
    [ObservableProperty] private string _frequency = string.Empty;
    [ObservableProperty] private string _protocol = string.Empty;
    [ObservableProperty] private string _eurId = string.Empty;
    [ObservableProperty] private string _baseId = string.Empty;
    [ObservableProperty] private string _appVersion = string.Empty;
    [ObservableProperty] private string _ftdiDeviceType = string.Empty;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private long _rxPacketCount;
    [ObservableProperty] private long _txPacketCount;
    [ObservableProperty] private bool _isSelected;

    public string BandAndProtocol => $"{Frequency} · {Protocol}";
    public string MetaLine => string.IsNullOrEmpty(BaseId) ? $"EURID {EurId}" : $"Base {BaseId} · EURID {EurId}";

    public DongleCardViewModel(DongleInfoDto dto)
    {
        SerialNumber = dto.SerialNumber;
        UpdateFrom(dto);
    }

    public void UpdateFrom(DongleInfoDto dto)
    {
        AppName = dto.AppName;
        DeviceFamily = dto.DeviceFamily;
        Frequency = dto.Frequency;
        Protocol = dto.Protocol;
        EurId = dto.EurID;
        BaseId = dto.BaseId;
        AppVersion = dto.AppVersion;
        FtdiDeviceType = dto.FtdiDeviceType;
        IsConnected = dto.IsConnected;
        IsStreaming = dto.IsStreaming;
        RxPacketCount = dto.RxPacketCount;
        TxPacketCount = dto.TxPacketCount;
        OnPropertyChanged(nameof(BandAndProtocol));
        OnPropertyChanged(nameof(MetaLine));
    }
}

public sealed class EnOceanTelegramRow
{
    public DateTime TimestampLocal { get; init; }
    public string TimeDisplay { get; init; } = string.Empty;
    public string Direction { get; init; } = "RX";
    public bool IsTx => string.Equals(Direction, "TX", StringComparison.OrdinalIgnoreCase);
    public string SerialNumber { get; init; } = string.Empty;
    public string Protocol { get; init; } = "ESP3";
    public byte PacketType { get; init; }
    public string PacketTypeName { get; init; } = string.Empty;
    public string RorgDisplay { get; init; } = string.Empty;
    public string SenderHex { get; init; } = string.Empty;
    public string DestinationHex { get; init; } = "FFFFFFFF";
    public string ProfileId { get; set; } = string.Empty;
    public string ProfileTitle { get; set; } = string.Empty;
    public string RssiDisplay { get; init; } = "—";
    public string Summary { get; set; } = string.Empty;
    public string DataHex { get; init; } = string.Empty;
    public string OptionalDataHex { get; init; } = string.Empty;
    public string RawFrameHex { get; init; } = string.Empty;
    public bool IsTeachIn { get; init; }
    public List<EepFieldDto> DecodedFields { get; set; } = new();
}

public sealed record Erp1PresetItem(string Name, byte Rorg, string PayloadHex, byte Status, string ProfileId);

public sealed partial class CommandParameterInputViewModel : ObservableObject
{
    private readonly Action _onChanged;

    public string Name { get; }
    public string Description { get; }
    public string Target { get; }
    public string Type { get; }
    public int? ByteLength { get; }
    public IReadOnlyList<KeyValuePair<string, string>> Options { get; }
    public bool IsEnum => Options.Count > 0;

    [ObservableProperty] private string _valueText;
    [ObservableProperty] private KeyValuePair<string, string>? _selectedOption;

    public CommandParameterInputViewModel(CommandParameterDefinition def, Action onChanged)
    {
        _onChanged = onChanged;
        Name = def.Name;
        Description = def.Description;
        Target = def.Target;
        Type = def.Type;
        ByteLength = def.ByteLength;
        Options = def.Options is not null
            ? def.Options.ToList()
            : Array.Empty<KeyValuePair<string, string>>();
        _valueText = def.DefaultValue ?? string.Empty;

        if (Options.Count > 0)
        {
            var match = Options.FirstOrDefault(o => string.Equals(o.Key, _valueText, StringComparison.OrdinalIgnoreCase));
            _selectedOption = string.IsNullOrEmpty(match.Key) ? Options[0] : match;
            if (string.IsNullOrEmpty(_valueText))
                _valueText = _selectedOption.Value.Key;
        }
    }

    partial void OnSelectedOptionChanged(KeyValuePair<string, string>? value)
    {
        if (value.HasValue && !string.Equals(ValueText, value.Value.Key, StringComparison.OrdinalIgnoreCase))
            ValueText = value.Value.Key;
    }

    partial void OnValueTextChanged(string value) => _onChanged();
}

/// <summary>
/// High-performance DolphinView-grade EnOcean workbench ViewModel.
/// Uses lock-free background ingestion, 60ms coalesced UI batch flushing, an O(1) bounded ring buffer,
/// debounced off-thread filtering, live hex validation, and plain-English guidance for newer users.
/// </summary>
public sealed partial class EnOceanWorkbenchViewModel : ObservableObject, IDisposable
{
    private const int MaxStoredRows = 5000;
    private const int FilterDebounceMs = 120;
    private const int AsyncFilterThreshold = 256;
    private static readonly TimeSpan UiFlushInterval = TimeSpan.FromMilliseconds(60);

    private readonly ICoreServiceClient? _client;
    private readonly IDispatcherService _dispatcher;
    private readonly IPeriodicTimerService _flushTimer;
    private readonly ICsvExportService? _csvExportService;
    private readonly Action? _openSetupGuide;
    private readonly ConcurrentQueue<EnOceanTelegramRow> _incomingQueue = new();
    private readonly Dictionary<string, DongleCardViewModel> _dongleMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _disposeCts = new();
    private CancellationTokenSource? _filterCts;
    private ProtocolDefinition _activeProtocol = ProtocolDefinitionLoader.Default;
    private bool _suppressParameterSync;
    private int _disposed;
    private int _isConnecting;
    private int _isAutoReconnecting;
    private long _totalRxCount;
    private long _totalTxCount;

    public event Action? ServiceConnected;

    public ObservableCollection<DongleCardViewModel> Dongles { get; } = new();
    public BoundedLogCollection<EnOceanTelegramRow> DisplayedTelegrams { get; } = new(MaxStoredRows);
    public ObservableCollection<EepFieldDto> SelectedPacketFields { get; } = new();
    public ObservableCollection<string> DongleFilterOptions { get; } = new() { "All Dongles (*)" };

    // JSON-Driven Protocol State & Dynamic Command Catalog
    public ObservableCollection<ProtocolProfileInfoDto> AvailableProtocols { get; } = new();
    public ObservableCollection<string> CommandCategories { get; } = new() { "All" };
    public ObservableCollection<ProtocolCommandDefinition> FilteredProtocolCommands { get; } = new();
    public ObservableCollection<CommandParameterInputViewModel> ActiveCommandParameters { get; } = new();

    [ObservableProperty] private ProtocolProfileInfoDto? _selectedProtocolProfile;
    [ObservableProperty] private string _activeProtocolName = string.Empty;
    [ObservableProperty] private string _activeProtocolBadge = string.Empty;
    [ObservableProperty] private string _activeProtocolDescription = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTransmitTabHelp))]
    private bool _supportsErpTabs = true;
    [ObservableProperty] private string _selectedCommandCategory = "All";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTextProtocolCommand))]
    [NotifyPropertyChangedFor(nameof(HasCommandPresets))]
    private ProtocolCommandDefinition? _selectedProtocolCommand;
    [ObservableProperty] private CommandPresetDefinition? _selectedCommandPreset;
    [ObservableProperty] private string _protocolParametersHex = string.Empty;
    [ObservableProperty] private string _protocolOptionalHex = string.Empty;
    [ObservableProperty] private string _protocolRawFrameHex = string.Empty;
    [ObservableProperty] private string _protocolTextCommand = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProtocolCommandError))]
    private string _protocolCommandValidationError = string.Empty;

    public bool HasProtocolCommandError => !string.IsNullOrEmpty(ProtocolCommandValidationError);
    public bool IsTextProtocolCommand => SelectedProtocolCommand is not null && !string.IsNullOrWhiteSpace(SelectedProtocolCommand.TextCommand);
    public bool HasCommandParameters => ActiveCommandParameters.Count > 0;
    public bool HasCommandPresets => SelectedProtocolCommand?.Presets.Count > 0;

    public IReadOnlyList<EepProfileInfo> AvailableEepProfiles => EepRegistry.SupportedProfiles;
    public IReadOnlyList<Esp3CommandDescriptor> AvailableEsp3Commands => Esp3CommandFactory.AllCommonCommands;

    public IReadOnlyList<Erp1PresetItem> Erp1Presets { get; } = new Erp1PresetItem[]
    {
        new("Rocker Switch AI Pressed (F6-02-01)", 0xF6, "10", 0x30, "F6-02-01"),
        new("Rocker Switch AO Pressed (F6-02-01)", 0xF6, "30", 0x30, "F6-02-01"),
        new("Rocker Switch Released (F6-02-01)", 0xF6, "00", 0x20, "F6-02-01"),
        new("Door/Window Contact Closed (D5-00-01)", 0xD5, "09", 0x00, "D5-00-01"),
        new("Door/Window Contact Open (D5-00-01)", 0xD5, "08", 0x00, "D5-00-01"),
        new("Temperature 22.5°C (A5-02-05)", 0xA5, "00007008", 0x00, "A5-02-05"),
        new("Temp 20°C + Hum 50% (A5-04-01)", 0xA5, "007D7D0A", 0x00, "A5-04-01"),
        new("D2-01 Switch Output ON 100% (D2-01-01)", 0xD2, "010064", 0x00, "D2-01-01"),
        new("D2-01 Switch Output OFF 0% (D2-01-01)", 0xD2, "010000", 0x00, "D2-01-01")
    };

    // Compact top-bar connection pill
    [ObservableProperty] private bool _isServiceConnected;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReconnect))]
    private bool _isBusyConnecting;
    public bool CanReconnect => !IsBusyConnecting;
    [ObservableProperty] private string _servicePillText = "Offline";
    [ObservableProperty] private string _servicePillTooltip = "DataGathering.CoreService NamedPipe status";
    [ObservableProperty] private string _androidSyncSummary = "Sync: —";

    // Dedicated Fluent InfoBar notification banner
    [ObservableProperty] private bool _isNotificationVisible;
    [ObservableProperty] private string _notificationTitle = string.Empty;
    [ObservableProperty] private string _notificationMessage = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotificationError))]
    [NotifyPropertyChangedFor(nameof(IsNotificationWarning))]
    private NotificationSeverity _notificationSeverity = NotificationSeverity.Info;
    [ObservableProperty] private bool _showNotificationRetry;

    public bool IsNotificationError => NotificationSeverity == NotificationSeverity.Error;
    public bool IsNotificationWarning => NotificationSeverity == NotificationSeverity.Warning;

    // Layout & Capture state
    [ObservableProperty] private bool _isCapturePaused;
    [ObservableProperty] private bool _isAutoScrollEnabled = true;
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private string _selectedDongleFilter = "All Dongles (*)";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetDongleSummary))]
    private DongleCardViewModel? _selectedDongle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTelegram))]
    [NotifyPropertyChangedFor(nameof(SelectedPacketGuidance))]
    private EnOceanTelegramRow? _selectedTelegram;

    [ObservableProperty] private EepProfileInfo? _selectedAssignProfile;
    [ObservableProperty] private long _rxCountDisplay;
    [ObservableProperty] private long _txCountDisplay;
    [ObservableProperty] private bool _isInspectorExpanded = true;
    [ObservableProperty] private bool _isTransmitDrawerExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsErp1TabSelected))]
    [NotifyPropertyChangedFor(nameof(IsErp2TabSelected))]
    [NotifyPropertyChangedFor(nameof(IsEsp3TabSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveTransmitTabHelp))]
    private int _selectedTransmitTabIndex;

    public bool IsErp1TabSelected => SelectedTransmitTabIndex == 0;
    public bool IsErp2TabSelected => SelectedTransmitTabIndex == 1;
    public bool IsEsp3TabSelected => SelectedTransmitTabIndex == 2;
    public bool HasSelectedTelegram => SelectedTelegram is not null;

    public string TargetDongleSummary => SelectedDongle is not null
        ? $"Target: {SelectedDongle.SerialNumber} ({SelectedDongle.Frequency})"
        : "Target: No dongle detected";

    public string ActiveTransmitTabHelp => SelectedTransmitTabIndex switch
    {
        0 when SupportsErpTabs => "ERP1: Classic sub-1 GHz telegrams (RPS F6, 1BS D5, 4BS A5, VLD D2). Pick an EEP preset to auto-fill RORG and payload.",
        1 when SupportsErpTabs => "ERP2: Compact sub-1 GHz framing with 3/4/6-byte Originator ID and optional Destination ID.",
        _ => $"{ActiveProtocolName}: Send any JSON-defined device command with structured parameters, presets, or a raw protocol frame."
    };

    public string SelectedPacketGuidance
    {
        get
        {
            if (SelectedTelegram is null)
                return "Click any telegram row in the log to decode its physical fields, inspect raw ESP3 bytes, or assign an EEP profile.";

            if (string.IsNullOrWhiteSpace(SelectedTelegram.ProfileId))
                return "No EEP profile assigned yet for this sender. Select a matching RORG-FUNC-TYPE profile below and click Apply to decode values.";

            return string.IsNullOrWhiteSpace(SelectedTelegram.ProfileTitle)
                ? $"Decoded using EEP {SelectedTelegram.ProfileId} from sender {SelectedTelegram.SenderHex}."
                : $"{SelectedTelegram.ProfileId} — {SelectedTelegram.ProfileTitle}";
        }
    }

    [ObservableProperty] private string _lastCommandResultText = "Ready";
    [ObservableProperty] private bool _lastCommandSucceeded = true;

    // ERP1 Transmit inputs
    [ObservableProperty] private Erp1PresetItem? _selectedErp1Preset;
    [ObservableProperty] private string _erp1RorgHex = "F6";
    [ObservableProperty] private string _erp1PayloadHex = "30";
    [ObservableProperty] private string _erp1SenderIdHex = "FF800001";
    [ObservableProperty] private string _erp1StatusHex = "30";
    [ObservableProperty] private string _erp1OptionalHex = "03FFFFFFFF0000";

    // ERP2 Transmit inputs
    [ObservableProperty] private Erp2TelegramType _erp2TelegramType = Erp2TelegramType.Rps;
    [ObservableProperty] private string _erp2OriginatorIdHex = "FF800001";
    [ObservableProperty] private string _erp2DestinationIdHex = string.Empty;
    [ObservableProperty] private string _erp2PayloadHex = "30";

    // ESP3 Command inputs
    [ObservableProperty] private Esp3CommandDescriptor? _selectedEsp3Command;
    [ObservableProperty] private string _esp3ParametersHex = string.Empty;
    [ObservableProperty] private string _esp3RawFrameHex = string.Empty;
    [ObservableProperty] private bool _awaitEsp3Response = true;

    // Live Hex Validation Feedback
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErp1Error))]
    private string _erp1ValidationError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErp2Error))]
    private string _erp2ValidationError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEsp3Error))]
    private string _esp3ValidationError = string.Empty;

    public bool HasErp1Error => !string.IsNullOrEmpty(Erp1ValidationError);
    public bool HasErp2Error => !string.IsNullOrEmpty(Erp2ValidationError);
    public bool HasEsp3Error => !string.IsNullOrEmpty(Esp3ValidationError);

    public IReadOnlyList<Erp2TelegramType> AvailableErp2Types { get; } = new[]
    {
        Erp2TelegramType.Rps,
        Erp2TelegramType.OneBs,
        Erp2TelegramType.FourBs,
        Erp2TelegramType.Vld,
        Erp2TelegramType.Ute,
        Erp2TelegramType.TeachIn
    };

    public EnOceanWorkbenchViewModel(
        ICoreServiceClient? client,
        IDispatcherService dispatcher,
        IPeriodicTimerService? flushTimer = null,
        ICsvExportService? csvExportService = null,
        Action? openSetupGuide = null)
    {
        _client = client;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _flushTimer = flushTimer ?? new WpfPeriodicTimerService();
        _csvExportService = csvExportService;
        _openSetupGuide = openSetupGuide;

        SelectedEsp3Command = AvailableEsp3Commands[0];
        SelectedErp1Preset = Erp1Presets[0];
        SelectedAssignProfile = AvailableEepProfiles[0];

        if (_client is not null)
        {
            _client.Esp3PacketReceived += OnPipePacketReceived;
            _client.Esp3PacketSent += OnPipePacketSent;
            _client.DeviceConnected += OnPipeDeviceConnected;
            _client.DeviceDisconnected += OnPipeDeviceDisconnected;
            _client.DeviceStatusChanged += OnPipeDeviceStatusChanged;
            _client.DeviceError += OnPipeDeviceError;
            _client.AndroidSyncUpdated += OnPipeAndroidSyncUpdated;
            _client.ProtocolChanged += OnPipeProtocolChanged;
            _client.Disconnected += OnPipeDisconnected;
        }

        LoadLocalProtocolCatalog();
        ApplyProtocolDefinition(_activeProtocol);

        _flushTimer.Start(UiFlushInterval, FlushIncomingQueueAsync);
        ValidateErp1Inputs();
        ValidateErp2Inputs();
        ValidateEsp3Inputs();
        ValidateProtocolCommandInputs();
    }

    partial void OnSelectedErp1PresetChanged(Erp1PresetItem? value)
    {
        if (value is null) return;
        Erp1RorgHex = value.Rorg.ToString("X2");
        Erp1PayloadHex = value.PayloadHex;
        Erp1StatusHex = value.Status.ToString("X2");
    }

    partial void OnErp1RorgHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1PayloadHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1SenderIdHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1StatusHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1OptionalHexChanged(string value) => ValidateErp1Inputs();

    partial void OnErp2OriginatorIdHexChanged(string value) => ValidateErp2Inputs();
    partial void OnErp2DestinationIdHexChanged(string value) => ValidateErp2Inputs();
    partial void OnErp2PayloadHexChanged(string value) => ValidateErp2Inputs();

    partial void OnSelectedEsp3CommandChanged(Esp3CommandDescriptor? value)
    {
        if (value is null) return;
        Esp3ParametersHex = value.DefaultParametersHex;
        ValidateEsp3Inputs();
    }

    partial void OnEsp3ParametersHexChanged(string value) => ValidateEsp3Inputs();
    partial void OnEsp3RawFrameHexChanged(string value) => ValidateEsp3Inputs();

    partial void OnSelectedCommandCategoryChanged(string value) => RefreshFilteredProtocolCommands();

    partial void OnSelectedProtocolCommandChanged(ProtocolCommandDefinition? value)
    {
        RebuildCommandParameterEditors(value);
        ValidateProtocolCommandInputs();
    }

    partial void OnSelectedCommandPresetChanged(CommandPresetDefinition? value)
    {
        if (value is null) return;
        _suppressParameterSync = true;
        try
        {
            ProtocolParametersHex = value.ParametersHex;
            ProtocolOptionalHex = value.OptionalDataHex;
        }
        finally
        {
            _suppressParameterSync = false;
        }
        ValidateProtocolCommandInputs();
    }

    partial void OnProtocolParametersHexChanged(string value) => ValidateProtocolCommandInputs();
    partial void OnProtocolOptionalHexChanged(string value) => ValidateProtocolCommandInputs();
    partial void OnProtocolRawFrameHexChanged(string value) => ValidateProtocolCommandInputs();
    partial void OnProtocolTextCommandChanged(string value) => ValidateProtocolCommandInputs();

    partial void OnSelectedDongleChanged(DongleCardViewModel? value)
    {
        foreach (var d in Dongles)
            d.IsSelected = ReferenceEquals(d, value);

        if (value is not null && !string.IsNullOrWhiteSpace(value.BaseId))
        {
            Erp1SenderIdHex = value.BaseId;
            Erp2OriginatorIdHex = value.BaseId;
        }
    }

    partial void OnSelectedTelegramChanged(EnOceanTelegramRow? value)
    {
        SelectedPacketFields.Clear();
        if (value is null) return;

        foreach (var field in value.DecodedFields)
            SelectedPacketFields.Add(field);

        var matching = AvailableEepProfiles.FirstOrDefault(p =>
            p.ProfileId.Equals(value.ProfileId, StringComparison.OrdinalIgnoreCase));
        if (matching is not null)
            SelectedAssignProfile = matching;
    }

    partial void OnFilterTextChanged(string value) => ScheduleFilter(debounce: true);
    partial void OnSelectedDongleFilterChanged(string value) => ScheduleFilter(debounce: false);

    [RelayCommand]
    private void SelectTransmitTab(string? tabIndex)
    {
        if (int.TryParse(tabIndex, out int idx) && idx >= 0 && idx <= 2)
            SelectedTransmitTabIndex = idx;
    }

    [RelayCommand]
    private void DismissNotification() => IsNotificationVisible = false;

    [RelayCommand]
    private void ToggleInspector() => IsInspectorExpanded = !IsInspectorExpanded;

    [RelayCommand]
    private void OpenSetupGuide() => _openSetupGuide?.Invoke();

    [RelayCommand]
    private void CopySelectedRawFrame()
    {
        if (SelectedTelegram is null || string.IsNullOrWhiteSpace(SelectedTelegram.RawFrameHex))
            return;

        try
        {
            Clipboard.SetText(SelectedTelegram.RawFrameHex);
            SetCommandFeedback(true, "Copied raw ESP3 frame to clipboard");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (_csvExportService is null || DisplayedTelegrams.Count == 0)
            return;

        try
        {
            IReadOnlyList<EnOceanTelegramRow> snapshot = DisplayedTelegrams.CaptureDisplayedSnapshot();
            string? path = await _csvExportService.ExportEnOceanTelegramsAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(path))
                SetCommandFeedback(true, $"Exported {snapshot.Count:N0} EnOcean telegrams");
        }
        catch (Exception ex)
        {
            ReportCommandError("CSV Export Failed", ex.Message);
        }
    }

    [RelayCommand]
    public async Task ConnectAndRefreshAsync()
    {
        if (_client is null)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                IsServiceConnected = false;
                ServicePillText = "Offline";
                ShowNotification(
                    NotificationSeverity.Warning,
                    "CoreService Not Configured",
                    "NamedPipe client is not initialized.",
                    showRetry: false);
            }).ConfigureAwait(false);
            return;
        }

        if (Interlocked.CompareExchange(ref _isConnecting, 1, 0) != 0)
            return;

        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                IsBusyConnecting = true;
                ServicePillText = "Connecting…";
            }).ConfigureAwait(false);

            if (!_client.IsConnected)
                await _client.ConnectAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            await _client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard }).ConfigureAwait(false);
            var activeProtocol = await _client.GetActiveProtocolAsync().ConfigureAwait(false);
            var availableProtocols = await _client.ListProtocolsAsync().ConfigureAwait(false);
            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            var sync = await _client.GetSyncStatusAsync().ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                IsServiceConnected = true;
                ServicePillText = $"Connected · {devices.Count}";
                ServicePillTooltip = $"Connected to DataGathering.CoreService via NamedPipe '{PipeServerNames.PipeName}'.";
                IsNotificationVisible = false;
                SyncProtocolCatalog(availableProtocols, activeProtocol);
                UpdateAndroidSyncLabel(sync);
                SyncDongleList(devices);
            }).ConfigureAwait(false);

            ServiceConnected?.Invoke();
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                IsServiceConnected = false;
                ServicePillText = "Offline (Retrying…)";
                ServicePillTooltip = $"CoreService connection failed: {ex.Message}";
                ShowNotification(
                    NotificationSeverity.Warning,
                    "CoreService Unavailable — Auto-Reconnecting",
                    $"Could not connect to NamedPipe '{PipeServerNames.PipeName}'. Will keep retrying automatically. ({ex.Message})",
                    showRetry: true);
            }).ConfigureAwait(false);
            StartAutoReconnectLoop();
        }
        finally
        {
            Interlocked.Exchange(ref _isConnecting, 0);
            await _dispatcher.InvokeAsync(() => IsBusyConnecting = false).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task ScanDevicesAsync()
    {
        if (_client is null || !_client.IsConnected)
        {
            await ConnectAndRefreshAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            await _client.ScanDevicesAsync().ConfigureAwait(false);
            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                SyncDongleList(devices);
                ServicePillText = $"Connected · {devices.Count}";
                IsNotificationVisible = false;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportCommandError("USB Scan Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void SelectDongle(DongleCardViewModel? dongle)
    {
        if (dongle is not null)
            SelectedDongle = dongle;
    }

    [RelayCommand]
    private async Task ToggleDongleStreamingAsync(DongleCardViewModel? dongle)
    {
        if (_client is null || !_client.IsConnected || dongle is null) return;
        try
        {
            if (dongle.IsStreaming)
                await _client.StopDeviceAsync(dongle.SerialNumber).ConfigureAwait(false);
            else
                await _client.StartDeviceAsync(dongle.SerialNumber).ConfigureAwait(false);

            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() => SyncDongleList(devices)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportCommandError($"Dongle {dongle.SerialNumber}", ex.Message);
        }
    }

    [RelayCommand]
    private async Task DisconnectDongleAsync(DongleCardViewModel? dongle)
    {
        if (_client is null || !_client.IsConnected || dongle is null) return;
        try
        {
            await _client.DisconnectDeviceAsync(dongle.SerialNumber).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportCommandError($"Disconnect {dongle.SerialNumber}", ex.Message);
        }
    }

    [RelayCommand]
    private void TogglePause() => IsCapturePaused = !IsCapturePaused;

    [RelayCommand]
    private void ClearLog()
    {
        CancelPendingFilter();
        while (_incomingQueue.TryDequeue(out _)) { }
        DisplayedTelegrams.Clear();
        SelectedTelegram = null;
        Interlocked.Exchange(ref _totalRxCount, 0);
        Interlocked.Exchange(ref _totalTxCount, 0);
        RxCountDisplay = 0;
        TxCountDisplay = 0;
    }

    [RelayCommand]
    private void ToggleTransmitDrawer() => IsTransmitDrawerExpanded = !IsTransmitDrawerExpanded;

    [RelayCommand]
    private void AssignSelectedEepProfile()
    {
        if (SelectedTelegram is null || SelectedAssignProfile is null) return;
        if (string.IsNullOrWhiteSpace(SelectedTelegram.SenderHex)) return;

        EepRegistry.Default.BindSenderProfile(SelectedTelegram.SenderHex, SelectedAssignProfile.ProfileId);

        if (!string.IsNullOrWhiteSpace(SelectedTelegram.RawFrameHex))
        {
            try
            {
                var parser = new Esp3ParserContext();
                Esp3Packet? parsed = null;
                parser.PacketReceived += (_, p) => parsed = p;
                parser.Feed(Convert.FromHexString(SelectedTelegram.RawFrameHex));

                if (parsed is not null)
                {
                    var decoded = EepRegistry.Default.DecodeEsp3(parsed, SelectedAssignProfile.ProfileId);
                    SelectedTelegram.ProfileId = decoded.ProfileId;
                    SelectedTelegram.ProfileTitle = decoded.ProfileTitle;
                    SelectedTelegram.Summary = decoded.Summary;
                    SelectedTelegram.DecodedFields = decoded.Fields
                        .Select(f => new EepFieldDto { Name = f.Name, Value = f.Value, Unit = f.Unit })
                        .ToList();

                    SelectedPacketFields.Clear();
                    foreach (var f in SelectedTelegram.DecodedFields)
                        SelectedPacketFields.Add(f);

                    OnPropertyChanged(nameof(SelectedPacketGuidance));
                    DisplayedTelegrams.RebuildFilterSynchronously(CreateFilterPredicate());
                    SetCommandFeedback(true, $"Assigned {SelectedAssignProfile.ProfileId} to {SelectedTelegram.SenderHex}");
                }
            }
            catch (Exception ex)
            {
                ReportCommandError("EEP Decode Failed", ex.Message);
            }
        }
    }

    [RelayCommand]
    private async Task SendErp1Async()
    {
        if (!EnsureTargetDongle(out string serial)) return;
        ValidateErp1Inputs();
        if (HasErp1Error)
        {
            ReportCommandError("Invalid ERP1 Hex Input", Erp1ValidationError);
            return;
        }

        try
        {
            byte rorg = Convert.ToByte(CleanHex(Erp1RorgHex), 16);
            byte status = string.IsNullOrWhiteSpace(Erp1StatusHex) ? (byte)0x00 : Convert.ToByte(CleanHex(Erp1StatusHex), 16);
            var sw = Stopwatch.StartNew();

            var resp = await _client!.SendRadioErp1Async(new RadioErp1RequestDto
            {
                SerialNumber = serial,
                Rorg = rorg,
                PayloadHex = CleanHex(Erp1PayloadHex),
                SenderIdHex = CleanHex(Erp1SenderIdHex),
                Status = status,
                OptionalDataHex = string.IsNullOrWhiteSpace(Erp1OptionalHex) ? null : CleanHex(Erp1OptionalHex),
                AwaitResponse = AwaitEsp3Response
            }).ConfigureAwait(false);

            sw.Stop();
            SetCommandFeedback(true, FormatTxResponse($"ERP1 0x{rorg:X2} → {serial}", resp, sw.ElapsedMilliseconds));
        }
        catch (Exception ex)
        {
            ReportCommandError("ERP1 Transmit Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SendErp2Async()
    {
        if (!EnsureTargetDongle(out string serial)) return;
        ValidateErp2Inputs();
        if (HasErp2Error)
        {
            ReportCommandError("Invalid ERP2 Hex Input", Erp2ValidationError);
            return;
        }

        try
        {
            byte[] orig = Convert.FromHexString(CleanHex(Erp2OriginatorIdHex));
            byte[] dest = string.IsNullOrWhiteSpace(Erp2DestinationIdHex)
                ? Array.Empty<byte>()
                : Convert.FromHexString(CleanHex(Erp2DestinationIdHex));
            byte[] payload = Convert.FromHexString(CleanHex(Erp2PayloadHex));

            var erp2Packet = Erp2Telegram.BuildEsp3Packet(Erp2TelegramType, orig, payload, dest);
            var sw = Stopwatch.StartNew();

            var resp = await _client!.SendRadioErp2Async(new RadioErp2RequestDto
            {
                SerialNumber = serial,
                PayloadHex = Convert.ToHexString(erp2Packet.Data),
                OptionalDataHex = Convert.ToHexString(erp2Packet.OptionalData),
                AwaitResponse = AwaitEsp3Response
            }).ConfigureAwait(false);

            sw.Stop();
            SetCommandFeedback(true, FormatTxResponse($"ERP2 {Erp2TelegramType} → {serial}", resp, sw.ElapsedMilliseconds));
        }
        catch (Exception ex)
        {
            ReportCommandError("ERP2 Transmit Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SendEsp3CommandAsync()
    {
        if (!EnsureTargetDongle(out string serial)) return;
        ValidateEsp3Inputs();
        if (HasEsp3Error)
        {
            ReportCommandError("Invalid ESP3 Hex Input", Esp3ValidationError);
            return;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            Esp3PacketDto? resp;

            if (!string.IsNullOrWhiteSpace(Esp3RawFrameHex))
            {
                resp = await _client!.SendEsp3Async(new SendEsp3RequestDto
                {
                    SerialNumber = serial,
                    RawFrameHex = CleanHex(Esp3RawFrameHex),
                    AwaitResponse = AwaitEsp3Response
                }).ConfigureAwait(false);
                sw.Stop();
                SetCommandFeedback(true, FormatTxResponse($"Raw ESP3 → {serial}", resp, sw.ElapsedMilliseconds));
            }
            else if (SelectedEsp3Command is not null)
            {
                resp = await _client!.SendCommonCommandAsync(new CommonCommandRequestDto
                {
                    SerialNumber = serial,
                    CommandCode = (byte)SelectedEsp3Command.Command,
                    ParametersHex = string.IsNullOrWhiteSpace(Esp3ParametersHex) ? null : CleanHex(Esp3ParametersHex),
                    AwaitResponse = AwaitEsp3Response
                }).ConfigureAwait(false);
                sw.Stop();
                SetCommandFeedback(true, FormatTxResponse($"{SelectedEsp3Command.Name} → {serial}", resp, sw.ElapsedMilliseconds));
            }
        }
        catch (Exception ex)
        {
            ReportCommandError("ESP3 Command Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task LoadProtocolJsonAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load Device & Protocol JSON Profile",
            Filter = "Protocol JSON (*.json)|*.json|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (Directory.Exists(ProtocolDefinitionLoader.DefaultProtocolsDirectory))
            dialog.InitialDirectory = ProtocolDefinitionLoader.DefaultProtocolsDirectory;

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var def = ProtocolDefinitionLoader.LoadFromFile(dialog.FileName);
            string json = ProtocolDefinitionLoader.SerializeToJson(def);

            if (_client is { IsConnected: true })
            {
                var info = await _client.LoadProtocolAsync(new LoadProtocolRequestDto
                {
                    FilePath = dialog.FileName,
                    ProtocolJson = json,
                    RescanDevices = true
                }).ConfigureAwait(false);

                var allProtos = await _client.ListProtocolsAsync().ConfigureAwait(false);
                var devices = await _client.GetDevicesAsync().ConfigureAwait(false);

                await _dispatcher.InvokeAsync(() =>
                {
                    SyncProtocolCatalog(allProtos, info);
                    SyncDongleList(devices);
                    SetCommandFeedback(true, $"Loaded '{def.Name}' ({devices.Count} device(s) matched)");
                }).ConfigureAwait(false);
            }
            else
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    ApplyProtocolDefinition(def);
                    SetCommandFeedback(true, $"Loaded '{def.Name}' locally (CoreService offline)");
                }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            ReportCommandError("Failed to Load Protocol JSON", ex.Message);
        }
    }

    [RelayCommand]
    private void ExportProtocolJson()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Active Protocol JSON Profile",
            Filter = "Protocol JSON (*.json)|*.json",
            FileName = $"{_activeProtocol.Id}.protocol.json"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            ProtocolDefinitionLoader.SaveToFile(_activeProtocol, dialog.FileName);
            SetCommandFeedback(true, $"Exported protocol JSON to {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            ReportCommandError("Failed to Export Protocol JSON", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ApplySelectedProtocolProfileAsync()
    {
        if (SelectedProtocolProfile is null)
            return;

        try
        {
            if (_client is { IsConnected: true })
            {
                var info = await _client.LoadProtocolAsync(new LoadProtocolRequestDto
                {
                    FilePath = string.IsNullOrWhiteSpace(SelectedProtocolProfile.FilePath)
                        ? SelectedProtocolProfile.Id
                        : SelectedProtocolProfile.FilePath,
                    ProtocolJson = SelectedProtocolProfile.ProtocolJson,
                    RescanDevices = true
                }).ConfigureAwait(false);

                var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() =>
                {
                    ApplyProtocolProfileDto(info);
                    SyncDongleList(devices);
                    SetCommandFeedback(true, $"Switched to '{info.Name}' ({devices.Count} device(s))");
                }).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(SelectedProtocolProfile.ProtocolJson))
            {
                var def = ProtocolDefinitionLoader.LoadFromJson(SelectedProtocolProfile.ProtocolJson);
                ApplyProtocolDefinition(def);
                SetCommandFeedback(true, $"Loaded '{def.Name}' locally");
            }
            else if (!string.IsNullOrWhiteSpace(SelectedProtocolProfile.FilePath) && File.Exists(SelectedProtocolProfile.FilePath))
            {
                var def = ProtocolDefinitionLoader.LoadFromFile(SelectedProtocolProfile.FilePath);
                ApplyProtocolDefinition(def);
                SetCommandFeedback(true, $"Loaded '{def.Name}' locally");
            }
        }
        catch (Exception ex)
        {
            ReportCommandError("Protocol Switch Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SendProtocolCommandAsync()
    {
        if (!EnsureTargetDongle(out string serial)) return;
        ValidateProtocolCommandInputs();
        if (HasProtocolCommandError)
        {
            ReportCommandError("Invalid Protocol Command Input", ProtocolCommandValidationError);
            return;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            Esp3PacketDto? resp;

            if (!string.IsNullOrWhiteSpace(ProtocolRawFrameHex))
            {
                resp = await _client!.SendProtocolCommandAsync(new ProtocolCommandRequestDto
                {
                    SerialNumber = serial,
                    RawFrameHex = CleanHex(ProtocolRawFrameHex),
                    AwaitResponse = AwaitEsp3Response
                }).ConfigureAwait(false);
                sw.Stop();
                SetCommandFeedback(true, FormatTxResponse($"Raw {_activeProtocol.Name} → {serial}", resp, sw.ElapsedMilliseconds));
            }
            else if (SelectedProtocolCommand is not null)
            {
                bool isText = !string.IsNullOrWhiteSpace(SelectedProtocolCommand.TextCommand);
                resp = await _client!.SendProtocolCommandAsync(new ProtocolCommandRequestDto
                {
                    SerialNumber = serial,
                    CommandId = isText ? null : SelectedProtocolCommand.Id,
                    TextCommand = isText ? ProtocolTextCommand : null,
                    ParametersHex = isText || string.IsNullOrWhiteSpace(ProtocolParametersHex) ? null : CleanHex(ProtocolParametersHex),
                    OptionalDataHex = string.IsNullOrWhiteSpace(ProtocolOptionalHex) ? null : CleanHex(ProtocolOptionalHex),
                    AwaitResponse = AwaitEsp3Response,
                    TimeoutMs = SelectedProtocolCommand.TimeoutMs > 0 ? SelectedProtocolCommand.TimeoutMs : 1000
                }).ConfigureAwait(false);
                sw.Stop();
                SetCommandFeedback(true, FormatTxResponse($"{SelectedProtocolCommand.Name} → {serial}", resp, sw.ElapsedMilliseconds));
            }
        }
        catch (Exception ex)
        {
            ReportCommandError("Protocol Command Failed", ex.Message);
        }
    }

    private void ValidateErp1Inputs()
    {
        if (!ValidateHex(Erp1RorgHex, [1], allowEmpty: false, out string err))
            Erp1ValidationError = $"RORG: {err}";
        else if (!ValidateHex(Erp1PayloadHex, null, allowEmpty: false, out err))
            Erp1ValidationError = $"Payload: {err}";
        else if (!ValidateHex(Erp1SenderIdHex, [4], allowEmpty: false, out err))
            Erp1ValidationError = $"Sender ID: {err}";
        else if (!ValidateHex(Erp1StatusHex, [1], allowEmpty: true, out err))
            Erp1ValidationError = $"Status: {err}";
        else if (!ValidateHex(Erp1OptionalHex, [7], allowEmpty: true, out err))
            Erp1ValidationError = $"Optional: {err}";
        else
            Erp1ValidationError = string.Empty;
    }

    private void ValidateErp2Inputs()
    {
        if (!ValidateHex(Erp2OriginatorIdHex, [3, 4, 6], allowEmpty: false, out string err))
            Erp2ValidationError = $"Originator ID: {err}";
        else if (!ValidateHex(Erp2DestinationIdHex, [4], allowEmpty: true, out err))
            Erp2ValidationError = $"Destination ID: {err}";
        else if (!ValidateHex(Erp2PayloadHex, null, allowEmpty: false, out err))
            Erp2ValidationError = $"Payload: {err}";
        else
            Erp2ValidationError = string.Empty;
    }

    private void ValidateEsp3Inputs()
    {
        if (!string.IsNullOrWhiteSpace(Esp3RawFrameHex))
        {
            if (!ValidateHex(Esp3RawFrameHex, null, allowEmpty: false, out string err))
                Esp3ValidationError = $"Raw Frame: {err}";
            else if (!CleanHex(Esp3RawFrameHex).StartsWith("55", StringComparison.OrdinalIgnoreCase))
                Esp3ValidationError = "Raw ESP3 frame must start with sync byte 55";
            else
                Esp3ValidationError = string.Empty;
            return;
        }

        if (!ValidateHex(Esp3ParametersHex, null, allowEmpty: true, out string paramErr))
            Esp3ValidationError = $"Parameters: {paramErr}";
        else
            Esp3ValidationError = string.Empty;
    }

    private void ValidateProtocolCommandInputs()
    {
        if (!string.IsNullOrWhiteSpace(ProtocolRawFrameHex))
        {
            if (!ValidateHex(ProtocolRawFrameHex, null, allowEmpty: false, out string err))
                ProtocolCommandValidationError = $"Raw Frame: {err}";
            else
                ProtocolCommandValidationError = string.Empty;
            return;
        }

        if (IsTextProtocolCommand)
        {
            ProtocolCommandValidationError = string.IsNullOrWhiteSpace(ProtocolTextCommand)
                ? "Command text is required"
                : string.Empty;
            return;
        }

        if (!ValidateHex(ProtocolParametersHex, null, allowEmpty: true, out string pErr))
            ProtocolCommandValidationError = $"Parameters: {pErr}";
        else if (!ValidateHex(ProtocolOptionalHex, null, allowEmpty: true, out string oErr))
            ProtocolCommandValidationError = $"Optional: {oErr}";
        else
            ProtocolCommandValidationError = string.Empty;
    }

    private void LoadLocalProtocolCatalog()
    {
        AvailableProtocols.Clear();
        foreach (var (filePath, def) in ProtocolDefinitionLoader.DiscoverProfiles())
        {
            AvailableProtocols.Add(new ProtocolProfileInfoDto
            {
                Id = def.Id,
                Name = def.Name,
                Version = def.Version,
                Vendor = def.Vendor,
                Description = def.Description,
                FilePath = filePath,
                SupportedFtdiChips = def.Hardware.SupportedFtdiChips.ToArray(),
                BaudRate = def.Communication.Uart.BaudRate,
                FramingMode = def.Communication.Framing.Mode.ToString(),
                CommandCount = def.Commands.Count,
                PacketDefinitionCount = def.Packets.Count,
                Tags = def.Tags.ToArray()
            });
        }

        SelectedProtocolProfile = AvailableProtocols.FirstOrDefault(p =>
            string.Equals(p.Id, _activeProtocol.Id, StringComparison.OrdinalIgnoreCase))
            ?? AvailableProtocols.FirstOrDefault();
    }

    private void SyncProtocolCatalog(IReadOnlyList<ProtocolProfileInfoDto> catalog, ProtocolProfileInfoDto active)
    {
        AvailableProtocols.Clear();
        foreach (var item in catalog)
            AvailableProtocols.Add(item);

        if (!string.IsNullOrWhiteSpace(active.Id) &&
            !AvailableProtocols.Any(p => string.Equals(p.Id, active.Id, StringComparison.OrdinalIgnoreCase)))
        {
            AvailableProtocols.Insert(0, active);
        }

        ApplyProtocolProfileDto(active);
    }

    private void ApplyProtocolProfileDto(ProtocolProfileInfoDto info)
    {
        if (!string.IsNullOrWhiteSpace(info.ProtocolJson))
        {
            var def = ProtocolDefinitionLoader.LoadFromJson(info.ProtocolJson);
            ApplyProtocolDefinition(def);
        }

        SelectedProtocolProfile = AvailableProtocols.FirstOrDefault(p =>
            string.Equals(p.Id, info.Id, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyProtocolDefinition(ProtocolDefinition def)
    {
        _activeProtocol = def;
        ActiveProtocolName = def.Name;
        ActiveProtocolDescription = def.Description;
        ActiveProtocolBadge = $"{def.Communication.Uart.BaudRate} bps · {def.Communication.Framing.Mode} · {def.Hardware.SupportedFtdiChips.Count} FTDI chips · {def.Commands.Count} cmds";
        SupportsErpTabs = def.HasTag("erp1") || def.HasTag("erp2");

        if (!SupportsErpTabs)
            SelectedTransmitTabIndex = 2;

        CommandCategories.Clear();
        CommandCategories.Add("All");
        foreach (var cat in def.Commands
                     .Select(c => string.IsNullOrWhiteSpace(c.Category) ? "General" : c.Category)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            CommandCategories.Add(cat);
        }
        SelectedCommandCategory = "All";
        RefreshFilteredProtocolCommands();
        OnPropertyChanged(nameof(ActiveTransmitTabHelp));
    }

    private void RefreshFilteredProtocolCommands()
    {
        FilteredProtocolCommands.Clear();
        string cat = SelectedCommandCategory;
        bool all = string.IsNullOrWhiteSpace(cat) || string.Equals(cat, "All", StringComparison.OrdinalIgnoreCase);

        foreach (var cmd in _activeProtocol.Commands)
        {
            if (all || string.Equals(cmd.Category, cat, StringComparison.OrdinalIgnoreCase))
                FilteredProtocolCommands.Add(cmd);
        }

        SelectedProtocolCommand = FilteredProtocolCommands.FirstOrDefault();
    }

    private void RebuildCommandParameterEditors(ProtocolCommandDefinition? cmd)
    {
        ActiveCommandParameters.Clear();
        SelectedCommandPreset = null;

        if (cmd is null)
        {
            ProtocolParametersHex = string.Empty;
            ProtocolOptionalHex = string.Empty;
            ProtocolTextCommand = string.Empty;
            OnPropertyChanged(nameof(HasCommandParameters));
            return;
        }

        _suppressParameterSync = true;
        try
        {
            foreach (var p in cmd.Parameters)
            {
                ActiveCommandParameters.Add(new CommandParameterInputViewModel(p, SyncParametersToHex));
            }

            ProtocolParametersHex = cmd.DefaultParametersHex ?? string.Empty;
            ProtocolOptionalHex = cmd.DefaultOptionalDataHex ?? string.Empty;
            ProtocolTextCommand = cmd.TextCommand ?? string.Empty;

            if (ActiveCommandParameters.Count > 0 && string.IsNullOrWhiteSpace(ProtocolParametersHex))
                SyncParametersToHex();
        }
        finally
        {
            _suppressParameterSync = false;
        }

        OnPropertyChanged(nameof(HasCommandParameters));
    }

    private void SyncParametersToHex()
    {
        if (_suppressParameterSync || SelectedProtocolCommand is null)
            return;

        var dataSb = new StringBuilder();
        var optSb = new StringBuilder();

        foreach (var p in ActiveCommandParameters)
        {
            string val = CleanHex(p.ValueText);
            if (string.Equals(p.Type, "ascii", StringComparison.OrdinalIgnoreCase))
                val = Convert.ToHexString(Encoding.ASCII.GetBytes(p.ValueText ?? string.Empty));

            if (string.Equals(p.Target, "optional", StringComparison.OrdinalIgnoreCase))
                optSb.Append(val);
            else
                dataSb.Append(val);
        }

        ProtocolParametersHex = dataSb.ToString();
        if (optSb.Length > 0)
            ProtocolOptionalHex = optSb.ToString();
    }

    private void OnPipeProtocolChanged(ProtocolProfileInfoDto info)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            ApplyProtocolProfileDto(info);
            SetCommandFeedback(true, $"Protocol active: {info.Name}");
        });
    }

    private static bool ValidateHex(string? raw, int[]? allowedByteCounts, bool allowEmpty, out string error)
    {
        string cleaned = CleanHex(raw);
        if (cleaned.Length == 0)
        {
            if (allowEmpty)
            {
                error = string.Empty;
                return true;
            }
            error = "required hex bytes";
            return false;
        }

        if ((cleaned.Length & 1) != 0)
        {
            error = "even number of hex digits required";
            return false;
        }

        for (int i = 0; i < cleaned.Length; i++)
        {
            if (!Uri.IsHexDigit(cleaned[i]))
            {
                error = $"invalid hex character '{cleaned[i]}'";
                return false;
            }
        }

        if (allowedByteCounts is not null)
        {
            int byteCount = cleaned.Length / 2;
            bool match = false;
            for (int i = 0; i < allowedByteCounts.Length; i++)
            {
                if (allowedByteCounts[i] == byteCount)
                {
                    match = true;
                    break;
                }
            }
            if (!match)
            {
                error = $"expected {string.Join("/", allowedByteCounts)} byte(s)";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private bool EnsureTargetDongle(out string serial)
    {
        serial = SelectedDongle?.SerialNumber ?? Dongles.FirstOrDefault()?.SerialNumber ?? string.Empty;
        if (_client is null || !_client.IsConnected)
        {
            ReportCommandError("CoreService Offline", "Connect to DataGathering.CoreService before transmitting.", showRetry: true);
            return false;
        }
        if (string.IsNullOrWhiteSpace(serial))
        {
            ReportCommandError("No Dongle Selected", "Plug in an EnOcean FTDI USB dongle and click Scan USB.");
            return false;
        }
        return true;
    }

    private static string FormatTxResponse(string label, Esp3PacketDto? resp, long elapsedMs)
    {
        if (resp is null)
            return $"{label} · Sent ({elapsedMs} ms)";
        return $"{label} · {resp.Summary} ({elapsedMs} ms)";
    }

    private void SetCommandFeedback(bool ok, string message)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            LastCommandSucceeded = ok;
            LastCommandResultText = message;
            if (ok && NotificationSeverity == NotificationSeverity.Error && !ShowNotificationRetry)
                IsNotificationVisible = false;
        });
    }

    private void ReportCommandError(string title, string detail, bool showRetry = false)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            LastCommandSucceeded = false;
            LastCommandResultText = title;
            ShowNotification(NotificationSeverity.Error, title, detail, showRetry);
        });
    }

    private void ShowNotification(NotificationSeverity severity, string title, string message, bool showRetry)
    {
        NotificationSeverity = severity;
        NotificationTitle = title;
        NotificationMessage = message;
        ShowNotificationRetry = showRetry;
        IsNotificationVisible = true;
    }

    private void OnPipePacketReceived(Esp3PacketDto dto)
    {
        Interlocked.Increment(ref _totalRxCount);
        if (IsCapturePaused) return;
        _incomingQueue.Enqueue(ToRow(dto));
    }

    private void OnPipePacketSent(Esp3PacketDto dto)
    {
        Interlocked.Increment(ref _totalTxCount);
        if (IsCapturePaused) return;
        _incomingQueue.Enqueue(ToRow(dto));
    }

    private static EnOceanTelegramRow ToRow(Esp3PacketDto dto)
    {
        DateTime local = dto.TimestampUtc.ToLocalTime();
        return new EnOceanTelegramRow
        {
            TimestampLocal = local,
            TimeDisplay = local.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            Direction = dto.Direction,
            SerialNumber = dto.SerialNumber,
            Protocol = dto.Protocol,
            PacketType = dto.PacketType,
            PacketTypeName = dto.PacketTypeName,
            RorgDisplay = string.IsNullOrEmpty(dto.RorgName) ? dto.PacketTypeName : $"{dto.RorgName} ({dto.RorgHex})",
            SenderHex = dto.SenderHex,
            DestinationHex = dto.DestinationHex,
            ProfileId = dto.ProfileId,
            ProfileTitle = dto.ProfileTitle,
            RssiDisplay = dto.RssiDbm.HasValue ? $"{dto.RssiDbm.Value} dBm" : "—",
            Summary = dto.Summary,
            DataHex = dto.DataHex,
            OptionalDataHex = dto.OptionalDataHex,
            RawFrameHex = dto.RawFrameHex,
            IsTeachIn = dto.IsTeachIn,
            DecodedFields = dto.DecodedFields ?? new List<EepFieldDto>()
        };
    }

    private async Task FlushIncomingQueueAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        long rx = Interlocked.Read(ref _totalRxCount);
        long tx = Interlocked.Read(ref _totalTxCount);

        if (_incomingQueue.IsEmpty && rx == RxCountDisplay && tx == TxCountDisplay)
            return;

        var drained = new List<EnOceanTelegramRow>(128);
        while (drained.Count < 500 && _incomingQueue.TryDequeue(out var row))
            drained.Add(row);

        await _dispatcher.InvokeAsync(() =>
        {
            RxCountDisplay = rx;
            TxCountDisplay = tx;

            if (drained.Count == 0) return;
            DisplayedTelegrams.AppendBatch(drained, CreateFilterPredicate());
        }, cancellationToken).ConfigureAwait(false);
    }

    private Func<EnOceanTelegramRow, bool>? CreateFilterPredicate()
    {
        string dongleFilter = SelectedDongleFilter;
        string query = FilterText.Trim();
        bool hasDongleFilter = !string.IsNullOrEmpty(dongleFilter) &&
                               !dongleFilter.StartsWith("All Dongles", StringComparison.OrdinalIgnoreCase);
        bool hasTextFilter = query.Length > 0;

        if (!hasDongleFilter && !hasTextFilter)
            return null;

        return row => MatchesFilter(row, hasDongleFilter ? dongleFilter : null, query);
    }

    private void ScheduleFilter(bool debounce)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        CancelPendingFilter();

        Func<EnOceanTelegramRow, bool>? predicate = CreateFilterPredicate();
        if (predicate is null)
        {
            DisplayedTelegrams.ApplyFilter(null, 0);
            return;
        }

        if (!debounce && DisplayedTelegrams.TotalCount <= AsyncFilterThreshold)
        {
            DisplayedTelegrams.RebuildFilterSynchronously(predicate);
            return;
        }

        var cts = new CancellationTokenSource();
        _filterCts = cts;
        EnOceanTelegramRow[] snapshot = DisplayedTelegrams.CaptureSnapshot();
        _ = RunFilterAsync(snapshot, predicate, debounce ? FilterDebounceMs : 0, cts.Token);
    }

    private async Task RunFilterAsync(
        EnOceanTelegramRow[] snapshot,
        Func<EnOceanTelegramRow, bool> predicate,
        int delayMs,
        CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, ct).ConfigureAwait(false);

            int[] indices = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var matched = new List<int>(Math.Min(snapshot.Length, 512));
                for (int i = 0; i < snapshot.Length; i++)
                {
                    if ((i & 511) == 0)
                        ct.ThrowIfCancellationRequested();
                    if (predicate(snapshot[i]))
                        matched.Add(i);
                }
                return matched.ToArray();
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            await _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                    return;

                // Reconcile if new items arrived while filtering off-thread
                if (DisplayedTelegrams.TotalCount == snapshot.Length)
                    DisplayedTelegrams.ApplyFilter(indices, indices.Length);
                else
                    DisplayedTelegrams.RebuildFilterSynchronously(predicate);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CancelPendingFilter()
    {
        if (_filterCts is not null)
        {
            _filterCts.Cancel();
            _filterCts.Dispose();
            _filterCts = null;
        }
    }

    private static bool MatchesFilter(EnOceanTelegramRow row, string? dongleSerial, string query)
    {
        if (dongleSerial is not null && !string.Equals(row.SerialNumber, dongleSerial, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrEmpty(query))
            return true;

        return row.SenderHex.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.ProfileId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.RorgDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.SerialNumber.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.DataHex.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void SyncDongleList(IReadOnlyList<DongleInfoDto> devices)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in devices)
        {
            seen.Add(dto.SerialNumber);
            if (_dongleMap.TryGetValue(dto.SerialNumber, out var existing))
            {
                existing.UpdateFrom(dto);
            }
            else
            {
                var card = new DongleCardViewModel(dto);
                _dongleMap[dto.SerialNumber] = card;
                Dongles.Add(card);
                if (!DongleFilterOptions.Contains(dto.SerialNumber))
                    DongleFilterOptions.Add(dto.SerialNumber);
            }
        }

        for (int i = Dongles.Count - 1; i >= 0; i--)
        {
            if (!seen.Contains(Dongles[i].SerialNumber))
            {
                var serial = Dongles[i].SerialNumber;
                _dongleMap.Remove(serial);
                Dongles.RemoveAt(i);
                DongleFilterOptions.Remove(serial);
            }
        }

        if (SelectedDongle is null || !seen.Contains(SelectedDongle.SerialNumber))
            SelectedDongle = Dongles.FirstOrDefault();

        OnPropertyChanged(nameof(TargetDongleSummary));
    }

    private void OnPipeDeviceConnected(DongleInfoDto dto)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (_dongleMap.TryGetValue(dto.SerialNumber, out var existing))
            {
                existing.UpdateFrom(dto);
            }
            else
            {
                var card = new DongleCardViewModel(dto);
                _dongleMap[dto.SerialNumber] = card;
                Dongles.Add(card);
                if (!DongleFilterOptions.Contains(dto.SerialNumber))
                    DongleFilterOptions.Add(dto.SerialNumber);
                SelectedDongle ??= card;
            }
            ServicePillText = $"Connected · {Dongles.Count}";
            OnPropertyChanged(nameof(TargetDongleSummary));
        });
    }

    private void OnPipeDeviceDisconnected(string serial)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (_dongleMap.Remove(serial, out var card))
            {
                Dongles.Remove(card);
                DongleFilterOptions.Remove(serial);
                if (ReferenceEquals(SelectedDongle, card))
                    SelectedDongle = Dongles.FirstOrDefault();
            }
            ServicePillText = $"Connected · {Dongles.Count}";
            OnPropertyChanged(nameof(TargetDongleSummary));
        });
    }

    private void OnPipeDeviceStatusChanged(DongleInfoDto dto)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (_dongleMap.TryGetValue(dto.SerialNumber, out var card))
                card.UpdateFrom(dto);
        });
    }

    private void OnPipeDeviceError(string serial, string error) =>
        ReportCommandError($"Dongle {serial} Error", error);

    private void OnPipeAndroidSyncUpdated(AndroidSyncStatusDto status) =>
        _ = _dispatcher.InvokeAsync(() => UpdateAndroidSyncLabel(status));

    private void UpdateAndroidSyncLabel(AndroidSyncStatusDto status)
    {
        AndroidSyncSummary = status.LastSyncUtc.HasValue
            ? $"Sync: {status.TotalSyncedTelegrams:N0} ({status.LastSyncUtc.Value.ToLocalTime():HH:mm})"
            : $"Sync: {(status.IsRunning ? $":{status.HttpPort}" : "Standby")} ({status.TotalSyncedTelegrams:N0})";
    }

    private void OnPipeDisconnected()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _ = _dispatcher.InvokeAsync(() =>
        {
            IsServiceConnected = false;
            ServicePillText = "Reconnecting…";
            ShowNotification(
                NotificationSeverity.Warning,
                "CoreService Disconnected — Auto-Reconnecting",
                "The NamedPipe connection to DataGathering.CoreService was lost. Reconnecting automatically…",
                showRetry: true);
        });

        StartAutoReconnectLoop();
    }

    private void StartAutoReconnectLoop()
    {
        if (_client is null || Volatile.Read(ref _disposed) != 0)
            return;
        if (Interlocked.CompareExchange(ref _isAutoReconnecting, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            int delaySeconds = 2;
            try
            {
                while (Volatile.Read(ref _disposed) == 0 && !_client.IsConnected)
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), _disposeCts.Token).ConfigureAwait(false);
                    if (Volatile.Read(ref _disposed) != 0 || _client.IsConnected)
                        break;

                    await ConnectAndRefreshAsync().ConfigureAwait(false);
                    if (_client.IsConnected)
                        break;

                    delaySeconds = Math.Min(15, delaySeconds * 2);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Interlocked.Exchange(ref _isAutoReconnecting, 0);
            }
        });
    }

    private static string CleanHex(string? input) =>
        string.IsNullOrWhiteSpace(input)
            ? string.Empty
            : input.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        CancelPendingFilter();
        _disposeCts.Cancel();
        _flushTimer.Dispose();
        _disposeCts.Dispose();

        if (_client is not null)
        {
            _client.Esp3PacketReceived -= OnPipePacketReceived;
            _client.Esp3PacketSent -= OnPipePacketSent;
            _client.DeviceConnected -= OnPipeDeviceConnected;
            _client.DeviceDisconnected -= OnPipeDeviceDisconnected;
            _client.DeviceStatusChanged -= OnPipeDeviceStatusChanged;
            _client.DeviceError -= OnPipeDeviceError;
            _client.AndroidSyncUpdated -= OnPipeAndroidSyncUpdated;
            _client.ProtocolChanged -= OnPipeProtocolChanged;
            _client.Disconnected -= OnPipeDisconnected;
        }
    }
}
