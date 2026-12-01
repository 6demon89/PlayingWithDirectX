// EnOceanWorkbenchTests.cs: End-to-end integration and unit tests for the EnOcean Workbench,
// SQLite repositories (including read-only DB and named-pipe fallbacks), BLE/STM550B decoding,
// and MainViewModel recovery flows, using lightweight fake services in place of real hardware/IPC.
using System.IO;
using DataGathering.DataContext;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using DataGathering.WPF.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace DataGathering.Charts.Tests;

/// <summary>
/// Integration and unit test suite covering SQLite EnOcean/BLE persistence, ERP1/ERP2 history decoding,
/// <see cref="EnOceanWorkbenchViewModel"/> filtering/aliasing/pulse throttling, and <see cref="MainViewModel"/>
/// live-vs-historical recovery.
/// </summary>
[TestClass]
public class EnOceanWorkbenchTests
{
    /// <summary>Temporary SQLite file path created fresh before each test and deleted afterward.</summary>
    private string _dbPath = string.Empty;

    /// <summary>
    /// Runs before every <c>[TestMethod]</c> to assign a unique temporary SQLite database path.
    /// </summary>
    [TestInitialize]
    public void Setup()
    {
        // Guid.NewGuid():N generates a unique 32-character hex ID so test runs never collide
        _dbPath = Path.Combine(Path.GetTempPath(), $"dg_wpf_enocean_test_{Guid.NewGuid():N}.db");
    }

