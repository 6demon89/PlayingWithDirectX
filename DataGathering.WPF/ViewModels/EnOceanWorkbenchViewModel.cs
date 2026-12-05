// ============================================================================
// File: EnOceanWorkbenchViewModel.cs
// ============================================================================
// What this file does:
//   Defines the single top-level EnOceanWorkbenchViewModel class for the
//   EnOcean Workbench screen in the WPF desktop application. Think of it as
//   the central "air-traffic controller" for EnOcean hardware, coordinating:
//     - Multi-dongle management (USB/FTDI EnOcean transceivers like USB 300)
//     - Named Pipe RPC client communication with DataGathering.CoreService
//     - Live RX/TX telegram capture, batching, filtering, and EEP decoding
//     - 1-to-1 Sender registry (aliases, notes, EEP profile binding, solo/filter)
//     - Dynamic JSON-driven protocol profile switching & command catalog
//     - Transmit (TX) telegram builders for ERP1, ERP2, ESP3, and custom protocols
//     - SQLite history backfill, CSV export, and chart/summary sub-ViewModels
//
// C# & MVVM concepts used throughout this file:
//   - "ObservableObject" (from CommunityToolkit.Mvvm): base class that notifies
//     the WPF UI whenever a property changes (INotifyPropertyChanged).
//   - "[ObservableProperty]": source-generator attribute on a private field
//     (e.g. "_appName") that auto-generates a public property ("AppName") and
//     optional "On<Name>Changed" partial hook methods at compile time.
//   - "[RelayCommand]": source-generator attribute that wraps a method into an
//     ICommand property (e.g. "ConnectCommand") that WPF Buttons can bind to.
//   - "partial class": splits a class across your code and compiler-generated code.
//   - "sealed": prevents other classes from inheriting from this class.
//   - "IDisposable": releases timers, cancellation tokens, and pipe event
//     subscriptions cleanly when the window closes.
// ============================================================================

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using UARTLib;
using UARTLib.Protocols;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Multi-view EnOcean workbench ViewModel with sub-navigation (Live Feed, Charts, Senders, Dongles, Transmit),
/// noise-reducing sender filtering, persistent 1-to-1 SenderId ↔ Alias configuration, activity/locate animations,
/// dynamic JSON-driven protocol switching, TX telegram builders, SQLite history backfill, CSV export,
/// and hardware-accelerated charts built from persisted + live EnOcean telemetry.
/// </summary>
public sealed partial class EnOceanWorkbenchViewModel : ObservableObject, IDisposable
{
    // Tuning constants for memory bounds, UI responsiveness, and background refresh intervals.
    // "const" values are baked in at compile time; "static readonly" values are initialized once at runtime.
    private const int MaxStoredRows = 5000;
    private const int MaxLiveSamples = 20_000;
    private const int FilterDebounceMs = 120;
    private const int AsyncFilterThreshold = 256;
    private static readonly TimeSpan UiFlushInterval = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan AgeRefreshInterval = TimeSpan.FromSeconds(10);

    // Core dependencies injected via the constructor ("readonly" means they cannot be reassigned after construction).
    // A trailing "?" indicates a nullable reference type (may be null in unit tests or design-time mode).
    private readonly ICoreServiceClient? _client;
    private readonly IDispatcherService _dispatcher;
    private readonly IPeriodicTimerService _flushTimer;
    private readonly ICsvExportService? _csvExportService;
    private readonly IEnOceanDataRepository? _repository;
    private readonly IFileDialogService _fileDialogService;
    private readonly IClipboardService _clipboardService;
    private readonly TimeProvider _timeProvider;
    private readonly Action? _openSetupGuide;

    // Thread-safe queue ("ConcurrentQueue") lets background pipe threads enqueue RX/TX rows safely for the UI timer to drain.
    private readonly ConcurrentQueue<EnOceanTelegramRow> _incomingQueue = new();
    // Lookup dictionaries keyed case-insensitively by Dongle SerialNumber or canonical SenderId.
    private readonly Dictionary<string, DongleCardViewModel> _dongleMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EnOceanSenderViewModel> _senderMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EnOceanSenderConfigRecord> _senderConfigs = new(StringComparer.OrdinalIgnoreCase);
    // In-memory backing stores for historical SQLite samples and live session samples fed to the Charts ViewModel.
    private readonly List<EnOceanTelemetrySample> _storedSamples = new();
    private readonly List<EnOceanTelemetrySample> _liveSamples = new();
    // Deduplication set prevents double-counting samples that exist in both SQLite backfill and live capture.
    private readonly HashSet<string> _seenStoredKeys = new(StringComparer.Ordinal);
    // CancellationTokenSource used to cancel all in-flight async operations when this ViewModel is disposed.
    private readonly CancellationTokenSource _disposeCts = new();
    // Lock object protecting concurrent swaps/cancellations of _historyLoadCts.
    private readonly object _historyCtsSync = new();

    // Mutable runtime state fields.
    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _historyLoadCts;
    // Value tuple storing the active custom chart date range (start, inclusive display end, exclusive query end).
    private (DateTime StartLocal, DateTime ToLocalDisplay, DateTime EndLocalExclusive) _customRange;
    private ProtocolDefinition _activeProtocol = ProtocolDefinitionLoader.Default;
    private DateTime _lastAgeRefreshUtc = DateTime.MinValue;
    private int _samplePingCounter;
    // Re-entrancy guard flags to avoid feedback loops when updating parameter textboxes vs hex strings or aliases.
    private bool _suppressParameterSync;
    private bool _suppressAliasClearFeedback;
    // Interlocked/Volatile integer flags (0 = false, 1 = true) for lock-free thread-safe state transitions.
    private int _initialized;
    private int _disposed;
    private int _isConnecting;
    private int _isAutoReconnecting;
    private long _totalRxCount;
    private long _totalTxCount;

    /// <summary>Event raised when the Named Pipe connection to <c>DataGathering.CoreService</c> succeeds.</summary>
    public event Action? ServiceConnected;

    /// <summary>Child ViewModel managing time-series charts and summary KPIs for EnOcean telemetry.</summary>
    public EnOceanChartViewModel Charts { get; }

    /// <summary>Observable list of attached EnOcean USB dongle cards bound to the Dongles view and top rail.</summary>
    public ObservableCollection<DongleCardViewModel> Dongles { get; } = new();
    /// <summary>Observable directory of discovered or configured EnOcean radio senders (devices/sensors).</summary>
    public ObservableCollection<EnOceanSenderViewModel> Senders { get; } = new();
    /// <summary>Bounded collection of telegram rows currently passing the active feed filters (capped at <see cref="MaxStoredRows"/>).</summary>
    public BoundedLogCollection<EnOceanTelegramRow> DisplayedTelegrams { get; } = new(MaxStoredRows);
    /// <summary>Decoded physical fields for the currently selected telegram row, shown in the packet inspector.</summary>
    public ObservableCollection<EepFieldDto> SelectedPacketFields { get; } = new();
    /// <summary>Dropdown filter options for selecting either all dongles or a specific dongle serial number.</summary>
    public ObservableCollection<string> DongleFilterOptions { get; } = new() { "All Dongles (*)" };

    // JSON-Driven Protocol State & Dynamic Command Catalog
    /// <summary>Protocol profiles loaded from disk/service (e.g., EnOcean ESP3, custom UART protocols).</summary>
    public ObservableCollection<ProtocolProfileInfoDto> AvailableProtocols { get; } = new();
    /// <summary>Category filter chips for the active protocol's command catalog (always starts with <c>"All"</c>).</summary>
    public ObservableCollection<string> CommandCategories { get; } = new() { "All" };
    /// <summary>Subset of protocol commands matching <see cref="SelectedCommandCategory"/>.</summary>
    public ObservableCollection<ProtocolCommandDefinition> FilteredProtocolCommands { get; } = new();
    /// <summary>Dynamic parameter editors generated for the currently selected <see cref="SelectedProtocolCommand"/>.</summary>
    public ObservableCollection<CommandParameterInputViewModel> ActiveCommandParameters { get; } = new();

    // Sub-Navigation State
    /// <summary>
    /// Currently active sub-tab inside the EnOcean Workbench (Live Feed, Charts, Senders, Dongles, or Transmit).
    /// Generates <c>SelectedSubSection</c> and notifies the five boolean tab-selection helper properties.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiveFeedSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsChartsSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsSendersSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsDonglesSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsTransmitSectionSelected))]
    private EnOceanSubSection _selectedSubSection = EnOceanSubSection.LiveFeed;

    /// <summary>Returns <c>true</c> when the Live Feed sub-section is active.</summary>
    public bool IsLiveFeedSectionSelected => SelectedSubSection == EnOceanSubSection.LiveFeed;
    /// <summary>Returns <c>true</c> when the Charts sub-section is active.</summary>
    public bool IsChartsSectionSelected => SelectedSubSection == EnOceanSubSection.Charts;
    /// <summary>Returns <c>true</c> when the Senders directory/config sub-section is active.</summary>
    public bool IsSendersSectionSelected => SelectedSubSection == EnOceanSubSection.Senders;
    /// <summary>Returns <c>true</c> when the Dongles management sub-section is active.</summary>
    public bool IsDonglesSectionSelected => SelectedSubSection == EnOceanSubSection.Dongles;
    /// <summary>Returns <c>true</c> when the Transmit builder sub-section is active.</summary>
    public bool IsTransmitSectionSelected => SelectedSubSection == EnOceanSubSection.Transmit;

    /// <summary>Tracks whether the EnOcean Workbench workspace tab itself is currently visible in the main window.</summary>
    [ObservableProperty] private bool _isWorkspaceActive;
    /// <summary>Indicates whether synthetic sample telemetry data has been loaded for demo/offline chart preview.</summary>
    [ObservableProperty] private bool _isSampleMode;

    // Senders Filtering & 1-to-1 Alias Configuration
    /// <summary>When <c>true</c>, the Live Feed only displays telegrams from checked senders in the Senders rail.</summary>
    [ObservableProperty] private bool _filterFeedBySelectedSenders = true;

    /// <summary>Search query string for filtering the Senders directory by Sender ID, alias, EEP, or notes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSenderSearchText))]
    private string _senderSearchText = string.Empty;

    /// <summary>Active chip filter mode for the Senders directory (<c>"All"</c>, <c>"Selected"</c>, <c>"Named"</c>, or <c>"Active"</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsDirFilterSelected))]
    [NotifyPropertyChangedFor(nameof(IsDirFilterNamed))]
    [NotifyPropertyChangedFor(nameof(IsDirFilterActive))]
    private string _senderDirectoryFilterMode = "All";

    /// <summary>When enabled, incoming radio packets automatically highlight, select, and scroll to the transmitting sender.</summary>
    [ObservableProperty] private bool _isIdentifyModeEnabled;

    /// <summary>Sender currently open in the 1-to-1 alias/notes/EEP configuration editor panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedConfigSender))]
    [NotifyPropertyChangedFor(nameof(CanSaveAlias))]
    private EnOceanSenderViewModel? _selectedConfigSender;

    /// <summary>Draft alias text currently typed in the sender configuration editor.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveAlias))]
    private string _editAliasText = string.Empty;

    /// <summary>Draft notes text currently typed in the sender configuration editor.</summary>
    [ObservableProperty] private string _editNotesText = string.Empty;
    /// <summary>Selected EEP profile in the sender configuration editor dropdown.</summary>
    [ObservableProperty] private EepProfileInfo? _selectedSenderEepProfile;

    /// <summary>Validation error shown if <see cref="EditAliasText"/> is invalid or duplicates another sender's alias.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAliasValidationError))]
    [NotifyPropertyChangedFor(nameof(CanSaveAlias))]
    private string _aliasValidationError = string.Empty;

    /// <summary>Transient confirmation message shown after saving or clearing a sender's 1-to-1 configuration.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAliasSaveFeedback))]
    private string _aliasSaveFeedback = string.Empty;

    /// <summary>Most recent sender requested to be scrolled into view by the Senders ListBox behavior.</summary>
    [ObservableProperty] private EnOceanSenderViewModel? _scrollTargetSender;

    /// <summary>Monotonic counter incremented whenever <see cref="LocateSender"/> requests scrolling.</summary>
    [ObservableProperty] private int _scrollTargetSenderVersion;

    /// <summary>Returns <c>true</c> if a sender search query is currently entered.</summary>
    public bool HasSenderSearchText => !string.IsNullOrWhiteSpace(SenderSearchText);
    /// <summary>Returns <c>true</c> if the Senders directory filter is set to <c>"All"</c>.</summary>
    public bool IsDirFilterAll => string.Equals(SenderDirectoryFilterMode, "All", StringComparison.Ordinal);
    /// <summary>Returns <c>true</c> if the Senders directory filter is set to <c>"Selected"</c>.</summary>
    public bool IsDirFilterSelected => string.Equals(SenderDirectoryFilterMode, "Selected", StringComparison.Ordinal);
    /// <summary>Returns <c>true</c> if the Senders directory filter is set to <c>"Named"</c> (has alias).</summary>
    public bool IsDirFilterNamed => string.Equals(SenderDirectoryFilterMode, "Named", StringComparison.Ordinal);
    /// <summary>Returns <c>true</c> if the Senders directory filter is set to <c>"Active"</c> (seen recently).</summary>
    public bool IsDirFilterActive => string.Equals(SenderDirectoryFilterMode, "Active", StringComparison.Ordinal);
    /// <summary>Returns <c>true</c> when a sender is selected for editing.</summary>
    public bool HasSelectedConfigSender => SelectedConfigSender is not null;
    /// <summary>Returns <c>true</c> when alias validation failed.</summary>
    public bool HasAliasValidationError => !string.IsNullOrEmpty(AliasValidationError);
    /// <summary>Returns <c>true</c> when there is a save status message to display.</summary>
    public bool HasAliasSaveFeedback => !string.IsNullOrEmpty(AliasSaveFeedback);
    /// <summary>Returns <c>true</c> when a sender is selected and its edited alias passes uniqueness/length validation.</summary>
    public bool CanSaveAlias => SelectedConfigSender is not null && !HasAliasValidationError;

    /// <summary>Gets the total number of known senders in <see cref="Senders"/>.</summary>
    public int TotalSenderCount => Senders.Count;

    /// <summary>
    /// Counts how many senders currently have <c>IsSelected == true</c>.
    /// Uses a <c>for</c> loop instead of LINQ to avoid allocating an enumerator on frequent UI updates.
    /// </summary>
    public int SelectedSenderCount
    {
        get
        {
            // Tally all senders whose checkbox is currently enabled.
            int count = 0;
            for (int i = 0; i < Senders.Count; i++)
            {
                if (Senders[i].IsSelected)
                    count++;
            }
            return count;
        }
    }
    /// <summary>Returns <c>true</c> when at least one sender exists in <see cref="Senders"/>.</summary>
    public bool HasAnySenders => Senders.Count > 0;
    /// <summary>Compact counter string for the UI rail, e.g. <c>"3/5 senders"</c>.</summary>
    public string SenderFilterSummary => Senders.Count == 0
        ? "0 senders"
        : $"{SelectedSenderCount}/{Senders.Count} senders";

    /// <summary>Compact status string for the dongle rail, e.g. <c>"1/2 streaming"</c>.</summary>
    public string DongleRailSummary => Dongles.Count == 0
        ? "No dongles attached"
        : $"{Dongles.Count(d => d.IsStreaming)}/{Dongles.Count} streaming";

