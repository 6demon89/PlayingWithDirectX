using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

[TestClass]
public class DeviceMonitorServiceTests
{
    [DataTestMethod]
    [DataRow(@"USB\VID_0403&PID_6001\FT123456", true)]
    [DataRow(@"usb\vid_0403&pid_6015\DN05ABCD", true)]
    [DataRow(@"FTDIBUS\VID_0403+PID_6001+FT123456A\0000", true)]
    [DataRow(@"USB\VID_1234&PID_5678\ABC", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void IsFtdiDeviceId_MatchesOnlyFtdiVendorCaseInsensitive(string? deviceId, bool expected)
    {
        Assert.AreEqual(expected, DeviceMonitorService.IsFtdiDeviceId(deviceId));
    }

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
        Assert.AreEqual(expectedSerial, DeviceMonitorService.ExtractSerialFromDeviceId(deviceId));
    }

    [TestMethod]
    public void GetConnectedFtdiDevicesAndSerials_IncludesAllEnOceanFtdiChips()
    {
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

        using var monitor = new DeviceMonitorService(enumerator);
        var devices = monitor.GetConnectedFtdiDevices();
        var serials = monitor.GetConnectedFtdiSerials();

        Assert.AreEqual(5, devices.Count);
        CollectionAssert.AreEquivalent(
            new[] { "FT_232R", "FT_XSER", "FT_2232H", "FT_232H", "FT_4232H" },
            serials);
    }

    [TestMethod]
    public void HandleDeviceArrivalAndRemoval_FiresCorrectEventsAndRescans()
    {
        var enumerator = new FakeFtdiDeviceEnumerator();
        using var monitor = new DeviceMonitorService(enumerator);

        var connected = new List<string>();
        var disconnected = new List<string>();
        monitor.OnDeviceConnected += s => connected.Add(s);
        monitor.OnDeviceDisconnected += s => disconnected.Add(s);

        monitor.HandleDeviceArrival(@"USB\VID_0403&PID_6001\FTUSB300");
        monitor.HandleDeviceArrival(@"FTDIBUS\VID_0403+PID_6015+FTUSB515A\0000");
        monitor.HandleDeviceArrival(@"USB\VID_9999&PID_0001\IGNORED");

        // Regression test: removal MUST fire OnDeviceDisconnected (NOT OnDeviceConnected!)
        monitor.HandleDeviceRemoval(@"USB\VID_0403&PID_6001\FTUSB300");
        monitor.HandleDeviceRemoval(@"FTDIBUS\VID_0403+PID_6015+FTUSB515A\0000");
        monitor.HandleDeviceRemoval(@"USB\VID_9999&PID_0001\IGNORED");

        CollectionAssert.AreEqual(new[] { "FTUSB300", "FTUSB515A" }, connected);
        CollectionAssert.AreEqual(new[] { "FTUSB300", "FTUSB515A" }, disconnected);
        Assert.AreEqual(4, enumerator.RescanCount);
    }

    [TestMethod]
    public void ConstructorAndDispose_ValidatesNullAndIsIdempotent()
    {
        Assert.ThrowsException<ArgumentNullException>(() => new DeviceMonitorService(null!));

        var monitor = new DeviceMonitorService(new FakeFtdiDeviceEnumerator());
        Assert.IsFalse(monitor.IsRunning);
        monitor.Stop(); // safe when not started
        monitor.Dispose();
        monitor.Dispose(); // idempotent
        Assert.ThrowsException<ObjectDisposedException>(() => monitor.Start());
    }
}

