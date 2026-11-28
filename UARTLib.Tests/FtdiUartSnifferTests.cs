using FTD2XX_NET;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

[TestClass]
public class FtdiUartSnifferTests
{
    private static FtdiSnifferOptions FastOptions => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        DefaultCommandTimeout = TimeSpan.FromMilliseconds(500),
        ProbeRetries = 2,
        PollIntervalMs = 1
    };

    [TestMethod]
    public void OpenBySerialNumber_WorksAcrossAllEnOceanUsbDeviceFamilies()
    {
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

    [TestMethod]
    public void OpenBySerialNumber_ProbingIgnoresUnsolicitedRadioTelegramsAndRetriesOnTimeout()
    {
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb300())
        {
            DropFirstNCommands = 1 // First CO_RD_VERSION times out; retry succeeds!
        };

        // Also queue an unsolicited ERP1 radio telegram before the version response arrives
        var unsolicitedRadio = Esp3Codec.CreateRadioErp1Packet(
            0xF6, new byte[] { 0x30 }, new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, 0x30);
        fake.InjectRxPacket(unsolicitedRadio);

        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        var dongle = sniffer.OpenBySerialNumber("FTUSB300");

        Assert.IsNotNull(dongle);
        Assert.IsTrue(dongle.Supported);
        Assert.AreEqual(EnOceanDeviceFamily.Usb300, dongle.DeviceFamily);
    }

    [TestMethod]
    public void OpenBySerialNumber_NonEnOceanOrFailurePaths_ReturnNullAndCloseHandle()
    {
        // 1. Non-EnOcean FTDI device must return null and close FTDI handle
        var nonEnOcean = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.NonEnOcean());
        using (var sniffer = new FtdiUartSniffer(nonEnOcean, FastOptions))
        {
            Assert.IsNull(sniffer.OpenBySerialNumber("FTOTHER01"));
            Assert.IsFalse(nonEnOcean.IsOpen);
            Assert.IsTrue(nonEnOcean.CloseCount >= 1);
        }

        // 2. Empty serial
        using (var sniffer = new FtdiUartSniffer(new FakeEnOceanFtdiDevice(), FastOptions))
        {
            Assert.IsNull(sniffer.OpenBySerialNumber(""));
            Assert.IsNull(sniffer.OpenBySerialNumber("   "));
        }

        // 3. Open status error
        var failOpen = new FakeEnOceanFtdiDevice { OpenStatus = FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND };
        using (var sniffer = new FtdiUartSniffer(failOpen, FastOptions))
        {
            Assert.IsNull(sniffer.OpenBySerialNumber("FTUSB515"));
        }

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

    [TestMethod]
    public void OpenByIndex_And_OpenEnOceanByIndex_WorkAndHandleFailures()
    {
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTIDX01"));
        using (var sniffer = new FtdiUartSniffer(fake, FastOptions))
        {
            var dongle = sniffer.OpenEnOceanByIndex(0);
            Assert.IsNotNull(dongle);
            Assert.AreEqual("FTIDX01", sniffer.SerialNumber);
            Assert.AreEqual(EnOceanDeviceFamily.Usb515, dongle.DeviceFamily);
        }

        var nonEnOcean = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.NonEnOcean("FTIDX02"));
        using (var sniffer = new FtdiUartSniffer(nonEnOcean, FastOptions))
        {
            Assert.IsNull(sniffer.OpenEnOceanByIndex(0));
            Assert.IsFalse(nonEnOcean.IsOpen);
        }

        var failed = new FakeEnOceanFtdiDevice { OpenStatus = FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND };
        using (var sniffer = new FtdiUartSniffer(failed, FastOptions))
        {
            Assert.IsFalse(sniffer.OpenByIndex(0));
            Assert.IsNull(sniffer.OpenEnOceanByIndex(0));
        }
    }

    [TestMethod]
    public async Task BiDirectional_ActiveStreaming_SendCommandsAndReceiveRadioSimultaneously()
    {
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

        sniffer.Start();
        sniffer.Start(); // idempotent
        Assert.IsTrue(sniffer.IsRunning);

        // Inject two asynchronous incoming radio telegrams (ERP1 + ERP2) while sending TX commands
        var rxErp1 = Esp3Codec.CreateRadioErp1Packet(0xA5, new byte[] { 0x80, 0x40, 0x00, 0x08 }, new byte[] { 0x05, 0x11, 0x22, 0x33 }, 0x00);
        var rxErp2 = Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x05, 0x44, 0x55, 0x66, 0x01 });

        var cmdTask1 = sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdVersion);
        fake.InjectRxPacket(rxErp1);
        var cmdTask2 = sniffer.SendRadioErp1Async(0xF6, new byte[] { 0x50 }, new byte[] { 0xFF, 0xAA, 0xBB, 0x01 }, 0x30);
        fake.InjectRxPacket(rxErp2);
        var cmdTask3 = sniffer.SendRadioErp2Async(new byte[] { 0x20, 0xFF, 0xAA, 0xBB, 0x01, 0x30 });
        var cmdTask4 = sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdIdBase);

        var responses = await Task.WhenAll(cmdTask1, cmdTask2, cmdTask3, cmdTask4);

        Assert.AreEqual(Esp3ReturnCode.Ok, responses[0].ReturnCode);
        Assert.AreEqual(33, responses[0].Data.Length); // CO_RD_VERSION payload
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[1].ReturnCode); // ERP1 TX ACK
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[2].ReturnCode); // ERP2 TX ACK
        Assert.AreEqual(Esp3ReturnCode.Ok, responses[3].ReturnCode); // CO_RD_IDBASE payload
        Assert.AreEqual(5, responses[3].Data.Length);

        Assert.IsTrue(radioEvent.Wait(TimeSpan.FromSeconds(2)), "Expected both async radio telegrams to be received.");
        Assert.IsTrue(rawRxCount > 0);
        Assert.IsTrue(rawTxCount >= 4);

        // Fire-and-forget SendCommand & SendPacket
        sniffer.SendCommand(EnOceanConstants.GetDutyCycleLimitCommand());
        sniffer.SendPacket(Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdStepCode));
        Assert.IsTrue(await sniffer.SendPacketAsync(Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoWrMode, new byte[] { 0x01 })));

        sniffer.Stop();
        sniffer.Stop(); // idempotent
        Assert.IsFalse(sniffer.IsRunning);
    }

    [TestMethod]
    public async Task BiDirectional_PreStartDirectMode_SendsAndAwaitsResponse()
    {
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb300("FTDIRECT"));
        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        Assert.IsNotNull(sniffer.OpenBySerialNumber("FTDIRECT"));

        // Do NOT call Start() — direct bi-directional mode should still work!
        var resp = await sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdIdBase);
        Assert.AreEqual(Esp3ReturnCode.Ok, resp.ReturnCode);
        Assert.AreEqual(5, resp.Data.Length);

        var ok = await sniffer.SendRawAsync(EnOceanConstants.GetStepCodeCommand());
        Assert.IsTrue(ok);
    }

    [TestMethod]
    public async Task BiDirectional_TimeoutAndCancellation_ThrowExpectedExceptions()
    {
        var fake = new FakeEnOceanFtdiDevice(FakeEnOceanProfile.Usb515("FTTIMEOUT"));
        using var sniffer = new FtdiUartSniffer(fake, FastOptions);
        Assert.IsNotNull(sniffer.OpenBySerialNumber("FTTIMEOUT"));
        sniffer.Start();

        fake.SuppressResponses = true;

        await Assert.ThrowsExceptionAsync<TimeoutException>(async () =>
            await sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdVersion, timeout: TimeSpan.FromMilliseconds(80)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(async () =>
            await sniffer.SendCommonCommandAsync(EnOceanCommonCommand.CoRdVersion, timeout: TimeSpan.FromSeconds(5), cancellationToken: cts.Token));
    }

    [TestMethod]
    public async Task FatalIoError_OnReadOrWrite_RaisesErrorAndDisconnectedAndFailsWaiters()
    {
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

    [TestMethod]
    public async Task GuardClauses_ValidateClosedEmptyAndDisposedStates()
    {
        Assert.ThrowsException<ArgumentNullException>(() => new FtdiUartSniffer(null!));

        var sniffer = new FtdiUartSniffer(new FakeEnOceanFtdiDevice(), FastOptions);
        Assert.ThrowsException<InvalidOperationException>(() => sniffer.Start());
        Assert.ThrowsException<ArgumentNullException>(() => sniffer.SendCommand(null!));
        Assert.ThrowsException<ArgumentException>(() => sniffer.SendCommand(Array.Empty<byte>()));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => sniffer.SendRawAsync(new byte[] { 0x55 }));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            sniffer.SendCommandAndWaitResponseAsync(Esp3Codec.CreateCommonCommandPacket(EnOceanCommonCommand.CoRdVersion)));

        sniffer.Dispose();
        sniffer.Dispose(); // idempotent
        Assert.ThrowsException<ObjectDisposedException>(() => sniffer.OpenBySerialNumber("X"));
        Assert.ThrowsException<ObjectDisposedException>(() => sniffer.Start());
        Assert.ThrowsException<ObjectDisposedException>(() => sniffer.SendCommand(new byte[] { 0x55 }));
    }
}

