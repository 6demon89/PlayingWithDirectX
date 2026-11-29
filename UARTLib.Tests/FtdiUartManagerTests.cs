// ============================================================================
// File: FtdiUartManagerTests.cs
// Purpose: Unit/integration tests for FtdiUartManager, which manages multiple
//          simultaneous FTDI/EnOcean USB dongles: discovering connected devices,
//          routing bi-directional ESP3 commands & radio telegrams by serial
//          number, preventing duplicate event subscriptions, handling fatal
//          USB I/O errors, and disposing cleanly.
// ============================================================================

using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// MSTest suite verifying multi-dongle orchestration in <see cref="FtdiUartManager"/>
/// using the in-memory <see cref="FakeFtdiBus"/> test double.
/// </summary>
[TestClass]
public class FtdiUartManagerTests
{
    /// <summary>
    /// Short probe and poll timeouts so tests finish in milliseconds instead of waiting
    /// for real hardware serial timeouts.
    /// </summary>
    private static FtdiSnifferOptions FastOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    /// <summary>
    /// Verifies that <see cref="FtdiUartManager.DiscoverAndConnectAllEnOceanDevices"/> opens
    /// and identifies all EnOcean USB families (USB 300, USB 515, USB 400J, EOP 350) while
    /// skipping non-EnOcean adapters and unsupported FTDI chip types.
    /// </summary>
    [TestMethod]
    public void DiscoverAndConnectAllEnOceanDevices_ConnectsAllEnOceanAndSkipsNonEnOcean()
    {
        // Arrange: Populate a virtual FTDI bus with 4 EnOcean dongles, 1 non-EnOcean adapter, and 1 unknown chip.
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb300("FT_USB300"));
        bus.Register(FakeEnOceanProfile.Usb515("FT_USB515"));
        bus.Register(FakeEnOceanProfile.Usb400J("FT_USB400J"));
        bus.Register(FakeEnOceanProfile.Eop350("FT_EOP350"));
        bus.Register(FakeEnOceanProfile.NonEnOcean("FT_GENERIC"));
        // Also add an unsupported FTDI chip type in enumerator
        bus.Enumerator.Devices.Add(new FtdiDeviceInfo("FT_UNKNOWN", "Unknown", FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN, 0, 99, 0));