    /// <summary>Selected JSON protocol profile in the protocol switcher dropdown.</summary>
    [ObservableProperty] private ProtocolProfileInfoDto? _selectedProtocolProfile;
    /// <summary>Display name of the currently active protocol profile.</summary>
    [ObservableProperty] private string _activeProtocolName = string.Empty;
    /// <summary>Short badge label for the active protocol (e.g., <c>"ESP3"</c>).</summary>
    [ObservableProperty] private string _activeProtocolBadge = string.Empty;
    /// <summary>Longer description of the active protocol profile.</summary>
    [ObservableProperty] private string _activeProtocolDescription = string.Empty;
    /// <summary>Whether the active protocol supports EnOcean ERP1/ERP2 radio transmit tabs (updates <see cref="ActiveTransmitTabHelp"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTransmitTabHelp))]
    private bool _supportsErpTabs = true;
    /// <summary>Selected category filter for the protocol command list.</summary>
    [ObservableProperty] private string _selectedCommandCategory = "All";
    /// <summary>Currently selected command definition from <see cref="FilteredProtocolCommands"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTextProtocolCommand))]
    [NotifyPropertyChangedFor(nameof(HasCommandPresets))]
    private ProtocolCommandDefinition? _selectedProtocolCommand;
    /// <summary>Currently selected preset within <see cref="SelectedProtocolCommand"/>.</summary>
    [ObservableProperty] private CommandPresetDefinition? _selectedCommandPreset;
    /// <summary>Hexadecimal bytes representing the command's parameter payload.</summary>
    [ObservableProperty] private string _protocolParametersHex = string.Empty;
    /// <summary>Hexadecimal bytes representing the command's optional data section.</summary>
    [ObservableProperty] private string _protocolOptionalHex = string.Empty;
    /// <summary>Raw complete frame hex override for sending arbitrary protocol frames.</summary>
    [ObservableProperty] private string _protocolRawFrameHex = string.Empty;
    /// <summary>Text-mode command string for ASCII/AT-style UART protocols.</summary>
    [ObservableProperty] private string _protocolTextCommand = string.Empty;
    /// <summary>Validation error for the dynamic protocol command builder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProtocolCommandError))]
    private string _protocolCommandValidationError = string.Empty;

    /// <summary>Returns <c>true</c> if the protocol command inputs have a validation error.</summary>
    public bool HasProtocolCommandError => !string.IsNullOrEmpty(ProtocolCommandValidationError);
    /// <summary>Returns <c>true</c> when the selected protocol command uses text framing rather than binary hex bytes.</summary>
    public bool IsTextProtocolCommand => SelectedProtocolCommand is not null && !string.IsNullOrWhiteSpace(SelectedProtocolCommand.TextCommand);
    /// <summary>Returns <c>true</c> if the selected protocol command defines structured parameters.</summary>
    public bool HasCommandParameters => ActiveCommandParameters.Count > 0;
    /// <summary>Returns <c>true</c> if the selected protocol command has predefined presets.</summary>
    public bool HasCommandPresets => SelectedProtocolCommand?.Presets.Count > 0;

    /// <summary>List of all supported EnOcean Equipment Profiles (EEPs) from the shared <see cref="EepRegistry"/>.</summary>
    public IReadOnlyList<EepProfileInfo> AvailableEepProfiles => EepRegistry.SupportedProfiles;
    /// <summary>Built-in list of common ESP3 common-command descriptors (e.g., CO_RD_VERSION, CO_RD_IDBASE).</summary>
    public IReadOnlyList<Esp3CommandDescriptor> AvailableEsp3Commands => Esp3CommandFactory.AllCommonCommands;

    /// <summary>Quick-pick ERP1 radio presets for testing rocker switches, door contacts, temperature/humidity sensors, and VLD actuators.</summary>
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
    /// <summary>Indicates whether the Named Pipe client is currently connected to <c>CoreService</c>.</summary>
    [ObservableProperty] private bool _isServiceConnected;
    /// <summary>Indicates whether a connect/reconnect attempt is currently in progress (disables the Reconnect button via <see cref="CanReconnect"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReconnect))]
    private bool _isBusyConnecting;
    /// <summary>Returns <c>true</c> when the user can click Reconnect (not currently connecting).</summary>
    public bool CanReconnect => !IsBusyConnecting;
    /// <summary>Short status text displayed inside the top-bar Named Pipe pill (e.g., <c>"Online"</c> or <c>"Offline"</c>).</summary>
    [ObservableProperty] private string _servicePillText = "Offline";
    /// <summary>Tooltip text shown on hover over the service connection pill.</summary>
    [ObservableProperty] private string _servicePillTooltip = "DataGathering.CoreService NamedPipe status";
    /// <summary>Summary badge text showing the latest Android sync status pushed over the pipe.</summary>
    [ObservableProperty] private string _androidSyncSummary = "Sync: —";

    // Dedicated Fluent InfoBar notification banner
    /// <summary>Controls visibility of the top notification banner.</summary>
    [ObservableProperty] private bool _isNotificationVisible;
    /// <summary>Bold title shown in the notification banner.</summary>
    [ObservableProperty] private string _notificationTitle = string.Empty;
    /// <summary>Detailed body message shown in the notification banner.</summary>
    [ObservableProperty] private string _notificationMessage = string.Empty;
    /// <summary>Severity level (Info, Warning, Error) driving banner styling and <see cref="IsNotificationError"/> / <see cref="IsNotificationWarning"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotificationError))]
    [NotifyPropertyChangedFor(nameof(IsNotificationWarning))]
    private NotificationSeverity _notificationSeverity = NotificationSeverity.Info;
    /// <summary>Whether the notification banner displays a Retry action button.</summary>
    [ObservableProperty] private bool _showNotificationRetry;

    /// <summary>Returns <c>true</c> when the current notification has <see cref="NotificationSeverity.Error"/>.</summary>
    public bool IsNotificationError => NotificationSeverity == NotificationSeverity.Error;
    /// <summary>Returns <c>true</c> when the current notification has <see cref="NotificationSeverity.Warning"/>.</summary>
    public bool IsNotificationWarning => NotificationSeverity == NotificationSeverity.Warning;

    // Layout & Capture state
    /// <summary>When <c>true</c>, incoming live packets are discarded instead of added to the feed.</summary>
    [ObservableProperty] private bool _isCapturePaused;
    /// <summary>When <c>true</c>, the Live Feed table automatically scrolls to the newest incoming telegram.</summary>
    [ObservableProperty] private bool _isAutoScrollEnabled = true;
    /// <summary>Free-text search filter applied across telegram rows (sender, alias, RORG, summary, raw hex).</summary>
    [ObservableProperty] private string _filterText = string.Empty;
    /// <summary>Selected dongle filter option from <see cref="DongleFilterOptions"/>.</summary>
    [ObservableProperty] private string _selectedDongleFilter = "All Dongles (*)";
    /// <summary>Dongle currently targeted for transmit commands and Base ID pre-filling.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetDongleSummary))]
    private DongleCardViewModel? _selectedDongle;

    /// <summary>Currently highlighted telegram row in the Live Feed, driving the packet inspector panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTelegram))]
    [NotifyPropertyChangedFor(nameof(HasSelectedTelegramSender))]
    [NotifyPropertyChangedFor(nameof(SelectedPacketGuidance))]
    private EnOceanTelegramRow? _selectedTelegram;

    /// <summary>EEP profile selected in the packet inspector's "Assign EEP Profile" dropdown.</summary>
    [ObservableProperty] private EepProfileInfo? _selectedAssignProfile;
    /// <summary>Total received telegram counter displayed in the workbench header.</summary>
    [ObservableProperty] private long _rxCountDisplay;
    /// <summary>Total transmitted telegram counter displayed in the workbench header.</summary>
    [ObservableProperty] private long _txCountDisplay;
    /// <summary>Controls whether the right-hand packet inspector pane is expanded or collapsed.</summary>
    [ObservableProperty] private bool _isInspectorExpanded = true;

    /// <summary>Zero-based index of the active Transmit sub-tab (0 = ERP1, 1 = ERP2, 2 = Protocol/ESP3).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsErp1TabSelected))]
    [NotifyPropertyChangedFor(nameof(IsErp2TabSelected))]
    [NotifyPropertyChangedFor(nameof(IsEsp3TabSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveTransmitTabHelp))]
    private int _selectedTransmitTabIndex;

    /// <summary>Returns <c>true</c> when the ERP1 transmit tab is selected.</summary>
    public bool IsErp1TabSelected => SelectedTransmitTabIndex == 0;
    /// <summary>Returns <c>true</c> when the ERP2 transmit tab is selected.</summary>
    public bool IsErp2TabSelected => SelectedTransmitTabIndex == 1;
    /// <summary>Returns <c>true</c> when the ESP3 / Protocol Command transmit tab is selected.</summary>
    public bool IsEsp3TabSelected => SelectedTransmitTabIndex == 2;
    /// <summary>Returns <c>true</c> when a telegram row is currently selected in the Live Feed.</summary>
    public bool HasSelectedTelegram => SelectedTelegram is not null;
    /// <summary>Returns <c>true</c> when the selected telegram is a radio packet (ERP1 or ERP2) with a valid Sender ID.</summary>
    public bool HasSelectedTelegramSender =>
        SelectedTelegram is not null &&
        SelectedTelegram.PacketType is (byte)Esp3PacketType.RadioErp1 or (byte)Esp3PacketType.RadioErp2 &&
        EnOceanIdNormalizer.IsValidRadioSenderId(SelectedTelegram.SenderNormalizedId);

    /// <summary>Summary string identifying the currently selected TX target dongle and its radio frequency band.</summary>
    public string TargetDongleSummary => SelectedDongle is not null
        ? $"{SelectedDongle.SerialNumber} ({SelectedDongle.Frequency})"
        : "No dongle detected";

    /// <summary>
    /// Contextual help banner shown above the active Transmit tab.
    /// Uses a C# <c>switch</c> expression with <c>when</c> pattern guards.
    /// </summary>
    public string ActiveTransmitTabHelp => SelectedTransmitTabIndex switch
    {
        0 when SupportsErpTabs => "ERP1: Classic sub-1 GHz telegrams (RPS F6, 1BS D5, 4BS A5, VLD D2). Pick an EEP preset to auto-fill RORG and payload.",
        1 when SupportsErpTabs => "ERP2: Compact sub-1 GHz framing with 3/4/6-byte Originator ID and optional Destination ID.",
        _ => $"{ActiveProtocolName}: Send any JSON-defined device command with structured parameters, presets, or a raw protocol frame."
    };

    /// <summary>
    /// Contextual guidance text displayed in the packet inspector based on the selected telegram's sender and EEP binding.
    /// </summary>
    public string SelectedPacketGuidance
    {
        get
        {
            // Prompt the user to pick a row if nothing is selected yet.
            if (SelectedTelegram is null)
                return "Click any telegram row in the feed to decode its physical fields, inspect raw ESP3 bytes, assign an EEP profile, or configure its 1-to-1 alias.";

            // Prefer showing "Alias (HexID)" when a friendly alias exists, otherwise just the hex ID.
            string senderLabel = SelectedTelegram.HasSenderAlias
                ? $"{SelectedTelegram.SenderAlias} ({SelectedTelegram.SenderHex})"
                : SelectedTelegram.SenderHex;

            // Guide the user to bind an EEP profile if this sender has none assigned yet.
            if (string.IsNullOrWhiteSpace(SelectedTelegram.ProfileId))
                return $"No EEP profile assigned yet for {senderLabel}. Select a matching RORG-FUNC-TYPE profile below and click Apply to decode values.";

            // Otherwise describe the EEP profile that decoded the packet.
            return string.IsNullOrWhiteSpace(SelectedTelegram.ProfileTitle)
                ? $"Decoded using EEP {SelectedTelegram.ProfileId} from sender {senderLabel}."
                : $"{SelectedTelegram.ProfileId} — {SelectedTelegram.ProfileTitle} ({senderLabel})";
        }
    }

    /// <summary>Status message showing the outcome of the most recent transmit or dongle command.</summary>
    [ObservableProperty] private string _lastCommandResultText = "Ready";
    /// <summary>Indicates whether the last transmit/control command succeeded (used for status badge coloring).</summary>
    [ObservableProperty] private bool _lastCommandSucceeded = true;

    // ERP1 Transmit inputs
    /// <summary>Currently selected quick-fill ERP1 preset.</summary>
    [ObservableProperty] private Erp1PresetItem? _selectedErp1Preset;
    /// <summary>ERP1 RORG byte in hex (2 hex digits, e.g. <c>"F6"</c>, <c>"A5"</c>).</summary>
    [ObservableProperty] private string _erp1RorgHex = "F6";
    /// <summary>ERP1 payload data bytes in hex.</summary>
    [ObservableProperty] private string _erp1PayloadHex = "30";
    /// <summary>ERP1 4-byte Sender ID in hex (typically the dongle's Base ID or an offset from it).</summary>
    [ObservableProperty] private string _erp1SenderIdHex = "FF800001";
    /// <summary>ERP1 status byte in hex (2 hex digits).</summary>
    [ObservableProperty] private string _erp1StatusHex = "30";
    /// <summary>ERP1 optional data bytes in hex (sub-telegram count, destination ID, dBm, security level).</summary>
    [ObservableProperty] private string _erp1OptionalHex = "03FFFFFFFF0000";

    // ERP2 Transmit inputs
    /// <summary>Selected ERP2 telegram type (RPS, 1BS, 4BS, VLD, UTE, or TeachIn).</summary>
    [ObservableProperty] private Erp2TelegramType _erp2TelegramType = Erp2TelegramType.Rps;
    /// <summary>ERP2 Originator ID in hex (3, 4, or 6 bytes).</summary>
    [ObservableProperty] private string _erp2OriginatorIdHex = "FF800001";
    /// <summary>Optional ERP2 Destination ID in hex (empty for broadcast).</summary>
    [ObservableProperty] private string _erp2DestinationIdHex = string.Empty;
    /// <summary>ERP2 payload data bytes in hex.</summary>
    [ObservableProperty] private string _erp2PayloadHex = "30";

    // ESP3 Command inputs
    /// <summary>Selected built-in ESP3 common command descriptor.</summary>
    [ObservableProperty] private Esp3CommandDescriptor? _selectedEsp3Command;
    /// <summary>Hexadecimal parameter bytes for the selected ESP3 command.</summary>
    [ObservableProperty] private string _esp3ParametersHex = string.Empty;
    /// <summary>Optional raw ESP3 packet hex (if provided, overrides structured command/parameters).</summary>
    [ObservableProperty] private string _esp3RawFrameHex = string.Empty;
    /// <summary>When <c>true</c>, waits for and displays the dongle's ESP3 response packet after sending.</summary>
    [ObservableProperty] private bool _awaitEsp3Response = true;

    // Live Hex Validation Feedback
    /// <summary>Validation error text for the ERP1 transmit form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErp1Error))]
    private string _erp1ValidationError = string.Empty;

    /// <summary>Validation error text for the ERP2 transmit form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErp2Error))]
    private string _erp2ValidationError = string.Empty;

    /// <summary>Validation error text for the ESP3 command form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEsp3Error))]
    private string _esp3ValidationError = string.Empty;

    /// <summary>Returns <c>true</c> if the ERP1 transmit inputs currently fail validation.</summary>
    public bool HasErp1Error => !string.IsNullOrEmpty(Erp1ValidationError);
    /// <summary>Returns <c>true</c> if the ERP2 transmit inputs currently fail validation.</summary>
    public bool HasErp2Error => !string.IsNullOrEmpty(Erp2ValidationError);
    /// <summary>Returns <c>true</c> if the ESP3 command inputs currently fail validation.</summary>
    public bool HasEsp3Error => !string.IsNullOrEmpty(Esp3ValidationError);

    /// <summary>Supported ERP2 telegram types populated in the ERP2 transmit dropdown.</summary>
    public IReadOnlyList<Erp2TelegramType> AvailableErp2Types { get; } = new[]
    {
        Erp2TelegramType.Rps,
        Erp2TelegramType.OneBs,
        Erp2TelegramType.FourBs,
        Erp2TelegramType.Vld,
        Erp2TelegramType.Ute,
        Erp2TelegramType.TeachIn
    };

