// ============================================================================
// File: HelpCenterViewModel.cs
// Role in WPF MVVM Architecture:
//   Defines HelpCenterViewModel, the ViewModel for the "Guide & Help" workspace
//   (and the quick-help drawer). It provides read-only quick-start steps,
//   keyboard shortcut lists, troubleshooting entries, and a searchable glossary
//   of BLE and EnOcean terms.
// C# keywords used:
//   - "public sealed partial class": visible to XAML bindings, non-inheritable,
//     and split across this file plus CommunityToolkit.Mvvm generated code.
//   - "ObservableObject": base class raising INotifyPropertyChanged events.
//   - "[ObservableProperty]": generates public notifying properties and
//     "On<Name>Changed" partial hooks from private "_field" backing fields.
//   - "[RelayCommand]": generates ICommand properties for XAML button clicks.
// ============================================================================

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Built-in onboarding, interactive glossary, keyboard shortcut guide, and troubleshooting reference
/// designed to help newer users understand BLE 0x03DA sensors and EnOcean ESP3/ERP hardware quickly.
/// </summary>
/// <remarks>
/// Inherits <see cref="ObservableObject"/> for WPF data binding; <c>partial</c> enables CommunityToolkit
/// source-generated properties and commands.
/// </remarks>
public sealed partial class HelpCenterViewModel : ObservableObject
{
    /// <summary>
    /// Full, unfiltered master list of glossary terms populated once in the constructor.
    /// <c>readonly</c> means the field reference cannot be reassigned after construction.
    /// </summary>
    private readonly IReadOnlyList<GlossaryTerm> _allGlossaryTerms;

    /// <summary>
    /// Read-only list of onboarding steps for the BLE Telemetry workspace.
    /// </summary>
    public IReadOnlyList<QuickStartStep> BleQuickStartSteps { get; }

    /// <summary>
    /// Read-only list of onboarding steps for the EnOcean Live workspace.
    /// </summary>
    public IReadOnlyList<QuickStartStep> EnOceanQuickStartSteps { get; }

    /// <summary>
    /// Read-only list of mouse and keyboard shortcuts for interactive charts.
    /// </summary>
    public IReadOnlyList<ShortcutGuideItem> ChartShortcuts { get; }

    /// <summary>
    /// Read-only list of global application keyboard shortcuts.
    /// </summary>
    public IReadOnlyList<ShortcutGuideItem> AppShortcuts { get; }

    /// <summary>
    /// Read-only list of common troubleshooting Q&amp;A entries.
    /// </summary>
    public IReadOnlyList<TroubleshootingEntry> TroubleshootingItems { get; }

    /// <summary>
    /// Dynamic collection of glossary items matching <see cref="GlossarySearchText"/>.
    /// <see cref="ObservableCollection{T}"/> notifies the WPF ItemsControl/ListBox automatically
    /// whenever items are added or cleared.
    /// </summary>
    public ObservableCollection<GlossaryTerm> FilteredGlossary { get; } = new();

    /// <summary>
    /// Backing field for the zero-based active section tab (0=Quick Start, 1=Charts/Shortcuts, 2=EnOcean, 3=Glossary, 4=Troubleshooting).
    /// <c>[NotifyPropertyChangedFor(...)]</c> tells WPF to also re-read the five computed <c>Is...Selected</c> booleans when this changes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuickStartSelected))]
    [NotifyPropertyChangedFor(nameof(IsChartsShortcutsSelected))]
    [NotifyPropertyChangedFor(nameof(IsEnOceanGuideSelected))]
    [NotifyPropertyChangedFor(nameof(IsGlossarySelected))]
    [NotifyPropertyChangedFor(nameof(IsTroubleshootingSelected))]
    private int _selectedSectionIndex;

    /// <summary>
    /// True when section 0 (Quick Start) is selected. Uses expression-bodied syntax (<c>=&gt;</c>).
    /// </summary>
    public bool IsQuickStartSelected => SelectedSectionIndex == 0;

    /// <summary>
    /// True when section 1 (Charts &amp; Shortcuts) is selected.
    /// </summary>
    public bool IsChartsShortcutsSelected => SelectedSectionIndex == 1;

    /// <summary>
    /// True when section 2 (EnOcean Guide) is selected.
    /// </summary>
    public bool IsEnOceanGuideSelected => SelectedSectionIndex == 2;

    /// <summary>
    /// True when section 3 (Glossary) is selected.
    /// </summary>
    public bool IsGlossarySelected => SelectedSectionIndex == 3;