        // Act: Create the manager with a factory (`bus.CreateRouter`) that routes each serial number to its fake device.
        using var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);
        var discovered = manager.DiscoverAndConnectAllEnOceanDevices();

        // Assert: Only the 4 EnOcean devices should connect and report their detected DeviceFamily.
        Assert.AreEqual(4, discovered.Count);
        Assert.AreEqual(4, manager.ConnectedDeviceCount);
        Assert.AreEqual(4, manager.GetConnectedDevices().Count);

        // `d300!` asserts non-null via the null-forgiving operator after Assert.IsTrue confirms TryGetDeviceInfo succeeded.
        Assert.IsTrue(manager.TryGetDeviceInfo("FT_USB300", out var d300));
        Assert.AreEqual(EnOceanDeviceFamily.Usb300, d300!.DeviceFamily);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_USB515", out var d515));
        Assert.AreEqual(EnOceanDeviceFamily.Usb515, d515!.DeviceFamily);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_USB400J", out var d400j));
        Assert.AreEqual(EnOceanDeviceFamily.Usb400J, d400j!.DeviceFamily);

        Assert.IsTrue(manager.TryGetDeviceInfo("FT_EOP350", out var deop));
        Assert.AreEqual(EnOceanDeviceFamily.Eop350, deop!.DeviceFamily);

        // Assert: Non-EnOcean and empty serial lookups return false.
        Assert.IsFalse(manager.TryGetDeviceInfo("FT_GENERIC", out _));
        Assert.IsFalse(manager.TryGetDeviceInfo("", out _));
    }

    /// <summary>
    /// Verifies concurrent bi-directional communication across two dongles (DEV_A = USB 300,
    /// DEV_B = USB 515): duplicate Add/Start calls are safe and idempotent, packets route to
    /// the correct serial number without duplicate events, and Stop/Remove clean up state.
    /// <para>
    /// C# syntax note: <see langword="async"/> <see cref="Task"/> marks an asynchronous test
    /// method that can use <see langword="await"/> to pause without blocking threads.
    /// </para>
    /// </summary>
    [TestMethod]
    public async Task MultiDevice_BiDirectionalCommunication_RoutesBySerialWithoutDuplicateEvents()
    {
        // Arrange: Register two EnOcean dongles on the fake bus and subscribe to manager events.
        var bus = new FakeFtdiBus();
        var dev300 = bus.Register(FakeEnOceanProfile.Usb300("DEV_A"));
        var dev515 = bus.Register(FakeEnOceanProfile.Usb515("DEV_B"));

        using var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);

        var started = new List<string>();
        var stopped = new List<string>();
        // `(string Serial, Esp3Packet Packet)` is a C# value tuple storing two named fields in one list element.
        var rxTelegrams = new List<(string Serial, Esp3Packet Packet)>();
        var txCounts = new Dictionary<string, int>();
        // ManualResetEventSlim acts as a thread-safe signal flag that turns true once 2 radio telegrams arrive.
        var rxSignal = new ManualResetEventSlim(false);

        manager.OnDeviceStarted += s => started.Add(s);
        manager.OnDeviceStopped += s => stopped.Add(s);
        // `lock (txCounts)` prevents race conditions when background polling threads increment the dictionary concurrently.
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

        // Act & Assert: Add devices (duplicates and empty strings must return null) and start streaming.
        Assert.IsNotNull(manager.AddDevice("DEV_A"));
        Assert.IsNull(manager.AddDevice("DEV_A")); // duplicate rejected
        Assert.IsNull(manager.AddDevice(""));
        Assert.IsNotNull(manager.AddDevice("DEV_B"));

        Assert.IsTrue(manager.StartDeviceCommunication("DEV_A"));
        Assert.IsTrue(manager.StartDeviceCommunication("DEV_A")); // idempotent — must NOT double-subscribe!
        Assert.IsTrue(manager.StartDeviceCommunication("DEV_B"));
        Assert.IsFalse(manager.StartDeviceCommunication("UNKNOWN"));

        Assert.AreEqual(2, started.Count); // DEV_A started only once!

        // Act: Launch 4 asynchronous send operations concurrently before awaiting them.
        // Send bi-directional commands to BOTH dongles concurrently
        var erp1RespTask = manager.SendRadioErp1Async("DEV_A", 0xF6, new byte[] { 0x30 }, new byte[] { 0xFF, 0x80, 0x00, 0x01 }, 0x30);
        var erp2RespTask = manager.SendRadioErp2Async("DEV_B", new byte[] { 0x20, 0xFF, 0xAA, 0xBB, 0x01, 0x30 });
        var verRespTask = manager.SendCommonCommandAsync("DEV_B", EnOceanCommonCommand.CoRdVersion);
        var pktSentTask = manager.SendPacketAsync("DEV_A", Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdIdBase));

        // Act: Also test raw synchronous send on known vs. unknown serials.
        Assert.IsTrue(manager.SendToDevice("DEV_A", EnOceanConstants.GetStepCodeCommand()));
        Assert.IsFalse(manager.SendToDevice("UNKNOWN", EnOceanConstants.GetStepCodeCommand()));

        // Act: Simulate incoming wireless telegrams arriving at each dongle from the air.
        // Inject radio telegrams on each dongle
        dev300.InjectRxPacket(Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x10 }, new byte[] { 0x01, 0x02, 0x03, 0x04 }, 0x30));
        dev515.InjectRxPacket(Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x01, 0x02, 0x03, 0x04, 0x55 }));

        // Assert: Await every command response and confirm all returned Ok.
        Assert.AreEqual(Esp3ReturnCode.Ok, (await erp1RespTask).ReturnCode);
        Assert.AreEqual(Esp3ReturnCode.Ok, (await erp2RespTask).ReturnCode);
        Assert.AreEqual(Esp3ReturnCode.Ok, (await verRespTask).ReturnCode);
        Assert.IsTrue(await pktSentTask);

        // Assert: Wait up to 2 seconds for both incoming radio telegrams, verifying each came from its own dongle once.
        Assert.IsTrue(rxSignal.Wait(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(2, rxTelegrams.Count); // Exactly 2 — proves no duplicate subscription on DEV_A!
        Assert.IsTrue(rxTelegrams.Any(r => r.Serial == "DEV_A" && r.Packet.KnownPacketType == Esp3PacketType.RadioErp1));
        Assert.IsTrue(rxTelegrams.Any(r => r.Serial == "DEV_B" && r.Packet.KnownPacketType == Esp3PacketType.RadioErp2));

        // Act & Assert: Verify stop/remove lifecycle and that sending to a removed device throws KeyNotFoundException.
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

    /// <summary>
    /// Verifies that when an open FTDI device suffers a fatal I/O error (such as abrupt USB
    /// unplug), <see cref="FtdiUartManager"/> fires <c>OnDeviceError</c> and
    /// <c>OnDeviceStopped</c> and automatically removes the dead device.
    /// </summary>
    [TestMethod]
    public async Task FatalDeviceError_AutomaticallyNotifiesAndRemovesDevice()
    {
        // Arrange: Connect and start one fake USB 515 dongle.
        var bus = new FakeFtdiBus();
        var dev = bus.Register(FakeEnOceanProfile.Usb515("DEV_ERR"));

        using var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);

        // TaskCompletionSource turns callback events into awaitable Task objects with async continuation safety.
        var errTcs = new TaskCompletionSource<(string, Exception)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        manager.OnDeviceError += (s, ex) => errTcs.TrySetResult((s, ex));
        manager.OnDeviceStopped += s => stoppedTcs.TrySetResult(s);

        Assert.IsNotNull(manager.AddDevice("DEV_ERR"));
        Assert.IsTrue(manager.StartDeviceCommunication("DEV_ERR"));

        // Act: Inject an FT_IO_ERROR on the next RX queue check to simulate unplugging the USB dongle.
        dev.NextGetRxStatus = FTDI.FT_STATUS.FT_IO_ERROR;

        // Assert: WaitAsync enforces a 2-second timeout so the test fails fast if events never fire.
        var (errSerial, ex) = await errTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual("DEV_ERR", errSerial);
        Assert.IsInstanceOfType(ex, typeof(IOException));

        var stoppedSerial = await stoppedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual("DEV_ERR", stoppedSerial);
        Assert.AreEqual(0, manager.ConnectedDeviceCount);
    }

    /// <summary>
    /// Verifies constructor null guards, idempotent <see cref="FtdiUartManager.Dispose"/>,
    /// automatic cleanup of connected devices on disposal, and <see cref="ObjectDisposedException"/>
    /// on subsequent API calls.
    /// </summary>
    [TestMethod]
    public void ConstructorAndDispose_ValidateGuards()
    {
        // Assert: Passing a null device factory must fail immediately.
        Assert.ThrowsException<ArgumentNullException>(() => new FtdiUartManager(null!));

        // Arrange: Add one device, then dispose the manager twice.
        var bus = new FakeFtdiBus();
        bus.Register(FakeEnOceanProfile.Usb300("DEV_DISP"));
        var manager = new FtdiUartManager(bus.CreateRouter, bus.Enumerator, FastOptions);
        Assert.IsNotNull(manager.AddDevice("DEV_DISP"));
        manager.Dispose();
        manager.Dispose(); // idempotent

        // Assert: Connected count is cleared and further operations throw ObjectDisposedException.
        Assert.AreEqual(0, manager.ConnectedDeviceCount);
        Assert.ThrowsException<ObjectDisposedException>(() => manager.AddDevice("DEV_DISP"));
        Assert.ThrowsException<ObjectDisposedException>(() => manager.DiscoverAndConnectAllEnOceanDevices());
    }
}

