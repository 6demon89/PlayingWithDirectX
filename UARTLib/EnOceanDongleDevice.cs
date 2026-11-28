namespace UARTLib;

/// <summary>
/// Generic FTDI USB-UART device metadata populated by protocol probing and JSON identification rules.
/// </summary>
public class ConnectedUartDevice
{
    public string SerialNumber { get; set; }
    public string ProtocolId { get; set; } = string.Empty;
    public string ProtocolName { get; set; } = string.Empty;
    public string DeviceFamilyName { get; set; } = string.Empty;
    public string[] SupportedCommunicationProtocols { get; set; } = Array.Empty<string>();
    public bool IsConnected { get; set; }
    public string Frequency { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string AdditionalSerialDeviceInfo { get; set; } = string.Empty;
    public string AppDescription { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string ApiVersion { get; set; } = string.Empty;
    public string ChipVersion { get; set; } = string.Empty;
    public string EurID { get; set; } = string.Empty;
    public string BaseId { get; set; } = string.Empty;
    public byte? RemainingBaseIdWrites { get; set; }
    public string FtdiDescription { get; set; } = string.Empty;
    public string FtdiDeviceType { get; set; } = string.Empty;
    public bool Supported { get; set; }
    public Dictionary<string, string> Metadata { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ConnectedUartDevice(string serialNumber)
    {
        SerialNumber = serialNumber ?? string.Empty;
    }
}

public class EnOceanDongleDevice : ConnectedUartDevice
{
    public EnOceanDeviceFamily DeviceFamily { get; set; } = EnOceanDeviceFamily.Unknown;

    public EnOceanDongleDevice(string serialNumber) : base(serialNumber)
    {
    }

    public override string ToString()
    {
        string family = string.IsNullOrEmpty(DeviceFamilyName) ? DeviceFamily.ToString() : DeviceFamilyName;
        return $"{AppName} (Serial={SerialNumber}, Family={family}, EurID={EurID}, BaseId={BaseId}, Freq={Frequency}, Proto={Protocol}, AppVer={AppVersion})";
    }
}
