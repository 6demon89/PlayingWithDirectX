// ============================================================================
// File: DeviceMonitorServiceTests.cs
// Purpose: Unit tests for DeviceMonitorService, which watches Windows USB/FTDI
//          device arrival and removal notifications, filters for FTDI Vendor ID
//          (VID_0403), extracts serial numbers from Windows PnP Device IDs, and
//          triggers device enumeration rescans using a fake FTDI enumerator.
// ============================================================================

using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// MSTest suite verifying Windows PnP device ID parsing, FTDI chip filtering,
/// hot-plug arrival/removal event dispatching, and safe disposal in
/// <see cref="DeviceMonitorService"/>.
/// </summary>
[TestClass]
public class DeviceMonitorServiceTests
{
    /// <summary>
    /// Verifies that <see cref="DeviceMonitorService.IsFtdiDeviceId"/> recognizes FTDI's
    /// USB Vendor ID (<c>VID_0403</c>) in both <c>USB\</c> and <c>FTDIBUS\</c> device paths
    /// regardless of letter casing, while rejecting non-FTDI, empty, or null strings.
    /// </summary>
    /// <param name="deviceId">
    /// A Windows Plug-and-Play device instance ID (the <c>string?</c> type means it is nullable and may be null).
    /// </param>
    /// <param name="expected">Whether the ID should be recognized as an FTDI device.</param>
    [DataTestMethod]
    [DataRow(@"USB\VID_0403&PID_6001\FT123456", true)]
    [DataRow(@"usb\vid_0403&pid_6015\DN05ABCD", true)]
    [DataRow(@"FTDIBUS\VID_0403+PID_6001+FT123456A\0000", true)]
    [DataRow(@"USB\VID_1234&PID_5678\ABC", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void IsFtdiDeviceId_MatchesOnlyFtdiVendorCaseInsensitive(string? deviceId, bool expected)
    {
        // Note: `@"..."` in the DataRows above is a verbatim string literal so backslashes `\` are treated literally.
        // Act & Assert: Verify the static helper matches the expected boolean result for this DataRow.
        Assert.AreEqual(expected, DeviceMonitorService.IsFtdiDeviceId(deviceId));
    }

    /// <summary>
    /// Verifies that <see cref="DeviceMonitorService.ExtractSerialFromDeviceId"/> extracts
    /// the FTDI serial number from both <c>USB\...</c> and <c>FTDIBUS\...</c> Plug-and-Play IDs,
    /// returning an empty string for malformed, incomplete, or null device IDs.
    /// </summary>
    /// <param name="deviceId">The Windows PnP device ID string to parse (nullable).</param>
    /// <param name="expectedSerial">The serial number expected to be extracted.</param>
    [DataTestMethod]
    [DataRow(@"USB\VID_0403&PID_6001\FT123456", "FT123456")]
    [DataRow(@"USB\VID_0403&PID_6015\DN05ABCD", "DN05ABCD")]
    [DataRow(@"FTDIBUS\VID_0403+PID_6001+FT123456A\0000", "FT123456A")]
    [DataRow(@"FTDIBUS\VID_0403+PID_6015+DN05ABCDA\0000", "DN05ABCDA")]
    [DataRow(@"FTDIBUS\VID_0403+PID_6001\0000", "")]
    [DataRow(@"USB\VID_0403&PID_6001", "")]
    [DataRow(@"SINGLEPART", "")]
    [DataRow("", "")]
    [DataRow(null, "")]
    public void ExtractSerialFromDeviceId_HandlesUsbAndFtdibusFormats(string? deviceId, string expectedSerial)
    {
        // Act & Assert: Check that serial extraction handles all path formats safely without throwing.
        Assert.AreEqual(expectedSerial, DeviceMonitorService.ExtractSerialFromDeviceId(deviceId));
    }

    /// <summary>
    /// Verifies that <see cref="DeviceMonitorService.GetConnectedFtdiDevices"/> and
    /// <see cref="DeviceMonitorService.GetConnectedFtdiSerials"/> return all supported EnOcean
    /// FTDI chip types while filtering out unknown chips and devices with empty serial numbers.
    /// </summary>
    [TestMethod]
    public void GetConnectedFtdiDevicesAndSerials_IncludesAllEnOceanFtdiChips()
    {
        // Arrange: Use FakeFtdiDeviceEnumerator (an in-memory test fake replacing real FTDI USB hardware).
        var enumerator = new FakeFtdiDeviceEnumerator();
        enumerator.Devices.AddRange(new[]
        {
            new FtdiDeviceInfo("FT_232R", "USB 300", FTDI.FT_DEVICE.FT_DEVICE_232R, 1, 1, 0),
            new FtdiDeviceInfo("FT_XSER", "USB 515", FTDI.FT_DEVICE.FT_DEVICE_X_SERIES, 2, 2, 0),
            new FtdiDeviceInfo("FT_2232H", "EOP 350", FTDI.FT_DEVICE.FT_DEVICE_2232H, 3, 3, 0),
            new FtdiDeviceInfo("FT_232H", "EnOcean Bridge", FTDI.FT_DEVICE.FT_DEVICE_232H, 4, 4, 0),
            new FtdiDeviceInfo("FT_4232H", "Quad Gateway", FTDI.FT_DEVICE.FT_DEVICE_4232H, 5, 5, 0),
            new FtdiDeviceInfo("FT_UNK", "Unknown", FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN, 6, 6, 0),
            new FtdiDeviceInfo("", "Empty Serial", FTDI.FT_DEVICE.FT_DEVICE_232R, 7, 7, 0)
        });

        // Arrange: `using var` automatically calls monitor.Dispose() when this test method exits.
        using var monitor = new DeviceMonitorService(enumerator);
        // Act: Query both full device info objects and the filtered serial number list.
        var devices = monitor.GetConnectedFtdiDevices();
        var serials = monitor.GetConnectedFtdiSerials();

        // Assert: Only the 5 valid EnOcean FTDI chips with non-empty serials should be included.
        Assert.AreEqual(5, devices.Count);
        // CollectionAssert.AreEquivalent checks that the two collections contain the exact same items in any order.
        CollectionAssert.AreEquivalent(
            new[] { "FT_232R", "FT_XSER", "FT_2232H", "FT_232H", "FT_4232H" },
            serials);
    }

    /// <summary>
    /// Verifies that simulating USB arrival and removal notifications raises
    /// <see cref="DeviceMonitorService.OnDeviceConnected"/> on arrival,
    /// <see cref="DeviceMonitorService.OnDeviceDisconnected"/> on removal,
    /// ignores non-FTDI devices, and triggers an FTDI rescan for each valid FTDI event.
    /// </summary>
    [TestMethod]
    public void HandleDeviceArrivalAndRemoval_FiresCorrectEventsAndRescans()
    {
        // Arrange: Create the monitor with a fake enumerator and record all raised events into lists.
        var enumerator = new FakeFtdiDeviceEnumerator();
        using var monitor = new DeviceMonitorService(enumerator);

        var connected = new List<string>();
        var disconnected = new List<string>();
        // Subscribe lambda event handlers (`s => ...`) to capture the serial numbers passed by each event.
        monitor.OnDeviceConnected += s => connected.Add(s);
        monitor.OnDeviceDisconnected += s => disconnected.Add(s);

        // Act: Simulate two FTDI arrivals and one non-FTDI arrival (VID_9999 should be ignored).
        monitor.HandleDeviceArrival(@"USB\VID_0403&PID_6001\FTUSB300");
        monitor.HandleDeviceArrival(@"FTDIBUS\VID_0403+PID_6015+FTUSB515A\0000");
        monitor.HandleDeviceArrival(@"USB\VID_9999&PID_0001\IGNORED");

        // Act: Simulate two FTDI removals and one non-FTDI removal.
        // Regression test: removal MUST fire OnDeviceDisconnected (NOT OnDeviceConnected!)
        monitor.HandleDeviceRemoval(@"USB\VID_0403&PID_6001\FTUSB300");
        monitor.HandleDeviceRemoval(@"FTDIBUS\VID_0403+PID_6015+FTUSB515A\0000");
        monitor.HandleDeviceRemoval(@"USB\VID_9999&PID_0001\IGNORED");

        // Assert: Verify exact ordered serial lists and that 4 FTDI events caused 4 enumerator rescans.
        CollectionAssert.AreEqual(new[] { "FTUSB300", "FTUSB515A" }, connected);
        CollectionAssert.AreEqual(new[] { "FTUSB300", "FTUSB515A" }, disconnected);
        Assert.AreEqual(4, enumerator.RescanCount);
    }

    /// <summary>
    /// Verifies constructor null validation, safe <see cref="DeviceMonitorService.Stop"/> before
    /// starting, idempotent <see cref="DeviceMonitorService.Dispose"/> (calling Dispose twice does
    /// not throw), and that <see cref="DeviceMonitorService.Start"/> throws
    /// <see cref="ObjectDisposedException"/> after disposal.
    /// </summary>
    [TestMethod]
    public void ConstructorAndDispose_ValidatesNullAndIsIdempotent()
    {
        // Assert: Passing null enumerator must throw ArgumentNullException immediately.
        Assert.ThrowsException<ArgumentNullException>(() => new DeviceMonitorService(null!));

        // Arrange: Construct a fresh service that has not been started yet.
        var monitor = new DeviceMonitorService(new FakeFtdiDeviceEnumerator());
        Assert.IsFalse(monitor.IsRunning);
        // Act & Assert: Calling Stop before Start, and calling Dispose multiple times, must be safe.
        monitor.Stop(); // safe when not started
        monitor.Dispose();
        monitor.Dispose(); // idempotent
        // Assert: Attempting to start a disposed service must fail with ObjectDisposedException.
        Assert.ThrowsException<ObjectDisposedException>(() => monitor.Start());
    }
}