    /// <summary>
    /// True when section 4 (Troubleshooting) is selected.
    /// </summary>
    public bool IsTroubleshootingSelected => SelectedSectionIndex == 4;

    /// <summary>
    /// Search box text bound to the Glossary filter input.
    /// Changing it automatically triggers <see cref="OnGlossarySearchTextChanged"/> and notifies dependent UI properties.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGlossarySearchText))]
    [NotifyPropertyChangedFor(nameof(GlossaryCountSummary))]
    private string _glossarySearchText = string.Empty;

    /// <summary>
    /// True when the glossary search box contains non-whitespace text (used to show/hide the Clear button).
    /// </summary>
    public bool HasGlossarySearchText => !string.IsNullOrWhiteSpace(GlossarySearchText);

    /// <summary>
    /// Formatted count summary such as "5 of 14 terms" displayed next to the glossary search box.
    /// </summary>
    public string GlossaryCountSummary => $"{FilteredGlossary.Count} of {_allGlossaryTerms.Count} terms";

    /// <summary>
    /// Initializes all static reference lists (quick-start steps, shortcuts, glossary, troubleshooting)
    /// and populates <see cref="FilteredGlossary"/> with the initial unfiltered terms.
    /// </summary>
    public HelpCenterViewModel()
    {
        // C# 12 collection expressions ([ ... ]) create concise read-only arrays/lists of records.
        BleQuickStartSteps =
        [
            new("1", "Pick a Time Window", "Start with Today or 24h in the Chart Deck. If your sensor logged data earlier, choose Week, All, or Custom."),
            new("2", "Filter & Isolate Sensors", "Click any sensor card in the left sidebar to toggle its trace, or hover and click Solo to isolate one device."),
            new("3", "Inspect Charts & Telegrams", "Switch between Temperature (°C) and Humidity (% r.h.), drag to pan, scroll to zoom, or filter the bottom BLE log by category."),
            new("4", "No Hardware Yet?", "Click Try Sample Data to load 24 hours of realistic STM 550B telemetry in memory without touching your SQLite database.")
        ];

        EnOceanQuickStartSteps =
        [
            new("1", "Start DataGathering.CoreService", "The EnOcean Live tab connects over a local NamedPipe to CoreService, which owns USB dongle I/O and Android HTTP sync."),
            new("2", "Plug In & Scan USB", "Connect an EnOcean USB 300, 310, 400J, 500U, 515, or EOP 350 dongle and click Scan USB if it does not appear automatically."),
            new("3", "Decode Incoming Telegrams", "Click any captured row to view its physical fields. If a sender shows raw hex, assign an EEP profile (e.g. F6-02-01) in the right inspector."),
            new("4", "Test Transmit Studio", "Select a target dongle, choose an ERP1 preset (like Rocker Switch AI Pressed), and click Send ERP1 to transmit.")
        ];

        ChartShortcuts =
        [
            new("Mouse Wheel", "Zoom at Cursor", "Zooms both X (time) and Y (value) centered on the mouse pointer."),
            new("Ctrl + Wheel", "Zoom Time Only", "Stretches or compresses the horizontal time axis without changing Y scale."),
            new("Shift + Wheel", "Zoom Value Only", "Stretches or compresses the vertical measurement axis only."),
            new("Left-Drag", "Pan Viewport", "Moves smoothly through time and values; drag the bottom or left axis gutter to scale a single axis."),
            new("Right-Drag", "Box Zoom", "Draws a selection rectangle to zoom directly into an interesting spike or event."),
            new("Alt+Drag / M", "Delta Ruler", "Measures exact ΔX (duration), ΔY (change), and slope between any two points."),
            new("Ctrl + Click", "Pin Callout", "Drops a persistent inspection marker on the chart. Press Del to clear pinned markers."),
            new("F / Auto Y", "Fit Y to Visible", "Rescales the vertical axis to fit only the data currently visible on screen."),
            new("R / Home / Dbl-Click", "Reset View", "Restores full 1.0× zoom across the active time range."),
            new("Backspace / Side Btn", "Undo / Redo Zoom", "Steps backward or forward through your zoom history stack."),
            new("G / C / P", "Grid / Crosshair / FPS", "Toggles background gridlines, multi-series crosshair tracker, or GPU FPS HUD.")
        ];

        AppShortcuts =
        [
            new("F1", "Quick Help Drawer", "Opens or closes the context-aware side help panel without leaving your workspace."),
            new("Ctrl + B", "Toggle Sidebar", "Collapses the left sensor/navigation panel to a compact 58px rail for maximum chart width."),
            new("F5", "Refresh Telemetry", "Reloads BLE data from the local SQLite database for the active time window."),
            new("Ctrl + 1 / 2 / 3", "Switch Workspaces", "Jumps between BLE Telemetry, EnOcean Live, and Guide & Help.")
        ];

        _allGlossaryTerms =
        [
            new("0x03DA", "BLE Telemetry", "EnOcean Alliance Bluetooth SIG Manufacturer ID",
                "EnOcean BLE sensors broadcast non-connectable advertising packets tagged with manufacturer company ID 0x03DA (986 decimal).",
                "Seen in the STM 550B packet header before the 4-byte sequence counter."),
            new("STM 550B", "BLE Telemetry", "EnOcean Solar Multisensor Module (BLE)",
                "A maintenance-free, solar-powered Bluetooth Low Energy multisensor measuring temperature, humidity, illumination, acceleration, and magnet contact.",
                "Broadcasts descriptor-tagged TLVs ending with a 4-byte AES-128-CCM security signature."),
            new("RSSI (dBm)", "Signal & Radio", "Received Signal Strength Indicator",
                "Measures radio power received by the antenna in decibel-milliwatts (closer to 0 is stronger). Above -70 dBm is strong; below -85 dBm indicates weak range or obstacles.",
                "-58 dBm = strong desk proximity; -90 dBm = far room or thick wall."),
            new("AES-128-CCM / MIC", "Security", "Message Integrity Code authentication tag",
                "Each 0x03DA frame carries a 4-byte MIC at the end. An amber key icon means a cryptographic MIC is present, while the decryption/auth key isn't provisioned locally.",
                "Unencrypted sensor fields still plot normally even when the key icon is amber."),
            new("ESP3", "EnOcean Radio", "EnOcean Serial Protocol 3",
                "The binary framing protocol used over USB/UART between your PC and EnOcean transceivers (USB 300, USB 515, etc.). Frames always start with sync byte 0x55.",
                "55 00 0A 07 01 ... (Sync + Header + CRC8H + Data + Optional + CRC8D)."),
            new("ERP1", "EnOcean Radio", "EnOcean Radio Protocol 1 (sub-1 GHz)",
                "Classic EnOcean wireless telegram format used on 868 MHz (EU), 902 MHz (US), and 928 MHz (JP). Supports RPS (F6), 1BS (D5), 4BS (A5), and VLD (D2) telegrams.",
                "RORG 0xF6 rocker switch press: payload 0x10, status 0x30."),
            new("ERP2", "EnOcean Radio", "EnOcean Radio Protocol 2 (compact sub-1 GHz)",
                "Newer, shorter EnOcean radio framing with variable address lengths (24/32/48-bit Originator ID) and higher air-time efficiency, common in 928 MHz and modern modules.",
                "Supports Originator ID, optional Destination ID, and compact header bits."),
            new("RORG (F6 / D5 / A5 / D2)", "EnOcean Radio", "Radio Telegram Organization Byte",
                "Identifies the ERP telegram family: F6 = Rocker/Switch (RPS), D5 = 1-Byte Sensor (1BS), A5 = 4-Byte Sensor (4BS), D2 = Variable-Length Data (VLD).",
                "A5-04-01 combines temperature and humidity inside a 4-byte 4BS payload."),
            new("EEP", "EnOcean Radio", "EnOcean Equipment Profile",
                "A 3-part code (RORG-FUNC-TYPE) defining how raw payload bytes map to physical units like °C, % r.h., lux, or switch state.",
                "Assigning F6-02-01 turns raw byte 0x10 into 'Rocker A Pressed'."),
            new("EURID", "Hardware", "EnOcean Unique Radio Identifier",
                "The factory-burned 32-bit permanent hardware address of an EnOcean radio chip or USB dongle.",
                "Displayed on each dongle card in the sidebar alongside its Base ID."),
            new("Base ID", "Hardware", "Configurable 128-address transmit range",
                "Each EnOcean USB dongle has a Base ID block allowing it to emulate up to 128 virtual sender IDs when transmitting ERP1/ERP2 telegrams.",
                "Selecting a dongle automatically fills its Base ID into the Transmit Studio."),
            new("Teach-In", "EnOcean Radio", "Pairing / profile announcement telegram",
                "Special telegram (e.g., 4BS LRN bit, UTE, or RPS) sent when pressing a sensor's learn button so receivers learn its Sender ID and EEP profile.",
                "Look for Teach-In rows when pairing a new physical sensor."),
            new("CoreService / NamedPipe", "Architecture", "Background hardware & sync daemon",
                "DataGathering.CoreService runs independently to manage FTDI USB dongles and Android HTTP sync, streaming packets to the WPF UI over a low-latency Windows NamedPipe.",
                "If CoreService isn't running, BLE SQLite charts still work normally."),
            new("Delta Ruler (Measure)", "Chart Tools", "Two-point difference measurement tool",
                "Hold Alt+Left-Drag, Middle-Drag, or enable Measure (M) to measure exact elapsed time (ΔX), value delta (ΔY), and rate of change between two chart points.",
                "Useful for measuring heating/cooling slopes or sensor reporting intervals.")
        ];

        TroubleshootingItems =
        [
            new("Charts show \"No telemetry data in this range\"",
                "The active window defaults to Today, so older recordings won't appear until you widen the range—or the local SQLite database is empty.",
                "Click Week or All Data in the Chart Deck, or click Try Sample Data to explore interactive charts immediately."),
            new("EnOcean Live shows \"Offline (Retrying…)\"",
                "DataGathering.CoreService is not currently running on this machine, so the NamedPipe cannot connect.",
                "Start DataGathering.CoreService, then click Reconnect in the EnOcean ribbon (auto-reconnect also retries every few seconds)."),
            new("No USB dongles appear after plugging one in",
                "The FTDI D2XX driver may still be enumerating, or another tool (like DolphinView) already holds the COM/FTDI handle.",
                "Close other serial/DolphinView tools using the dongle, verify FTDI D2XX drivers are installed, and click Scan USB."),
            new("Incoming EnOcean packets show only raw hex bytes",
                "EnOcean sensors do not always broadcast their EEP profile in every packet unless a Teach-In was captured first.",
                "Click the packet row, pick the sensor's profile in 'Assign EEP to Sender' (right inspector), and click Apply."),
            new("BLE sensor shows an amber key icon",
                "The sensor is broadcasting AES-128-CCM signed 0x03DA advertisements, and no matching security key is provisioned.",
                "This is informational—unencrypted sensor descriptors such as temperature and humidity still decode and plot normally.")
        ];

        // Populate FilteredGlossary initially with all terms (since search text starts empty).
        ApplyGlossaryFilter();
    }

