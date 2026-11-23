using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

[TestClass]
public class Crc8AndConstantsTests
{
    [TestMethod]
    public void Crc8Calculator_MatchesKnownEsp3Vectors()
    {
        // Header for CO_RD_VERSION: 00 01 00 05 -> CRC8H = 0x70
        Assert.AreEqual((byte)0x70, Crc8Calculator.CalculateCrc(new byte[] { 0x00, 0x01, 0x00, 0x05 }));
        // Data for CO_RD_VERSION: 03 -> CRC8D = 0x09
        Assert.AreEqual((byte)0x09, Crc8Calculator.CalculateCrc(new byte[] { 0x03 }));
        // Data for CO_RD_FREQUENCY_INFO: 25 -> CRC8D = 0xFB
        Assert.AreEqual((byte)0xFB, Crc8Calculator.CalculateCrc(new byte[] { 0x25 }));
        // Empty input -> 0x00
        Assert.AreEqual((byte)0x00, Crc8Calculator.CalculateCrc(Array.Empty<byte>()));
        // Span overload matches byte[] overload
        ReadOnlySpan<byte> span = new byte[] { 0xA5, 0x10, 0x20, 0x30, 0x40 };
        Assert.AreEqual(Crc8Calculator.CalculateCrc(span.ToArray()), Crc8Calculator.CalculateCrc(span));
    }

    [TestMethod]
    public void Crc8Calculator_NullArray_ThrowsArgumentNullException()
    {
        Assert.ThrowsException<ArgumentNullException>(() => Crc8Calculator.CalculateCrc((byte[])null!));
    }

    [TestMethod]
    public void ConverterHelper_ConvertsLittleAndBigEndianAndValidatesInput()
    {
        var bytes = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        Assert.AreEqual(0x04030201u, ConverterHelper.ConvertBytesToUint(bytes));
        Assert.AreEqual(0x01020304u, ConverterHelper.ConvertBytesToUintBigEndian(bytes));

        Assert.ThrowsException<ArgumentNullException>(() => ConverterHelper.ConvertBytesToUint(null!));
        Assert.ThrowsException<ArgumentException>(() => ConverterHelper.ConvertBytesToUint(new byte[] { 1, 2, 3 }));
        Assert.ThrowsException<ArgumentException>(() => ConverterHelper.ConvertBytesToUintBigEndian(new byte[] { 1, 2 }));
    }

    [TestMethod]
    public void EnOceanConstants_CommandBuildersProduceValidEsp3Frames()
    {
        CollectionAssert.AreEqual(new byte[] { 0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x03, 0x09 }, EnOceanConstants.InitCommand());
        CollectionAssert.AreEqual(new byte[] { 0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x25, 0xFB }, EnOceanConstants.GetVersionCommand());

        var idBase = EnOceanConstants.GetIdBaseCommand();
        Assert.AreEqual((byte)0x55, idBase[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdIdBase, idBase[6]);

        var duty = EnOceanConstants.GetDutyCycleLimitCommand();
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdDutyCycleLimit, duty[6]);

        var step = EnOceanConstants.GetStepCodeCommand();
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdStepCode, step[6]);