    /// <summary>
    /// Runs after every <c>[TestMethod]</c> to release SQLite file locks and delete temporary test files.
    /// </summary>
    [TestCleanup]
    public void Cleanup()
    {
        // ClearAllPools closes pooled SQLite connections so Windows lets us delete the .db files
        SqliteConnection.ClearAllPools();
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            string file = _dbPath + suffix;
            if (File.Exists(file))
            {
                try { File.Delete(file); } catch { }
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="SqliteEnOceanDataRepository"/> enforces unique (1-to-1) sender aliases,
    /// frees an alias when cleared, persists selections across instances, and reads stored UART chunks.
    /// </summary>
    [TestMethod]
    public async Task SqliteEnOceanRepository_EnforcesOneToOneAliasesAndPersistsSelectionsAndHistory()
    {
        // Arrange & Act: open repository, insert sender 1 with alias "Living Room", and test alias conflicts
        using (var repo = new SqliteEnOceanDataRepository(_dbPath))
        {
            var r1 = await repo.UpsertSenderConfigAsync(new EnOceanSenderConfigRecord(
                "05:12:aa:01", "Living Room", "A5-04-01", true, "Wall sensor", DateTime.UtcNow));
            Assert.IsTrue(r1.Success);

            // Different sender attempting the same alias (case-insensitive) must be rejected 1-to-1
            var dup = await repo.UpsertSenderConfigAsync(new EnOceanSenderConfigRecord(
                "0512BB02", "  living room ", "A5-04-02", true, null, DateTime.UtcNow));
            Assert.IsFalse(dup.Success);
            Assert.AreEqual("0512AA01", dup.ConflictingSenderId);

            // Clearing alias on sender 1 frees it for sender 2
            var cleared = await repo.UpsertSenderConfigAsync(new EnOceanSenderConfigRecord(
                "0512AA01", null, "A5-04-01", false, null, DateTime.UtcNow));
            Assert.IsTrue(cleared.Success);

            var r2 = await repo.UpsertSenderConfigAsync(new EnOceanSenderConfigRecord(
                "0512BB02", "Living Room", "A5-04-02", true, null, DateTime.UtcNow));
            Assert.IsTrue(r2.Success);
        }

        // Verify persistence across repository instances + stored UART chunk reading
        // Write a dummy FTDI device and one ERP1 packet into the SQLite database via EF Core DataStorage
        using (var storage = new DataStorage(_dbPath))
        {
            int d1 = await storage.AddFTDIDevice("FT_D1", "USB 300", "2.15", "868.3", "01020304");
            byte[] frame = BuildErp1Packet(0xA5, [0x00, 0x7D, 0x7D, 0x0A], "0512BB02", rssiDbm: -61).ToBytes();
            await storage.AddUartData(frame, "FT_D1", DateTime.UtcNow.AddMinutes(-5));
            Assert.IsTrue(d1 > 0);
        }

        // Assert: re-opening the repository reads back the saved sender configs and stored UART chunk
        using (var repo2 = new SqliteEnOceanDataRepository(_dbPath))
        {
            var configs = await repo2.GetAllSenderConfigsAsync();
            Assert.AreEqual(2, configs.Count);

            var c1 = configs.Single(c => c.SenderId == "0512AA01");
            Assert.IsNull(c1.Alias);
            Assert.IsFalse(c1.IsSelected);
            Assert.AreEqual("A5-04-01", c1.EepProfileId);

            var c2 = configs.Single(c => c.SenderId == "0512BB02");
            Assert.AreEqual("Living Room", c2.Alias);
            Assert.IsTrue(c2.IsSelected);

            var chunks = await repo2.GetStoredUartChunksAsync(null, null);
            Assert.AreEqual(1, chunks.Count);
            Assert.AreEqual("FT_D1", chunks[0].SerialNumber);
        }
    }

    /// <summary>
    /// Verifies that <see cref="EnOceanHistoryDecoder"/> reassembles fragmented UART chunks per dongle
    /// without mixing dongles, extracts temperature/humidity/RSSI/contact/rocker metrics, and supports re-decoding.
    /// </summary>
    [TestMethod]
    public void EnOceanHistoryDecoder_AndMetricExtractor_HandleMultiDongleStreamsAndReDecode()
    {
        // Arrange: bind three EEP profiles to three sender IDs and build raw ESP3 packets
        var registry = new EepRegistry();
        registry.BindSenderProfile("0512AA01", "A5-04-01");
        registry.BindSenderProfile("0512DD04", "D5-00-01");
        registry.BindSenderProfile("0512FF06", "F6-02-01");

        byte[] p1 = BuildErp1Packet(0xA5, [0x00, 0x7D, 0x7D, 0x0A], "0512AA01", rssiDbm: -58).ToBytes();
        byte[] p2 = BuildErp1Packet(0xD5, [0x09], "0512DD04", rssiDbm: -72).ToBytes();
        byte[] p3 = BuildErp1Packet(0xF6, [0x10], "0512FF06", status: 0x30, rssiDbm: -64).ToBytes();

        // Split p1 across two chunks on FT_D1 while interleaving FT_D2 in between ("p1[..split]" is C# range slice)
        int split = p1.Length / 2;
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var chunks = new List<StoredUartChunk>
        {
            new(1, "FT_D1", p1[..split], t0),
            new(2, "FT_D2", p2, t0.AddSeconds(1)),
            new(3, "FT_D1", p1[split..], t0.AddSeconds(2)),
            new(4, "FT_D2", p3, t0.AddSeconds(3))
        };

        // Act: decode all chunks across both dongles
        var samples = EnOceanHistoryDecoder.DecodeChunks(chunks, registry);

        // Assert: all 3 packets decoded with expected numeric and discrete metrics
        Assert.AreEqual(3, samples.Count);

        var tempHum = samples.Single(s => s.SenderId == "0512AA01");
        Assert.IsTrue(tempHum.Metrics.Any(m => m.MetricKey == "temperature" && Math.Abs(m.Value - 20.0) < 0.2));
        Assert.IsTrue(tempHum.Metrics.Any(m => m.MetricKey == "humidity" && Math.Abs(m.Value - 50.0) < 0.5));
        Assert.IsTrue(tempHum.Metrics.Any(m => m.MetricKey == "rssi" && Math.Abs(m.Value - (-58)) < 0.1));

        var contact = samples.Single(s => s.SenderId == "0512DD04");
        Assert.IsTrue(contact.Metrics.Any(m => m.MetricKey == "contact" && m.IsDiscrete && m.Value == 1.0));

        var rocker = samples.Single(s => s.SenderId == "0512FF06");
        Assert.IsTrue(rocker.Metrics.Any(m => m.MetricKey == "rocker action" && m.IsDiscrete && m.Value == 1.0));

        // Re-decode tempHum as A5-04-02 (-20..60 °C) and confirm Temperature metric updates
        var redecoded = EnOceanHistoryDecoder.ReDecodeSample(tempHum, "A5-04-02", registry);
        var updatedTemp = redecoded.Metrics.Single(m => m.MetricKey == "temperature");
        Assert.IsTrue(Math.Abs(updatedTemp.Value - 20.0) < 0.5);
        Assert.AreEqual("A5-04-02", redecoded.ProfileId);
    }

    /// <summary>
    /// End-to-end test of <see cref="EnOceanWorkbenchViewModel"/>: historical sender discovery,
    /// D3D airspace visibility guard, 1-to-1 alias validation, live packet pulse &amp; chart append,
    /// and noise filtering when a sender is deselected.
    /// </summary>
    [TestMethod]
    public async Task EnOceanWorkbenchViewModel_SupportsSubNavNoiseFilterAliasesPulseAndDynamicCharts()
    {
        // Pre-populate stored UART data + 1-to-1 alias in SQLite
        using (var storage = new DataStorage(_dbPath))
        {
            await storage.AddFTDIDevice("FT_D1", "USB 300", "2.15", "868.3", "01020304");
            byte[] f1 = BuildErp1Packet(0xA5, [0x00, 0x7D, 0x7D, 0x0A], "0512AA01", rssiDbm: -55).ToBytes();
            byte[] f2 = BuildErp1Packet(0xA5, [0x00, 0x64, 0x96, 0x0A], "0512BB02", rssiDbm: -67).ToBytes();
            await storage.AddUartData(f1, "FT_D1", DateTime.UtcNow.AddMinutes(-3));
            await storage.AddUartData(f2, "FT_D1", DateTime.UtcNow.AddMinutes(-2));
        }

        using var repo = new SqliteEnOceanDataRepository(_dbPath);
        await repo.UpsertSenderConfigAsync(new EnOceanSenderConfigRecord(
            "0512AA01", "Office Temp", "A5-04-01", true, null, DateTime.UtcNow));

        // Inject fake client, immediate dispatcher, and manual timer so the test runs deterministically
        var fakeClient = new FakeCoreServiceClient();
        var dispatcher = new ImmediateDispatcherService();
        var manualTimer = new ManualTimerService();

        using var vm = new EnOceanWorkbenchViewModel(
            fakeClient,
            dispatcher,
            manualTimer,
            repository: repo);

        await vm.InitializeAsync();

        // Both senders discovered from stored history
        Assert.AreEqual(2, vm.Senders.Count);
        var s1 = vm.Senders.Single(s => s.SenderId == "0512AA01");
        var s2 = vm.Senders.Single(s => s.SenderId == "0512BB02");
        Assert.AreEqual("Office Temp", s1.Alias);

        // Charts built dynamically from stored history for selected senders
        Assert.IsTrue(vm.Charts.AvailableMetrics.Any(m => m.MetricKey == "temperature"));
        Assert.AreEqual(2, vm.Charts.ActiveSeries.Count);

        // Airspace guard: D3DChartHost is only active when both workspace=EnOcean and subTab=Charts
        Assert.IsFalse(vm.Charts.ShowNativeChartHost);
        vm.IsWorkspaceActive = true;
        Assert.IsFalse(vm.Charts.ShowNativeChartHost);
        vm.SelectSubSectionCommand.Execute("1"); // Charts
        Assert.IsTrue(vm.Charts.IsChartsSectionSelected);
        Assert.IsTrue(vm.Charts.ShowNativeChartHost);

        // 1-to-1 alias conflict validation blocks assigning "Office Temp" to s2
        vm.SelectedConfigSender = s2;
        vm.EditAliasText = "office temp";
        Assert.IsTrue(vm.HasAliasValidationError);
        Assert.IsFalse(vm.CanSaveAlias);

        // Assigning unique alias to s2 updates Charts series label
        vm.EditAliasText = "Hallway Temp";
        Assert.IsFalse(vm.HasAliasValidationError);
        await vm.SaveSelectedSenderAliasCommand.ExecuteAsync(null);
        Assert.AreEqual("Hallway Temp", s2.Alias);
        Assert.IsTrue(vm.Charts.ActiveSeries.Any(series => series.Key == "Hallway Temp"));

        // Live packet arrival increments ActivityPulseVersion, updates Live Feed, and appends to ChartSeries
        int beforePulse = s1.ActivityPulseVersion;
        int beforeSeriesCount = vm.Charts.ActiveSeries.Single(series => series.Key == "Office Temp").Count;
        fakeClient.EmitPacket(new Esp3PacketDto
        {
            SerialNumber = "FT_D1",
            Direction = "RX",
            Protocol = "ERP1",
            PacketType = (byte)Esp3PacketType.RadioErp1,
            RorgName = "FourBs",
            RorgHex = "0xA5",
            ProfileId = "A5-04-01",
            ProfileTitle = "Temp & Humidity Sensor",
            SenderHex = "0512AA01",
            RssiDbm = -53,
            Summary = "Temp: 21.5 °C, Humidity: 48.0 %",
            DecodedFields =
            [
                new EepFieldDto { Name = "Temperature", Value = "21.5", Unit = "°C", NumericValue = 21.5 },
                new EepFieldDto { Name = "Humidity", Value = "48.0", Unit = "% r.h.", NumericValue = 48.0 }
            ],
            TimestampUtc = DateTime.UtcNow
        });

        // Also send a packet from s2 so noise filter can be verified
        fakeClient.EmitPacket(new Esp3PacketDto
        {
            SerialNumber = "FT_D1",
            Direction = "RX",
            Protocol = "ERP1",
            PacketType = (byte)Esp3PacketType.RadioErp1,
            RorgName = "FourBs",
            RorgHex = "0xA5",
            ProfileId = "A5-04-01",
            SenderHex = "0512BB02",
            RssiDbm = -68,
            Summary = "Temp: 19.0 °C",
            DecodedFields = [new EepFieldDto { Name = "Temperature", Value = "19.0", Unit = "°C", NumericValue = 19.0 }],
            TimestampUtc = DateTime.UtcNow.AddSeconds(1)
        });

        // Manually trigger one UI flush tick to process the queued live packets
        await manualTimer.TriggerAsync();

        Assert.IsTrue(s1.ActivityPulseVersion > beforePulse);
        Assert.AreEqual(beforeSeriesCount + 1, vm.Charts.ActiveSeries.Single(series => series.Key == "Office Temp").Count);
        Assert.AreEqual(2, vm.DisplayedTelegrams.Count);

        // Noise filtering: deselect s2 -> Live Feed and Charts exclude s2
        s2.IsSelected = false;
        Assert.AreEqual(1, vm.DisplayedTelegrams.Count);
        Assert.AreEqual("0512AA01", vm.DisplayedTelegrams[0].SenderNormalizedId);
        Assert.AreEqual(1, vm.Charts.ActiveSeries.Count);
        Assert.AreEqual("Office Temp", vm.Charts.ActiveSeries[0].Key);
    }

    /// <summary>
    /// Ensures <see cref="EnOceanHistoryDecoder"/> skips ESP3 Responses, Events, non-ERP1/ERP2 radio types,
    /// and broadcast/placeholder sender IDs (<c>FFFFFFFF</c>), keeping only real ERP1 and ERP2 telegrams.
    /// </summary>
    [TestMethod]
    public void EnOceanHistoryDecoder_IgnoresNonRadioPacketsAndPlaceholderSenderIds()
    {
        // Arrange: mix Responses, Events, SubTel, 802.15.4, placeholder FFFFFFFF, real ERP1, and real ERP2
        var reg = new EepRegistry();
        DateTime t0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

        byte[] versionData = new byte[33];
        versionData[0] = 0x00;
        versionData[9] = 0x01;
        versionData[10] = 0x23;

        var chunks = new List<StoredUartChunk>
        {
            new(1, "FT_D1", new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = versionData }.ToBytes(), t0),
            new(2, "FT_D1", new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = [0x00, 0xFF, 0x80, 0x00, 0x00], OptionalData = [0x0A] }.ToBytes(), t0.AddMilliseconds(20)),
            new(3, "FT_D1", new Esp3Packet { PacketType = (byte)Esp3PacketType.Event, Data = [(byte)Esp3EventCode.CoReady, 0x00] }.ToBytes(), t0.AddMilliseconds(40)),
            new(4, "FT_D1", new Esp3Packet { PacketType = (byte)Esp3PacketType.RadioSubTel, Data = [0xF6, 0x30, 0x09, 0x08, 0x07, 0x06, 0x30] }.ToBytes(), t0.AddMilliseconds(60)),
            new(5, "FT_D1", new Esp3Packet { PacketType = (byte)Esp3PacketType.Radio802154, Data = [0x41, 0x88, 0x07, 0xCA, 0xFE, 0x01, 0x02] }.ToBytes(), t0.AddMilliseconds(80)),
            new(6, "FT_D1", BuildErp1Packet(0xF6, [0x10], "FFFFFFFF").ToBytes(), t0.AddMilliseconds(100)),
            new(7, "FT_D1", BuildErp1Packet(0xF6, [0x10], "0512AA01").ToBytes(), t0.AddMilliseconds(120)),
            new(8, "FT_D1", Erp2Telegram.BuildEsp3Packet(Erp2TelegramType.Rps, [0x05, 0x12, 0xCC, 0x03], [0x30]).ToBytes(), t0.AddMilliseconds(140))
        };

        // Act
        IReadOnlyList<EnOceanTelemetrySample> samples = EnOceanHistoryDecoder.DecodeChunks(chunks, reg);

        // Assert: only chunks 7 (ERP1) and 8 (ERP2) survive filtering
        Assert.AreEqual(2, samples.Count);
        Assert.AreEqual("0512AA01", samples[0].SenderId);
        Assert.AreEqual("0512CC03", samples[1].SenderId);
    }

