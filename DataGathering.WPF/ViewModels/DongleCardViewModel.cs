// ============================================================================
// File: DongleCardViewModel.cs
// Role in WPF MVVM Architecture:
//   Defines DongleCardViewModel, representing a single attached EnOcean USB
//   transceiver dongle card (such as a USB 300 or USB 515) in the Dongles view
//   and top hardware rail. Think of it like a live status badge for one piece
//   of plugged-in hardware.
// C# keywords used:
//   - "public sealed partial class": visible to XAML bindings, cannot be
//     inherited, and combined with CommunityToolkit.Mvvm generated code.
//   - "ObservableObject": notifies WPF UI bindings whenever a property changes.
//   - "[ObservableProperty]": auto-generates public properties (like AppName,
//     IsConnected, RxPacketCount) from private "_field" backing fields.
//   - "=>": expression-bodied read-only computed properties (BandAndProtocol,
//     MetaLine).
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using DataGathering.Pipes;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// ViewModel representing a single attached EnOcean USB dongle card in the UI.
/// </summary>
/// <remarks>
/// Inherits from <see cref="ObservableObject"/> so UI bindings update automatically when fields change,
/// and uses <c>sealed partial</c> so CommunityToolkit.Mvvm can generate property boilerplate.
/// </remarks>
public sealed partial class DongleCardViewModel : ObservableObject
{
    /// <summary>Gets the hardware serial number uniquely identifying this FTDI/USB dongle (read-only after construction).</summary>
    public string SerialNumber { get; }

    /// <summary>Human-readable firmware application name reported by the dongle (backing field for generated <c>AppName</c> property).</summary>
    [ObservableProperty] private string _appName = string.Empty;
    /// <summary>Hardware device family string reported by the transceiver (backing field for <c>DeviceFamily</c>).</summary>
    [ObservableProperty] private string _deviceFamily = string.Empty;
    /// <summary>Sub-1 GHz radio frequency band, such as 868 MHz or 902 MHz (backing field for <c>Frequency</c>).</summary>
    [ObservableProperty] private string _frequency = string.Empty;
    /// <summary>Active serial framing protocol name, such as ESP3 (backing field for <c>Protocol</c>).</summary>
    [ObservableProperty] private string _protocol = string.Empty;
    /// <summary>EnOcean Unique Radio Identifier (EURID) burned into the chip (backing field for <c>EurId</c>).</summary>
    [ObservableProperty] private string _eurId = string.Empty;
    /// <summary>Configurable 32-bit Base ID used when transmitting telegrams from this dongle (backing field for <c>BaseId</c>).</summary>
    [ObservableProperty] private string _baseId = string.Empty;
    /// <summary>Firmware application version string (backing field for <c>AppVersion</c>).</summary>
    [ObservableProperty] private string _appVersion = string.Empty;
    /// <summary>FTDI USB bridge chip type, e.g., FT232R (backing field for <c>FtdiDeviceType</c>).</summary>
    [ObservableProperty] private string _ftdiDeviceType = string.Empty;
    /// <summary>Indicates whether the serial port to this dongle is currently open (backing field for <c>IsConnected</c>).</summary>
    [ObservableProperty] private bool _isConnected;
    /// <summary>Indicates whether live telegram streaming is active on this dongle (backing field for <c>IsStreaming</c>).</summary>
    [ObservableProperty] private bool _isStreaming;
    /// <summary>Total received (RX) packets counted on this dongle (backing field for <c>RxPacketCount</c>).</summary>
    [ObservableProperty] private long _rxPacketCount;
    /// <summary>Total transmitted (TX) packets counted on this dongle (backing field for <c>TxPacketCount</c>).</summary>
    [ObservableProperty] private long _txPacketCount;
    /// <summary>Indicates whether this dongle card is currently selected as the TX target in the UI (backing field for <c>IsSelected</c>).</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>
    /// Computed display string combining frequency band and protocol (the <c>=&gt;</c> syntax defines a read-only expression-bodied getter).
    /// </summary>
    public string BandAndProtocol => $"{Frequency} · {Protocol}";

    /// <summary>
    /// Computed metadata subtitle showing Base ID and EURID, or only EURID if no Base ID is available.
    /// </summary>
    public string MetaLine => string.IsNullOrEmpty(BaseId) ? $"EURID {EurId}" : $"Base {BaseId} · EURID {EurId}";

    /// <summary>
    /// Initializes a new <see cref="DongleCardViewModel"/> from a Named Pipe data transfer object (DTO).
    /// </summary>
    /// <param name="dto">Initial dongle snapshot received from <c>CoreService</c>.</param>
    public DongleCardViewModel(DongleInfoDto dto)
    {
        // Store the immutable hardware serial number, then populate all observable fields from the DTO.
        SerialNumber = dto.SerialNumber;
        UpdateFrom(dto);
    }

    /// <summary>
    /// Refreshes all observable properties on this dongle card from an updated <see cref="DongleInfoDto"/> snapshot.
    /// </summary>
    /// <param name="dto">Latest dongle status snapshot from the background service.</param>
    public void UpdateFrom(DongleInfoDto dto)
    {
        // Copy each field from the DTO into the generated properties so the UI updates only what changed.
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

        // Explicitly notify WPF that the two computed properties also need to be re-read.
        OnPropertyChanged(nameof(BandAndProtocol));
        OnPropertyChanged(nameof(MetaLine));
    }
}