    /// <summary>
    /// Initializes a new <see cref="EnOceanWorkbenchViewModel"/> with injected services (or safe defaults for tests).
    /// Subscribes to Named Pipe events, configures the chart sub-ViewModel, loads local protocol JSON definitions,
    /// starts the 60 ms UI flush timer, and runs initial TX input validation.
    /// </summary>
    /// <param name="client">Optional Named Pipe RPC client for talking to <c>CoreService</c>.</param>
    /// <param name="dispatcher">UI dispatcher abstraction used to marshal background updates safely onto the WPF UI thread.</param>
    /// <param name="flushTimer">Optional periodic timer service (defaults to <see cref="WpfPeriodicTimerService"/>).</param>
    /// <param name="csvExportService">Optional CSV file export helper.</param>
    /// <param name="openSetupGuide">Optional callback to open the hardware/driver setup guide window.</param>
    /// <param name="repository">Optional SQLite repository for persisting sender configs and loading historical telemetry.</param>
    /// <param name="timeProvider">Optional clock abstraction (<c>TimeProvider.System</c> in production; fakeable in unit tests).</param>
    /// <param name="fileDialogService">Optional file open/save dialog abstraction for loading and exporting protocol JSON profiles.</param>
    /// <param name="clipboardService">Optional clipboard abstraction for copying Sender IDs and raw ESP3 hex frames.</param>
    public EnOceanWorkbenchViewModel(
        ICoreServiceClient? client,
        IDispatcherService dispatcher,
        IPeriodicTimerService? flushTimer = null,
        ICsvExportService? csvExportService = null,
        Action? openSetupGuide = null,
        IEnOceanDataRepository? repository = null,
        TimeProvider? timeProvider = null,
        IFileDialogService? fileDialogService = null,
        IClipboardService? clipboardService = null)
    {
        // Store dependencies; throw immediately if the required UI dispatcher is missing.
        _client = client;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _flushTimer = flushTimer ?? new WpfPeriodicTimerService();
        _csvExportService = csvExportService;
        _openSetupGuide = openSetupGuide;
        _repository = repository;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _fileDialogService = fileDialogService ?? new WpfFileDialogService();
        _clipboardService = clipboardService ?? new WpfClipboardService();

        // Initialize the default custom chart window to yesterday 00:00 through today 23:59:59 local time.
        DateTime localToday = _timeProvider.GetLocalNow().DateTime.Date;
        _customRange = (localToday.AddDays(-1), localToday.AddDays(1).AddSeconds(-1), localToday.AddDays(1));

        // Create the child Charts ViewModel and pass delegate callbacks so Charts can trigger history loads or navigate to Senders.
        Charts = new EnOceanChartViewModel(
            LoadEnOceanHistoryAsync,
            LoadEnOceanCustomRangeAsync,
            SelectAllSenders,
            () => SelectedSubSection = EnOceanSubSection.Senders,
            LoadEnOceanSampleData);

        // Seed the chart date/time picker fields with the initial custom range.
        Charts.CustomFromDate = _customRange.StartLocal.Date;
        Charts.CustomFromTimeText = "00:00:00";
        Charts.CustomToDate = localToday;
        Charts.CustomToTimeText = "23:59:59";
        Charts.ActiveRangeSummary = "All Stored + Live";

        // Pre-select the first default item in each TX/EEP dropdown so controls never start blank.
        SelectedEsp3Command = AvailableEsp3Commands[0];
        SelectedErp1Preset = Erp1Presets[0];
        SelectedAssignProfile = AvailableEepProfiles[0];
        SelectedSenderEepProfile = AvailableEepProfiles[0];

        // Subscribe to asynchronous events from the CoreService Named Pipe client when provided.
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

        // Load built-in/custom protocol JSON profiles and apply the active protocol definition to the Transmit catalog.
        LoadLocalProtocolCatalog();
        ApplyProtocolDefinition(_activeProtocol);

        // Start the 60 ms periodic UI timer that drains _incomingQueue onto the ObservableCollections in batches.
        _flushTimer.Start(UiFlushInterval, FlushIncomingQueueAsync);
        // Compute initial validation states for all Transmit forms.
        ValidateErp1Inputs();
        ValidateErp2Inputs();
        ValidateEsp3Inputs();
        ValidateProtocolCommandInputs();
    }

