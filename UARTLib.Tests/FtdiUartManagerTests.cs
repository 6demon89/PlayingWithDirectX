using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

[TestClass]
public class FtdiUartManagerTests
{
    private static FtdiSnifferOptions FastOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    [TestMethod]
    public void DiscoverAndConnectAllEnOceanDevices_ConnectsAllEnOceanAndSkipsNonEnOcean()
    {
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb300("FT_USB300"));
        bus.Register(FakeEnOceanProfile.Usb515("FT_USB515"));
        bus.Register(FakeEnOceanProfile.Usb400J("FT_USB400J"));
        bus.Register(FakeEnOceanProfile.Eop350("FT_EOP350"));
        bus.Register(FakeEnOceanProfile.NonEnOcean("FT_GENERIC"));
        // Also add an unsupported FTDI chip type in enumerator
        bus.Enumerator.Devices.Add(new FtdiDeviceInfo("FT_UNKNOWN", "Unknown", FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN, 0, 99, 0));

        using var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);
        var discovered = manager.DiscoverAndConnectAllEnOceanDevices();

        Assert.AreEqual(4, discovered.Count);
        Assert.AreEqual(4, manager.ConnectedDeviceCount);
        Assert.AreEqual(4, manager.GetConnectedDevices().Count);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_USB300", out var d300));
        Assert.AreEqual(EnOceanDeviceFamily.Usb300, d300!.DeviceFamily);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_USB515", out var d515));
        Assert.AreEqual(EnOceanDeviceFamily.Usb515, d515!.DeviceFamily);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_USB400J", out var d400j));
        Assert.AreEqual(EnOceanDeviceFamily.Usb400J, d400j!.DeviceFamily);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_EOP350", out var deop));
        Assert.AreEqual(EnOceanDeviceFamily.Eop350, deop!.DeviceFamily);

        Assert.IsFalse(manager.TryGetDeviceInfo("FT_GENERIC", out _));
        Assert.IsFalse(manager.TryGetDeviceInfo("", out _));
    }

    [TestMethod]
    public async Task MultiDevice_BiDirectionalCommunication_RoutesBySerialWithoutDuplicateEvents()
    {
        var bus = new FakeFtdiBus();
        var dev300 = bus.Register(FakeEnOceanProfile.Usb300("DEV_A"));
        var dev515 = bus.Register(FakeEnOceanProfile.Usb515("DEV_B"));

        using var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);

        var started = new List<string>();
        var stopped = new List<string>();
        var rxTelegrams = new List<(string Serial, Esp3Packet Packet)>();
        var txCounts = new Dictionary<string, int>();
        var rxSignal = new ManualResetEventSlim(false);

        manager.OnDeviceStarted += s => started.Add(s);
        manager.OnDeviceStopped += s => stopped.Add(s);
        manager.OnDataSent += (s, _) =>
        {
            lock (txCounts) txCounts[s] = txCounts.GetValueOrDefault(s) + 1;
        };
        manager.OnTelegramReceived += (s, p) =>
        {
            if (p.KnownPacketType is Esp3PacketType.RadioErp1 or Esp3PacketType.RadioErp2)
            {
                lock (rxTelegrams)
                {
                    rxTelegrams.Add((s, p));
                    if (rxTelegrams.Count >= 2)
                        rxSignal.Set();
                }
            }
        };

        Assert.IsNotNull(manager.AddDevice("DEV_A"));
        Assert.IsNull(manager.AddDevice("DEV_A")); // duplicate rejected
        Assert.IsNull(manager.AddDevice(""));
        Assert.IsNotNull(manager.AddDevice("DEV_B"));

        Assert.IsTrue(manager.StartDeviceCommunication("DEV_A"));
        Assert.IsTrue(manager.StartDeviceCommunication("DEV_A")); // idempotent — must NOT double-subscribe!
        Assert.IsTrue(manager.StartDeviceCommunication("DEV_B"));
        Assert.IsFalse(manager.StartDeviceCommunication("UNKNOWN"));

        Assert.AreEqual(2, started.Count); // DEV_A started only once!

        // Send bi-directional commands to BOTH dongles concurrently
        var erp1RespTask = manager.SendRadioErp1Async("DEV_A", 0xF6, new byte[] { 0x30 }, new byte[] { 0xFF, 0x80, 0x00, 0x01 }, 0x30);
        var erp2RespTask = manager.SendRadioErp2Async("DEV_B", new byte[] { 0x20, 0xFF, 0xAA, 0xBB, 0x01, 0x30 });
        var verRespTask = manager.SendCommonCommandAsync("DEV_B", EnOceanCommonCommand.CoRdVersion);
        var pktSentTask = manager.SendPacketAsync("DEV_A", Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdIdBase));

        Assert.IsTrue(manager.SendToDevice("DEV_A", EnOceanConstants.GetStepCodeCommand()));
        Assert.IsFalse(manager.SendToDevice("UNKNOWN", EnOceanConstants.GetStepCodeCommand()));

        // Inject radio telegrams on each dongle
        dev300.InjectRxPacket(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x10 }, new byte[] { 0x01, 0x02, 0x03, 0x04 }, 0x30));
        dev515.InjectRxPacket(Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x01, 0x02, 0x03, 0x04, 0x55 }));

        Assert.AreEqual(Esp3ReturnCode.Ok, (await erp1RespTask).ReturnCode);
        Assert.AreEqual(Esp3ReturnCode.Ok, (await erp2RespTask).ReturnCode);
        Assert.AreEqual(Esp3ReturnCode.Ok, (await verRespTask).ReturnCode);
        Assert.IsTrue(await pktSentTask);

        Assert.IsTrue(rxSignal.Wait(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(2, rxTelegrams.Count); // Exactly 2 — proves no duplicate subscription on DEV_A!
        Assert.IsTrue(rxTelegrams.Any(r => r.Serial == "DEV_A" && r.Packet.KnownPacketType == Esp3PacketType.RadioErp1));
        Assert.IsTrue(rxTelegrams.Any(r => r.Serial == "DEV_B" && r.Packet.KnownPacketType == Esp3PacketType.RadioErp2));

        // Stop & Remove lifecycle
        Assert.IsTrue(manager.StopDeviceCommunication("DEV_A"));
        Assert.IsFalse(manager.StopDeviceCommunication("DEV_A")); // already stopped
        Assert.IsFalse(manager.StopDeviceCommunication("UNKNOWN"));

        Assert.IsTrue(manager.RemoveDevice("DEV_A"));
        Assert.IsFalse(manager.RemoveDevice("DEV_A"));
        Assert.IsFalse(manager.RemoveDevice(""));
        Assert.AreEqual(1, manager.ConnectedDeviceCount);

        await Assert.ThrowsExceptionAsync<KeyNotFoundException>(() =>
            manager.SendCommonCommandAsync("DEV_A", EnOceanCommonCommand.CoRdVersion));
    }

    [TestMethod]
    public async Task FatalDeviceError_AutomaticallyNotifiesAndRemovesDevice()
    {
        var bus = new FakeFtdiBus();
        var dev = bus.Register(FakeEnOceanProfile.Usb515("DEV_ERR"));

        using var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);

        var errTcs = new TaskCompletionSource<(string, Exception)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        manager.OnDeviceError += (s, ex) => errTcs.TrySetResult((s, ex));
        manager.OnDeviceStopped += s => stoppedTcs.TrySetResult(s);

        Assert.IsNotNull(manager.AddDevice("DEV_ERR"));
        Assert.IsTrue(manager.StartDeviceCommunication("DEV_ERR"));

        dev.NextGetRxStatus = FTDI.FT_STATUS.FT_IO_ERROR;

        var (errSerial, ex) = await errTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual("DEV_ERR", errSerial);
        Assert.IsInstanceOfType(ex, typeof(IOException));

        var stoppedSerial = await stoppedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual("DEV_ERR", stoppedSerial);
        Assert.AreEqual(0, manager.ConnectedDeviceCount);
    }

    [TestMethod]
    public void ConstructorAndDispose_ValidateGuards()
    {
        Assert.ThrowsException<ArgumentNullException>(() => new FtdiUartManager(null!));

        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb300("DEV_DISP"));
        var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);
        Assert.IsNotNull(manager.AddDevice("DEV_DISP"));
        manager.Dispose();
        manager.Dispose(); // idempotent

        Assert.AreEqual(0, manager.ConnectedDeviceCount);
        Assert.ThrowsException<ObjectDisposedException>(() => manager.AddDevice("DEV_DISP"));
        Assert.ThrowsException<ObjectDisposedException>(() => manager.DiscoverAndConnectAllEnOceanDevices());
    }
}