    /// <summary>
    /// Verifies that Response packets, outgoing TX packets, and <c>FFFFFFFF</c> placeholders still appear in the
    /// live telegram log without registering phantom senders, and that sender activity pulses throttle within 950 ms.
    /// </summary>
    [TestMethod]
    public async Task EnOceanWorkbench_IgnoresTxAndResponsePacketsForSenderDiscovery_AndThrottlesRapidPulses()
    {
        // Arrange
        var dispatcher = new ImmediateDispatcherService();
        var manualTimer = new ManualTimerService();
        var fakeClient = new FakeCoreServiceClient();
        using var repo = new SqliteEnOceanDataRepository(_dbPath);

        using var vm = new EnOceanWorkbenchViewModel(fakeClient, dispatcher, manualTimer, null, null, repo);
        await vm.InitializeAsync();

        DateTime t0 = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        // Response packet carrying dongle EurID must NOT register a sender
        fakeClient.EmitPacket(new Esp3PacketDto
        {
            SerialNumber = "FT_D1",
            Direction = "RX",
            PacketType = (byte)Esp3PacketType.Response,
            PacketTypeName = "Response",
            SenderHex = "01020304",
            Summary = "CO_RD_VERSION",
            TimestampUtc = t0
        });

        // TX radio packet from local dongle BaseID must NOT register a sender
        fakeClient.EmitSentPacket(new Esp3PacketDto
        {
            SerialNumber = "FT_D1",
            Direction = "TX",
            PacketType = (byte)Esp3PacketType.RadioErp1,
            PacketTypeName = "RadioErp1",
            RorgName = "Rps",
            RorgHex = "0xF6",
            SenderHex = "FF800001",
            Summary = "TX Rocker",
            TimestampUtc = t0.AddMilliseconds(50)
        });

        // Placeholder FFFFFFFF RX radio must NOT register a sender
        fakeClient.EmitPacket(new Esp3PacketDto
        {
            SerialNumber = "FT_D1",
            Direction = "RX",
            PacketType = (byte)Esp3PacketType.RadioErp1,
            PacketTypeName = "RadioErp1",
            SenderHex = "FFFFFFFF",
            TimestampUtc = t0.AddMilliseconds(100)
        });

        // Real RX radio telegram from physical sensor
        fakeClient.EmitPacket(new Esp3PacketDto
        {
            SerialNumber = "FT_D1",
            Direction = "RX",
            PacketType = (byte)Esp3PacketType.RadioErp1,
            PacketTypeName = "RadioErp1",
            RorgName = "Rps",
            RorgHex = "0xF6",
            SenderHex = "0512AA01",
            RssiDbm = -58,
            Summary = "Pressed (AI)",
            TimestampUtc = t0.AddMilliseconds(150)
        });

        // Act: flush pending packets to ViewModel
        await manualTimer.TriggerAsync();

        // Assert: only 1 physical sender registered, while all 4 rows show in DisplayedTelegrams
        Assert.AreEqual(1, vm.Senders.Count);
        Assert.AreEqual("0512AA01", vm.Senders[0].SenderId);
        Assert.AreEqual(4, vm.DisplayedTelegrams.Count);

        EnOceanSenderViewModel sender = vm.Senders[0];
        DateTime pulseStartUtc = DateTime.UtcNow.AddSeconds(2);
        sender.TriggerActivityPulse(pulseStartUtc);
        int afterFirst = sender.ActivityPulseVersion;

        // Rapid burst within 950ms must be throttled
        sender.TriggerActivityPulse(pulseStartUtc.AddMilliseconds(400));
        sender.TriggerActivityPulse(pulseStartUtc.AddMilliseconds(900));
        Assert.AreEqual(afterFirst, sender.ActivityPulseVersion);

        // Pulse after >= 950ms triggers again
        sender.TriggerActivityPulse(pulseStartUtc.AddMilliseconds(960));
        Assert.AreEqual(afterFirst + 1, sender.ActivityPulseVersion);
    }

