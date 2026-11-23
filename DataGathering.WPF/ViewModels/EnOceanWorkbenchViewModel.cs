using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Pipes;
using DataGathering.WPF.Services;
using UARTLib;

namespace DataGathering.WPF.ViewModels;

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
    public string TimeDisplay => TimestampLocal.ToString("HH:mm:ss.fff");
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

/// <summary>
/// High-performance DolphinView-grade EnOcean workbench ViewModel.
/// Uses lock-free background ingestion + 60ms coalesced UI batch flushing + bounded ring buffer
/// so multi-dongle high-rate traffic never degrades WPF or Vortice chart frame rates.
/// </summary>
public sealed partial class EnOceanWorkbenchViewModel : ObservableObject, IDisposable
{
    private const int MaxStoredRows = 5000;
    private static readonly TimeSpan UiFlushInterval = TimeSpan.FromMilliseconds(60);

    private readonly ICoreServiceClient? _client;
    private readonly IDispatcherService _dispatcher;
    private readonly IPeriodicTimerService _flushTimer;
    private readonly ConcurrentQueue<EnOceanTelegramRow> _incomingQueue = new();
    private readonly List<EnOceanTelegramRow> _allRows = new(1024);
    private readonly Dictionary<string, DongleCardViewModel> _dongleMap = new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;
    private long _totalRxCount;
    private long _totalTxCount;

    public ObservableCollection<DongleCardViewModel> Dongles { get; } = new();
    public BatchObservableCollection<EnOceanTelegramRow> DisplayedTelegrams { get; } = new();
    public ObservableCollection<EepFieldDto> SelectedPacketFields { get; } = new();
    public ObservableCollection<string> DongleFilterOptions { get; } = new() { "All Dongles (*)" };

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