    /// <summary>
    /// Performs one-time asynchronous startup: kicks off the Named Pipe connection, loads saved sender aliases/EEPs
    /// from SQLite, and backfills persisted telemetry history into the charts.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous initialization work.</returns>
    public async Task InitializeAsync()
    {
        // Guard against running after Dispose() or running more than once concurrently (Interlocked.Exchange is atomic).
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        // Start NamedPipe connection immediately so shared live BLE/EnOcean events aren't blocked by SQLite history load
        // Fire-and-forget ("_ =") the pipe connection, then await sender configs and chart history in sequence.
        _ = ConnectAndRefreshAsync();
        await LoadSavedSenderConfigsAsync().ConfigureAwait(false);
        await LoadEnOceanHistoryAsync(Charts.SelectedRange).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads persisted 1-to-1 sender configurations (aliases, notes, EEP bindings, selection state) from SQLite
    /// and applies them onto the UI-bound <see cref="Senders"/> collection.
    /// </summary>
    /// <returns>A <see cref="Task"/> that completes when configs have been applied on the UI thread.</returns>
    public async Task LoadSavedSenderConfigsAsync()
    {
        // Nothing to load if no repository was injected or the ViewModel is already disposed.
        if (_repository is null || Volatile.Read(ref _disposed) != 0)
            return;

        try
        {
            // Fetch all saved sender config records on a background thread without capturing the UI synchronization context.
            IReadOnlyList<EnOceanSenderConfigRecord> configs = await _repository
                .GetAllSenderConfigsAsync(_disposeCts.Token)
                .ConfigureAwait(false);

            // Switch back to the WPF UI thread because ObservableCollections and ViewModel properties are UI-bound.
            await _dispatcher.InvokeAsync(() =>
            {
                _senderConfigs.Clear();
                foreach (EnOceanSenderConfigRecord cfg in configs)
                {
                    // Skip malformed or non-radio sender IDs.
                    if (!EnOceanIdNormalizer.IsValidRadioSenderId(cfg.SenderId))
                        continue;

                    // Cache the config and bind its EEP profile into the decoder registry if one was saved.
                    _senderConfigs[cfg.SenderId] = cfg;
                    if (!string.IsNullOrWhiteSpace(cfg.EepProfileId))
                        EepRegistry.Default.BindSenderProfile(cfg.SenderId, cfg.EepProfileId);

                    // Create (or reuse) the sender card and hydrate its alias, notes, and selection checkbox.
                    EnOceanSenderViewModel sender = GetOrCreateSender(cfg.SenderId);
                    sender.ApplyConfig(cfg);
                }

                // Recompute sender directory filters, header summary counts, and live feed row filters.
                ApplySenderVisibilityFilters();
                NotifySenderCountProperties();
                ScheduleFilter(debounce: false);
            }, _disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown/dispose; ignore silently.
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Failed loading saved EnOcean sender configs: {0}", ex.Message);
        }
    }

    // Partial hook auto-called by CommunityToolkit.Mvvm when SelectedSubSection changes; informs Charts if it is visible.
    partial void OnSelectedSubSectionChanged(EnOceanSubSection value)
    {
        Charts.IsChartsSectionSelected = value == EnOceanSubSection.Charts;
    }

    // Partial hook auto-called when IsWorkspaceActive changes; pauses/resumes chart rendering when tab is hidden.
    partial void OnIsWorkspaceActiveChanged(bool value)
    {
        Charts.IsWorkspaceActive = value;
    }

    // Re-filter the Live Feed immediately when the user toggles "Filter feed by selected senders".
    partial void OnFilterFeedBySelectedSendersChanged(bool value) => ScheduleFilter(debounce: false);

    // Recompute which sender cards match the search box and directory mode chip.
    partial void OnSenderSearchTextChanged(string value) => ApplySenderVisibilityFilters();

    // Recompute which sender cards match the selected directory filter mode ("All", "Selected", "Named", "Active").
    partial void OnSenderDirectoryFilterModeChanged(string value) => ApplySenderVisibilityFilters();

    // Partial hook auto-called when the user selects a sender in the 1-to-1 configuration panel.
    partial void OnSelectedConfigSenderChanged(EnOceanSenderViewModel? value)
    {
        // Clear any previous "Saved" banner unless a save/clear operation intentionally suppressed clearing it.
        if (!_suppressAliasClearFeedback)
            AliasSaveFeedback = string.Empty;

        // If selection was cleared, reset the editor textboxes and validation error.
        if (value is null)
        {
            EditAliasText = string.Empty;
            EditNotesText = string.Empty;
            AliasValidationError = string.Empty;
            return;
        }

        // Populate the editor fields from the newly selected sender card.
        EditAliasText = value.Alias;
        EditNotesText = value.Notes;

        // Pre-select the sender's currently bound EEP profile in the editor dropdown if known.
        if (!string.IsNullOrWhiteSpace(value.EepProfileId))
        {
            var match = AvailableEepProfiles.FirstOrDefault(p =>
                p.ProfileId.Equals(value.EepProfileId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                SelectedSenderEepProfile = match;
        }

        // Validate the loaded alias and trigger a brief highlight pulse on the card so the user sees which sender is active.
        ValidateEditAlias();
        value.TriggerLocatePulse();
    }

    // Re-validate the draft alias on every keystroke and clear stale save feedback.
    partial void OnEditAliasTextChanged(string value)
    {
        if (!_suppressAliasClearFeedback)
            AliasSaveFeedback = string.Empty;
        ValidateEditAlias();
    }

    // Copy RORG, payload hex, and status byte into the ERP1 form whenever the user picks a preset.
    partial void OnSelectedErp1PresetChanged(Erp1PresetItem? value)
    {
        if (value is null) return;
        Erp1RorgHex = value.Rorg.ToString("X2");
        Erp1PayloadHex = value.PayloadHex;
        Erp1StatusHex = value.Status.ToString("X2");
    }

    // Live-validate ERP1 inputs whenever any ERP1 field changes.
    partial void OnErp1RorgHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1PayloadHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1SenderIdHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1StatusHexChanged(string value) => ValidateErp1Inputs();
    partial void OnErp1OptionalHexChanged(string value) => ValidateErp1Inputs();

    // Live-validate ERP2 inputs whenever any ERP2 field changes.
    partial void OnErp2OriginatorIdHexChanged(string value) => ValidateErp2Inputs();
    partial void OnErp2DestinationIdHexChanged(string value) => ValidateErp2Inputs();
    partial void OnErp2PayloadHexChanged(string value) => ValidateErp2Inputs();

    // Populate default hex parameters when the user switches the built-in ESP3 common command.
    partial void OnSelectedEsp3CommandChanged(Esp3CommandDescriptor? value)
    {
        if (value is null) return;
        Esp3ParametersHex = value.DefaultParametersHex;
        ValidateEsp3Inputs();
    }

    // Live-validate ESP3 inputs whenever parameters or raw frame hex change.
    partial void OnEsp3ParametersHexChanged(string value) => ValidateEsp3Inputs();
    partial void OnEsp3RawFrameHexChanged(string value) => ValidateEsp3Inputs();

    // Refresh the visible command list when the user selects a different command category chip.
    partial void OnSelectedCommandCategoryChanged(string value) => RefreshFilteredProtocolCommands();

    // Rebuild dynamic parameter input controls and re-validate when the selected JSON protocol command changes.
    partial void OnSelectedProtocolCommandChanged(ProtocolCommandDefinition? value)
    {
        RebuildCommandParameterEditors(value);
        ValidateProtocolCommandInputs();
    }

    // Apply a JSON command preset's parameter/optional hex values without triggering a feedback loop.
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

    // Live-validate dynamic protocol command inputs whenever any text or hex field changes.
    partial void OnProtocolParametersHexChanged(string value) => ValidateProtocolCommandInputs();
    partial void OnProtocolOptionalHexChanged(string value) => ValidateProtocolCommandInputs();
    partial void OnProtocolRawFrameHexChanged(string value) => ValidateProtocolCommandInputs();
    partial void OnProtocolTextCommandChanged(string value) => ValidateProtocolCommandInputs();

    // Update card selection highlight and auto-fill TX Base IDs when the user selects a target dongle.
    partial void OnSelectedDongleChanged(DongleCardViewModel? value)
    {
        // Mark only the chosen dongle card as selected (ReferenceEquals checks object identity).
        foreach (var d in Dongles)
            d.IsSelected = ReferenceEquals(d, value);

        // Pre-fill ERP1 Sender ID and ERP2 Originator ID with the dongle's Base ID if available.
        if (value is not null && !string.IsNullOrWhiteSpace(value.BaseId))
        {
            Erp1SenderIdHex = value.BaseId;
            Erp2OriginatorIdHex = value.BaseId;
        }
        OnPropertyChanged(nameof(TargetDongleSummary));
    }

    // Populate the Packet Inspector fields and pre-select the matching EEP profile when a telegram row is clicked.
    partial void OnSelectedTelegramChanged(EnOceanTelegramRow? value)
    {
        SelectedPacketFields.Clear();
        if (value is null) return;

        // Copy each decoded physical field into the inspector's observable list.
        foreach (var field in value.DecodedFields)
            SelectedPacketFields.Add(field);

        // Match the row's assigned EEP profile ID (if any) in the inspector's "Assign EEP" dropdown.
        var matching = AvailableEepProfiles.FirstOrDefault(p =>
            p.ProfileId.Equals(value.ProfileId, StringComparison.OrdinalIgnoreCase));
        if (matching is not null)
            SelectedAssignProfile = matching;
    }

    // Debounce typing in the text filter so we don't re-scan 5,000 rows on every keystroke.
    partial void OnFilterTextChanged(string value) => ScheduleFilter(debounce: true);
    // Re-filter immediately when the user picks a dongle from the dropdown.
    partial void OnSelectedDongleFilterChanged(string value) => ScheduleFilter(debounce: false);

    /// <summary>
    /// Refreshes theme-dependent brush colors on all sender cards and chart series (called when switching Light/Dark mode).
    /// </summary>
    public void RefreshThemeBrushes()
    {
        for (int i = 0; i < Senders.Count; i++)
            Senders[i].RefreshThemeBrush();

        Charts.RefreshThemeColors(_senderMap);
    }

    /// <summary>
    /// Command bound to sub-navigation tabs to switch between Live Feed, Charts, Senders, Dongles, and Transmit.
    /// </summary>
    /// <param name="sectionIndex">String integer corresponding to an <see cref="EnOceanSubSection"/> enum value.</param>
    [RelayCommand]
    private void SelectSubSection(string? sectionIndex)
    {
        // Parse the command parameter and verify it corresponds to a valid enum member before assigning.
        if (int.TryParse(sectionIndex, out int idx) && Enum.IsDefined(typeof(EnOceanSubSection), idx))
            SelectedSubSection = (EnOceanSubSection)idx;
    }

    /// <summary>
    /// Command bound to the Transmit sub-tabs (0 = ERP1, 1 = ERP2, 2 = Protocol/ESP3).
    /// </summary>
    /// <param name="tabIndex">String index (<c>"0"</c>, <c>"1"</c>, or <c>"2"</c>).</param>
    [RelayCommand]
    private void SelectTransmitTab(string? tabIndex)
    {
        if (int.TryParse(tabIndex, out int idx) && idx >= 0 && idx <= 2)
            SelectedTransmitTabIndex = idx;
    }

    /// <summary>Clears the sender directory search box.</summary>
    [RelayCommand]
    private void ClearSenderSearch() => SenderSearchText = string.Empty;

    /// <summary>Sets the Senders directory filter chip mode (<c>"All"</c>, <c>"Selected"</c>, <c>"Named"</c>, or <c>"Active"</c>).</summary>
    /// <param name="mode">Target filter mode string.</param>
    [RelayCommand]
    private void SetDirectoryFilterMode(string? mode)
    {
        if (!string.IsNullOrWhiteSpace(mode))
            SenderDirectoryFilterMode = mode;
    }

    /// <summary>Checks every sender in the Senders rail so all senders appear in the Live Feed and Charts.</summary>
    [RelayCommand]
    private void SelectAllSenders()
    {
        // Update all senders silently first to avoid firing N separate filter/chart rebuilds, then apply once.
        var batch = new Dictionary<string, bool>(Senders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Senders.Count; i++)
        {
            Senders[i].IsSolo = false;
            Senders[i].SetIsSelectedSilently(true);
            batch[Senders[i].SenderId] = true;
        }
        FinishBulkSenderSelectionChange(batch);
    }

    /// <summary>Unchecks every sender in the Senders rail.</summary>
    [RelayCommand]
    private void DeselectAllSenders()
    {
        var batch = new Dictionary<string, bool>(Senders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Senders.Count; i++)
        {
            Senders[i].IsSolo = false;
            Senders[i].SetIsSelectedSilently(false);
            batch[Senders[i].SenderId] = false;
        }
        FinishBulkSenderSelectionChange(batch);
    }

    /// <summary>Selects only senders that have a user-assigned alias, hiding unnamed background noise devices.</summary>
    [RelayCommand]
    private void SelectNamedSendersOnly()
    {
        var batch = new Dictionary<string, bool>(Senders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Senders.Count; i++)
        {
            bool keep = Senders[i].HasAlias;
            Senders[i].IsSolo = false;
            Senders[i].SetIsSelectedSilently(keep);
            batch[Senders[i].SenderId] = keep;
        }
        FinishBulkSenderSelectionChange(batch);
    }

    /// <summary>
    /// Applies UI updates, feed re-filtering, chart rebuilds, and SQLite persistence after a bulk sender selection change.
    /// </summary>
    /// <param name="batch">Map of Sender ID to new selection state.</param>
    private void FinishBulkSenderSelectionChange(Dictionary<string, bool> batch)
    {
        ApplySenderVisibilityFilters();
        NotifySenderCountProperties();
        ScheduleFilter(debounce: false);
        RebuildChartsFromEffectiveSamples();
        PersistSelectionsInBackground(batch);
    }

    /// <summary>
    /// Toggles "Solo" mode on a single sender: selects only that sender, or restores all senders if already soloed.
    /// </summary>
    /// <param name="target">The sender card whose Solo button was clicked.</param>
    private void SoloSender(EnOceanSenderViewModel target)
    {
        // Clicking Solo a second time on an already-soloed sender un-solos and restores all senders.
        if (target.IsSolo)
        {
            SelectAllSenders();
            return;
        }

        // Select only the target sender and deselect all others silently.
        var batch = new Dictionary<string, bool>(Senders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Senders.Count; i++)
        {
            EnOceanSenderViewModel s = Senders[i];
            bool keep = string.Equals(s.SenderId, target.SenderId, StringComparison.OrdinalIgnoreCase);
            s.IsSolo = keep;
            s.SetIsSelectedSilently(keep);
            batch[s.SenderId] = keep;
        }

        FinishBulkSenderSelectionChange(batch);
    }

    /// <summary>
    /// Callback invoked when the user checks or unchecks an individual sender card.
    /// </summary>
    /// <param name="sender">Sender card whose checkbox changed.</param>
    /// <param name="isSelected">New selection state.</param>
    private void OnSenderSelectionChanged(EnOceanSenderViewModel sender, bool isSelected)
    {
        // Manual checkbox changes clear any active Solo state across all cards.
        for (int i = 0; i < Senders.Count; i++)
            Senders[i].IsSolo = false;

        // Refresh filters, counters, feed rows, and charts immediately.
        ApplySenderVisibilityFilters();
        NotifySenderCountProperties();
        ScheduleFilter(debounce: false);
        RebuildChartsFromEffectiveSamples();

        // Persist the updated checkbox state to SQLite in the background (skipped in sample mode).
        if (!IsSampleMode && _repository is not null)
        {
            string id = sender.SenderId;
            _ = PersistSingleSelectionAsync(id, isSelected);
        }
    }

    /// <summary>
    /// Persists a single sender's selection checkbox state to SQLite asynchronously.
    /// </summary>
    private async Task PersistSingleSelectionAsync(string senderId, bool isSelected)
    {
        if (_repository is null || IsSampleMode)
            return;

        try
        {
            await _repository.UpdateSenderSelectionAsync(senderId, isSelected, _disposeCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Failed persisting sender selection for {0}: {1}", senderId, ex.Message);
        }
    }

    /// <summary>
    /// Updates the in-memory config cache and writes a bulk dictionary of sender selection flags to SQLite on a background thread.
    /// </summary>
    private void PersistSelectionsInBackground(Dictionary<string, bool> batch)
    {
        if (_repository is null || IsSampleMode || batch.Count == 0)
            return;

        // Update in-memory cached config records using C# "with" expression (non-destructive record copy).
        foreach (var (id, sel) in batch)
        {
            if (_senderConfigs.TryGetValue(id, out var existing))
                _senderConfigs[id] = existing with { IsSelected = sel, UpdatedAtUtc = DateTime.UtcNow };
        }

        // Offload the SQLite batch write onto the thread pool so the UI remains responsive.
        _ = Task.Run(async () =>
        {
            try
            {
                await _repository.UpdateSenderSelectionsBatchAsync(batch, _disposeCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Failed persisting sender selection batch: {0}", ex.Message);
            }
        });
    }

    /// <summary>
    /// Callback raised by a sender card's Configure button; switches to the Senders view and focuses that sender.
    /// </summary>
    private void OnSenderConfigureRequested(EnOceanSenderViewModel sender)
    {
        LocateSender(sender);
    }

    /// <summary>
    /// Navigates to the Senders directory tab, selects the given sender in the config panel,
    /// triggers a visual locate pulse animation, and asks the View to scroll it into view.
    /// </summary>
    /// <param name="sender">The sender card to locate and focus.</param>
    [RelayCommand]
    private void LocateSender(EnOceanSenderViewModel? sender)
    {
        if (sender is null)
            return;

        SelectedSubSection = EnOceanSubSection.Senders;
        SelectedConfigSender = sender;
        sender.TriggerLocatePulse();
        ScrollTargetSender = sender;
        ScrollTargetSenderVersion++;
    }

    /// <summary>
    /// Opens the Senders configuration view for the sender of the currently selected Live Feed telegram.
    /// </summary>
    [RelayCommand]
    private void ConfigureSenderFromTelegram()
    {
        // Guard against missing row selection or non-radio packets that lack a Sender ID.
        if (SelectedTelegram is null || string.IsNullOrWhiteSpace(SelectedTelegram.SenderNormalizedId))
            return;

        EnOceanSenderViewModel sender = GetOrCreateSender(SelectedTelegram.SenderNormalizedId);
        LocateSender(sender);
    }

    /// <summary>
    /// Validates and saves the 1-to-1 alias and notes for <see cref="SelectedConfigSender"/> to SQLite,
    /// then updates all live sender cards, existing telegram rows, and chart series labels.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous save operation.</returns>
    [RelayCommand]
    private async Task SaveSelectedSenderAliasAsync()
    {
        if (SelectedConfigSender is null)
            return;

        // Re-run uniqueness check before writing to the database.
        ValidateEditAlias();
        if (HasAliasValidationError)
            return;

        // Normalize whitespace/empty text to null so cleared aliases are stored cleanly.
        EnOceanSenderViewModel sender = SelectedConfigSender;
        string? normalizedAlias = EnOceanIdNormalizer.NormalizeAlias(EditAliasText);
        string? normalizedNotes = EnOceanIdNormalizer.NormalizeAlias(EditNotesText);
        string? eep = string.IsNullOrWhiteSpace(sender.EepProfileId) ? null : sender.EepProfileId;

        var record = new EnOceanSenderConfigRecord(
            sender.SenderId,
            normalizedAlias,
            eep,
            sender.IsSelected,
            normalizedNotes,
            DateTime.UtcNow);

        // Persist to SQLite (unless we are in synthetic sample mode) and surface DB-level 1-to-1 conflicts if any.
        if (!IsSampleMode && _repository is not null)
        {
            SenderAliasSaveResult result = await _repository
                .UpsertSenderConfigAsync(record, _disposeCts.Token)
                .ConfigureAwait(false);

            if (!result.Success)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    AliasValidationError = result.ErrorMessage ?? "Could not save 1-to-1 alias.";
                    AliasSaveFeedback = string.Empty;
                }).ConfigureAwait(false);
                return;
            }
        }

        // Apply the saved alias/notes back on the UI thread across the sender card, feed rows, and charts.
        await _dispatcher.InvokeAsync(() =>
        {
            _senderConfigs[sender.SenderId] = record;
            sender.Alias = normalizedAlias ?? string.Empty;
            sender.Notes = normalizedNotes ?? string.Empty;

            UpdateTelegramRowsForSender(sender.SenderId, normalizedAlias ?? string.Empty);
            ApplySenderVisibilityFilters();
            RebuildChartsFromEffectiveSamples();

            // Suppress clearing AliasSaveFeedback while resetting validation state.
            _suppressAliasClearFeedback = true;
            try
            {
                AliasValidationError = string.Empty;
                AliasSaveFeedback = normalizedAlias is null
                    ? $"Cleared alias for {sender.SenderId}"
                    : $"Saved 1-to-1 alias '{normalizedAlias}' ↔ {sender.SenderId}";
            }
            finally
            {
                _suppressAliasClearFeedback = false;
            }

            OnPropertyChanged(nameof(SelectedPacketGuidance));
            sender.TriggerLocatePulse();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Clears the draft alias text and immediately persists the removal to SQLite.
    /// </summary>
    [RelayCommand]
    private Task ClearSelectedSenderAliasAsync()
    {
        EditAliasText = string.Empty;
        return SaveSelectedSenderAliasAsync();
    }

    /// <summary>
    /// Binds <see cref="SelectedSenderEepProfile"/> to <see cref="SelectedConfigSender"/>, persists it to SQLite,
    /// and re-decodes existing feed rows and chart telemetry samples for that sender using the new EEP profile.
    /// </summary>
    [RelayCommand]
    private async Task ApplySelectedSenderEepAsync()
    {
        if (SelectedConfigSender is null || SelectedSenderEepProfile is null)
            return;

        EnOceanSenderViewModel sender = SelectedConfigSender;
        EepProfileInfo profile = SelectedSenderEepProfile;

        // Register the SenderId -> EEP binding in the runtime decoder registry.
        EepRegistry.Default.BindSenderProfile(sender.SenderId, profile.ProfileId);

        var record = new EnOceanSenderConfigRecord(
            sender.SenderId,
            EnOceanIdNormalizer.NormalizeAlias(sender.Alias),
            profile.ProfileId,
            sender.IsSelected,
            EnOceanIdNormalizer.NormalizeAlias(sender.Notes),
            DateTime.UtcNow);

        // Save the updated EEP profile to SQLite when running against real persisted data.
        if (!IsSampleMode && _repository is not null)
            await _repository.UpsertSenderConfigAsync(record, _disposeCts.Token).ConfigureAwait(false);

        // Update UI state and retroactively decode past packets from this sender with the new profile.
        await _dispatcher.InvokeAsync(() =>
        {
            _senderConfigs[sender.SenderId] = record;
            sender.EepProfileId = profile.ProfileId;
            sender.EepProfileTitle = profile.Title;

            ReDecodeSamplesAndRowsForSender(sender, profile.ProfileId);
            RebuildChartsFromEffectiveSamples();
            AliasSaveFeedback = $"Applied {profile.ProfileId} to {sender.DisplayName}";
            sender.TriggerLocatePulse();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies the currently configured sender's 8-character hex Sender ID to the Windows clipboard.
    /// </summary>
    [RelayCommand]
    private void CopySenderId()
    {
        if (SelectedConfigSender is null)
            return;

        try
        {
            _clipboardService.SetText(SelectedConfigSender.SenderId);
            AliasSaveFeedback = $"Copied {SelectedConfigSender.SenderId}";
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Ensures the configured sender is checked/included and navigates to the Charts sub-section.
    /// </summary>
    [RelayCommand]
    private void OpenChartsForSelectedSender()
    {
        if (SelectedConfigSender is not null && !SelectedConfigSender.IsSelected)
            SelectedConfigSender.IsSelected = true;

        SelectedSubSection = EnOceanSubSection.Charts;
    }

    /// <summary>
    /// Ensures the configured sender is checked/included and navigates to the Live Feed sub-section.
    /// </summary>
    [RelayCommand]
    private void OpenLiveFeedForSelectedSender()
    {
        if (SelectedConfigSender is not null && !SelectedConfigSender.IsSelected)
            SelectedConfigSender.IsSelected = true;

        SelectedSubSection = EnOceanSubSection.LiveFeed;
    }

    /// <summary>
    /// Enforces the 1-to-1 invariant between Sender IDs and aliases by checking whether <see cref="EditAliasText"/>
    /// is already used by another sender in <see cref="Senders"/>.
    /// </summary>
    private void ValidateEditAlias()
    {
        if (SelectedConfigSender is null)
        {
            AliasValidationError = string.Empty;
            return;
        }

        // Empty/cleared aliases are always valid (every sender may be unnamed).
        string? trimmed = EnOceanIdNormalizer.NormalizeAlias(EditAliasText);
        if (string.IsNullOrEmpty(trimmed))
        {
            AliasValidationError = string.Empty;
            return;
        }

        // Scan other senders case-insensitively to prevent duplicate alias names.
        foreach (EnOceanSenderViewModel other in Senders)
        {
            if (string.Equals(other.SenderId, SelectedConfigSender.SenderId, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrWhiteSpace(other.Alias) &&
                string.Equals(other.Alias.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                AliasValidationError = $"'{trimmed}' is already assigned to {other.SenderId} (must be 1-to-1).";
                return;
            }
        }

        AliasValidationError = string.Empty;
    }

    /// <summary>
    /// Populates the workbench with synthetic EnOcean senders, live feed rows, and chart samples so users
    /// can explore all features without physical EnOcean hardware attached.
    /// </summary>
    [RelayCommand]
    private void LoadEnOceanSampleData()
    {
        // Generate a deterministic batch of sample telegrams and sensor time-series points anchored at "now".
        DateTime now = _timeProvider.GetLocalNow().DateTime;
        var (samples, rows) = EnOceanSampleDataGenerator.GenerateBatch(now);

        // Switch into sample mode and clear any real/pending queue state.
        IsSampleMode = true;
        CancelPendingFilter();
        while (_incomingQueue.TryDequeue(out _)) { }
        _storedSamples.Clear();
        _liveSamples.Clear();
        _seenStoredKeys.Clear();
        _senderMap.Clear();
        Senders.Clear();

        // Create sender cards from the sample seed definitions.
        foreach (var seed in EnOceanSampleDataGenerator.Seeds)
        {
            EnOceanSenderViewModel sender = GetOrCreateSender(seed.SenderId);
            // Leave the last seed unnamed so users can test assigning a 1-to-1 alias immediately!
            if (!string.Equals(seed.SenderId, "0512FF06", StringComparison.OrdinalIgnoreCase))
                sender.Alias = seed.SuggestedAlias;
            sender.EepProfileId = seed.ProfileId;
            sender.EepProfileTitle = seed.ProfileTitle;
        }

        // Replay each generated sample into _liveSamples and update each sender card's latest reading and RSSI.
        foreach (EnOceanTelemetrySample sample in samples)
        {
            _liveSamples.Add(sample);
            EnOceanSenderViewModel sender = GetOrCreateSender(sample.SenderId);
            sender.RecordTelemetry(
                sample.TimestampLocal,
                now,
                sample.SerialNumber,
                sample.RorgDisplay,
                sample.ProfileId,
                sample.ProfileTitle,
                sample.RssiDbm,
                sample.Summary,
                sample.Metrics);
        }

        // Populate the Live Feed table and reset counters.
        DisplayedTelegrams.Clear();
        DisplayedTelegrams.AppendBatch(rows, CreateFilterPredicate());

        Interlocked.Exchange(ref _totalRxCount, rows.Count);
        Interlocked.Exchange(ref _totalTxCount, 0);
        RxCountDisplay = rows.Count;
        TxCountDisplay = 0;

        // Focus the first sample sender and rebuild all chart series.
        SelectedConfigSender = Senders.FirstOrDefault();
        ApplySenderVisibilityFilters();
        NotifySenderCountProperties();
        Charts.SelectedRange = EnOceanChartRange.All;
        RebuildChartsFromEffectiveSamples();
        SetCommandFeedback(true, $"Sample mode: {Senders.Count} senders, {rows.Count:N0} telegrams");
    }

    /// <summary>
    /// Exits synthetic sample mode, clears demo data, and reloads persisted SQLite sender configs and history.
    /// </summary>
    [RelayCommand]
    private async Task ExitEnOceanSampleDataAsync()
    {
        // Reset sample mode and wipe all synthetic senders, feed rows, and samples.
        IsSampleMode = false;
        CancelPendingFilter();
        while (_incomingQueue.TryDequeue(out _)) { }
        DisplayedTelegrams.Clear();
        _storedSamples.Clear();
        _liveSamples.Clear();
        _seenStoredKeys.Clear();
        _senderMap.Clear();
        Senders.Clear();
        SelectedConfigSender = null;
        Interlocked.Exchange(ref _totalRxCount, 0);
        Interlocked.Exchange(ref _totalTxCount, 0);
        RxCountDisplay = 0;
        TxCountDisplay = 0;

        // Restore real persisted configurations and historical telemetry from SQLite.
        await LoadSavedSenderConfigsAsync().ConfigureAwait(false);
        await LoadEnOceanHistoryAsync(Charts.SelectedRange).ConfigureAwait(false);
    }

    /// <summary>
    /// Injects a single synthetic live telegram when in Sample Mode so users can test live animations,
    /// Identify Mode auto-scrolling, and real-time chart appending.
    /// </summary>
    [RelayCommand]
    private void SimulateSamplePing()
    {
        if (!IsSampleMode)
            return;

        // Pick the next sample seed in round-robin fashion using an atomic counter.
        DateTime now = _timeProvider.GetLocalNow().DateTime;
        DateTime nowUtc = now.ToUniversalTime();
        int idx = Interlocked.Increment(ref _samplePingCounter);
        var seed = EnOceanSampleDataGenerator.Seeds[idx % EnOceanSampleDataGenerator.Seeds.Count];
        EnOceanTelemetrySample sample = EnOceanSampleDataGenerator.CreateLivePingSample(seed, now, idx);

        // Append to the bounded live sample ring buffer.
        _liveSamples.Add(sample);
        if (_liveSamples.Count > MaxLiveSamples)
            _liveSamples.RemoveAt(0);

        // Update the sender card's telemetry summary and flash its activity LED animation.
        EnOceanSenderViewModel sender = GetOrCreateSender(sample.SenderId);
        sender.RecordTelemetry(
            sample.TimestampLocal,
            now,
            sample.SerialNumber,
            sample.RorgDisplay,
            sample.ProfileId,
            sample.ProfileTitle,
            sample.RssiDbm,
            sample.Summary,
            sample.Metrics);
        sender.TriggerActivityPulse(nowUtc);

        // If Identify Mode is enabled, bubble the active sender to the top of the list.
        if (IsIdentifyModeEnabled)
            MoveSenderToTop(sender);

        // Build a matching Live Feed row and append it if it passes active filters.
        var row = new EnOceanTelegramRow
        {
            TimestampLocal = sample.TimestampLocal,
            TimeDisplay = sample.TimestampLocal.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            Direction = "RX",
            SerialNumber = sample.SerialNumber,
            Protocol = sample.Protocol,
            PacketType = 1,
            PacketTypeName = "RadioErp1",
            RorgDisplay = sample.RorgDisplay,
            SenderHex = sample.SenderId,
            SenderNormalizedId = sample.SenderId,
            SenderAlias = sender.Alias,
            DestinationHex = "FFFFFFFF",
            ProfileId = sample.ProfileId,
            ProfileTitle = sample.ProfileTitle,
            RssiDbm = sample.RssiDbm,
            RssiDisplay = sample.RssiDbm.HasValue ? $"{sample.RssiDbm.Value} dBm" : "—",
            Summary = sample.Summary,
            DataHex = "LIVE",
            OptionalDataHex = string.Empty,
            RawFrameHex = string.Empty
        };

        DisplayedTelegrams.AppendBatch(new[] { row }, CreateFilterPredicate());
        long rx = Interlocked.Increment(ref _totalRxCount);
        RxCountDisplay = rx;

        // Incrementally append to the chart if possible; otherwise trigger a full chart rebuild.
        if (sender.IsSelected && IsSampleInActiveRange(sample) && !Charts.AppendLiveSample(sample, sender))
            RebuildChartsFromEffectiveSamples();
    }

    /// <summary>Hides the top notification InfoBar banner.</summary>
    [RelayCommand]
    private void DismissNotification() => IsNotificationVisible = false;

    /// <summary>Toggles visibility of the right-hand Packet Inspector panel.</summary>
    [RelayCommand]
    private void ToggleInspector() => IsInspectorExpanded = !IsInspectorExpanded;

    /// <summary>Invokes the host callback to open the EnOcean hardware/driver setup guide dialog.</summary>
    [RelayCommand]
    private void OpenSetupGuide() => _openSetupGuide?.Invoke();

    /// <summary>Copies the raw hexadecimal ESP3 frame of <see cref="SelectedTelegram"/> to the Windows clipboard.</summary>
    [RelayCommand]
    private void CopySelectedRawFrame()
    {
        if (SelectedTelegram is null || string.IsNullOrWhiteSpace(SelectedTelegram.RawFrameHex))
            return;

        try
        {
            _clipboardService.SetText(SelectedTelegram.RawFrameHex);
            SetCommandFeedback(true, "Copied raw ESP3 frame to clipboard");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Exports all currently displayed telegram rows in <see cref="DisplayedTelegrams"/> to a CSV file.
    /// </summary>
    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (_csvExportService is null || DisplayedTelegrams.Count == 0)
            return;

        try
        {
            // Capture an immutable snapshot on the current thread before awaiting file I/O.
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

    /// <summary>
    /// Connects to <c>DataGathering.CoreService</c> over Named Pipes, subscribes to live dongle events,
    /// fetches active protocol profiles, attached FTDI dongles, and Android sync status, and refreshes the UI.
    /// Automatically enters a background retry loop if the service is offline.
    /// </summary>
    [RelayCommand]
    public async Task ConnectAndRefreshAsync()
    {
        // If no pipe client was provided (e.g., offline design/test mode), show a warning banner and stop.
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

        // Prevent overlapping connection attempts using an atomic compare-and-swap (0 -> 1).
        if (Interlocked.CompareExchange(ref _isConnecting, 1, 0) != 0)
            return;

        try
        {
            // Show busy spinner/connecting status on the UI thread.
            await _dispatcher.InvokeAsync(() =>
            {
                IsBusyConnecting = true;
                ServicePillText = "Connecting…";
            }).ConfigureAwait(false);

            // Open the Named Pipe connection if not already connected, then run initial RPC queries.
            if (!_client.IsConnected)
                await _client.ConnectAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            await _client.SubscribeAsync(new[] { PipeActions.AllDonglesWildcard }).ConfigureAwait(false);
            var activeProtocol = await _client.GetActiveProtocolAsync().ConfigureAwait(false);
            var availableProtocols = await _client.ListProtocolsAsync().ConfigureAwait(false);
            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            var sync = await _client.GetSyncStatusAsync().ConfigureAwait(false);

            // Apply fetched service state, protocol catalog, sync badge, and dongle cards on the UI thread.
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
            // Surface connection failure with a Retry button and start periodic auto-reconnect in the background.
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
            // Always clear the in-progress flag and busy indicator even if an exception occurred.
            Interlocked.Exchange(ref _isConnecting, 0);
            await _dispatcher.InvokeAsync(() => IsBusyConnecting = false).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asks <c>CoreService</c> to re-scan USB/FTDI ports for newly plugged EnOcean dongles and updates the UI list.
    /// </summary>
    [RelayCommand]
    private async Task ScanDevicesAsync()
    {
        // If not connected yet, perform a full connect + refresh instead.
        if (_client is null || !_client.IsConnected)
        {
            await ConnectAndRefreshAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            // Trigger hardware scan RPC, then fetch the updated device list.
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

    /// <summary>Sets the clicked dongle card as the active transmit target.</summary>
    /// <param name="dongle">Dongle card to select.</param>
    [RelayCommand]
    private void SelectDongle(DongleCardViewModel? dongle)
    {
        if (dongle is not null)
            SelectedDongle = dongle;
    }

    /// <summary>
    /// Starts or stops live packet streaming on the specified dongle card via <c>CoreService</c>.
    /// </summary>
    /// <param name="dongle">Target dongle card whose streaming state should toggle.</param>
    [RelayCommand]
    private async Task ToggleDongleStreamingAsync(DongleCardViewModel? dongle)
    {
        if (_client is null || !_client.IsConnected || dongle is null) return;
        try
        {
            // Send the opposite streaming command based on current state, then refresh all dongle cards.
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

    /// <summary>
    /// Starts packet streaming on every connected dongle that is not already streaming.
    /// </summary>
    [RelayCommand]
    private async Task StartAllDonglesAsync()
    {
        if (_client is null || !_client.IsConnected) return;
        try
        {
            // Snapshot Dongles with ToArray() before iterating across await points.
            foreach (DongleCardViewModel d in Dongles.ToArray())
            {
                if (!d.IsStreaming)
                    await _client.StartDeviceAsync(d.SerialNumber).ConfigureAwait(false);
            }
            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() => SyncDongleList(devices)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportCommandError("Start All Dongles", ex.Message);
        }
    }

    /// <summary>
    /// Stops packet streaming on every dongle that is currently streaming.
    /// </summary>
    [RelayCommand]
    private async Task StopAllDonglesAsync()
    {
        if (_client is null || !_client.IsConnected) return;
        try
        {
            foreach (DongleCardViewModel d in Dongles.ToArray())
            {
                if (d.IsStreaming)
                    await _client.StopDeviceAsync(d.SerialNumber).ConfigureAwait(false);
            }
            var devices = await _client.GetDevicesAsync().ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() => SyncDongleList(devices)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportCommandError("Stop All Dongles", ex.Message);
        }
    }

    /// <summary>
    /// Disconnects and closes the serial handle for a single dongle via <c>CoreService</c>.
    /// </summary>
    /// <param name="dongle">Dongle card to disconnect.</param>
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

    /// <summary>Toggles live feed capture pause/resume.</summary>
    [RelayCommand]
    private void TogglePause() => IsCapturePaused = !IsCapturePaused;

    /// <summary>
    /// Clears all buffered and displayed telegram rows from the Live Feed and resets the RX/TX counters to zero.
    /// </summary>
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

    /// <summary>
    /// Assigns <see cref="SelectedAssignProfile"/> to the sender of <see cref="SelectedTelegram"/>,
    /// persists the binding to SQLite, re-decodes the selected packet immediately, and updates all matching rows/charts.
    /// </summary>
    [RelayCommand]
    private async Task AssignSelectedEepProfileAsync()
    {
        if (SelectedTelegram is null || SelectedAssignProfile is null) return;
        if (string.IsNullOrWhiteSpace(SelectedTelegram.SenderHex)) return;

        // Normalize the sender ID and bind the chosen EEP profile in the runtime decoder registry.
        string senderId = EnOceanIdNormalizer.Normalize(SelectedTelegram.SenderHex);
        EepProfileInfo profile = SelectedAssignProfile;
        EepRegistry.Default.BindSenderProfile(senderId, profile.ProfileId);

        // Update the corresponding sender card's profile metadata.
        EnOceanSenderViewModel sender = GetOrCreateSender(senderId);
        sender.EepProfileId = profile.ProfileId;
        sender.EepProfileTitle = profile.Title;

        // Save the sender's new EEP profile into SQLite unless we are in demo sample mode.
        if (!IsSampleMode && _repository is not null)
        {
            var record = new EnOceanSenderConfigRecord(
                sender.SenderId,
                EnOceanIdNormalizer.NormalizeAlias(sender.Alias),
                profile.ProfileId,
                sender.IsSelected,
                EnOceanIdNormalizer.NormalizeAlias(sender.Notes),
                DateTime.UtcNow);
            await _repository.UpsertSenderConfigAsync(record, _disposeCts.Token).ConfigureAwait(false);
            _senderConfigs[sender.SenderId] = record;
        }

        // Re-parse the raw frame on the UI thread to immediately refresh the Packet Inspector fields and chart series.
        await _dispatcher.InvokeAsync(() =>
        {
            if (!string.IsNullOrWhiteSpace(SelectedTelegram.RawFrameHex))
            {
                try
                {
                    // Reconstruct the Esp3Packet from RawFrameHex using Esp3ParserContext so EepRegistry can decode it.
                    var parser = new Esp3ParserContext();
                    Esp3Packet? parsed = null;
                    parser.PacketReceived += (_, p) => parsed = p;
                    parser.Feed(Convert.FromHexString(SelectedTelegram.RawFrameHex));

                    if (parsed is not null)
                    {
                        var decoded = EepRegistry.Default.DecodeEsp3(parsed, profile.ProfileId);
                        SelectedTelegram.ProfileId = decoded.ProfileId;
                        SelectedTelegram.ProfileTitle = decoded.ProfileTitle;
                        SelectedTelegram.Summary = decoded.Summary;
                        SelectedTelegram.DecodedFields = decoded.Fields
                            .Select(f => new EepFieldDto
                            {
                                Name = f.Name,
                                Value = f.Value,
                                Unit = f.Unit,
                                NumericValue = f.NumericValue
                            })
                            .ToList();

                        SelectedPacketFields.Clear();
                        foreach (var f in SelectedTelegram.DecodedFields)
                            SelectedPacketFields.Add(f);
                    }
                }
                catch (Exception ex)
                {
                    ReportCommandError("EEP Decode Failed", ex.Message);
                    return;
                }
            }

            // Retroactively decode any cached rows/samples from the same sender, rebuild charts, and re-filter the feed.
            ReDecodeSamplesAndRowsForSender(sender, profile.ProfileId);
            RebuildChartsFromEffectiveSamples();
            OnPropertyChanged(nameof(SelectedPacketGuidance));
            DisplayedTelegrams.RebuildFilterSynchronously(CreateFilterPredicate());
            SetCommandFeedback(true, $"Assigned {profile.ProfileId} to {sender.DisplayName}");
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates the ERP1 form fields and transmits an EnOcean Radio ERP1 telegram through the selected dongle.
    /// </summary>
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
            // Parse the RORG and Status hex strings into single bytes and measure round-trip execution time.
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

    /// <summary>
    /// Validates the ERP2 form fields, constructs an ESP3-wrapped ERP2 packet, and transmits it via the selected dongle.
    /// </summary>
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
            // Convert hex strings into raw byte arrays (destination defaults to empty for broadcast).
            byte[] orig = Convert.FromHexString(CleanHex(Erp2OriginatorIdHex));
            byte[] dest = string.IsNullOrWhiteSpace(Erp2DestinationIdHex)
                ? Array.Empty<byte>()
                : Convert.FromHexString(CleanHex(Erp2DestinationIdHex));
            byte[] payload = Convert.FromHexString(CleanHex(Erp2PayloadHex));

            // Pack the ERP2 header, originator/destination IDs, and payload into an ESP3 packet frame.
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

    /// <summary>
    /// Sends either a raw ESP3 hex frame override or the selected ESP3 common command to the target dongle.
    /// </summary>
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

            // If the user supplied a raw ESP3 frame hex string, transmit it verbatim; otherwise send the structured common command.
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

    /// <summary>
    /// Prompts the user to pick a JSON protocol definition file, loads and parses it, and applies it
    /// either through <c>CoreService</c> (if connected) or locally in offline mode.
    /// </summary>
    [RelayCommand]
    private async Task LoadProtocolJsonAsync()
    {
        // Ask the injected file dialog service to pick a protocol JSON profile.
        string? filePath = _fileDialogService.ShowOpenFileDialog(
            "Load Device & Protocol JSON Profile",
            "Protocol JSON (*.json)|*.json|All Files (*.*)|*.*",
            ProtocolDefinitionLoader.DefaultProtocolsDirectory);

        // Abort if the user canceled the file picker.
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            // Parse and validate the JSON protocol schema into a ProtocolDefinition object.
            var def = ProtocolDefinitionLoader.LoadFromFile(filePath);
            string json = ProtocolDefinitionLoader.SerializeToJson(def);

            // If connected to CoreService, push the protocol to the service so it can re-scan/re-frame dongles.
            if (_client is { IsConnected: true })
            {
                var info = await _client.LoadProtocolAsync(new LoadProtocolRequestDto
                {
                    FilePath = filePath,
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
                // Otherwise apply the protocol definition locally so the user can inspect commands offline.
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

    /// <summary>
    /// Exports the currently active <see cref="ProtocolDefinition"/> to a user-chosen <c>.json</c> file.
    /// </summary>
    [RelayCommand]
    private void ExportProtocolJson()
    {
        string? filePath = _fileDialogService.ShowSaveFileDialog(
            "Export Active Protocol JSON Profile",
            "Protocol JSON (*.json)|*.json",
            $"{_activeProtocol.Id}.protocol.json",
            ".json");

        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            ProtocolDefinitionLoader.SaveToFile(_activeProtocol, filePath);
            SetCommandFeedback(true, $"Exported protocol JSON to {Path.GetFileName(filePath)}");
        }
        catch (Exception ex)
        {
            ReportCommandError("Failed to Export Protocol JSON", ex.Message);
        }
    }

    /// <summary>
    /// Switches the active protocol profile to <see cref="SelectedProtocolProfile"/> via <c>CoreService</c>
    /// or from local JSON/file fallback when offline.
    /// </summary>
    [RelayCommand]
    private async Task ApplySelectedProtocolProfileAsync()
    {
        if (SelectedProtocolProfile is null)
            return;

        try
        {
            // When CoreService is online, ask the service to switch protocol and re-enumerate matching hardware.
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
            // Offline fallback 1: parse embedded ProtocolJson text carried inside the DTO.
            else if (!string.IsNullOrWhiteSpace(SelectedProtocolProfile.ProtocolJson))
            {
                var def = ProtocolDefinitionLoader.LoadFromJson(SelectedProtocolProfile.ProtocolJson);
                ApplyProtocolDefinition(def);
                SetCommandFeedback(true, $"Loaded '{def.Name}' locally");
            }
            // Offline fallback 2: load from the DTO's file path on disk if it exists.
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

    /// <summary>
    /// Validates and sends either a raw protocol frame, a text command, or a structured JSON-defined command
    /// to the currently selected dongle.
    /// </summary>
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

            // Raw frame hex overrides the structured command builder when non-empty.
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
                // Determine whether this JSON command uses ASCII text framing or binary command ID + hex parameters.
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

    /// <summary>
    /// Sets a custom local date/time window for chart history and triggers an immediate SQLite reload.
    /// Automatically swaps the endpoints if the caller passed them in reverse order.
    /// </summary>
    /// <param name="fromLocalInclusive">Inclusive start timestamp in local time.</param>
    /// <param name="toLocalInclusive">Inclusive end timestamp in local time.</param>
    /// <returns>A <see cref="Task"/> representing the history reload operation.</returns>
    public Task LoadEnOceanCustomRangeAsync(DateTime fromLocalInclusive, DateTime toLocalInclusive)
    {
        // Swap bounds using tuple deconstruction if start is after end.
        if (fromLocalInclusive > toLocalInclusive)
            (fromLocalInclusive, toLocalInclusive) = (toLocalInclusive, fromLocalInclusive);

        // Store exclusive end (+1 second) so the entire final second is included in SQLite range queries.
        lock (_historyCtsSync)
        {
            _customRange = (fromLocalInclusive, toLocalInclusive, toLocalInclusive.AddSeconds(1));
        }

        return LoadEnOceanHistoryAsync(EnOceanChartRange.Custom);
    }

    /// <summary>
    /// Queries historical UART chunks from SQLite for the requested <paramref name="range"/>, decodes them
    /// on a background thread, updates sender cards, and rebuilds all chart series.
    /// Cancels any earlier in-flight history load to avoid stale data overwriting newer selections.
    /// </summary>
    /// <param name="range">Predefined or custom time window to load.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous load and chart rebuild.</returns>
    public async Task LoadEnOceanHistoryAsync(EnOceanChartRange range)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        // In Sample Mode, skip SQLite and simply re-filter the in-memory synthetic samples.
        if (IsSampleMode)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                Charts.SelectedRange = range;
                RebuildChartsFromEffectiveSamples();
            }).ConfigureAwait(false);
            return;
        }

        // Cancel any previous history query and obtain a fresh CancellationToken for this request.
        CancellationTokenSource loadCts = ReplaceHistoryLoadCts();
        CancellationToken ct = loadCts.Token;

        try
        {
            // Show the loading indicator on the Charts tab.
            await _dispatcher.InvokeAsync(() =>
            {
                Charts.SelectedRange = range;
                Charts.IsLoadingHistory = true;
            }, ct).ConfigureAwait(false);

            IReadOnlyList<EnOceanTelemetrySample> decodedStored = Array.Empty<EnOceanTelemetrySample>();
            (DateTime? startLocal, DateTime? endLocalExclusive) = GetChartRangeBoundsLocal(range);

            // Fetch and decode persisted SQLite UART chunks unless the user chose Live Session Only.
            if (range != EnOceanChartRange.LiveOnly && _repository is not null)
            {
                DateTime? startUtc = startLocal?.ToUniversalTime();
                DateTime? endUtc = endLocalExclusive?.ToUniversalTime();

                IReadOnlyList<StoredUartChunk> chunks = await _repository
                    .GetStoredUartChunksAsync(startUtc, endUtc, 50_000, ct)
                    .ConfigureAwait(false);

                // Offload CPU-heavy ESP3/EEP frame parsing to a background thread pool worker.
                if (chunks.Count > 0)
                {
                    decodedStored = await Task
                        .Run(() => EnOceanHistoryDecoder.DecodeChunks(chunks), ct)
                        .ConfigureAwait(false);
                }
            }

            ct.ThrowIfCancellationRequested();

            DateTime nowLocal = _timeProvider.GetLocalNow().DateTime;
            string summary = FormatChartRangeSummary(range, startLocal, endLocalExclusive);

            // Apply decoded historical samples onto UI collections on the WPF dispatcher thread.
            await _dispatcher.InvokeAsync(() =>
            {
                _storedSamples.Clear();
                _seenStoredKeys.Clear();

                for (int i = 0; i < decodedStored.Count; i++)
                {
                    EnOceanTelemetrySample sample = decodedStored[i];
                    if (!EnOceanIdNormalizer.IsValidRadioSenderId(sample.SenderId))
                        continue;

                    // Record each sample and its deduplication key so live samples won't duplicate SQLite rows.
                    _storedSamples.Add(sample);
                    _seenStoredKeys.Add(BuildSampleDedupKey(sample));

                    // Update (or create) the sender card with its latest historical reading.
                    EnOceanSenderViewModel sender = GetOrCreateSender(sample.SenderId);
                    sender.RecordTelemetry(
                        sample.TimestampLocal,
                        nowLocal,
                        sample.SerialNumber,
                        sample.RorgDisplay,
                        sample.ProfileId,
                        sample.ProfileTitle,
                        sample.RssiDbm,
                        sample.Summary,
                        sample.Metrics);
                }

                ApplySenderVisibilityFilters();
                NotifySenderCountProperties();
                RebuildChartsFromEffectiveSamples(summary);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when the user switches chart ranges rapidly or the ViewModel is disposed.
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Failed loading EnOcean UART history: {0}", ex.Message);
        }
        finally
        {
            // Hide the loading indicator and clean up this request's CancellationTokenSource.
            if (Volatile.Read(ref _disposed) == 0)
            {
                try
                {
                    await _dispatcher.InvokeAsync(() => Charts.IsLoadingHistory = false).ConfigureAwait(false);
                }
                catch
                {
                }
            }
            ReleaseHistoryLoadCts(loadCts);
        }
    }

    /// <summary>
    /// Merges stored and live samples matching the active date range and checked senders,
    /// then instructs <see cref="Charts"/> to rebuild all series and KPI cards.
    /// </summary>
    /// <param name="explicitRangeSummary">Optional pre-formatted range label; computed from <c>Charts.SelectedRange</c> if omitted.</param>
    private void RebuildChartsFromEffectiveSamples(string? explicitRangeSummary = null)
    {
        // Combine SQLite history + live session samples within the active range.
        List<EnOceanTelemetrySample> effective = BuildEffectiveSamplesForActiveRange();
        // Collect only the sender cards whose checkboxes are currently enabled.
        var selectedSenders = new List<EnOceanSenderViewModel>(Senders.Count);
        for (int i = 0; i < Senders.Count; i++)
        {
            if (Senders[i].IsSelected)
                selectedSenders.Add(Senders[i]);
        }

        string rangeSummary = explicitRangeSummary ?? Charts.ActiveRangeSummary;
        if (explicitRangeSummary is null)
        {
            (DateTime? s, DateTime? e) = GetChartRangeBoundsLocal(Charts.SelectedRange);
            rangeSummary = FormatChartRangeSummary(Charts.SelectedRange, s, e);
        }

        Charts.RebuildFromSamples(effective, selectedSenders, rangeSummary);
    }

    /// <summary>
    /// Combines <c>_storedSamples</c> and <c>_liveSamples</c> for the active chart time range,
    /// using <c>_seenStoredKeys</c> to avoid double-counting packets present in both lists.
    /// </summary>
    private List<EnOceanTelemetrySample> BuildEffectiveSamplesForActiveRange()
    {
        var merged = new List<EnOceanTelemetrySample>(_storedSamples.Count + _liveSamples.Count);
        var seen = new HashSet<string>(_seenStoredKeys, StringComparer.Ordinal);

        // First add all persisted SQLite samples falling within the active range.
        for (int i = 0; i < _storedSamples.Count; i++)
        {
            if (IsSampleInActiveRange(_storedSamples[i]))
                merged.Add(_storedSamples[i]);
        }

        // Then append live session samples that are in range and not already represented in SQLite history.
        for (int i = 0; i < _liveSamples.Count; i++)
        {
            EnOceanTelemetrySample live = _liveSamples[i];
            if (!IsSampleInActiveRange(live))
                continue;
            if (seen.Add(BuildSampleDedupKey(live)))
                merged.Add(live);
        }

        return merged;
    }

    /// <summary>
    /// Checks whether a telemetry sample belongs in the currently selected chart range.
    /// </summary>
    private bool IsSampleInActiveRange(EnOceanTelemetrySample sample)
    {
        // Exclude historical DB rows when the user selected "Live Session Only".
        if (Charts.SelectedRange == EnOceanChartRange.LiveOnly && sample.IsStoredHistory)
            return false;

        (DateTime? startLocal, DateTime? endLocalExclusive) = GetChartRangeBoundsLocal(Charts.SelectedRange);
        if (startLocal.HasValue && sample.TimestampLocal < startLocal.Value)
            return false;
        if (endLocalExclusive.HasValue && sample.TimestampLocal >= endLocalExclusive.Value)
            return false;
        return true;
    }

    /// <summary>
    /// Translates an <see cref="EnOceanChartRange"/> enum value into local start (inclusive) and end (exclusive) bounds.
    /// Returns <c>(null, null)</c> for unbounded ranges such as <c>All</c> or <c>LiveOnly</c>.
    /// </summary>
    private (DateTime? StartLocal, DateTime? EndLocalExclusive) GetChartRangeBoundsLocal(EnOceanChartRange range)
    {
        DateTime now = _timeProvider.GetLocalNow().DateTime;
        DateTime today = now.Date;
        return range switch
        {
            EnOceanChartRange.Last12Hours => (now.AddHours(-12), null),
            EnOceanChartRange.Last24Hours => (now.AddHours(-24), null),
            EnOceanChartRange.Today => (today, today.AddDays(1)),
            EnOceanChartRange.ThisWeek => GetCurrentWeekBounds(today),
            EnOceanChartRange.Custom => GetCustomRangeBoundsLocal(),
            _ => (null, null)
        };
    }

    /// <summary>Thread-safely reads the current custom range start and exclusive end timestamps.</summary>
    private (DateTime? StartLocal, DateTime? EndLocalExclusive) GetCustomRangeBoundsLocal()
    {
        lock (_historyCtsSync)
            return (_customRange.StartLocal, _customRange.EndLocalExclusive);
    }

    /// <summary>
    /// Computes the Monday-to-Monday local date range covering the week that contains <paramref name="today"/>.
    /// </summary>
    private static (DateTime? StartLocal, DateTime? EndLocalExclusive) GetCurrentWeekBounds(DateTime today)
    {
        // Convert .NET DayOfWeek (Sunday=0..Saturday=6) to Monday=0..Sunday=6 offset.
        int daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        DateTime weekStart = today.AddDays(-daysSinceMonday);
        return (weekStart, weekStart.AddDays(7));
    }

    /// <summary>Formats a human-readable summary label describing the active chart date/time range.</summary>
    private string FormatChartRangeSummary(EnOceanChartRange range, DateTime? startLocal, DateTime? endLocalExclusive)
    {
        if (IsSampleMode)
            return "Sample 24h Dataset (In-Memory)";

        return range switch
        {
            EnOceanChartRange.Last12Hours => "Last 12 Hours",
            EnOceanChartRange.Last24Hours => "Last 24 Hours",
            EnOceanChartRange.Today when startLocal.HasValue => $"Today ({startLocal.Value:yyyy-MM-dd})",
            EnOceanChartRange.ThisWeek when startLocal.HasValue && endLocalExclusive.HasValue =>
                $"This Week ({startLocal.Value:MM-dd} → {endLocalExclusive.Value.AddDays(-1):MM-dd})",
            EnOceanChartRange.LiveOnly => "Live Session Only",
            EnOceanChartRange.Custom => FormatCustomSummary(),
            _ => "All Stored + Live"
        };
    }

    /// <summary>Formats the custom date/time range into a readable <c>start → end</c> string.</summary>
    private string FormatCustomSummary()
    {
        lock (_historyCtsSync)
            return $"{_customRange.StartLocal:yyyy-MM-dd HH:mm:ss} → {_customRange.ToLocalDisplay:yyyy-MM-dd HH:mm:ss}";
    }

    /// <summary>
    /// Returns <c>true</c> if a telegram row is a received (RX) ERP1 or ERP2 radio frame with a valid Sender ID.
    /// </summary>
    private static bool IsRadioRxSenderRow(EnOceanTelegramRow row) =>
        string.Equals(row.Direction, "RX", StringComparison.OrdinalIgnoreCase) &&
        row.PacketType is (byte)Esp3PacketType.RadioErp1 or (byte)Esp3PacketType.RadioErp2 &&
        EnOceanIdNormalizer.IsValidRadioSenderId(row.SenderNormalizedId);

    /// <summary>
    /// Builds a deduplication key combining Sender ID, 1-second-resolution UTC ticks, and raw frame hex.
    /// </summary>
    private static string BuildSampleDedupKey(EnOceanTelemetrySample sample) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{sample.SenderId}|{sample.TimestampUtc.Ticks / TimeSpan.TicksPerSecond}|{sample.RawFrameHex}");

    /// <summary>
    /// Re-decodes all stored and live chart samples as well as visible feed rows belonging to <paramref name="sender"/>
    /// after the user assigns a new EEP profile (<paramref name="profileId"/>).
    /// </summary>
    private void ReDecodeSamplesAndRowsForSender(EnOceanSenderViewModel sender, string profileId)
    {
        var metricNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Re-decode historical SQLite samples belonging to this sender.
        for (int i = 0; i < _storedSamples.Count; i++)
        {
            if (string.Equals(_storedSamples[i].SenderId, sender.SenderId, StringComparison.OrdinalIgnoreCase))
            {
                EnOceanTelemetrySample updated = EnOceanHistoryDecoder.ReDecodeSample(_storedSamples[i], profileId);
                _storedSamples[i] = updated;
                foreach (var m in updated.Metrics)
                    metricNames.Add(m.DisplayName);
                // Keep the sender card's summary aligned with the newest sample seen so far.
                if (updated.TimestampLocal >= sender.LastSeenLocal)
                {
                    sender.LastSummary = updated.Summary;
                    sender.EepProfileTitle = updated.ProfileTitle;
                }
            }
        }

        // Re-decode in-memory live samples belonging to this sender.
        for (int i = 0; i < _liveSamples.Count; i++)
        {
            if (string.Equals(_liveSamples[i].SenderId, sender.SenderId, StringComparison.OrdinalIgnoreCase))
            {
                EnOceanTelemetrySample updated = EnOceanHistoryDecoder.ReDecodeSample(_liveSamples[i], profileId);
                _liveSamples[i] = updated;
                foreach (var m in updated.Metrics)
                    metricNames.Add(m.DisplayName);
                if (updated.TimestampLocal >= sender.LastSeenLocal)
                {
                    sender.LastSummary = updated.Summary;
                    sender.EepProfileTitle = updated.ProfileTitle;
                }
            }
        }

        // Update the metric chips shown on the sender card (e.g., Temperature, Humidity).
        if (metricNames.Count > 0)
            sender.ReplaceMetricChips(metricNames);

        // Also re-decode every visible telegram row in the Live Feed that has raw ESP3 frame bytes.
        EnOceanTelegramRow[] rows = DisplayedTelegrams.CaptureSnapshot();
        for (int i = 0; i < rows.Length; i++)
        {
            EnOceanTelegramRow row = rows[i];
            if (!string.Equals(row.SenderNormalizedId, sender.SenderId, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(row.RawFrameHex))
            {
                continue;
            }

            try
            {
                // Parse the raw ESP3 bytes and re-run EEP decoding with the newly assigned profile.
                var parser = new Esp3ParserContext();
                Esp3Packet? parsed = null;
                parser.PacketReceived += (_, p) => parsed = p;
                parser.Feed(Convert.FromHexString(row.RawFrameHex));
                if (parsed is null) continue;

                var decoded = EepRegistry.Default.DecodeEsp3(parsed, profileId);
                row.ProfileId = decoded.ProfileId;
                row.ProfileTitle = decoded.ProfileTitle;
                row.Summary = decoded.Summary;
                row.DecodedFields = decoded.Fields
                    .Select(f => new EepFieldDto
                    {
                        Name = f.Name,
                        Value = f.Value,
                        Unit = f.Unit,
                        NumericValue = f.NumericValue
                    })
                    .ToList();
            }
            catch
            {
                // Ignore malformed historical raw frames during bulk re-decoding.
            }
        }
    }

    /// <summary>
    /// Looks up an existing <see cref="EnOceanSenderViewModel"/> by normalized Sender ID or creates,
    /// hydrates from saved config, registers, and adds a new sender card to <see cref="Senders"/>.
    /// </summary>
    private EnOceanSenderViewModel GetOrCreateSender(string normalizedSenderId)
    {
        if (_senderMap.TryGetValue(normalizedSenderId, out EnOceanSenderViewModel? existing))
            return existing;

        // Assign a deterministic palette color index based on discovery order.
        int colorIndex = Senders.Count;
        var sender = new EnOceanSenderViewModel(
            normalizedSenderId,
            colorIndex,
            OnSenderSelectionChanged,
            SoloSender,
            OnSenderConfigureRequested);

        // Apply any persisted alias/notes/EEP/selection state loaded from SQLite.
        if (_senderConfigs.TryGetValue(normalizedSenderId, out EnOceanSenderConfigRecord? cfg))
            sender.ApplyConfig(cfg);

        _senderMap[normalizedSenderId] = sender;
        Senders.Add(sender);
        return sender;
    }

    /// <summary>
    /// Moves a sender card to index 0 of <see cref="Senders"/> (used in Identify Mode when a device transmits).
    /// </summary>
    private void MoveSenderToTop(EnOceanSenderViewModel sender)
    {
        int idx = Senders.IndexOf(sender);
        if (idx > 0)
            Senders.Move(idx, 0);
    }

    /// <summary>
    /// Evaluates <see cref="SenderSearchText"/> and <see cref="SenderDirectoryFilterMode"/> for every sender card,
    /// updating <c>IsVisibleInSidebar</c> and <c>IsVisibleInDirectory</c> without removing items from <see cref="Senders"/>.
    /// </summary>
    private void ApplySenderVisibilityFilters()
    {
        string query = SenderSearchText?.Trim() ?? string.Empty;
        bool hasQuery = query.Length > 0;
        string mode = SenderDirectoryFilterMode;

        for (int i = 0; i < Senders.Count; i++)
        {
            EnOceanSenderViewModel s = Senders[i];
            bool matchesQuery = !hasQuery
                || s.SenderId.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.Alias.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.EepProfileId.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.LastSummary.Contains(query, StringComparison.OrdinalIgnoreCase);

            // The compact sidebar filter rail filters only by text search.
            s.IsVisibleInSidebar = matchesQuery;

            // The full Senders directory also applies the selected mode chip ("All", "Selected", "Named", "Active").
            bool matchesMode = mode switch
            {
                "Selected" => s.IsSelected,
                "Named" => s.HasAlias,
                "Active" => s.IsRecentlyActive,
                _ => true
            };

            s.IsVisibleInDirectory = matchesQuery && matchesMode;
        }
    }

    /// <summary>Notifies WPF that computed sender count/summary properties need re-evaluation.</summary>
    private void NotifySenderCountProperties()
    {
        OnPropertyChanged(nameof(TotalSenderCount));
        OnPropertyChanged(nameof(SelectedSenderCount));
        OnPropertyChanged(nameof(HasAnySenders));
        OnPropertyChanged(nameof(SenderFilterSummary));
    }

    /// <summary>
    /// Propagates a newly saved or cleared alias onto all existing telegram rows in the Live Feed matching <paramref name="senderId"/>.
    /// </summary>
    private void UpdateTelegramRowsForSender(string senderId, string alias)
    {
        EnOceanTelegramRow[] snapshot = DisplayedTelegrams.CaptureSnapshot();
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (string.Equals(snapshot[i].SenderNormalizedId, senderId, StringComparison.OrdinalIgnoreCase))
                snapshot[i].SenderAlias = alias;
        }
    }

    /// <summary>Validates all five hex fields in the ERP1 transmit form and sets <see cref="Erp1ValidationError"/>.</summary>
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

    /// <summary>Validates Originator ID (3/4/6 bytes), optional Destination ID (4 bytes), and Payload for ERP2 transmit.</summary>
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

    /// <summary>Validates either the raw ESP3 frame override (must begin with sync byte 0x55) or structured command parameter hex.</summary>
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

    /// <summary>Validates dynamic JSON protocol command inputs (raw frame, ASCII text command, or hex parameters/optional data).</summary>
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

    /// <summary>
    /// Discovers built-in and user-placed JSON protocol files from disk to populate <see cref="AvailableProtocols"/> at startup.
    /// </summary>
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

    /// <summary>
    /// Replaces the local protocol dropdown list with the catalog reported by <c>CoreService</c> and activates the current profile.
    /// </summary>
    private void SyncProtocolCatalog(IReadOnlyList<ProtocolProfileInfoDto> catalog, ProtocolProfileInfoDto active)
    {
        AvailableProtocols.Clear();
        foreach (var item in catalog)
            AvailableProtocols.Add(item);

        // Ensure the active profile appears in the dropdown even if it was loaded from an ad-hoc path.
        if (!string.IsNullOrWhiteSpace(active.Id) &&
            !AvailableProtocols.Any(p => string.Equals(p.Id, active.Id, StringComparison.OrdinalIgnoreCase)))
        {
            AvailableProtocols.Insert(0, active);
        }

        ApplyProtocolProfileDto(active);
    }

    /// <summary>Parses the JSON inside a <see cref="ProtocolProfileInfoDto"/> (if present) and selects it in the dropdown.</summary>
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

    /// <summary>
    /// Applies a parsed <see cref="ProtocolDefinition"/> to the workbench UI: updates protocol badges,
    /// toggles ERP1/ERP2 tab visibility, and rebuilds the command categories and command list.
    /// </summary>
    private void ApplyProtocolDefinition(ProtocolDefinition def)
    {
        _activeProtocol = def;
        ActiveProtocolName = def.Name;
        ActiveProtocolDescription = def.Description;
        ActiveProtocolBadge = $"{def.Communication.Uart.BaudRate} bps · {def.Communication.Framing.Mode} · {def.Hardware.SupportedFtdiChips.Count} FTDI chips · {def.Commands.Count} cmds";
        // Only show EnOcean ERP1/ERP2 radio tabs when the protocol declares "erp1" or "erp2" capability tags.
        SupportsErpTabs = def.HasTag("erp1") || def.HasTag("erp2");

        if (!SupportsErpTabs)
            SelectedTransmitTabIndex = 2;

        // Collect unique command categories while keeping "All" as the first chip.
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

    /// <summary>Filters <c>_activeProtocol.Commands</c> by <see cref="SelectedCommandCategory"/> into <see cref="FilteredProtocolCommands"/>.</summary>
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

    /// <summary>
    /// Rebuilds the dynamic <see cref="ActiveCommandParameters"/> input controls whenever the user picks a different command.
    /// </summary>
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

        // Suppress SyncParametersToHex while initializing default values so defaults don't overwrite each other.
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

    /// <summary>
    /// Concatenates values from all <see cref="ActiveCommandParameters"/> editors into <see cref="ProtocolParametersHex"/>
    /// and <see cref="ProtocolOptionalHex"/>, encoding ASCII fields to hex when requested.
    /// </summary>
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

    /// <summary>Handles Named Pipe push notifications when <c>CoreService</c> switches the active protocol profile.</summary>
    private void OnPipeProtocolChanged(ProtocolProfileInfoDto info)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            ApplyProtocolProfileDto(info);
            SetCommandFeedback(true, $"Protocol active: {info.Name}");
        });
    }

    /// <summary>
    /// Validates a user-entered hexadecimal string for even digit count, valid hex characters (0-9, A-F),
    /// and optional allowed byte lengths.
    /// </summary>
    /// <param name="raw">Raw user input (spaces, hyphens, and colons are stripped before checking).</param>
    /// <param name="allowedByteCounts">Optional array of permitted byte lengths, or <c>null</c> for any length.</param>
    /// <param name="allowEmpty">Whether an empty input string should be treated as valid.</param>
    /// <param name="error">Outputs a short human-readable error message when validation returns <c>false</c>.</param>
    /// <returns><c>true</c> if valid; otherwise <c>false</c>.</returns>
    private static bool ValidateHex(string? raw, int[]? allowedByteCounts, bool allowEmpty, out string error)
    {
        // Strip common separators (" ", "-", ":") before validating digits.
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

        // Bitwise "& 1" checks if the length is odd (each byte requires exactly 2 hex characters).
        if ((cleaned.Length & 1) != 0)
        {
            error = "even number of hex digits required";
            return false;
        }

        // Verify every character is a valid hexadecimal digit (0-9, a-f, A-F).
        for (int i = 0; i < cleaned.Length; i++)
        {
            if (!Uri.IsHexDigit(cleaned[i]))
            {
                error = $"invalid hex character '{cleaned[i]}'";
                return false;
            }
        }

        // If specific byte lengths are required (e.g., 4 bytes for Sender ID), enforce them here.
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

    /// <summary>
    /// Verifies that <c>CoreService</c> is connected and resolves a target dongle serial number
    /// (preferring <see cref="SelectedDongle"/>, or falling back to the first attached dongle).
    /// </summary>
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

    /// <summary>Formats a concise single-line TX result message including optional dongle response summary and latency.</summary>
    private static string FormatTxResponse(string label, Esp3PacketDto? resp, long elapsedMs)
    {
        if (resp is null)
            return $"{label} · Sent ({elapsedMs} ms)";
        return $"{label} · {resp.Summary} ({elapsedMs} ms)";
    }

    /// <summary>Updates the bottom-bar command status message on the UI thread and clears stale non-retryable error banners on success.</summary>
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

    /// <summary>Updates command feedback as failed and displays an Error notification banner on the UI thread.</summary>
    private void ReportCommandError(string title, string detail, bool showRetry = false)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            LastCommandSucceeded = false;
            LastCommandResultText = title;
            ShowNotification(NotificationSeverity.Error, title, detail, showRetry);
        });
    }

    /// <summary>Populates and shows the top Fluent InfoBar notification banner.</summary>
    private void ShowNotification(NotificationSeverity severity, string title, string message, bool showRetry)
    {
        NotificationSeverity = severity;
        NotificationTitle = title;
        NotificationMessage = message;
        ShowNotificationRetry = showRetry;
        IsNotificationVisible = true;
    }

    /// <summary>
    /// Pipe event handler for incoming (RX) packets; increments the RX counter and enqueues the row
    /// into <c>_incomingQueue</c> for batched UI processing unless paused or in sample mode.
    /// </summary>
    private void OnPipePacketReceived(Esp3PacketDto dto)
    {
        Interlocked.Increment(ref _totalRxCount);
        if (IsCapturePaused || IsSampleMode) return;
        _incomingQueue.Enqueue(ToRow(dto));
    }

    /// <summary>
    /// Pipe event handler for outgoing (TX) packets echoed back from <c>CoreService</c>.
    /// </summary>
    private void OnPipePacketSent(Esp3PacketDto dto)
    {
        Interlocked.Increment(ref _totalTxCount);
        if (IsCapturePaused || IsSampleMode) return;
        _incomingQueue.Enqueue(ToRow(dto));
    }

    /// <summary>
    /// Converts a wire-level <see cref="Esp3PacketDto"/> from the Named Pipe into a UI-ready <see cref="EnOceanTelegramRow"/>.
    /// </summary>
    private static EnOceanTelegramRow ToRow(Esp3PacketDto dto)
    {
        // Convert UTC timestamp from CoreService to local wall-clock time for display.
        DateTime local = dto.TimestampUtc.Kind == DateTimeKind.Utc
            ? dto.TimestampUtc.ToLocalTime()
            : dto.TimestampUtc;
        string normalizedSender = EnOceanIdNormalizer.Normalize(dto.SenderHex);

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
            SenderNormalizedId = normalizedSender,
            DestinationHex = dto.DestinationHex,
            ProfileId = dto.ProfileId,
            ProfileTitle = dto.ProfileTitle,
            RssiDbm = dto.RssiDbm,
            RssiDisplay = dto.RssiDbm.HasValue ? $"{dto.RssiDbm.Value} dBm" : "—",
            Summary = dto.Summary,
            DataHex = dto.DataHex,
            OptionalDataHex = dto.OptionalDataHex,
            RawFrameHex = dto.RawFrameHex,
            IsTeachIn = dto.IsTeachIn,
            DecodedFields = dto.DecodedFields ?? new List<EepFieldDto>()
        };
    }

    /// <summary>
    /// Periodic timer callback (every 60 ms) that drains up to 500 queued telegrams per tick,
    /// updates sender cards, triggers Identify Mode/activity pulses, appends live chart points,
    /// and refreshes relative "last seen" ages every 10 seconds.
    /// </summary>
    private async Task FlushIncomingQueueAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        // Read atomic RX/TX counters and check whether 10 seconds have passed since the last relative-age refresh.
        long rx = Interlocked.Read(ref _totalRxCount);
        long tx = Interlocked.Read(ref _totalTxCount);
        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        bool shouldRefreshAges = nowUtc - _lastAgeRefreshUtc >= AgeRefreshInterval && Senders.Count > 0;

        // Fast exit: avoid dispatching to the UI thread if nothing new arrived and no age refresh is due.
        if (_incomingQueue.IsEmpty && rx == RxCountDisplay && tx == TxCountDisplay && !shouldRefreshAges)
            return;

        // Drain up to 500 rows in one batch to keep the UI responsive under heavy RF traffic.
        var drained = new List<EnOceanTelegramRow>(128);
        while (drained.Count < 500 && _incomingQueue.TryDequeue(out var row))
            drained.Add(row);

        // Marshal all collection mutations and property updates onto the WPF UI thread.
        await _dispatcher.InvokeAsync(() =>
        {
            if (shouldRefreshAges)
            {
                _lastAgeRefreshUtc = nowUtc;
                DateTime nowLocal = _timeProvider.GetLocalNow().DateTime;
                for (int i = 0; i < Senders.Count; i++)
                    Senders[i].RefreshRelativeTime(nowLocal);
            }

            RxCountDisplay = rx;
            TxCountDisplay = tx;

            if (drained.Count == 0)
                return;

            DateTime currentLocal = _timeProvider.GetLocalNow().DateTime;
            bool senderListChanged = false;
            bool needsChartRebuild = false;
            bool appendedChartPoints = false;

            for (int i = 0; i < drained.Count; i++)
            {
                EnOceanTelegramRow row = drained[i];
                // Non-radio or TX rows don't create new sender cards, but still inherit any known alias.
                if (!IsRadioRxSenderRow(row))
                {
                    if (!string.IsNullOrEmpty(row.SenderNormalizedId) &&
                        _senderMap.TryGetValue(row.SenderNormalizedId, out EnOceanSenderViewModel? knownSender))
                    {
                        row.SenderAlias = knownSender.Alias;
                    }
                    continue;
                }

                // Look up or register the transmitting sender card.
                bool existed = _senderMap.ContainsKey(row.SenderNormalizedId);
                EnOceanSenderViewModel sender = GetOrCreateSender(row.SenderNormalizedId);
                if (!existed)
                    senderListChanged = true;

                row.SenderAlias = sender.Alias;

                // Extract numeric sensor metrics (Temperature, Humidity, RSSI, etc.) and update the sender card.
                IReadOnlyList<EnOceanMetricPoint> metrics = EnOceanMetricExtractor.Extract(row.DecodedFields, row.RssiDbm);
                sender.RecordTelemetry(
                    row.TimestampLocal,
                    currentLocal,
                    row.SerialNumber,
                    row.RorgDisplay,
                    row.ProfileId,
                    row.ProfileTitle,
                    row.RssiDbm,
                    row.Summary,
                    metrics);
                sender.TriggerActivityPulse(nowUtc);

                if (IsIdentifyModeEnabled)
                    MoveSenderToTop(sender);

                DateTime tsUtc = row.TimestampLocal.Kind == DateTimeKind.Utc
                    ? row.TimestampLocal
                    : row.TimestampLocal.ToUniversalTime();

                // Build a chart-ready telemetry sample and add it to the bounded live buffer.
                var sample = new EnOceanTelemetrySample
                {
                    TimestampUtc = tsUtc,
                    TimestampLocal = row.TimestampLocal,
                    UnixSeconds = (tsUtc - DateTime.UnixEpoch).TotalSeconds,
                    SerialNumber = row.SerialNumber,
                    SenderId = row.SenderNormalizedId,
                    Direction = row.Direction,
                    Protocol = row.Protocol,
                    RorgDisplay = row.RorgDisplay,
                    ProfileId = row.ProfileId,
                    ProfileTitle = row.ProfileTitle,
                    RssiDbm = row.RssiDbm,
                    Summary = row.Summary,
                    RawFrameHex = row.RawFrameHex,
                    IsStoredHistory = false,
                    Metrics = metrics
                };

                _liveSamples.Add(sample);
                if (_liveSamples.Count > MaxLiveSamples)
                    _liveSamples.RemoveAt(0);

                // Push points incrementally to Charts (deferring legend refresh until after the batch loop).
                if (sender.IsSelected && IsSampleInActiveRange(sample))
                {
                    if (Charts.AppendLiveSample(sample, sender, deferLegendUpdate: true))
                        appendedChartPoints = true;
                    else
                        needsChartRebuild = true;
                }
            }

            // Recompute sidebar/directory visibility if any brand-new sender was discovered in this batch.
            if (senderListChanged)
            {
                ApplySenderVisibilityFilters();
                NotifySenderCountProperties();
            }

            // Append the batch of rows to the Live Feed table using the active filter predicate.
            DisplayedTelegrams.AppendBatch(drained, CreateFilterPredicate());

            // Either perform a full chart rebuild (if a new series/metric appeared) or refresh the legend once.
            if (needsChartRebuild)
                RebuildChartsFromEffectiveSamples();
            else if (appendedChartPoints)
                Charts.RefreshLegend();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds a filter predicate combining dongle dropdown selection, search text, and checked-senders filtering.
    /// Returns <c>null</c> when no filter is active so the feed skips per-row filtering overhead.
    /// </summary>
    private Func<EnOceanTelegramRow, bool>? CreateFilterPredicate()
    {
        string dongleFilter = SelectedDongleFilter;
        string query = FilterText.Trim();
        bool hasDongleFilter = !string.IsNullOrEmpty(dongleFilter) &&
                               !dongleFilter.StartsWith("All Dongles", StringComparison.OrdinalIgnoreCase);
        bool hasTextFilter = query.Length > 0;
        bool hasSenderFilter = FilterFeedBySelectedSenders && Senders.Count > 0;

        if (!hasDongleFilter && !hasTextFilter && !hasSenderFilter)
            return null;

        return row => MatchesFilter(row, hasDongleFilter ? dongleFilter : null, query, hasSenderFilter);
    }

    /// <summary>
    /// Re-evaluates the Live Feed filter, running synchronously for small buffers or debounced/offloaded
    /// onto a background thread when the buffer exceeds <see cref="AsyncFilterThreshold"/>.
    /// </summary>
    private void ScheduleFilter(bool debounce)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        CancelPendingFilter();

        // Fast path when all filters are cleared.
        Func<EnOceanTelegramRow, bool>? predicate = CreateFilterPredicate();
        if (predicate is null)
        {
            DisplayedTelegrams.ApplyFilter(null, 0);
            return;
        }

        // For small collections without debounce, filter immediately on the UI thread.
        if (!debounce && DisplayedTelegrams.TotalCount <= AsyncFilterThreshold)
        {
            DisplayedTelegrams.RebuildFilterSynchronously(predicate);
            return;
        }

        // Otherwise snapshot the backing array and run matching on a background thread with cancellation support.
        var cts = new CancellationTokenSource();
        _filterCts = cts;
        EnOceanTelegramRow[] snapshot = DisplayedTelegrams.CaptureSnapshot();
        _ = RunFilterAsync(snapshot, predicate, debounce ? FilterDebounceMs : 0, cts.Token);
    }

    /// <summary>
    /// Executes debounced background filtering over a row snapshot and applies the matched indices back on the UI thread.
    /// </summary>
    private async Task RunFilterAsync(
        EnOceanTelegramRow[] snapshot,
        Func<EnOceanTelegramRow, bool> predicate,
        int delayMs,
        CancellationToken ct)
    {
        try
        {
            // Wait for the debounce interval so rapid typing cancels older scans before doing work.
            if (delayMs > 0)
                await Task.Delay(delayMs, ct).ConfigureAwait(false);

            // Scan the snapshot on the thread pool, checking cancellation every 512 items.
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

            // Apply the precomputed indices if the collection length hasn't changed; otherwise rebuild synchronously.
            await _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                    return;

                if (DisplayedTelegrams.TotalCount == snapshot.Length)
                    DisplayedTelegrams.ApplyFilter(indices, indices.Length);
                else
                    DisplayedTelegrams.RebuildFilterSynchronously(predicate);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when superseded by a newer filter change.
        }
    }

    /// <summary>Cancels and disposes any in-flight debounced feed filter task.</summary>
    private void CancelPendingFilter()
    {
        if (_filterCts is not null)
        {
            _filterCts.Cancel();
            _filterCts.Dispose();
            _filterCts = null;
        }
    }

    /// <summary>
    /// Evaluates whether a single telegram row satisfies the checked-sender, dongle serial, and text search criteria.
    /// </summary>
    private bool MatchesFilter(EnOceanTelegramRow row, string? dongleSerial, string query, bool filterBySelectedSenders)
    {
        // Exclude rows from unchecked senders when sender-based noise filtering is active.
        if (filterBySelectedSenders && !string.IsNullOrEmpty(row.SenderNormalizedId))
        {
            if (_senderMap.TryGetValue(row.SenderNormalizedId, out var sender) && !sender.IsSelected)
                return false;
        }

        // Exclude rows from other dongles when a specific dongle serial is selected.
        if (dongleSerial is not null && !string.Equals(row.SerialNumber, dongleSerial, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrEmpty(query))
            return true;

        // Match the search query across sender ID, alias, EEP profile, summary, RORG, dongle serial, or hex payload.
        return row.SenderHex.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.SenderAlias.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.ProfileId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.RorgDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.SerialNumber.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               row.DataHex.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reconciles the UI <see cref="Dongles"/> collection and <see cref="DongleFilterOptions"/> with the latest
    /// list of attached dongles returned by <c>CoreService</c>.
    /// </summary>
    private void SyncDongleList(IReadOnlyList<DongleInfoDto> devices)
    {
        // Add new dongles and update existing ones in place.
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

        // Iterate backward to safely remove dongles that are no longer reported by CoreService.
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

        // Ensure SelectedDongle points to a valid attached dongle if one exists.
        if (SelectedDongle is null || !seen.Contains(SelectedDongle.SerialNumber))
            SelectedDongle = Dongles.FirstOrDefault();

        OnPropertyChanged(nameof(TargetDongleSummary));
        OnPropertyChanged(nameof(DongleRailSummary));
    }

    /// <summary>Handles Named Pipe push events when a USB dongle is plugged in or initialized.</summary>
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
                // Null-coalescing assignment (??=) selects the new dongle only if none was selected yet.
                SelectedDongle ??= card;
            }
            ServicePillText = $"Connected · {Dongles.Count}";
            OnPropertyChanged(nameof(TargetDongleSummary));
            OnPropertyChanged(nameof(DongleRailSummary));
        });
    }

    /// <summary>Handles Named Pipe push events when a USB dongle is unplugged or removed.</summary>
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
            OnPropertyChanged(nameof(DongleRailSummary));
        });
    }

    /// <summary>Handles Named Pipe push updates when a dongle's streaming state or packet counts change.</summary>
    private void OnPipeDeviceStatusChanged(DongleInfoDto dto)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (_dongleMap.TryGetValue(dto.SerialNumber, out var card))
                card.UpdateFrom(dto);
            OnPropertyChanged(nameof(DongleRailSummary));
        });
    }

    /// <summary>Surfaces dongle-level errors pushed over the Named Pipe in the top notification banner.</summary>
    private void OnPipeDeviceError(string serial, string error) =>
        ReportCommandError($"Dongle {serial} Error", error);

    /// <summary>Dispatches Android HTTP sync status updates pushed over the Named Pipe onto the UI thread.</summary>
    private void OnPipeAndroidSyncUpdated(AndroidSyncStatusDto status) =>
        _ = _dispatcher.InvokeAsync(() => UpdateAndroidSyncLabel(status));

    /// <summary>Formats the <see cref="AndroidSyncSummary"/> top-bar status pill text.</summary>
    private void UpdateAndroidSyncLabel(AndroidSyncStatusDto status)
    {
        AndroidSyncSummary = status.LastSyncUtc.HasValue
            ? $"Sync: {status.TotalSyncedTelegrams:N0} ({status.LastSyncUtc.Value.ToLocalTime():HH:mm})"
            : $"Sync: {(status.IsRunning ? $":{status.HttpPort}" : "Standby")} ({status.TotalSyncedTelegrams:N0})";
    }

    /// <summary>
    /// Handles Named Pipe disconnection from <c>CoreService</c>, updates the offline indicator,
    /// and starts the exponential-backoff auto-reconnect loop.
    /// </summary>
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

    /// <summary>
    /// Runs a single background auto-reconnect loop with exponential backoff (2 s up to 15 s)
    /// until the pipe reconnects or this ViewModel is disposed.
    /// </summary>
    private void StartAutoReconnectLoop()
    {
        if (_client is null || Volatile.Read(ref _disposed) != 0)
            return;
        // Ensure only one auto-reconnect loop runs at a time.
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

                    // Double the wait interval after each failed retry, capped at 15 seconds.
                    delaySeconds = Math.Min(15, delaySeconds * 2);
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped cleanly via Dispose().
            }
            finally
            {
                Interlocked.Exchange(ref _isAutoReconnecting, 0);
            }
        });
    }

    /// <summary>
    /// Creates a new linked <see cref="CancellationTokenSource"/> for a history load and cancels any previous one.
    /// </summary>
    private CancellationTokenSource ReplaceHistoryLoadCts()
    {
        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        CancellationTokenSource? prev;
        lock (_historyCtsSync)
        {
            prev = _historyLoadCts;
            _historyLoadCts = nextCts;
        }
        try { prev?.Cancel(); } catch (ObjectDisposedException) { }
        return nextCts;
    }

    /// <summary>Clears and disposes a completed history load <see cref="CancellationTokenSource"/>.</summary>
    private void ReleaseHistoryLoadCts(CancellationTokenSource cts)
    {
        lock (_historyCtsSync)
        {
            if (ReferenceEquals(_historyLoadCts, cts))
                _historyLoadCts = null;
        }
        cts.Dispose();
    }

    /// <summary>Strips spaces, hyphens, colons, and outer whitespace from a user-entered hex string.</summary>
    private static string CleanHex(string? input) =>
        string.IsNullOrWhiteSpace(input)
            ? string.Empty
            : input.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim();

    /// <summary>
    /// Releases managed resources (<see cref="IDisposable"/>): cancels background tasks, stops the UI flush timer,
    /// and unsubscribes all Named Pipe client event handlers to prevent memory leaks.
    /// </summary>
    public void Dispose()
    {
        // Ensure Dispose() is idempotent (only runs once even if called from multiple threads).
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        CancelPendingFilter();
        _disposeCts.Cancel();
        _flushTimer.Dispose();

        // Cancel and dispose any active SQLite history load CancellationTokenSource.
        CancellationTokenSource? histCts;
        lock (_historyCtsSync)
        {
            histCts = _historyLoadCts;
            _historyLoadCts = null;
        }
        try { histCts?.Cancel(); } catch { }
        histCts?.Dispose();

        _disposeCts.Dispose();

        // Detach event handlers from the long-lived ICoreServiceClient so this ViewModel can be garbage-collected.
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
