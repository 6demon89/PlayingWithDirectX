namespace UARTLib;

public class EnOceanDongleDevice
{
    public string SerialNumber { get; set; }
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
    public EnOceanDeviceFamily DeviceFamily { get; set; } = EnOceanDeviceFamily.Unknown;
    public bool Supported { get; set; }

    public EnOceanDongleDevice(string serialNumber)
    {
        SerialNumber = serialNumber ?? string.Empty;
    }

    public override string ToString()
    {
        return $"{AppName} (Serial={SerialNumber}, Family={DeviceFamily}, EurID={EurID}, BaseId={BaseId}, Freq={Frequency}, Proto={Protocol}, AppVer={AppVersion})";
    }
}

