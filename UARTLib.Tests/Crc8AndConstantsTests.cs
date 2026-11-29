// ============================================================================
// File: Crc8AndConstantsTests.cs
// Purpose: Unit tests verifying EnOcean ESP3 CRC-8 checksum calculation,
//          endian byte-order conversion helpers, ESP3 command frame builders,
//          frequency/protocol lookup tables, USB dongle family identification,
//          FTDI chip support checks, and basic device info model classes.
// Note for C# beginners:
//   This file uses Microsoft's MSTest framework ([TestClass], [TestMethod],
//   [DataTestMethod], Assert.*, CollectionAssert.*, StringAssert.*).
// ============================================================================

using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// MSTest test suite for low-level EnOcean protocol constants, CRC-8 math,
/// byte conversion helpers, and FTDI/EnOcean device metadata models.
/// In MSTest, the <c>[TestClass]</c> attribute marks a class that contains automated tests.
/// </summary>
[TestClass]
public class Crc8AndConstantsTests
{
    /// <summary>
    /// Verifies that <see cref="Crc8Calculator.CalculateCrc(byte[])"/> and its
    /// <see cref="ReadOnlySpan{T}"/> overload compute the exact CRC-8 checksums
    /// defined by the EnOcean ESP3 specification, including empty input handling.
    /// The <c>[TestMethod]</c> attribute tells the test runner to execute this method as one test case.
    /// </summary>
    [TestMethod]
    public void Crc8Calculator_MatchesKnownEsp3Vectors()
    {
        // Act & Assert: Test known ESP3 header bytes and check the resulting 8-bit CRC (CRC8H).
        // `(byte)0x70` casts the integer literal 0x70 to an 8-bit unsigned byte so types match Assert.AreEqual.
        // Header for CO_RD_VERSION: 00 01 00 05 -> CRC8H = 0x70
        Assert.AreEqual((byte)0x70, Crc8Calculator.CalculateCrc(new byte[] { 0x00, 0x01, 0x00, 0x05 }));
        // Data for CO_RD_VERSION: 03 -> CRC8D = 0x09
        Assert.AreEqual((byte)0x09, Crc8Calculator.CalculateCrc(new byte[] { 0x03 }));
        // Data for CO_RD_FREQUENCY_INFO: 25 -> CRC8D = 0xFB
        Assert.AreEqual((byte)0xFB, Crc8Calculator.CalculateCrc(new byte[] { 0x25 }));
        // Empty input -> 0x00
        Assert.AreEqual((byte)0x00, Crc8Calculator.CalculateCrc(Array.Empty<byte>()));
        // Arrange: ReadOnlySpan<byte> is a lightweight, zero-allocation view over contiguous bytes in memory.
        // Span overload matches byte[] overload
        ReadOnlySpan<byte> span = new byte[] { 0xA5, 0x10, 0x20, 0x30, 0x40 };
        // Assert: Verify the Span overload produces the exact same checksum as passing a regular byte[] array.
        Assert.AreEqual(Crc8Calculator.CalculateCrc(span.ToArray()), Crc8Calculator.CalculateCrc(span));
    }

    /// <summary>
    /// Verifies that passing <see langword="null"/> to <see cref="Crc8Calculator.CalculateCrc(byte[])"/>
    /// throws an <see cref="ArgumentNullException"/> instead of crashing later with a NullReferenceException.
    /// </summary>
    [TestMethod]
    public void Crc8Calculator_NullArray_ThrowsArgumentNullException()
    {
        // Act & Assert: `() => ...` is a lambda expression (an inline anonymous function) passed to Assert.ThrowsException.
        // `(byte[])null!` casts null to byte[]; the `!` null-forgiving operator silences the compiler's nullable warning
        // because we intentionally pass null here to test error handling.
        Assert.ThrowsException<ArgumentNullException>(() => Crc8Calculator.CalculateCrc((byte[])null!));
    }