    /// <summary>
    /// Source-generated partial hook called automatically whenever <see cref="GlossarySearchText"/> changes.
    /// Refreshes the filtered glossary list and updates the displayed term count.
    /// </summary>
    /// <param name="value">The new search query string.</param>
    partial void OnGlossarySearchTextChanged(string value)
    {
        // Re-run filtering against the master glossary list.
        ApplyGlossaryFilter();
        // Notify XAML bindings that GlossaryCountSummary has changed because FilteredGlossary.Count may differ.
        OnPropertyChanged(nameof(GlossaryCountSummary));
    }

    /// <summary>
    /// Command bound to Help Center section navigation buttons; switches to the requested section (0..4).
    /// </summary>
    /// <param name="indexText">String representation of the target tab index passed via CommandParameter in XAML.</param>
    [RelayCommand]
    private void SelectSection(string? indexText)
    {
        // Safely parse the string parameter and verify it falls within the 5 valid sections (0 through 4).
        if (int.TryParse(indexText, out int idx) && idx >= 0 && idx <= 4)
            SelectedSectionIndex = idx;
    }

    /// <summary>
    /// Command bound to the "Clear" button inside the glossary search box; resets search text to empty.
    /// </summary>
    [RelayCommand]
    private void ClearGlossarySearch() => GlossarySearchText = string.Empty;

    /// <summary>
    /// Rebuilds <see cref="FilteredGlossary"/> by checking every term against the current <see cref="GlossarySearchText"/>.
    /// </summary>
    private void ApplyGlossaryFilter()
    {
        // Clear existing visible items before adding matching ones.
        FilteredGlossary.Clear();
        // Trim leading/trailing spaces; fall back to empty string if GlossarySearchText is null.
        string query = GlossarySearchText?.Trim() ?? string.Empty;

        // Loop over every term in the master list and include it if the query is empty or matches any field (case-insensitive).
        for (int i = 0; i < _allGlossaryTerms.Count; i++)
        {
            GlossaryTerm term = _allGlossaryTerms[i];
            if (string.IsNullOrEmpty(query)
                || term.Term.Contains(query, StringComparison.OrdinalIgnoreCase)
                || term.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                || term.Summary.Contains(query, StringComparison.OrdinalIgnoreCase)
                || term.Details.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredGlossary.Add(term);
            }
        }
    }
}