        var reset = EnOceanConstants.ResetCommand();
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrReset, reset[6]);

        var setModeErp2 = EnOceanConstants.SetModeCommand(0x01);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrMode, setModeErp2[6]);
        Assert.AreEqual((byte)0x01, setModeErp2[7]);
    }

    [DataTestMethod]
    [DataRow((byte)0x00, "315 MHz")]
    [DataRow((byte)0x01, "868.3 MHz")]
    [DataRow((byte)0x02, "902.875 MHz")]
    [DataRow((byte)0x03, "925 MHz")]
    [DataRow((byte)0x04, "928 MHz")]
    [DataRow((byte)0x20, "2.4 GHz")]
    [DataRow((byte)0xFF, "")]
    public void EnOceanConstants_LookUpFrequency_MapsAllKnownBands(byte code, string expected)
    {
        Assert.AreEqual(expected, EnOceanConstants.LookUpFrequency(code));
    }

    [DataTestMethod]
    [DataRow((byte)0x00, "ERP1")]
    [DataRow((byte)0x01, "ERP2")]
    [DataRow((byte)0x10, "802.15.4")]
    [DataRow((byte)0x20, "Bluetooth")]
    [DataRow((byte)0x30, "Long Range")]
    [DataRow((byte)0x99, "")]
    public void EnOceanConstants_LookUpProtocol_MapsAllKnownProtocols(byte code, string expected)
    {
        Assert.AreEqual(expected, EnOceanConstants.LookUpProtocol(code));
    }

    [DataTestMethod]
    [DataRow("GATEWAYCTRL", "EnOcean USB 515", "868.3 MHz", "ERP2", EnOceanDeviceFamily.Usb515)]
    [DataRow("GATEWAYCTRL", "EnOcean USB 500U", "902.875 MHz", "ERP2", EnOceanDeviceFamily.Usb500U)]
    [DataRow("GATEWAYCTRL", "EnOcean USB 400J", "928 MHz", "ERP2", EnOceanDeviceFamily.Usb400J)]
    [DataRow("GATEWAYCTRL", "EnOcean USB 310", "868.3 MHz", "ERP1", EnOceanDeviceFamily.Usb310)]
    [DataRow("GATEWAYCTRL", "USB 300DB", "868.3 MHz", "ERP1", EnOceanDeviceFamily.Usb300Db)]
    [DataRow("GATEWAYCTRL", "EnOcean USB 300U", "902.875 MHz", "ERP1", EnOceanDeviceFamily.Usb300U)]
    [DataRow("GATEWAYCTRL", "EnOcean USB 300C", "315 MHz", "ERP1", EnOceanDeviceFamily.Usb300C)]
    [DataRow("GATEWAYCTRL", "EnOcean USB 300", "868.3 MHz", "ERP1", EnOceanDeviceFamily.Usb300)]
    [DataRow("GATEWAYCTRL", "EnOcean EOP 350", "868.3 MHz", "ERP1", EnOceanDeviceFamily.Eop350)]
    [DataRow("TCM515", "FT230X", "868.3 MHz", "ERP2", EnOceanDeviceFamily.Tcm515)]
    [DataRow("TCM310", "FT232R", "868.3 MHz", "ERP1", EnOceanDeviceFamily.Tcm310)]
    [DataRow("GATEWAYCTRL", "FT230X", "928 MHz", "ERP2", EnOceanDeviceFamily.Usb400J)]
    [DataRow("GATEWAYCTRL", "FT230X", "902.875 MHz", "ERP2", EnOceanDeviceFamily.Usb500U)]
    [DataRow("GATEWAYCTRL", "FT232R", "902.875 MHz", "ERP1", EnOceanDeviceFamily.Usb300U)]
    [DataRow("GATEWAYCTRL", "FT232R", "315 MHz", "ERP1", EnOceanDeviceFamily.Usb300C)]
    [DataRow("GATEWAYCTRL", "FT230X", "868.3 MHz", "ERP2", EnOceanDeviceFamily.Usb515)]
    [DataRow("GATEWAYCTRL", "FT232R", "868.3 MHz", "ERP1", EnOceanDeviceFamily.Usb300)]
    [DataRow("CUSTOMAPP", "", "", "", EnOceanDeviceFamily.GenericEsp3)]
    [DataRow("", "", "", "", EnOceanDeviceFamily.Unknown)]
    public void EnOceanConstants_IdentifyDeviceFamily_RecognizesAllEnOceanUsbDevices(
        string appDesc, string ftdiDesc, string freq, string proto, EnOceanDeviceFamily expected)
    {
        Assert.AreEqual(expected, EnOceanConstants.IdentifyDeviceFamily(appDesc, ftdiDesc, freq, proto));
    }

    [TestMethod]
    public void FtdiChipSupport_RecognizesAllEnOceanFtdiChipsAndRejectsUnsupported()
    {
        var supported = new[]
        {
            FTDI.FT_DEVICE.FT_DEVICE_232R,
            FTDI.FT_DEVICE.FT_DEVICE_X_SERIES,
            FTDI.FT_DEVICE.FT_DEVICE_2232,
            FTDI.FT_DEVICE.FT_DEVICE_2232H,
            FTDI.FT_DEVICE.FT_DEVICE_232H,
            FTDI.FT_DEVICE.FT_DEVICE_4232H,
            FTDI.FT_DEVICE.FT_DEVICE_BM,
            FTDI.FT_DEVICE.FT_DEVICE_AM,
            FTDI.FT_DEVICE.FT_DEVICE_232HP,
            FTDI.FT_DEVICE.FT_DEVICE_2232HP,
            FTDI.FT_DEVICE.FT_DEVICE_4232HP,
            FTDI.FT_DEVICE.FT_DEVICE_233HP,
            FTDI.FT_DEVICE.FT_DEVICE_2233HP,
            FTDI.FT_DEVICE.FT_DEVICE_4233HP,
            FTDI.FT_DEVICE.FT_DEVICE_2232HA,
            FTDI.FT_DEVICE.FT_DEVICE_4232HA
        };

        foreach (var chip in supported)
            Assert.IsTrue(FtdiChipSupport.IsSupportedEnOceanFtdiChip(chip), $"Expected {chip} to be supported.");

        var unsupported = new[]
        {
            FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN,
            FTDI.FT_DEVICE.FT_DEVICE_100AX,
            FTDI.FT_DEVICE.FT_DEVICE_4222_PROG,
            FTDI.FT_DEVICE.FT_DEVICE_UMFTPD3A
        };

        foreach (var chip in unsupported)
            Assert.IsFalse(FtdiChipSupport.IsSupportedEnOceanFtdiChip(chip), $"Expected {chip} to be unsupported.");
    }

    [TestMethod]
    public void FtdiDeviceInfo_And_EnOceanDongleDevice_PropertiesAndToString()
    {
        var openInfo = new FtdiDeviceInfo("FT1", "USB 300", FTDI.FT_DEVICE.FT_DEVICE_232R, 1, 2, 0x01);
        var closedInfo = new FtdiDeviceInfo("FT2", "USB 515", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 1, 3, 0x00);
        Assert.IsTrue(openInfo.IsOpen);
        Assert.IsFalse(closedInfo.IsOpen);

        var dongle = new EnOceanDongleDevice("FT12345")
        {
            AppName = "TCM515 868.3 MHz ERP2",
            DeviceFamily = EnOceanDeviceFamily.Usb515,
            EurID = "01020304",
            BaseId = "FF112200",
            Frequency = "868.3 MHz",
            Protocol = "ERP2",
            AppVersion = "2.15.0.0"
        };

        StringAssert.Contains(dongle.ToString(), "FT12345");
        StringAssert.Contains(dongle.ToString(), "Usb515");
        StringAssert.Contains(dongle.ToString(), "01020304");

        var nullSerialDongle = new EnOceanDongleDevice(null!);
        Assert.AreEqual(string.Empty, nullSerialDongle.SerialNumber);
    }
}

