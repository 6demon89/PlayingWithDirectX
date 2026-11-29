// ============================================================================
// File: FtdiUartSnifferTests.cs
// Purpose: Unit/integration tests for FtdiUartSniffer (the single-dongle UART
//          driver). Verifies device probing across all 9 EnOcean USB families,
//          57600 8N1 UART configuration, probe retries, non-EnOcean rejection,
//          bi-directional streaming with fragmented reads/writes, timeouts,
//          cancellation, fatal I/O errors, and argument/disposal guards.
// ============================================================================

using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// MSTest suite verifying single-device connection, probing, streaming, and error handling
/// in <see cref="FtdiUartSniffer"/> against <see cref="FakeEnOceanFtdiDevice"/>.
/// </summary>
[TestClass]
public class FtdiUartSnifferTests
{
    /// <summary>
    /// Fast timing configuration so probe retries and command timeouts run quickly in unit tests.
    /// </summary>
    private static FtdiSnifferOptions FastOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    /// <summary>
    /// Verifies that <see cref="FtdiUartSniffer.OpenBySerialNumber"/> probes and identifies
    /// all 9 EnOcean USB/TCM hardware families, reads version/EURID/BaseID metadata, and
    /// configures FTDI serial parameters to 57600 baud, 8N1, no flow control.
    /// </summary>
    [TestMethod]
    public void OpenBySerialNumber_WorksAcrossAllEnOceanUsbDeviceFamilies()
    {
        // Arrange: List of (FakeProfile, ExpectedFamily, ExpectedFrequency, ExpectedProtocol) tuples.
        var profiles = new[]
        {
            (FakeEnOceanProfile.Usb300(), EnOceanDeviceFamily.Usb300, "Unknown", "ERP1"),
            (FakeEnOceanProfile.Usb300U(), EnOceanDeviceFamily.Usb300U, "902.875 MHz", "ERP1"),
            (FakeEnOceanProfile.Usb300C(), EnOceanDeviceFamily.Usb300C, "315 MHz", "ERP1"),
            (FakeEnOceanProfile.Usb300Db(), EnOceanDeviceFamily.Usb300Db, "868.3 MHz", "ERP1"),
            (FakeEnOceanProfile.Usb310(), EnOceanDeviceFamily.Usb310, "Unknown", "ERP1"),
            (FakeEnOceanProfile.Usb400J(), EnOceanDeviceFamily.Usb400J, "928 MHz", "ERP2"),
            (FakeEnOceanProfile.Usb500U(), EnOceanDeviceFamily.Usb500U, "902.875 MHz", "ERP2"),
            (FakeEnOceanProfile.Usb515(), EnOceanDeviceFamily.Usb515, "868.3 MHz", "ERP2"),
            (FakeEnOceanProfile.Eop350(), EnOceanDeviceFamily.Eop350, "868.3 MHz", "ERP1"),
        };

        // Act & Assert: Loop through every hardware family and verify metadata + UART port settings.
        foreach (var (profile, expectedFamily, expectedFreq, expectedProto) in profiles)
        {
            var fake = new FakeEnOceanFtdiDevice(profile);
            using var sniffer = new FtdiUartSniffer(fake, FastOptions);

            var dongle = sniffer.OpenBySerialNumber(profile.SerialNumber);

            Assert.IsNotNull(dongle, $"Failed to open {profile.FtdiDescription}");
            Assert.IsTrue(dongle.Supported);
            Assert.IsTrue(dongle.IsConnected);
            Assert.AreEqual(profile.SerialNumber, dongle.SerialNumber);
            Assert.AreEqual(expectedFamily, dongle.DeviceFamily);
            Assert.AreEqual(expectedFreq, dongle.Frequency);
            Assert.AreEqual(expectedProto, dongle.Protocol);
            Assert.AreEqual("2.15.0.0", dongle.AppVersion);
            Assert.AreEqual("2.6.3.0", dongle.ApiVersion);
            Assert.AreEqual(Convert.ToHexString(profile.ChipId), dongle.EurID);
            Assert.AreEqual(Convert.ToHexString(profile.BaseId), dongle.BaseId);
            Assert.AreEqual(profile.RemainingBaseIdWrites, dongle.RemainingBaseIdWrites);

            // Assert: Confirm the sniffer configured standard EnOcean UART settings (57600 8N1) and purged buffers.
            // Verify proper EnOcean FTDI UART configuration (57600 8N1 using real FTD2XX constants)
            Assert.AreEqual(57600u, fake.ConfiguredBaudRate);
            Assert.AreEqual(FTDI.FT_DATA_BITS.FT_BITS_8, fake.ConfiguredDataBits);
            Assert.AreEqual(FTDI.FT_STOP_BITS.FT_STOP_BITS_1, fake.ConfiguredStopBits);
            Assert.AreEqual(FTDI.FT_PARITY.FT_PARITY_NONE, fake.ConfiguredParity);
            Assert.AreEqual(FTDI.FT_FLOW_CONTROL.FT_FLOW_NONE, fake.ConfiguredFlowControl);
            Assert.AreEqual(EnOceanConstants.DefaultLatencyMs, fake.ConfiguredLatency);
            Assert.IsTrue(fake.PurgeCount >= 1);
        }
    }