    [ObservableProperty] private bool _isServiceConnected;
    [ObservableProperty] private string _serviceStatusText = "CoreService: Connecting…";
    [ObservableProperty] private string _androidSyncSummary = "Android Sync: —";
    [ObservableProperty] private bool _isCapturePaused;
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private string _selectedDongleFilter = "All Dongles (*)";
    [ObservableProperty] private DongleCardViewModel? _selectedDongle;
    [ObservableProperty] private EnOceanTelegramRow? _selectedTelegram;
    [ObservableProperty] private EepProfileInfo? _selectedAssignProfile;
    [ObservableProperty] private long _rxCountDisplay;
    [ObservableProperty] private long _txCountDisplay;
    [ObservableProperty] private bool _isTransmitDrawerExpanded = true;
    [ObservableProperty] private int _selectedTransmitTabIndex;
    [ObservableProperty] private string _lastCommandResultText = "Ready to transmit ERP1 / ERP2 / ESP3";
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
        IPeriodicTimerService? flushTimer = null)
    {
        _client = client;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _flushTimer = flushTimer ?? new WpfPeriodicTimerService();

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
            _client.Disconnected += OnPipeDisconnected;
        }

        _flushTimer.Start(UiFlushInterval, FlushIncomingQueueAsync);
    }

    partial void OnSelectedErp1PresetChanged(Erp1PresetItem? value)
    {
        if (value is null) return;
        Erp1RorgHex = value.Rorg.ToString("X2");
        Erp1PayloadHex = value.PayloadHex;
        Erp1StatusHex = value.Status.ToString("X2");
    }

    partial void OnSelectedEsp3CommandChanged(Esp3CommandDescriptor? value)
    {
        if (value is null) return;
        Esp3ParametersHex = value.DefaultParametersHex;
    }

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

    partial void OnFilterTextChanged(string value) => RebuildFilteredView();
    partial void OnSelectedDongleFilterChanged(string value) => RebuildFilteredView();

    [RelayCommand]
    public async Task ConnectAndRefreshAsync()
    {
        if (_client is null)
        {
            ServiceStatusText = "CoreService: Offline (no client)";
            IsServiceConnected = false;
            return;
        }

        try
        {
            if (!_client.IsConnected)
            {
                ServiceStatusText = "CoreService: Connecting…";
                await _client.ConnectAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }

            await _client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard }).ConfigureAwait(false);
            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            var sync = await _client.GetSyncStatusAsync().ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                IsServiceConnected = true;
                ServiceStatusText = $"CoreService Connected · {devices.Count} dongle(s)";
                UpdateAndroidSyncLabel(sync);
                SyncDongleList(devices);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                IsServiceConnected = false;
                ServiceStatusText = $"CoreService Offline ({ex.Message})";
            }).ConfigureAwait(false);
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
                ServiceStatusText = $"CoreService Connected · {devices.Count} dongle(s)";
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SetCommandFeedback(false, $"Scan failed: {ex.Message}");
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
            SetCommandFeedback(false, $"Control error on {dongle.SerialNumber}: {ex.Message}");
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
            SetCommandFeedback(false, $"Disconnect error: {ex.Message}");
        }
    }

    [RelayCommand]
    private void TogglePause() => IsCapturePaused = !IsCapturePaused;

    [RelayCommand]
    private void ClearLog()
    {
        while (_incomingQueue.TryDequeue(out _)) { }
        _allRows.Clear();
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

        // Re-decode selected packet immediately with the newly assigned EEP profile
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

                    RebuildFilteredView();
                    SetCommandFeedback(true, $"Assigned {SelectedAssignProfile.ProfileId} to sender {SelectedTelegram.SenderHex}");
                }
            }
            catch (Exception ex)
            {
                SetCommandFeedback(false, $"EEP decode failed: {ex.Message}");
            }
        }
    }

    [RelayCommand]
    private async Task SendErp1Async()
    {
        if (!EnsureTargetDongle(out string serial)) return;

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
            SetCommandFeedback(false, $"ERP1 TX failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SendErp2Async()
    {
        if (!EnsureTargetDongle(out string serial)) return;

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
            SetCommandFeedback(false, $"ERP2 TX failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SendEsp3CommandAsync()
    {
        if (!EnsureTargetDongle(out string serial)) return;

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
            SetCommandFeedback(false, $"ESP3 command failed: {ex.Message}");
        }
    }

    private bool EnsureTargetDongle(out string serial)
    {
        serial = SelectedDongle?.SerialNumber ?? Dongles.FirstOrDefault()?.SerialNumber ?? string.Empty;
        if (_client is null || !_client.IsConnected)
        {
            SetCommandFeedback(false, "Not connected to DataGathering.CoreService.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(serial))
        {
            SetCommandFeedback(false, "No EnOcean FTDI dongle connected.");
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
        });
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

    private static EnOceanTelegramRow ToRow(Esp3PacketDto dto) => new()
    {
        TimestampLocal = dto.TimestampUtc.ToLocalTime(),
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

            _allRows.AddRange(drained);
            if (_allRows.Count > MaxStoredRows)
            {
                int overflow = _allRows.Count - MaxStoredRows;
                _allRows.RemoveRange(0, overflow);
                RebuildFilteredView();
                return;
            }

            var matched = new List<EnOceanTelegramRow>(drained.Count);
            foreach (var r in drained)
            {
                if (MatchesFilter(r))
                    matched.Add(r);
            }

            if (matched.Count > 0)
            {
                if (DisplayedTelegrams.Count + matched.Count > MaxStoredRows)
                    RebuildFilteredView();
                else
                    DisplayedTelegrams.AddRange(matched);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private void RebuildFilteredView()
    {
        var filtered = new List<EnOceanTelegramRow>(_allRows.Count);
        foreach (var r in _allRows)
        {
            if (MatchesFilter(r))
                filtered.Add(r);
        }
        DisplayedTelegrams.ReplaceAll(filtered);
    }

    private bool MatchesFilter(EnOceanTelegramRow row)
    {
        if (!string.IsNullOrEmpty(SelectedDongleFilter) &&
            !SelectedDongleFilter.StartsWith("All Dongles", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(row.SerialNumber, SelectedDongleFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(FilterText))
            return true;

        string q = FilterText.Trim();
        return row.SenderHex.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.ProfileId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.Summary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.RorgDisplay.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.SerialNumber.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.DataHex.Contains(q, StringComparison.OrdinalIgnoreCase);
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
            ServiceStatusText = $"CoreService Connected · {Dongles.Count} dongle(s)";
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
            ServiceStatusText = $"CoreService Connected · {Dongles.Count} dongle(s)";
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
        SetCommandFeedback(false, $"Dongle {serial} error: {error}");

    private void OnPipeAndroidSyncUpdated(AndroidSyncStatusDto status) =>
        _ = _dispatcher.InvokeAsync(() => UpdateAndroidSyncLabel(status));

    private void UpdateAndroidSyncLabel(AndroidSyncStatusDto status)
    {
        AndroidSyncSummary = status.LastSyncUtc.HasValue
            ? $"Android Sync: {status.TotalSyncedTelegrams:N0} pkts ({status.LastSyncUtc.Value.ToLocalTime():HH:mm:ss})"
            : $"Android Sync: {(status.IsRunning ? $"Port {status.HttpPort}" : "Standby")} ({status.TotalSyncedTelegrams:N0})";
    }

    private void OnPipeDisconnected()
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            IsServiceConnected = false;
            ServiceStatusText = "CoreService Disconnected — click Reconnect";
        });
    }

    private static string CleanHex(string? input) =>
        string.IsNullOrWhiteSpace(input)
            ? string.Empty
            : input.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _flushTimer.Dispose();

        if (_client is not null)
        {
            _client.Esp3PacketReceived -= OnPipePacketReceived;
            _client.Esp3PacketSent -= OnPipePacketSent;
            _client.DeviceConnected -= OnPipeDeviceConnected;
            _client.DeviceDisconnected -= OnPipeDeviceDisconnected;
            _client.DeviceStatusChanged -= OnPipeDeviceStatusChanged;
            _client.DeviceError -= OnPipeDeviceError;
            _client.AndroidSyncUpdated -= OnPipeAndroidSyncUpdated;
            _client.Disconnected -= OnPipeDisconnected;
        }
    }
}