    /// <summary>
    /// Verifies that <see cref="ConverterHelper"/> correctly converts 4-byte arrays into 32-bit
    /// unsigned integers (<see langword="uint"/>) in both little-endian and big-endian byte orders,
    /// and rejects null or wrong-length arrays.
    /// </summary>
    [TestMethod]
    public void ConverterHelper_ConvertsLittleAndBigEndianAndValidatesInput()
    {
        // Arrange: 4 bytes with distinct values so byte-order reversal is immediately visible.
        // `var` lets the C# compiler infer the local variable type (here `byte[]`).
        var bytes = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        // Act & Assert: The `u` suffix on `0x04030201u` makes the literal an unsigned 32-bit integer (uint).
        // Little-endian puts the first byte (0x01) in the least-significant position.
        Assert.AreEqual(0x04030201u, ConverterHelper.ConvertBytesToUint(bytes));
        // Big-endian puts the first byte (0x01) in the most-significant position.
        Assert.AreEqual(0x01020304u, ConverterHelper.ConvertBytesToUintBigEndian(bytes));

        // Assert: Verify invalid inputs (null or fewer than 4 bytes) throw the expected validation exceptions.
        Assert.ThrowsException<ArgumentNullException>(() => ConverterHelper.ConvertBytesToUint(null!));
        Assert.ThrowsException<ArgumentException>(() => ConverterHelper.ConvertBytesToUint(new byte[] { 1, 2, 3 }));
        Assert.ThrowsException<ArgumentException>(() => ConverterHelper.ConvertBytesToUintBigEndian(new byte[] { 1, 2 }));
    }

    /// <summary>
    /// Verifies that <see cref="EnOceanConstants"/> helper methods build valid, complete ESP3
    /// Common Command frames starting with sync byte <c>0x55</c>, header CRC, command opcode, and data CRC.
    /// </summary>
    [TestMethod]
    public void EnOceanConstants_CommandBuildersProduceValidEsp3Frames()
    {
        // Act & Assert: CollectionAssert.AreEqual compares arrays element-by-element (unlike Assert.AreEqual, which checks object reference).
        // Frame format: [0x55 sync][DataLen 2B][OptLen 1B][PacketType 1B][CRC8H][Data...][CRC8D]
        CollectionAssert.AreEqual(new byte[] { 0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x03, 0x09 }, EnOceanConstants.InitCommand());
        CollectionAssert.AreEqual(new byte[] { 0x55, 0x00, 0x01, 0x00, 0x05, 0x70, 0x25, 0xFB }, EnOceanConstants.GetVersionCommand());

        // Act & Assert: Check sync byte (index 0) and command opcode (index 6) for other common commands.
        var idBase = EnOceanConstants.GetIdBaseCommand();
        Assert.AreEqual((byte)0x55, idBase[0]);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdIdBase, idBase[6]);