    /// <summary>
    /// Simulates a 120-packet burst from one sensor across 4 timer flushes, plus a real WPF
    /// virtualized <see cref="System.Windows.Controls.DataGrid"/> on an STA thread with deferred
    /// auto-scroll, verifying no <c>Generator_Inconsistent</c> layout exceptions occur.
    /// </summary>
    [TestMethod]
    public async Task EnOceanWorkbench_HighFrequencySingleSenderBurst_UpdatesFeedAndChartsCleanly()
    {
        // Arrange
        var dispatcher = new ImmediateDispatcherService();
        var manualTimer = new ManualTimerService();
        var fakeClient = new FakeCoreServiceClient();
        using var repo = new SqliteEnOceanDataRepository(_dbPath);

        using var vm = new EnOceanWorkbenchViewModel(fakeClient, dispatcher, manualTimer, null, null, repo);
        await vm.InitializeAsync();

        DateTime baseUtc = DateTime.UtcNow.AddMinutes(-1);

        // Emit 120 rapid RX packets from a single sender across 4 flush batches (30 per batch)
        for (int batch = 0; batch < 4; batch++)
        {
            for (int i = 0; i < 30; i++)
            {
                int idx = batch * 30 + i;
                double temp = 20.0 + (idx % 10) * 0.1;
                fakeClient.EmitPacket(new Esp3PacketDto
                {
                    SerialNumber = "FT_D1",
                    Direction = "RX",
                    Protocol = "ERP1",
                    PacketType = (byte)Esp3PacketType.RadioErp1,
                    PacketTypeName = "RadioErp1",
                    RorgName = "FourBs",
                    RorgHex = "0xA5",
                    ProfileId = "A5-04-01",
                    ProfileTitle = "Temp & Humidity Sensor",
                    SenderHex = "0512AA01",
                    RssiDbm = -55,
                    Summary = $"Temp: {temp:F1} °C",
                    RawFrameHex = $"55000A0701EBA5{idx:X8}0512AA0100",
                    DecodedFields =
                    [
                        new EepFieldDto { Name = "Temperature", Value = temp.ToString("F1", System.Globalization.CultureInfo.InvariantCulture), Unit = "°C", NumericValue = temp }
                    ],
                    TimestampUtc = baseUtc.AddMilliseconds(idx * 20)
                });
            }

            await manualTimer.TriggerAsync();
        }

        // Assert: all 120 telegrams and 120 chart points recorded under 1 sender
        Assert.AreEqual(120, vm.DisplayedTelegrams.Count);
        Assert.AreEqual(1, vm.Senders.Count);
        Assert.AreEqual(1, vm.Charts.ActiveSeries.Count);
        Assert.AreEqual(120, vm.Charts.ActiveSeries[0].Count);
        Assert.AreEqual(1, vm.Charts.ActiveLegendItems.Count);
        Assert.AreEqual("120 pts", vm.Charts.ActiveLegendItems[0].PointCountDisplay);

        // Verify on an STA thread with a virtualized DataGrid + deferred Background auto-scroll
        // that rapid BoundedLogCollection.AppendBatch Reset notifications never throw Generator_Inconsistent.
        // WPF UI controls require a Single-Threaded Apartment (STA) thread
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var grid = new System.Windows.Controls.DataGrid
                {
                    EnableRowVirtualization = true,
                    AutoGenerateColumns = false,
                    CanUserAddRows = false,
                    CanUserDeleteRows = false,
                    Width = 600,
                    Height = 300
                };
                System.Windows.Controls.VirtualizingPanel.SetIsVirtualizing(grid, true);
                System.Windows.Controls.VirtualizingPanel.SetVirtualizationMode(grid, System.Windows.Controls.VirtualizationMode.Recycling);
                grid.Columns.Add(new System.Windows.Controls.DataGridTextColumn
                {
                    Header = "Sender",
                    Binding = new System.Windows.Data.Binding(nameof(EnOceanTelegramRow.SenderHex))
                });

                // Coalesce CollectionChanged auto-scroll calls onto Background priority
                bool scrollPending = false;
                vm.DisplayedTelegrams.CollectionChanged += (_, _) =>
                {
                    if (scrollPending)
                        return;
                    scrollPending = true;
                    disp.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                    {
                        scrollPending = false;
                        int itemsCount = grid.Items.Count;
                        if (itemsCount > 0 && itemsCount == vm.DisplayedTelegrams.Count)
                            grid.ScrollIntoView(grid.Items[itemsCount - 1]);
                    }));
                };

                // Bind and measure/arrange the DataGrid so WPF creates its virtualized ItemContainerGenerator
                grid.ItemsSource = vm.DisplayedTelegrams;
                grid.Measure(new System.Windows.Size(600, 300));
                grid.Arrange(new System.Windows.Rect(0, 0, 600, 300));
                grid.UpdateLayout();

                for (int batch = 0; batch < 5; batch++)
                {
                    var rows = new List<EnOceanTelegramRow>(10);
                    for (int k = 0; k < 10; k++)
                    {
                        rows.Add(new EnOceanTelegramRow
                        {
                            SenderHex = "0512AA01",
                            SenderNormalizedId = "0512AA01",
                            Direction = "RX",
                            PacketType = (byte)Esp3PacketType.RadioErp1,
                            Summary = $"Burst {batch}-{k}"
                        });
                    }
                    vm.DisplayedTelegrams.AppendBatch(rows);
                    // Pump Background dispatcher queue so deferred ScrollIntoView executes
                    disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                }

                Assert.AreEqual(170, grid.Items.Count);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(staException, staException?.ToString());
    }

    /// <summary>
    /// Verifies that <see cref="DataStorage"/>, <see cref="SqliteBleDataRepository"/>, and
    /// <see cref="SqliteEnOceanDataRepository"/> work cleanly when the main telemetry SQLite file is ReadOnly
    /// (by reading with <c>Mode=ReadOnly</c> / immutable and writing user configs to a separate writable DB).
    /// </summary>
    [TestMethod]
    public async Task SqliteRepositories_WorkCleanlyWhenTelemetryDbIsReadOnly()
    {
        string telemetryDbPath = Path.Combine(Path.GetTempPath(), $"dg_ro_telemetry_{Guid.NewGuid():N}.db");
        string configDbPath = Path.Combine(Path.GetTempPath(), $"dg_rw_config_{Guid.NewGuid():N}.db");
        string freshRoDbPath = Path.Combine(Path.GetTempPath(), $"dg_ro_fresh_{Guid.NewGuid():N}.db");

        try
        {
            // Arrange: seed telemetry + legacy EnOcean config via EF Core DataStorage
            using (var storage = new DataStorage(telemetryDbPath))
            {
                await storage.AddFTDIDevice("FT_D1", "EnOcean USB 300", "1.0", "868", "01020304");
                byte[] frame = BuildErp1Packet(0xF6, [0x10], "0512AA01").ToBytes();
                await storage.AddUartData(frame, "FT_D1", DateTime.UtcNow.AddMinutes(-2));

                await storage.EnOceanSenderConfigs.AddAsync(new EnOceanSenderConfig
                {
                    SenderId = "0512AA01",
                    Alias = "Legacy Kitchen",
                    EepProfileId = "F6-02-01",
                    IsSelected = true,
                    CreatedAtUtc = DateTime.UtcNow.AddDays(-1),
                    UpdatedAtUtc = DateTime.UtcNow.AddDays(-1)
                });
                await storage.BLEDataSet.AddAsync(new BleAdvertisement
                {
                    RecievedAt = DateTime.Now.AddMinutes(-1),
                    DeviceAddress = "AA:BB:CC:DD:EE:FF",
                    Rssi = -55,
                    ManufacturerDataHex = "0102"
                });
                await storage.SaveChangesAsync();
            }

            // Create a separate unseen SQLite DB to verify DataStorage.EnsureDatabaseInitialized tolerates ReadOnly
            await using (var conn = new SqliteConnection($"Data Source={freshRoDbPath};Pooling=False"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE BLEDataSet (Id INTEGER PRIMARY KEY AUTOINCREMENT, RecievedAt TEXT NOT NULL, DeviceAddress TEXT NOT NULL, Rssi INTEGER NOT NULL, ManufacturerDataHex TEXT NULL, AdvertisementData BLOB NULL);
                    CREATE TABLE FTDIDevices (Id INTEGER PRIMARY KEY AUTOINCREMENT, SerialNumber TEXT NOT NULL, AppName TEXT NOT NULL, AppVersion TEXT NOT NULL, Frequency TEXT NOT NULL, EurID TEXT NOT NULL);
                    CREATE TABLE UartDatas (Id INTEGER PRIMARY KEY AUTOINCREMENT, RawData BLOB NOT NULL, RecievedAt TEXT NOT NULL, FTDIDeviceId INTEGER NOT NULL);
                    INSERT INTO BLEDataSet (RecievedAt, DeviceAddress, Rssi) VALUES ('2026-06-01T10:00:00', '11:22:33:44:55:66', -60);
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // Mark both telemetry databases read-only at the Windows filesystem level
            SqliteConnection.ClearAllPools();
            File.SetAttributes(telemetryDbPath, FileAttributes.ReadOnly);
            File.SetAttributes(freshRoDbPath, FileAttributes.ReadOnly);

            // 1. DataStorage constructor against an unseen read-only DB must not throw SQLite Error 8
            using (var roStorage = new DataStorage(freshRoDbPath))
            {
                Assert.AreEqual(freshRoDbPath, roStorage.Path);
            }

            // 2. SqliteBleDataRepository reads from read-only telemetry DB cleanly
            using (var bleRepo = new SqliteBleDataRepository(telemetryDbPath))
            {
                int maxId = await bleRepo.GetMaxAdvertisementIdAsync();
                Assert.IsTrue(maxId >= 1);
            }

            // 3. SqliteEnOceanDataRepository migrates legacy configs, reads read-only UartDatas, and writes aliases/selections to configDbPath
            using (var enOceanRepo = new SqliteEnOceanDataRepository(telemetryDbPath, configDbPath))
            {
                IReadOnlyList<EnOceanSenderConfigRecord> configs = await enOceanRepo.GetAllSenderConfigsAsync();
                Assert.AreEqual(1, configs.Count);
                Assert.AreEqual("0512AA01", configs[0].SenderId);
                Assert.AreEqual("Legacy Kitchen", configs[0].Alias);

                SenderAliasSaveResult saveResult = await enOceanRepo.UpsertSenderConfigAsync(
                    new EnOceanSenderConfigRecord("0512BB02", "Hallway", "A5-04-01", true, null, DateTime.UtcNow));
                Assert.IsTrue(saveResult.Success, saveResult.ErrorMessage);

                await enOceanRepo.UpdateSenderSelectionAsync("0512BB02", false);

                IReadOnlyList<EnOceanSenderConfigRecord> updated = await enOceanRepo.GetAllSenderConfigsAsync();
                Assert.AreEqual(2, updated.Count);
                EnOceanSenderConfigRecord hallway = updated.Single(c => c.SenderId == "0512BB02");
                Assert.AreEqual("Hallway", hallway.Alias);
                Assert.IsFalse(hallway.IsSelected);

                IReadOnlyList<StoredUartChunk> chunks = await enOceanRepo.GetStoredUartChunksAsync(null, null);
                Assert.AreEqual(1, chunks.Count);
            }
        }
        finally
        {
            // Restore Normal file attributes so cleanup can delete the read-only temp files
            SqliteConnection.ClearAllPools();
            foreach (string path in new[] { telemetryDbPath, configDbPath, freshRoDbPath })
            {
                foreach (string suffix in new[] { "", "-wal", "-shm" })
                {
                    string f = path + suffix;
                    if (File.Exists(f))
                    {
                        try
                        {
                            File.SetAttributes(f, FileAttributes.Normal);
                            File.Delete(f);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Verifies that when SQLite cannot open the database file (Error 14 CANTOPEN),
    /// <see cref="SqliteBleDataRepository"/> transparently paginates stored BLE rows over the
    /// CoreService named pipe, preserving out-of-order IDs and ManufacturerDataHex fallback payloads.
    /// </summary>
    [TestMethod]
    public async Task SqliteBleRepository_FallsBackToCoreServicePipe_WhenSqliteCannotOpen()
    {
        // Point SqliteBleDataRepository at a directory path so Microsoft.Data.Sqlite throws Error 14 (CANTOPEN).
        string invalidDbPath = Path.GetTempPath();
        DateTime now = DateTime.Now;
        DateTime t0 = now.AddMinutes(-10);
        DateTime t1 = now.AddMinutes(-5);
        DateTime t2 = now.AddMinutes(-1);

        // Intentionally out-of-order IDs vs timestamps (e.g., Android-synced historical rows appended later)
        // plus duplicate timestamps to exercise timestamp+Id cursor pagination across multiple pages.
        var all = new[]
        {
            new BleAdvertisementDto
            {
                Id = 30,
                ReceivedAt = t0,
                DeviceAddress = "AA:BB:CC:DD:EE:01",
                Rssi = -54,
                AdvertisementDataHex = "01020304"
            },
            new BleAdvertisementDto
            {
                Id = 25,
                ReceivedAt = t1,
                DeviceAddress = "AA:BB:CC:DD:EE:02",
                Rssi = -63,
                ManufacturerDataHex = "AABBCC"
            },
            new BleAdvertisementDto
            {
                Id = 26,
                ReceivedAt = t1,
                DeviceAddress = "AA:BB:CC:DD:EE:03",
                Rssi = -61,
                AdvertisementDataHex = "05060708"
            },
            new BleAdvertisementDto
            {
                Id = 10,
                ReceivedAt = t2,
                DeviceAddress = "AA:BB:CC:DD:EE:04",
                Rssi = -50,
                AdvertisementDataHex = "11223344"
            }
        };

        // Track how many paged pipe calls the repository issues using StoredBleHandler lambda
        int pipeCallCount = 0;
        var fakeClient = new FakeCoreServiceClient
        {
            StoredBleHandler = query =>
            {
                pipeCallCount++;
                IEnumerable<BleAdvertisementDto> q = all;
                if (query.FromLocal.HasValue)
                    q = q.Where(a => a.ReceivedAt >= query.FromLocal.Value);
                if (query.ToLocal.HasValue)
                    q = q.Where(a => a.ReceivedAt < query.ToLocal.Value);
                if (query.AfterIdExclusive.HasValue)
                    q = q.Where(a => a.Id > query.AfterIdExclusive.Value);

                List<BleAdvertisementDto> page = q
                    .OrderBy(a => a.ReceivedAt)
                    .ThenBy(a => a.Id)
                    .Take(query.Limit)
                    .ToList();
                return Task.FromResult<IReadOnlyList<BleAdvertisementDto>>(page);
            }
        };

        using var repo = new SqliteBleDataRepository(invalidDbPath, fakeClient, pipePageSize: 2);

        // Act & Assert: watermark check avoids full pipe transfer, then GetAdvertisementsAsync pages through all 4 rows
        int maxId = await repo.GetMaxAdvertisementIdAsync();
        Assert.AreEqual(SqliteBleDataRepository.UnboundedPipeWatermark, maxId);
        Assert.AreEqual(0, pipeCallCount, "GetMaxAdvertisementIdAsync should not download the full dataset over pipe");

        IReadOnlyList<BleAdvertisementProjection> rows = await repo.GetAdvertisementsAsync(null, null, null, maxId);
        Assert.IsTrue(pipeCallCount > 1, "Pagination should issue multiple small pipe pages");
        Assert.AreEqual(4, rows.Count);
        Assert.AreEqual(30, rows[0].Id);
        CollectionAssert.AreEqual(new byte[] { 0x01, 0x02, 0x03, 0x04 }, rows[0].AdvertisementData);
        Assert.AreEqual(25, rows[1].Id);
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0xBB, 0xCC }, rows[1].AdvertisementData);
        Assert.AreEqual(26, rows[2].Id);
        Assert.AreEqual(10, rows[3].Id);
        CollectionAssert.AreEqual(new byte[] { 0x11, 0x22, 0x33, 0x44 }, rows[3].AdvertisementData);
    }

    /// <summary>
    /// Verifies that <see cref="SqliteBleDataRepository"/> can read directly from a read-only SQLite file
    /// even when no CoreService pipe client is available (<c>coreServiceClient: null</c>).
    /// </summary>
    [TestMethod]
    public async Task SqliteBleRepository_ReadsDirectFromReadOnlyDatabaseFile()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"ble_ro_{Guid.NewGuid():N}.db");
        DateTime now = DateTime.Now;
        try
        {
            // Arrange: seed 1 BLE row then mark the file ReadOnly
            using (var storage = new DataStorage(tempDb))
            {
                await storage.BLEDataSet.AddAsync(new BleAdvertisement
                {
                    RecievedAt = now,
                    DeviceAddress = "E5:00:15:00:26:78",
                    Rssi = -58,
                    AdvertisementData = Convert.FromHexString("01000000409808AABBCCDD"),
                    ManufacturerDataHex = "01000000409808AABBCCDD"
                });
                await storage.SaveChangesAsync();
            }

            File.SetAttributes(tempDb, File.GetAttributes(tempDb) | FileAttributes.ReadOnly);

            // Act & Assert
            using var repo = new SqliteBleDataRepository(tempDb, coreServiceClient: null);
            int maxId = await repo.GetMaxAdvertisementIdAsync();
            Assert.AreEqual(1, maxId);

            IReadOnlyList<BleAdvertisementProjection> rows = await repo.GetAdvertisementsAsync(null, null, null, maxId);
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("E5:00:15:00:26:78", rows[0].DeviceAddress);
            Assert.AreEqual(-58, rows[0].Rssi);
        }
        finally
        {
            if (File.Exists(tempDb))
            {
                try
                {
                    File.SetAttributes(tempDb, FileAttributes.Normal);
                    File.Delete(tempDb);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>
    /// Verifies that when a read-only WAL database fails over the CoreService pipe with SQLite Error 8,
    /// <see cref="SqliteBleDataRepository"/> falls back to SQLite's <c>Immutable=1</c> read mode.
    /// </summary>
    [TestMethod]
    public async Task SqliteBleRepository_FallsBackToImmutableRead_WhenPipeFailsOnReadOnlyWalDb()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"ble_wal_ro_{Guid.NewGuid():N}.db");
        DateTime now = DateTime.Now;
        try
        {
            // Arrange: seed a BLE advertisement row then lock the database file as ReadOnly
            using (var storage = new DataStorage(tempDb))
            {
                await storage.BLEDataSet.AddAsync(new BleAdvertisement
                {
                    RecievedAt = now.AddMinutes(-5),
                    DeviceAddress = "E5:00:15:00:26:78",
                    Rssi = -52,
                    AdvertisementData = Convert.FromHexString("01000000409808AABBCCDD"),
                    ManufacturerDataHex = "01000000409808AABBCCDD"
                });
                await storage.SaveChangesAsync();
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.SetAttributes(tempDb, File.GetAttributes(tempDb) | FileAttributes.ReadOnly);

            // Simulate a CoreService pipe returning SQLite Error 8
            var fakeClient = new FakeCoreServiceClient
            {
                IsConnectedState = true,
                StoredBleHandler = _ => Task.FromException<IReadOnlyList<BleAdvertisementDto>>(
                    new InvalidOperationException("SQLite Error 8: 'attempt to write a readonly database'."))
            };

            // Act & Assert: repository recovers via immutable read and returns the stored row
            using var repo = new SqliteBleDataRepository(tempDb, fakeClient);
            int maxId = await repo.GetMaxAdvertisementIdAsync();
            IReadOnlyList<BleAdvertisementProjection> rows = await repo.GetAdvertisementsAsync(null, null, null, maxId);

            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("E5:00:15:00:26:78", rows[0].DeviceAddress);
            Assert.AreEqual(-52, rows[0].Rssi);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (string path in new[] { tempDb, tempDb + "-wal", tempDb + "-shm" })
            {
                if (!File.Exists(path))
                    continue;
                try
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="MainViewModel"/> connects the CoreService pipe immediately on initialization
    /// without blocking on failed SQLite history, and catches up historical BLE rows once connected.
    /// </summary>
    [TestMethod]
    public async Task MainViewModel_RecoversBleViaCoreServicePipeOnConnect_AndConnectsPipeWithoutWaitingForHistory()
    {
        string invalidDbPath = Path.GetTempPath();
        DateTime now = DateTime.Now;

        // Fake client starts disconnected, then connects when ConnectAsync is called (without waiting for SQLite history!)
        // TaskCompletionSource acts as a one-shot async signal awaited by the test
        var connectTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeClient = new FakeCoreServiceClient
        {
            IsConnectedState = false,
            OnConnectAsync = () =>
            {
                connectTcs.TrySetResult();
                return Task.CompletedTask;
            },
            StoredBleHandler = _ => Task.FromResult<IReadOnlyList<BleAdvertisementDto>>(new[]
            {
                new BleAdvertisementDto
                {
                    Id = 42,
                    ReceivedAt = now,
                    DeviceAddress = "AA:BB:CC:DD:EE:99",
                    Rssi = -51,
                    AdvertisementDataHex = "01000000409808AABBCCDD"
                }
            })
        };

        var bleRepo = new SqliteBleDataRepository(invalidDbPath, fakeClient);
        var dispatcher = new ImmediateDispatcherService();
        var timer = new ManualTimerService();

        using var mainVm = new MainViewModel(
            bleRepo,
            new Stm550bTelegramDecoder(),
            dispatcher,
            timer,
            new DataGathering.Charts.Axes.TimeAxis(),
            new TemperaturAxis(),
            new HumidityAxis(),
            coreServiceClient: fakeClient);

        // First load happens while fakeClient is still disconnected -> triggers SQLite error & sets initial Sync error
        await mainVm.InitializeCommand.ExecuteAsync(null);
        await connectTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Give EnOcean.ServiceConnected -> CatchUpFromStorageAsync a moment to finish on background thread
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (mainVm.TelegramInspector.TotalCount == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        // Assert: pipe connected, all 3 decoded fields from STM550B populated, and sync error cleared
        Assert.IsTrue(fakeClient.IsConnected);
        Assert.AreEqual(3, mainVm.TelegramInspector.TotalCount);
        Assert.AreEqual(1, mainVm.Sensors.Count);
        Assert.IsFalse(mainVm.SyncIndicatorText.StartsWith("Sync error", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Ensures that if initial historical storage loading fails, incoming live BLE advertisements
    /// still decode and render on screen with a <c>"Live only"</c> status indicator.
    /// </summary>
    [TestMethod]
    public async Task MainViewModel_LiveBlePacketsStillRenderWhenStorageLoadFails()
    {
        // Arrange: invalid DB path + disconnected pipe causes initial load to fail
        string invalidDbPath = Path.GetTempPath();
        var fakeClient = new FakeCoreServiceClient { IsConnectedState = false };

        var bleRepo = new SqliteBleDataRepository(invalidDbPath, fakeClient);
        var dispatcher = new ImmediateDispatcherService();
        var timer = new ManualTimerService();

        using var mainVm = new MainViewModel(
            bleRepo,
            new Stm550bTelegramDecoder(),
            dispatcher,
            timer,
            new DataGathering.Charts.Axes.TimeAxis(),
            new TemperaturAxis(),
            new HumidityAxis(),
            coreServiceClient: fakeClient);

        // Initial load fails on Today -> _loadedRangeStart remains null and SyncIndicatorText surfaces exact error
        await mainVm.LoadDataAsync(DataRange.Today);
        Assert.IsTrue(mainVm.SyncIndicatorText.StartsWith("Sync error:", StringComparison.Ordinal));

        // Live runtime BLE batch arrives while Today range wasn't loaded yet -> must STILL render instead of dropping
        fakeClient.EmitBleBatch(new[]
        {
            new BleAdvertisementDto
            {
                Id = 101,
                ReceivedAt = DateTime.Now,
                DeviceAddress = "E5:00:10:00:26:79",
                Rssi = -53,
                AdvertisementDataHex = "01000000409808AABBCCDD"
            }
        });

        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (mainVm.Chart.ChartItemsTemperature.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        // Assert: live sensor, temperature chart point, and 3 telegram rows all appear under "Live only" mode
        Assert.AreEqual(1, mainVm.Sensors.Count);
        Assert.AreEqual(1, mainVm.Chart.ChartItemsTemperature.Count);
        Assert.AreEqual(3, mainVm.TelegramInspector.TotalCount);
        Assert.IsTrue(mainVm.SyncIndicatorText.StartsWith("Live only", StringComparison.Ordinal));
    }

    /// <summary>
    /// Verifies that receiving a live BLE packet before storage connects does not prevent historical
    /// rows from loading afterward—even on <see cref="DataRange.All"/>—and deduplicates overlapping IDs.
    /// </summary>
    [TestMethod]
    public async Task MainViewModel_LoadsHistoricalBleAfterLivePacketArrivedFirst_EvenOnAllRange()
    {
        // Arrange: two stored rows (Id=50 from 2 days ago, Id=200 from now)
        string invalidDbPath = Path.GetTempPath();
        DateTime now = DateTime.Now;
        var storedRows = new[]
        {
            new BleAdvertisementDto
            {
                Id = 50,
                ReceivedAt = now.AddDays(-2),
                DeviceAddress = "E5:00:15:00:04:79",
                Rssi = -60,
                AdvertisementDataHex = "01000000409808AABBCCDD"
            },
            new BleAdvertisementDto
            {
                Id = 200,
                ReceivedAt = now,
                DeviceAddress = "E5:00:15:00:26:78",
                Rssi = -51,
                AdvertisementDataHex = "0200000040A40111223344"
            }
        };

        var fakeClient = new FakeCoreServiceClient
        {
            IsConnectedState = false,
            StoredBleHandler = _ => Task.FromResult<IReadOnlyList<BleAdvertisementDto>>(storedRows)
        };

        var bleRepo = new SqliteBleDataRepository(invalidDbPath, fakeClient);
        var dispatcher = new ImmediateDispatcherService();
        var timer = new ManualTimerService();

        using var mainVm = new MainViewModel(
            bleRepo,
            new Stm550bTelegramDecoder(),
            dispatcher,
            timer,
            new DataGathering.Charts.Axes.TimeAxis(),
            new TemperaturAxis(),
            new HumidityAxis(),
            coreServiceClient: fakeClient);

        // Initial load fails on DataRange.All while CoreService is disconnected
        await mainVm.LoadDataAsync(DataRange.All);
        Assert.IsTrue(mainVm.SyncIndicatorText.StartsWith("Sync error:", StringComparison.Ordinal));

        // Live runtime BLE packet arrives FIRST -> _lastSeenId becomes 200 and _seenBleIds is non-empty,
        // yet SyncIndicatorText must still disclose "Live only" because history has not loaded.
        fakeClient.EmitBleBatch(new[] { storedRows[1] });
        DateTime liveDeadline = DateTime.UtcNow.AddSeconds(5);
        while (mainVm.Chart.ChartItemsTemperature.Count == 0 && DateTime.UtcNow < liveDeadline)
            await Task.Delay(25);

        Assert.AreEqual(1, mainVm.Sensors.Count);
        Assert.IsTrue(mainVm.SyncIndicatorText.StartsWith("Live only", StringComparison.Ordinal));

        // Now CoreService connects -> CatchUpFromStorageAsync must still load historical rows even on All range
        await mainVm.EnOcean.ConnectAndRefreshAsync();

        DateTime historyDeadline = DateTime.UtcNow.AddSeconds(5);
        while (mainVm.Sensors.Count < 2 && DateTime.UtcNow < historyDeadline)
            await Task.Delay(25);

        // Assert: both sensors loaded, Id=200 was NOT duplicated, and sync status is healthy
        Assert.AreEqual(2, mainVm.Sensors.Count);
        Assert.AreEqual(2, mainVm.Chart.ChartItemsTemperature.Count, "Historical load + live packet (Id=200) must not duplicate");
        Assert.AreEqual(6, mainVm.TelegramInspector.TotalCount);
        Assert.IsFalse(mainVm.SyncIndicatorText.StartsWith("Live only", StringComparison.Ordinal));
        Assert.IsFalse(mainVm.SyncIndicatorText.StartsWith("Sync error", StringComparison.Ordinal));
    }

    /// <summary>
    /// Fuzz/edge-case test confirming <see cref="Stm550bTelegramDecoder"/> never throws on truncated
    /// sensor descriptors, all-zero commissioning frames, or empty sizeCode-3 descriptors.
    /// </summary>
    [TestMethod]
    public void Stm550bDecoder_DoesNotThrowOnShortDescriptorBytesOrNonStm550bPackets()
    {
        // Arrange: 3 malformed/non-standard payloads + 1 valid STM550B advertisement
        var decoder = new Stm550bTelegramDecoder();
        DateTime now = DateTime.Now;

        byte[] commissionZeros = new byte[22];
        byte[] shortDescriptors =
        [
            0x01, 0x02, 0x03, 0x04, // Sequence counter
            0x00, 0x11,             // desc=0x00 (TEMPERATURE with 1-byte sizeCode)
            0x01, 0x22,             // desc=0x01 (VOLTAGE with 1-byte sizeCode)
            0x04, 0x33,             // desc=0x04 (ILLUMINATION_CELL with 1-byte sizeCode)
            0x05, 0x44,             // desc=0x05 (ILLUMINATION_SENSOR with 1-byte sizeCode)
            0x0A, 0x55,             // desc=0x0A (ACCELERATION with 1-byte sizeCode)
            0x4A, 0x66, 0x77,       // desc=0x4A (ACCELERATION with 2-byte sizeCode)
            0xAA, 0xBB, 0xCC, 0xDD  // Security signature
        ];
        byte[] sizeCode3Empty =
        [
            0x05, 0x00, 0x00, 0x00, // Sequence counter
            0xC0,                   // desc=0xC0 (type 0, sizeCode 3 -> 0 remaining bytes before MIC)
            0xAA, 0xBB, 0xCC, 0xDD  // Security signature
        ];
        byte[] validStm550b = Convert.FromHexString("01000000409808AABBCCDD");

        // Act
        DecodedSensorBatch batch = decoder.Decode(new[]
        {
            new BleAdvertisementProjection(1, now.AddSeconds(-3), "E5:00:10:00:0A:79", -60, shortDescriptors),
            new BleAdvertisementProjection(2, now.AddSeconds(-2), "E5:00:10:00:0A:79", -61, commissionZeros),
            new BleAdvertisementProjection(3, now.AddSeconds(-1), "E5:00:10:00:0A:79", -62, sizeCode3Empty),
            new BleAdvertisementProjection(4, now, "E5:00:15:00:26:78", -52, validStm550b)
        });

        // Assert: valid packet produces 1 temperature point and truncated packet records diagnostic text
        Assert.AreEqual(1, batch.Temperatures.Count);
        Assert.AreEqual(2, batch.Sensors.Count);
        Assert.IsTrue(batch.Telegrams.Any(t => t.Property == "TEMPERATURE" && t.Value.Contains("Invalid data length", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Helper that builds a valid EnOcean ESP3 Radio ERP1 packet with RORG, payload, 4-byte sender ID,
    /// status byte, and 7-byte optional telemetry block containing RSSI.
    /// </summary>
    /// <param name="rorg">EnOcean Radio Organization byte (e.g., <c>0xA5</c> for 4BS, <c>0xF6</c> for RPS).</param>
    /// <param name="payload">Sensor data bytes.</param>
    /// <param name="senderHex">8-character hex sender ID (e.g., <c>"0512AA01"</c>).</param>
    /// <param name="status">Telegram status byte (default <c>0x00</c>).</param>
    /// <param name="rssiDbm">Signal strength in dBm (stored negated in ESP3 optional data).</param>
    /// <returns>A constructed <see cref="Esp3Packet"/> ready to convert via <c>ToBytes()</c>.</returns>
    private static Esp3Packet BuildErp1Packet(byte rorg, byte[] payload, string senderHex, byte status = 0x00, int rssiDbm = -60)
    {
        byte[] sender = Convert.FromHexString(senderHex);
        // Layout: [RORG (1)] + [payload (N)] + [SenderID (4)] + [Status (1)]
        byte[] data = new byte[1 + payload.Length + 4 + 1];
        data[0] = rorg;
        Buffer.BlockCopy(payload, 0, data, 1, payload.Length);
        Buffer.BlockCopy(sender, 0, data, 1 + payload.Length, 4);
        data[^1] = status;

        // OptionalData: [SubTelNum=1, DestId=FFFFFFFF, dBm=-rssi, SecurityLevel=0]
        byte[] optional = [0x01, 0xFF, 0xFF, 0xFF, 0xFF, (byte)Math.Clamp(-rssiDbm, 0, 255), 0x00];
        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp1,
            Data = data,
            OptionalData = optional
        };
    }

    /// <summary>
    /// Test fake implementing <see cref="IDispatcherService"/> by running actions synchronously
    /// on the calling thread instead of posting to a WPF UI Dispatcher.
    /// </summary>
    private sealed class ImmediateDispatcherService : IDispatcherService
    {
        /// <summary>Executes <paramref name="action"/> immediately and returns a completed task.</summary>
        /// <param name="action">Delegate to run.</param>
        /// <param name="cancellationToken">Unused cancellation token.</param>
        public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
        {
            action();
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Test fake implementing <see cref="IPeriodicTimerService"/> so unit tests can fire timer ticks
    /// deterministically on demand via <see cref="TriggerAsync"/> instead of waiting on wall-clock time.
    /// </summary>
    private sealed class ManualTimerService : IPeriodicTimerService
    {
        /// <summary>Stored callback registered by the ViewModel under test.</summary>
        private Func<CancellationToken, Task>? _callback;

        /// <summary>Saves the callback without starting any real background timer.</summary>
        public void Start(TimeSpan interval, Func<CancellationToken, Task> callback) => _callback = callback;
        /// <summary>Clears the stored callback.</summary>
        public void Stop() => _callback = null;
        /// <summary>Clears the stored callback on disposal.</summary>
        public void Dispose() => _callback = null;

        /// <summary>Manually invokes one timer tick so tests can assert state right after a flush.</summary>
        public Task TriggerAsync() => _callback is null ? Task.CompletedTask : _callback(CancellationToken.None);
    }

    /// <summary>
    /// In-memory fake implementation of <see cref="ICoreServiceClient"/> replacing the named-pipe IPC
    /// client so tests can simulate packet arrival, BLE batches, pipe queries, and connect/disconnect events.
    /// </summary>
    private sealed class FakeCoreServiceClient : ICoreServiceClient
    {
        /// <summary>Backing state controlling what <see cref="IsConnected"/> reports.</summary>
        public bool IsConnectedState { get; set; } = true;
        /// <summary>Gets whether the fake client currently reports as connected.</summary>
        public bool IsConnected => IsConnectedState;
        /// <summary>Optional hook invoked when <see cref="ConnectAsync"/> is called.</summary>
        public Func<Task>? OnConnectAsync { get; set; }
        /// <summary>Optional handler supplying fake stored BLE rows for <see cref="GetStoredBleDataAsync"/>.</summary>
        public Func<StoredBleQueryDto, Task<IReadOnlyList<BleAdvertisementDto>>>? StoredBleHandler { get; set; }

        /// <summary>Raised when <see cref="EmitPacket"/> simulates an incoming RX ESP3 packet.</summary>
        public event Action<Esp3PacketDto>? Esp3PacketReceived;
        /// <summary>Raised when <see cref="EmitSentPacket"/> simulates an outgoing TX ESP3 packet.</summary>
        public event Action<Esp3PacketDto>? Esp3PacketSent;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<RawUartDataDto>? RawDataReceived;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<DongleInfoDto>? DeviceConnected;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<string>? DeviceDisconnected;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<DongleInfoDto>? DeviceStatusChanged;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<string, string>? DeviceError;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<AndroidSyncStatusDto>? AndroidSyncUpdated;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action<ProtocolProfileInfoDto>? ProtocolChanged;
        /// <summary>Raised when <see cref="EmitBleBatch"/> simulates a live BLE advertisement batch.</summary>
        public event Action<IReadOnlyList<BleAdvertisementDto>>? BleAdvertisementsReceived;
        /// <summary>Unused event required by <see cref="ICoreServiceClient"/>.</summary>
        public event Action? Disconnected;

        /// <summary>Simulates receiving an ESP3 packet from CoreService.</summary>
        public void EmitPacket(Esp3PacketDto dto) => Esp3PacketReceived?.Invoke(dto);
        /// <summary>Simulates CoreService reporting a transmitted (TX) ESP3 packet.</summary>
        public void EmitSentPacket(Esp3PacketDto dto) => Esp3PacketSent?.Invoke(dto);
        /// <summary>Simulates receiving a live batch of BLE advertisements.</summary>
        public void EmitBleBatch(IReadOnlyList<BleAdvertisementDto> batch) => BleAdvertisementsReceived?.Invoke(batch);

        /// <summary>Simulates connecting to CoreService and runs <see cref="OnConnectAsync"/> if configured.</summary>
        public async Task ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            IsConnectedState = true;
            if (OnConnectAsync is not null)
                await OnConnectAsync().ConfigureAwait(false);
        }
        /// <summary>Always returns <c>true</c> for ping checks.</summary>
        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        /// <summary>Returns an empty default <see cref="CoreServiceStatusDto"/>.</summary>
        public Task<CoreServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CoreServiceStatusDto());
        /// <summary>Returns an empty list of devices.</summary>
        public Task<IReadOnlyList<DongleInfoDto>> GetDevicesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DongleInfoDto>>(Array.Empty<DongleInfoDto>());
        /// <summary>Returns an empty list of scanned devices.</summary>
        public Task<IReadOnlyList<DongleInfoDto>> ScanDevicesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DongleInfoDto>>(Array.Empty<DongleInfoDto>());
        /// <summary>Returns a stub <see cref="DongleInfoDto"/> for the requested serial number.</summary>
        public Task<DongleInfoDto> ConnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default) => Task.FromResult(new DongleInfoDto { SerialNumber = serialNumber });
        /// <summary>No-op stub returning a completed task.</summary>
        public Task DisconnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>No-op stub returning a completed task.</summary>
        public Task StartDeviceAsync(string serialNumber, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>No-op stub returning a completed task.</summary>
        public Task StopDeviceAsync(string serialNumber, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>No-op stub returning a completed task.</summary>
        public Task SubscribeAsync(string[]? serialNumbers = null, bool includeRawBytes = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>No-op stub returning a completed task.</summary>
        public Task UnsubscribeAsync(string[]? serialNumbers = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>No-op stub returning <c>null</c>.</summary>
        public Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default) => Task.FromResult<Esp3PacketDto?>(null);
        /// <summary>No-op stub returning <c>null</c>.</summary>
        public Task<Esp3PacketDto?> SendCommonCommandAsync(CommonCommandRequestDto request, CancellationToken cancellationToken = default) => Task.FromResult<Esp3PacketDto?>(null);
        /// <summary>No-op stub returning <c>null</c>.</summary>
        public Task<Esp3PacketDto?> SendRadioErp1Async(RadioErp1RequestDto request, CancellationToken cancellationToken = default) => Task.FromResult<Esp3PacketDto?>(null);
        /// <summary>No-op stub returning <c>null</c>.</summary>
        public Task<Esp3PacketDto?> SendRadioErp2Async(RadioErp2RequestDto request, CancellationToken cancellationToken = default) => Task.FromResult<Esp3PacketDto?>(null);
        /// <summary>No-op stub returning <c>null</c>.</summary>
        public Task<Esp3PacketDto?> SendProtocolCommandAsync(ProtocolCommandRequestDto request, CancellationToken cancellationToken = default) => Task.FromResult<Esp3PacketDto?>(null);
        /// <summary>Returns an empty <see cref="ProtocolProfileInfoDto"/>.</summary>
        public Task<ProtocolProfileInfoDto> GetActiveProtocolAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProtocolProfileInfoDto());
        /// <summary>Returns an empty list of protocol profiles.</summary>
        public Task<IReadOnlyList<ProtocolProfileInfoDto>> ListProtocolsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ProtocolProfileInfoDto>>(Array.Empty<ProtocolProfileInfoDto>());
        /// <summary>Returns an empty <see cref="ProtocolProfileInfoDto"/>.</summary>
        public Task<ProtocolProfileInfoDto> LoadProtocolAsync(LoadProtocolRequestDto request, CancellationToken cancellationToken = default) => Task.FromResult(new ProtocolProfileInfoDto());
        /// <summary>Returns an empty list of stored UART records.</summary>
        public Task<IReadOnlyList<StoredUartRecordDto>> GetStoredUartDataAsync(StoredUartQueryDto? query = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<StoredUartRecordDto>>(Array.Empty<StoredUartRecordDto>());
        /// <summary>Delegates to <see cref="StoredBleHandler"/> if set, or returns an empty array.</summary>
        public Task<IReadOnlyList<BleAdvertisementDto>> GetStoredBleDataAsync(StoredBleQueryDto? query = null, CancellationToken cancellationToken = default) =>
            StoredBleHandler is not null
                ? StoredBleHandler(query ?? new StoredBleQueryDto())
                : Task.FromResult<IReadOnlyList<BleAdvertisementDto>>(Array.Empty<BleAdvertisementDto>());
        /// <summary>Returns a default <see cref="AndroidSyncStatusDto"/>.</summary>
        public Task<AndroidSyncStatusDto> GetSyncStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AndroidSyncStatusDto());
        /// <summary>No-op disposal for the in-memory fake client.</summary>
        public void Dispose() { }
    }
}