    /// <summary>
    /// Verifies that during initial handshake probing, <see cref="FtdiUartSniffer"/> ignores
    /// unsolicited incoming radio telegrams (does not confuse them with a command response)
    /// and retries when the first probe command times out.
    /// </summary>
    [TestMethod]
    public void OpenBySerialNumber_ProbingIgnoresUnsolicitedRadioTelegramsAndRetriesOnTimeout()
    {
        // Arrange: Configure the fake dongle to drop the very first command so probe retry logic is exercised.
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb300())
        {
            DropFirstNCommands = 1 // First CO_RD_VERSION times out; retry succeeds!
        };

        // Arrange: Pre-load an unrelated radio telegram into the RX buffer before probing begins.
        // Also queue an unsolicited ERP1 radio telegram before the version response arrives
        var unsolicitedRadio = Esp3Codec.CreateRadioErp1Packet(
            0xF6, new byte[] { 0x30 }, new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, 0x30);
        fake.InjectRxPacket(unsolicitedRadio);

        // Act: Open and probe the device.
        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        var dongle = sniffer.OpenBySerialNumber("FTUSB300");

        // Assert: Probing must succeed on retry and identify the USB 300.
        Assert.IsNotNull(dongle);
        Assert.IsTrue(dongle.Supported);
        Assert.AreEqual(EnOceanDeviceFamily.Usb300, dongle.DeviceFamily);
    }

    /// <summary>
    /// Verifies that opening a non-EnOcean device, an empty/whitespace serial, or encountering
    /// FTDI open/baud/line-coding failures returns <see langword="null"/> and closes the FTDI handle.
    /// </summary>
    [TestMethod]
    public void OpenBySerialNumber_NonEnOceanOrFailurePaths_ReturnNullAndCloseHandle()
    {
        // Act & Assert 1: Non-EnOcean FTDI device fails ESP3 probe, returns null, and closes the USB handle.
        // 1. Non-EnOcean FTDI device must return null and close FTDI handle
        var nonEnOcean = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.NonEnOcean());
        using (var sniffer = new FtdiUartSniffer(nonEnOcean, FastOptions))
        {
            Assert.IsNull(sniffer.OpenBySerialNumber("FTOTHER01"));
            Assert.IsFalse(nonEnOcean.IsOpen);
            Assert.IsTrue(nonEnOcean.CloseCount >= 1);
        }

        // Act & Assert 2: Empty or whitespace-only serial numbers return null immediately.
        // 2. Empty serial
        using (var sniffer = new FtdiUartSniffer(new FakeEnOceanFtdiDevice(), FastOptions))
        {
            Assert.IsNull(sniffer.OpenBySerialNumber(""));
            Assert.IsNull(sniffer.OpenBySerialNumber("   "));
        }

        // Act & Assert 3: Driver open failure returns null.
        // 3. Open status error
        var failOpen = new FakeEnOceanFtdiDevice { OpenStatus = FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND };
        using (var sniffer = new FtdiUartSniffer(failOpen, FastOptions))
        {
            Assert.IsNull(sniffer.OpenBySerialNumber("FTUSB515"));
        }

        // Act & Assert 4: Iterate over three Action<FakeEnOceanFtdiDevice> lambdas that inject UART config errors.
        // 4. UART config failures close handle cleanly
        foreach (var setupFail in new Action<FakeEnOceanFtdiDevice>[]
        {
            f => f.SetBaudRateStatus = FTDI.FT_STATUS.FT_INVALID_BAUD_RATE,
            f => f.SetDataCharacteristicsStatus = FTDI.FT_STATUS.FT_INVALID_PARAMETER,
            f => f.SetFlowControlStatus = FTDI.FT_STATUS.FT_IO_ERROR
        })
        {
            var fake = new FakeEnOceanFtdiDevice();
            setupFail(fake);
            using var sniffer = new FtdiUartSniffer(fake, FastOptions);
            Assert.IsNull(sniffer.OpenBySerialNumber(fake.Profile.SerialNumber));
            Assert.IsFalse(fake.IsOpen);
        }
    }

    /// <summary>
    /// Verifies <see cref="FtdiUartSniffer.OpenByIndex"/> and
    /// <see cref="FtdiUartSniffer.OpenEnOceanByIndex"/> for valid EnOcean devices, non-EnOcean
    /// adapters, and driver open errors.
    /// </summary>
    [TestMethod]
    public void OpenByIndex_And_OpenEnOceanByIndex_WorkAndHandleFailures()
    {
        // Act & Assert 1: Index 0 on a USB 515 populates SerialNumber and DeviceFamily.
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTIDX01"));
        using (var sniffer = new FtdiUartSniffer(fake, FastOptions))
        {
            var dongle = sniffer.OpenEnOceanByIndex(0);
            Assert.IsNotNull(dongle);
            Assert.AreEqual("FTIDX01", sniffer.SerialNumber);
            Assert.AreEqual(EnOceanDeviceFamily.Usb515, dongle.DeviceFamily);
        }

        // Act & Assert 2: Non-EnOcean device at index 0 returns null and closes handle.
        var nonEnOcean = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.NonEnOcean("FTIDX02"));
        using (var sniffer = new FtdiUartSniffer(nonEnOcean, FastOptions))
        {
            Assert.IsNull(sniffer.OpenEnOceanByIndex(0));
            Assert.IsFalse(nonEnOcean.IsOpen);
        }

        // Act & Assert 3: Driver error returns false / null cleanly.
        var failed = new FakeEnOceanFtdiDevice { OpenStatus = FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND };
        using (var sniffer = new FtdiUartSniffer(failed, FastOptions))
        {
            Assert.IsFalse(sniffer.OpenByIndex(0));
            Assert.IsNull(sniffer.OpenEnOceanByIndex(0));
        }
    }

    /// <summary>
    /// Verifies active background streaming under partial writes (3 bytes/call) and fragmented
    /// reads (4 bytes/call): multiple concurrent commands receive their matching responses while
    /// unsolicited ERP1 and ERP2 radio packets arrive simultaneously.
    /// </summary>
    [TestMethod]
    public async Task BiDirectional_ActiveStreaming_SendCommandsAndReceiveRadioSimultaneously()
    {
        // Arrange: Force fragmented USB transfers (max 3 bytes written, 4 bytes read per FTDI call).
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTBIDIR1"))
        {
            MaxBytesPerWrite = 3, // Exercise partial write loop
            MaxBytesPerRead = 4   // Exercise fragmented ESP3 RX assembly
        };

        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        var dongle = sniffer.OpenBySerialNumber("FTBIDIR1");
        Assert.IsNotNull(dongle);

        var receivedRadios = new List<Esp3Packet>();
        var rawRxCount = 0;
        var rawTxCount = 0;
        var radioEvent = new ManualResetEventSlim(false);

        // Interlocked.Increment safely increments counters across background RX/TX threads without locks.
        sniffer.OnDataReceived += _ => Interlocked.Increment(ref rawRxCount);
        sniffer.OnDataSent += _ => Interlocked.Increment(ref rawTxCount);
        sniffer.OnTelegramReceived += p =>
        {
            if (p.KnownPacketType is Esp3PacketType.RadioErp1 or Esp3PacketType.RadioErp2)
            {
                lock (receivedRadios)
                {
                    receivedRadios.Add(p);
                    if (receivedRadios.Count >= 2)
                        radioEvent.Set();
                }
            }
        };

        // Act: Start background polling (second Start() call tests idempotency).
        sniffer.Start();
        sniffer.Start(); // idempotent
        Assert.IsTrue(sniffer.IsRunning);

        // Act: Interleave 4 outbound commands with 2 incoming radio telegrams.
        // Inject two asynchronous incoming radio telegrams (ERP1 + ERP2) while sending TX commands
        var rxErp1 = Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x80, 0x40, 0x00, 0x08 }, new byte[] { 0x05, 0x11, 0x22, 0x33 }, 0x00);
        var rxErp2 = Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x05, 0x44, 0x55, 0x66, 0x01 });

        var cmdTask1 = sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdVersion);
        fake.InjectRxPacket(rxErp1);
        var cmdTask2 = sniffer.SendRadioErp1Async(0xF6, new byte[] { 0x50 }, new byte[] { 0xFF, 0xAA, 0xBB, 0x01 }, 0x30);
        fake.InjectRxPacket(rxErp2);
        var cmdTask3 = sniffer.SendRadioErp2Async(new byte[] { 0x20, 0xFF, 0xAA, 0xBB, 0x01, 0x30 });
        var cmdTask4 = sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdIdBase);

        // Task.WhenAll awaits all 4 command tasks concurrently and returns an array of their responses.
        var responses = await Task.WhenAll(cmdTask1, cmdTask2, cmdTask3, cmdTask4);

        // Assert: Each command received its expected ESP3 response payload.
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[0].ReturnCode);
        Assert.AreEqual(33, responses[0].Data.Length); // CO_RD_VERSION payload
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[1].ReturnCode); // ERP1 TX ACK
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[2].ReturnCode); // ERP2 TX ACK
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[3].ReturnCode); // CO_RD_IDBASE payload
        Assert.AreEqual(5, responses[3].Data.Length);

        // Assert: Both async radio telegrams and raw byte events were delivered.
        Assert.IsTrue(radioEvent.Wait(TimeSpan.FromSeconds(2)), "Expected both async radio telegrams to be received.");
        Assert.IsTrue(rawRxCount > 0);
        Assert.IsTrue(rawTxCount >= 4);

        // Act: Also verify fire-and-forget SendCommand/SendPacket and async SendPacketAsync.
        // Fire-and-forget SendCommand & SendPacket
        sniffer.SendCommand(EnOceanConstants.GetDutyCycleLimitCommand());
        sniffer.SendPacket(Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdStepCode));
        Assert.IsTrue(await sniffer.SendPacketAsync(Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrMode, new byte[] { 0x01 })));

        // Act & Assert: Stop() is safe to call twice and sets IsRunning to false.
        sniffer.Stop();
        sniffer.Stop(); // idempotent
        Assert.IsFalse(sniffer.IsRunning);
    }

    /// <summary>
    /// Verifies that commands can be sent and awaited immediately after opening the device,
    /// even before calling <see cref="FtdiUartSniffer.Start"/> (direct synchronous-poll mode).
    /// </summary>
    [TestMethod]
    public async Task BiDirectional_PreStartDirectMode_SendsAndAwaitsResponse()
    {
        // Arrange: Open the fake USB 300 without calling Start().
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb300("FTDIRECT"));
        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        Assert.IsNotNull(sniffer.OpenBySerialNumber("FTDIRECT"));

        // Act & Assert: Direct mode must still send commands, read responses, and send raw frames.
        // Do NOT call Start() — direct bi-directional mode should still work!
        var resp = await sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdIdBase);
        Assert.AreEqual(Esp3ReturnCode.Ok, resp.ReturnCode);
        Assert.AreEqual(5, resp.Data.Length);

        var ok = await sniffer.SendRawAsync(EnOceanConstants.GetStepCodeCommand());
        Assert.IsTrue(ok);
    }

    /// <summary>
    /// Verifies that when the dongle stops replying, <see cref="FtdiUartSniffer.SendCommonCommandAsync"/>
    /// throws <see cref="TimeoutException"/> on timeout and <see cref="TaskCanceledException"/> when
    /// cancelled via a <see cref="CancellationToken"/>.
    /// </summary>
    [TestMethod]
    public async Task BiDirectional_TimeoutAndCancellation_ThrowExpectedExceptions()
    {
        // Arrange: Start streaming and suppress all automatic firmware replies on the fake device.
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTTIMEOUT"));
        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        Assert.IsNotNull(sniffer.OpenBySerialNumber("FTTIMEOUT"));
        sniffer.Start();

        fake.SuppressResponses = true;

        // Act & Assert: Expect TimeoutException after 80 ms without a response.
        await Assert.ThrowsExceptionAsync<TimeoutException>(async () =>
            await sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdVersion, timeout: TimeSpan.FromMilliseconds(80)));

        // Act & Assert: CancellationTokenSource cancels after 50 ms, preempting the 5-second command timeout.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(async () =>
            await sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdVersion, timeout: TimeSpan.FromSeconds(5), cancellationToken: cts.Token));
    }

    /// <summary>
    /// Verifies that fatal FTDI read errors, write errors, or zero-byte writes raise
    /// <c>OnError</c>, mark the device disconnected (<c>OnDisconnected</c>), and throw
    /// <see cref="IOException"/> to callers awaiting writes.
    /// </summary>
    [TestMethod]
    public async Task FatalIoError_OnReadOrWrite_RaisesErrorAndDisconnectedAndFailsWaiters()
    {
        // Act & Assert 1: Fatal read error in the background polling loop fires OnError & OnDisconnected.
        // 1. Fatal Read error
        var fakeReadFail = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTERR1"));
        using (var sniffer = new FtdiUartSniffer(fakeReadFail, FastOptions))
        {
            Assert.IsNotNull(sniffer.OpenBySerialNumber("FTERR1"));
            var errorTcs = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
            var discTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            sniffer.OnError += ex => errorTcs.TrySetResult(ex);
            sniffer.OnDisconnected += () => discTcs.TrySetResult(true);
            sniffer.Start();

            fakeReadFail.NextGetRxStatus = FTDI.FT_STATUS.FT_IO_ERROR;

            var err = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.IsInstanceOfType(err, typeof(IOException));
            Assert.IsTrue(await discTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.IsFalse(sniffer.DeviceInfo!.IsConnected);
        }

        // Act & Assert 2: Fatal FTDI write failure causes SendRawAsync to throw IOException.
        // 2. Fatal Write error fails SendRawAsync & raises OnError
        var fakeWriteFail = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTERR2"));
        using (var sniffer = new FtdiUartSniffer(fakeWriteFail, FastOptions))
        {
            Assert.IsNotNull(sniffer.OpenBySerialNumber("FTERR2"));
            sniffer.Start();

            fakeWriteFail.NextWriteStatus = FTDI.FT_STATUS.FT_FAILED_TO_WRITE_DEVICE;
            await Assert.ThrowsExceptionAsync<IOException>(async () =>
                await sniffer.SendRawAsync(EnOceanConstants.InitCommand()));
        }

        // Act & Assert 3: Stalled USB write (0 bytes written with FT_OK) also triggers IOException.
        // 3. Zero bytes written triggers IOException
        var fakeZeroWrite = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTERR3"));
        using (var sniffer = new FtdiUartSniffer(fakeZeroWrite, FastOptions))
        {
            Assert.IsNotNull(sniffer.OpenBySerialNumber("FTERR3"));
            fakeZeroWrite.SimulateZeroBytesWritten = true;
            await Assert.ThrowsExceptionAsync<IOException>(async () =>
                await sniffer.SendRawAsync(EnOceanConstants.InitCommand()));
        }
    }

    /// <summary>
    /// Verifies defensive guard clauses for null constructor arguments, operations on an
    /// unopened sniffer, null/empty command buffers, and operations after disposal.
    /// </summary>
    [TestMethod]
    public async Task GuardClauses_ValidateClosedEmptyAndDisposedStates()
    {
        // Assert: Null FTDI device rejected.
        Assert.ThrowsException<ArgumentNullException>(() => new FtdiUartSniffer(null!));

        // Arrange & Assert: Unopened sniffer rejects Start/Send and empty/null payloads.
        var sniffer = new FtdiUartSniffer(new FakeEnOceanFtdiDevice(), FastOptions);
        Assert.ThrowsException<InvalidOperationException>(() => sniffer.Start());
        Assert.ThrowsException<ArgumentNullException>(() => sniffer.SendCommand(null!));
        Assert.ThrowsException<ArgumentException>(() => sniffer.SendCommand(Array.Empty<byte>()));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => sniffer.SendRawAsync(new byte[] { 0x55 }));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            sniffer.SendCommandAndWaitResponseAsync(Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdVersion)));

        // Act & Assert: Disposal is idempotent and blocks all subsequent operations with ObjectDisposedException.
        sniffer.Dispose();
        sniffer.Dispose(); // idempotent
        Assert.ThrowsException<ObjectDisposedException>(() => sniffer.OpenBySerialNumber("X"));
        Assert.ThrowsException<ObjectDisposedException>(() => sniffer.Start());
        Assert.ThrowsException<ObjectDisposedException>(() => sniffer.SendCommand(new byte[] { 0x55 }));
    }
}