        var duty = EnOceanConstants.GetDutyCycleLimitCommand();
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdDutyCycleLimit, duty[6]);

        var step = EnOceanConstants.GetStepCodeCommand();
        Assert.AreEqual((byte)EnOceanCommonCommand.CoRdStepCode, step[6]);

        var reset = EnOceanConstants.ResetCommand();
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrReset, reset[6]);

        // Act & Assert: SetModeCommand includes the command opcode (byte 6) plus the mode argument (0x01 = ERP2 at byte 7).
        var setModeErp2 = EnOceanConstants.SetModeCommand(0x01);
        Assert.AreEqual((byte)EnOceanCommonCommand.CoWrMode, setModeErp2[6]);
        Assert.AreEqual((byte)0x01, setModeErp2[7]);
    }

    /// <summary>
    /// Verifies that <see cref="EnOceanConstants.LookUpFrequency(byte)"/> maps all known EnOcean
    /// radio frequency codes to human-readable frequency strings and returns empty string for unknown codes.
    /// <c>[DataTestMethod]</c> runs this method once for every <c>[DataRow(...)]</c> attribute below.
    /// </summary>
    /// <param name="code">The raw frequency byte returned by the EnOcean module.</param>
    /// <param name="expected">The expected human-readable frequency band string.</param>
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
        // Act & Assert: Compare the lookup result for the current DataRow against the expected string.
        Assert.AreEqual(expected, EnOceanConstants.LookUpFrequency(code));
    }

    /// <summary>
    /// Verifies that <see cref="EnOceanConstants.LookUpProtocol(byte)"/> maps all known EnOcean
    /// air-protocol codes (ERP1, ERP2, etc.) and returns an empty string for unrecognized codes.
    /// </summary>
    /// <param name="code">The raw protocol code byte from module frequency/version info.</param>
    /// <param name="expected">The expected protocol name.</param>
    [DataTestMethod]
    [DataRow((byte)0x00, "ERP1")]
    [DataRow((byte)0x01, "ERP2")]
    [DataRow((byte)0x10, "802.15.4")]
    [DataRow((byte)0x20, "Bluetooth")]
    [DataRow((byte)0x30, "Long Range")]
    [DataRow((byte)0x99, "")]
    public void EnOceanConstants_LookUpProtocol_MapsAllKnownProtocols(byte code, string expected)
    {
        // Act & Assert: Verify the mapped protocol name matches the DataRow expectation.
        Assert.AreEqual(expected, EnOceanConstants.LookUpProtocol(code));
    }

    /// <summary>
    /// Verifies that <see cref="EnOceanConstants.IdentifyDeviceFamily"/> classifies USB dongles and
    /// gateway modules (USB 300, USB 515, TCM 310/515, etc.) from their firmware description,
    /// FTDI chip description, radio frequency, and protocol.
    /// </summary>
    /// <param name="appDesc">Application description string read from EnOcean firmware.</param>
    /// <param name="ftdiDesc">USB product description reported by the FTDI chip.</param>
    /// <param name="freq">Detected frequency band string.</param>
    /// <param name="proto">Detected air protocol string.</param>
    /// <param name="expected">The expected <see cref="EnOceanDeviceFamily"/> enum value.</param>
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
        // Act & Assert: Confirm the heuristic matches the expected hardware family for this combination.
        Assert.AreEqual(expected, EnOceanConstants.IdentifyDeviceFamily(appDesc, ftdiDesc, freq, proto));
    }

    /// <summary>
    /// Verifies that <see cref="FtdiChipSupport.IsSupportedEnOceanFtdiChip"/> accepts all FTDI
    /// USB-to-UART chip types used on EnOcean dongles/gateways and rejects unrelated or unknown types.
    /// </summary>
    [TestMethod]
    public void FtdiChipSupport_RecognizesAllEnOceanFtdiChipsAndRejectsUnsupported()
    {
        // Arrange: `new[] { ... }` creates an implicitly typed array of FTDI.FT_DEVICE enum values.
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

        // Act & Assert: Every chip in the supported list must return true; `$"{chip}"` is string interpolation for clear failure messages.
        foreach (var chip in supported)
            Assert.IsTrue(FtdiChipSupport.IsSupportedEnOceanFtdiChip(chip), $"Expected {chip} to be supported.");

        // Arrange: Sample chip types that are not supported EnOcean UART bridges.
        var unsupported = new[]
        {
            FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN,
            FTDI.FT_DEVICE.FT_DEVICE_100AX,
            FTDI.FT_DEVICE.FT_DEVICE_4222_PROG,
            FTDI.FT_DEVICE.FT_DEVICE_UMFTPD3A
        };

        // Act & Assert: Each unsupported chip type must return false.
        foreach (var chip in unsupported)
            Assert.IsFalse(FtdiChipSupport.IsSupportedEnOceanFtdiChip(chip), $"Expected {chip} to be unsupported.");
    }

    /// <summary>
    /// Verifies <see cref="FtdiDeviceInfo.IsOpen"/> flag interpretation and
    /// <see cref="EnOceanDongleDevice"/> property assignment, <see cref="object.ToString"/> formatting,
    /// and null serial-number normalization.
    /// </summary>
    [TestMethod]
    public void FtdiDeviceInfo_And_EnOceanDongleDevice_PropertiesAndToString()
    {
        // Arrange: Flag 0x01 indicates the FTDI device handle is currently open; 0x00 means closed.
        var openInfo = new FtdiDeviceInfo("FT1", "USB 300", FTDI.FT_DEVICE.FT_DEVICE_232R, 1, 2, 0x01);
        var closedInfo = new FtdiDeviceInfo("FT2", "USB 515", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 1, 3, 0x00);
        // Assert: Verify IsOpen reflects bit 0 of the FTDI flags field.
        Assert.IsTrue(openInfo.IsOpen);
        Assert.IsFalse(closedInfo.IsOpen);

        // Arrange: Object initializer syntax (`new Type("arg") { Prop = val }`) sets properties immediately after construction.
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

        // Assert: StringAssert.Contains verifies key identifying fields appear in ToString() output for logging/UI display.
        StringAssert.Contains(dongle.ToString(), "FT12345");
        StringAssert.Contains(dongle.ToString(), "Usb515");
        StringAssert.Contains(dongle.ToString(), "01020304");

        // Act & Assert: Passing null as serial number safely normalizes to string.Empty instead of throwing.
        var nullSerialDongle = new EnOceanDongleDevice(null!);
        Assert.AreEqual(string.Empty, nullSerialDongle.SerialNumber);
    }
}

