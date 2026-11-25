using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using FTD2XX_NET;

namespace UARTLib;

/// <summary>
/// Configuration options for <see cref="FtdiUartSniffer"/>.
/// </summary>
public sealed class FtdiSnifferOptions
{
    public uint BaudRate { get; init; } = EnOceanConstants.DefaultBaudRate;
    public byte LatencyMs { get; init; } = EnOceanConstants.DefaultLatencyMs;
    public uint ReadTimeoutMs { get; init; } = EnOceanConstants.DefaultReadTimeoutMs;
    public uint WriteTimeoutMs { get; init; } = EnOceanConstants.DefaultWriteTimeoutMs;
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromMilliseconds(600);
    public TimeSpan DefaultCommandTimeout { get; init; } = TimeSpan.FromMilliseconds(1000);
    public int ProbeRetries { get; init; } = 2;
    public int PollIntervalMs { get; init; } = 1;
}

public class FtdiUartSniffer : IDisposable
{
    private sealed record TxRequest(byte[] Frame, TaskCompletionSource<bool>? Completion);

    private readonly IFtdiDevice _ftdi;
    private readonly FtdiSnifferOptions _options;
    private readonly ConcurrentQueue<TxRequest> _txQueue = new();
    private readonly SemaphoreSlim _txSignal = new(0);
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly object _lifecycleLock = new();
    private readonly object _parserLock = new();
    private readonly object _pendingResponseLock = new();
    private readonly Esp3ParserContext _parser = new();

    private CancellationTokenSource? _cts;
    private Thread? _readThread;
    private Thread? _writeThread;
    private TaskCompletionSource<Esp3Packet>? _pendingResponseTcs;
    private volatile bool _running;
    private bool _disposed;

    public string SerialNumber { get; private set; } = string.Empty;
    public EnOceanDongleDevice? DeviceInfo { get; private set; }
    public bool IsOpen => _ftdi.IsOpen;
    public bool IsRunning => _running;

    public event Action<byte[]>? OnDataReceived;
    public event Action<byte[]>? OnDataSent;
    public event Action<Esp3Packet>? OnTelegramReceived;
    public event Action<Exception>? OnError;
    public event Action? OnDisconnected;

    public FtdiUartSniffer() : this(new FtdiDeviceAdapter(), new FtdiSnifferOptions()) { }

    public FtdiUartSniffer(IFtdiDevice ftdiDevice, FtdiSnifferOptions? options = null)
    {
        _ftdi = ftdiDevice ?? throw new ArgumentNullException(nameof(ftdiDevice));
        _options = options ?? new FtdiSnifferOptions();
        _parser.PacketReceived += HandleParsedPacket;
    }

    private void HandleParsedPacket(object? sender, Esp3Packet packet)
    {
        if (packet.IsResponse)
        {
            TaskCompletionSource<Esp3Packet>? waiter;
            lock (_pendingResponseLock)
            {
                waiter = _pendingResponseTcs;
                _pendingResponseTcs = null;
            }
            waiter?.TrySetResult(packet);
        }

        OnTelegramReceived?.Invoke(packet);
    }

    /// <summary>
    /// Opens an FTDI USB device by serial number, configures EnOcean ESP3 UART settings (57600 8N1),
    /// and probes whether it is an EnOcean USB transceiver (USB 300/300U/300C/300DB/310/400J/500U/515/TCM310/TCM515/EOP350).
    /// Closes the FTDI handle and returns null if the device cannot be opened or is not an EnOcean ESP3 device.
    /// </summary>
    public EnOceanDongleDevice? OpenBySerialNumber(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        var status = _ftdi.OpenBySerialNumber(serial);
        if (status != FTDI.FT_STATUS.FT_OK)
            return null;

        SerialNumber = serial;

        if (!ConfigureEnOceanUart())
        {
            _ftdi.Close();
            return null;
        }

        var device = ProbeDongleInfo();
        if (!device.Supported)
        {
            _ftdi.Close();
            DeviceInfo = null;
            return null;
        }

        DeviceInfo = device;
        return device;
    }

    /// <summary>
    /// Opens an FTDI USB device by index and configures EnOcean ESP3 UART settings (57600 8N1).
    /// </summary>
    public bool OpenByIndex(uint index = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var status = _ftdi.OpenByIndex(index);
        if (status != FTDI.FT_STATUS.FT_OK)
            return false;

        if (_ftdi.GetSerialNumber(out string serial) == FTDI.FT_STATUS.FT_OK && !string.IsNullOrEmpty(serial))
            SerialNumber = serial;

        if (!ConfigureEnOceanUart())
        {
            _ftdi.Close();
            return false;
        }

        return true;
    }

    /// <summary>
    /// Opens an FTDI USB device by index, configures EnOcean ESP3 UART settings, and probes EnOcean device information.
    /// </summary>
    public EnOceanDongleDevice? OpenEnOceanByIndex(uint index = 0)
    {
        if (!OpenByIndex(index))
            return null;

        var device = ProbeDongleInfo();
        if (!device.Supported)
        {
            _ftdi.Close();
            DeviceInfo = null;
            return null;
        }

        DeviceInfo = device;
        return device;
    }

    private bool ConfigureEnOceanUart()
    {
        _ftdi.ResetDevice();

        if (_ftdi.SetBaudRate(_options.BaudRate) != FTDI.FT_STATUS.FT_OK)
            return false;

        if (_ftdi.SetDataCharacteristics(
                FTDI.FT_DATA_BITS.FT_BITS_8,
                FTDI.FT_STOP_BITS.FT_STOP_BITS_1,
                FTDI.FT_PARITY.FT_PARITY_NONE) != FTDI.FT_STATUS.FT_OK)
            return false;

        if (_ftdi.SetFlowControl(FTDI.FT_FLOW_CONTROL.FT_FLOW_NONE, 0x11, 0x13) != FTDI.FT_STATUS.FT_OK)
            return false;

        _ftdi.SetLatency(_options.LatencyMs);
        _ftdi.SetTimeouts(_options.ReadTimeoutMs, _options.WriteTimeoutMs);
        _ftdi.Purge(FTDI.FT_PURGE.FT_PURGE_RX | FTDI.FT_PURGE.FT_PURGE_TX);

        return true;
    }

    /// <summary>
    /// Probes the connected FTDI device using standard EnOcean ESP3 commands:
    /// 1. CO_RD_VERSION (0x03) - required, supported by all EnOcean USB devices.
    /// 2. CO_RD_FREQUENCY_INFO (0x25) - optional, supported by newer EnOcean USB devices (TCM515/USB515/USB500U/USB400J).
    /// 3. CO_RD_IDBASE (0x08) - optional, retrieves the dongle Base ID and remaining write cycles.
    /// </summary>
    public EnOceanDongleDevice ProbeDongleInfo()
    {
        var device = new EnOceanDongleDevice(SerialNumber);

        if (_ftdi.GetDescription(out string ftdiDesc) == FTDI.FT_STATUS.FT_OK && !string.IsNullOrWhiteSpace(ftdiDesc))
            device.FtdiDescription = ftdiDesc.Trim();

        FTDI.FT_DEVICE ftdiType = FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN;
        if (_ftdi.GetDeviceType(ref ftdiType) == FTDI.FT_STATUS.FT_OK && ftdiType != FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN)
            device.FtdiDeviceType = ftdiType.ToString();

        // Step 1: CO_RD_VERSION (0x03) - universal across ALL EnOcean ESP3 USB devices
        Esp3Packet? versionResp = null;
        int attempts = Math.Max(1, _options.ProbeRetries);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (attempt > 0)
                _ftdi.Purge(FTDI.FT_PURGE.FT_PURGE_RX);

            versionResp = TryDirectCommandSync(EnOceanConstants.InitCommand(), _options.ProbeTimeout);
            if (versionResp is not null &&
                versionResp.IsResponse &&
                versionResp.ReturnCode == Esp3ReturnCode.Ok &&
                versionResp.Data.Length >= 33)
            {
                break;
            }
            versionResp = null;
        }

        if (versionResp is null)
        {
            device.Supported = false;
            return device;
        }

        var vData = versionResp.Data;
        device.AppVersion = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", vData[1], vData[2], vData[3], vData[4]);
        device.ApiVersion = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", vData[5], vData[6], vData[7], vData[8]);
        device.EurID = string.Format(CultureInfo.InvariantCulture, "{0:X2}{1:X2}{2:X2}{3:X2}", vData[9], vData[10], vData[11], vData[12]);
        device.ChipVersion = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", vData[13], vData[14], vData[15], vData[16]);
        device.AppDescription = ExtractAsciiString(vData, 17, 16);

        // Step 2: CO_RD_FREQUENCY_INFO (0x25) - optional (USB 300 / TCM 310 return RET_NOT_SUPPORTED)
        var freqResp = TryDirectCommandSync(EnOceanConstants.GetVersionCommand(), _options.ProbeTimeout);
        if (freqResp is not null &&
            freqResp.IsResponse &&
            freqResp.ReturnCode == Esp3ReturnCode.Ok &&
            freqResp.Data.Length >= 3)
        {
            device.Frequency = EnOceanConstants.LookUpFrequency(freqResp.Data[1]);
            device.Protocol = EnOceanConstants.LookUpProtocol(freqResp.Data[2]);
        }

        if (string.IsNullOrEmpty(device.Protocol))
            device.Protocol = "ERP1";
        if (string.IsNullOrEmpty(device.Frequency))
            device.Frequency = "Unknown";

        // Step 3: CO_RD_IDBASE (0x08) - optional
        var idBaseResp = TryDirectCommandSync(EnOceanConstants.GetIdBaseCommand(), _options.ProbeTimeout);
        if (idBaseResp is not null &&
            idBaseResp.IsResponse &&
            idBaseResp.ReturnCode == Esp3ReturnCode.Ok &&
            idBaseResp.Data.Length >= 5)
        {
            device.BaseId = string.Format(
                CultureInfo.InvariantCulture,
                "{0:X2}{1:X2}{2:X2}{3:X2}",
                idBaseResp.Data[1], idBaseResp.Data[2], idBaseResp.Data[3], idBaseResp.Data[4]);
            if (idBaseResp.OptionalData.Length >= 1)
                device.RemainingBaseIdWrites = idBaseResp.OptionalData[0];
        }

        device.DeviceFamily = EnOceanConstants.IdentifyDeviceFamily(
            device.AppDescription,
            device.FtdiDescription,
            device.Frequency,
            device.Protocol);

        device.AppName = BuildAppName(device.AppDescription, device.Frequency, device.Protocol);
        device.SupportedCommunicationProtocols = DetermineSupportedProtocols(device.Protocol, device.DeviceFamily);
        device.AdditionalSerialDeviceInfo = string.IsNullOrEmpty(device.FtdiDescription)
            ? device.FtdiDeviceType
            : $"{device.FtdiDescription} ({device.FtdiDeviceType})".Trim();
        device.IsConnected = true;
        device.Supported = true;

        return device;
    }

    private static string ExtractAsciiString(byte[] data, int offset, int maxLength)
    {
        int available = Math.Min(maxLength, Math.Max(0, data.Length - offset));
        int length = 0;
        while (length < available && data[offset + length] != 0x00 && data[offset + length] != 0xFF)
            length++;

        return Encoding.ASCII.GetString(data, offset, length).Trim();
    }

    private static string BuildAppName(string appDescription, string frequency, string protocol)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(appDescription)) parts.Add(appDescription);
        if (!string.IsNullOrWhiteSpace(frequency) && !frequency.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            parts.Add(frequency);
        if (!string.IsNullOrWhiteSpace(protocol)) parts.Add(protocol);
        return string.Join(' ', parts);
    }

    private static string[] DetermineSupportedProtocols(string protocol, EnOceanDeviceFamily family)
    {
        if (family is EnOceanDeviceFamily.Usb515 or EnOceanDeviceFamily.Tcm515
            or EnOceanDeviceFamily.Usb500U or EnOceanDeviceFamily.Usb400J)
        {
            return new[] { "ERP1", "ERP2" };
        }

        if (!string.IsNullOrWhiteSpace(protocol))
            return new[] { protocol };

        return new[] { "ERP1" };
    }

    /// <summary>
    /// Starts full-duplex background RX and TX worker threads.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleLock)
        {
            if (_running) return;
            if (!_ftdi.IsOpen)
                throw new InvalidOperationException("FTDI device must be opened before starting communication.");

            _cts = new CancellationTokenSource();
            _running = true;

            _readThread = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = $"FtdiRead-{SerialNumber}"
            };
            _writeThread = new Thread(WriteLoop)
            {
                IsBackground = true,
                Name = $"FtdiWrite-{SerialNumber}"
            };

            _readThread.Start();
            _writeThread.Start();
        }
    }

    /// <summary>
    /// Stops full-duplex background RX and TX worker threads without closing the FTDI handle.
    /// </summary>
    public void Stop()
    {
        Thread? readThread;
        Thread? writeThread;
        CancellationTokenSource? cts;

        lock (_lifecycleLock)
        {
            if (!_running) return;
            _running = false;
            readThread = _readThread;
            writeThread = _writeThread;
            cts = _cts;
            _readThread = null;
            _writeThread = null;
            _cts = null;
        }

        try { cts?.Cancel(); } catch { }

        CancelPendingWaiters(new OperationCanceledException("FTDI communication stopped."));

        int currentThreadId = Environment.CurrentManagedThreadId;
        if (readThread is not null && readThread.ManagedThreadId != currentThreadId)
            readThread.Join(TimeSpan.FromSeconds(2));
        if (writeThread is not null && writeThread.ManagedThreadId != currentThreadId)
            writeThread.Join(TimeSpan.FromSeconds(2));

        cts?.Dispose();
    }

    /// <summary>
    /// Enqueues raw bytes for asynchronous transmission to the FTDI device.
    /// </summary>
    public void SendCommand(byte[] payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
            throw new ArgumentException("Payload cannot be empty.", nameof(payload));

        var copy = new byte[payload.Length];
        Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

        if (_txQueue.Count >= 4096)
            _txQueue.TryDequeue(out _);

        _txQueue.Enqueue(new TxRequest(copy, null));
        try { _txSignal.Release(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Enqueues an ESP3 packet for asynchronous transmission.
    /// </summary>
    public void SendPacket(Esp3Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        SendCommand(packet.ToBytes());
    }

    /// <summary>
    /// Sends raw bytes and awaits completion of the underlying FTDI write operation.
    /// </summary>
    public async Task<bool> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
            throw new ArgumentException("Payload cannot be empty.", nameof(payload));
        if (!_ftdi.IsOpen)
            throw new InvalidOperationException("FTDI device is not open.");

        var copy = new byte[payload.Length];
        Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

        if (_running)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

            _txQueue.Enqueue(new TxRequest(copy, tcs));
            _txSignal.Release();

            return await tcs.Task.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool ok = WriteAllBytes(copy, out var error);
        if (!ok)
            throw error ?? new IOException("Failed to write to FTDI device.");

        OnDataSent?.Invoke(copy);
        return true;
    }

    /// <summary>
    /// Encodes and sends an ESP3 packet, awaiting completion of the FTDI write operation.
    /// </summary>
    public Task<bool> SendPacketAsync(Esp3Packet packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return SendRawAsync(packet.ToBytes(), cancellationToken);
    }

    /// <summary>
    /// Bi-directional ESP3 transaction: sends the packet and asynchronously awaits the EnOcean RESPONSE (PacketType 0x02).
    /// Concurrent callers are serialized safely while incoming asynchronous radio telegrams continue to be delivered.
    /// </summary>
    public async Task<Esp3Packet> SendCommandAndWaitResponseAsync(
        Esp3Packet commandPacket,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(commandPacket);
        if (!_ftdi.IsOpen)
            throw new InvalidOperationException("FTDI device is not open.");

        var effectiveTimeout = timeout ?? _options.DefaultCommandTimeout;
        var frame = commandPacket.ToBytes();

        await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_running)
            {
                var responseTcs = new TaskCompletionSource<Esp3Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingResponseLock)
                {
                    _pendingResponseTcs = responseTcs;
                }

                try
                {
                    await SendRawAsync(frame, cancellationToken).ConfigureAwait(false);

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(effectiveTimeout);

                    using var reg = timeoutCts.Token.Register(() =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                            responseTcs.TrySetCanceled(cancellationToken);
                        else
                            responseTcs.TrySetException(new TimeoutException(
                                $"Timed out after {effectiveTimeout.TotalMilliseconds:F0}ms waiting for ESP3 response from device '{SerialNumber}'."));
                    });

                    return await responseTcs.Task.ConfigureAwait(false);
                }
                finally
                {
                    lock (_pendingResponseLock)
                    {
                        if (ReferenceEquals(_pendingResponseTcs, responseTcs))
                            _pendingResponseTcs = null;
                    }
                }
            }

            // Direct synchronous-style path when background loops are not running
            return await Task.Run(() => DirectCommandSync(frame, effectiveTimeout, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _commandLock.Release();
        }
    }

    public Task<Esp3Packet> SendCommonCommandAsync(
        EnOceanCommonCommand command,
        byte[]? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var packet = Esp3Codec.CreateCommonCommandPacket(command, parameters);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    public Task<Esp3Packet> SendRadioErp1Async(
        byte rorg,
        byte[] payload,
        byte[] senderId,
        byte status = 0x00,
        byte[]? optionalData = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(senderId);

        var packet = Esp3Codec.CreateRadioErp1Packet(rorg, payload, senderId, status, optionalData);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    public Task<Esp3Packet> SendRadioErp2Async(
        byte[] erp2Payload,
        byte[]? optionalData = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erp2Payload);

        var packet = Esp3Codec.CreateRadioErp2Packet(erp2Payload, optionalData);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    private Esp3Packet? TryDirectCommandSync(byte[] frame, TimeSpan timeout)
    {
        try
        {
            return DirectCommandSync(frame, timeout, CancellationToken.None);
        }
        catch
        {
            return null;
        }
    }

    private Esp3Packet DirectCommandSync(byte[] frame, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Esp3Packet? matchedResponse = null;

        void OnPacket(object? _, Esp3Packet packet)
        {
            if (packet.IsResponse && matchedResponse is null)
                matchedResponse = packet;
        }

        lock (_parserLock)
        {
            _parser.PacketReceived += OnPacket;
            try
            {
                if (!WriteAllBytes(frame, out var writeError))
                    throw writeError ?? new IOException("Failed to write ESP3 command to FTDI device.");

                OnDataSent?.Invoke(frame);

                var deadline = DateTime.UtcNow + timeout;
                var buffer = new byte[1024];

                while (matchedResponse is null)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    uint available = 0;
                    var status = _ftdi.GetRxBytesAvailable(ref available);
                    if (status != FTDI.FT_STATUS.FT_OK)
                        throw new IOException($"FTDI GetRxBytesAvailable failed with status {status}.");

                    if (available > 0)
                    {
                        uint toRead = Math.Min(available, (uint)buffer.Length);
                        uint bytesRead = 0;
                        status = _ftdi.Read(buffer, toRead, ref bytesRead);
                        if (status != FTDI.FT_STATUS.FT_OK)
                            throw new IOException($"FTDI Read failed with status {status}.");

                        if (bytesRead > 0)
                        {
                            var chunk = new byte[bytesRead];
                            Buffer.BlockCopy(buffer, 0, chunk, 0, (int)bytesRead);
                            OnDataReceived?.Invoke(chunk);
                            _parser.Feed(chunk);
                            if (matchedResponse is not null)
                                return matchedResponse;
                        }
                    }

                    if (DateTime.UtcNow >= deadline)
                        throw new TimeoutException(
                            $"Timed out after {timeout.TotalMilliseconds:F0}ms waiting for ESP3 response from device '{SerialNumber}'.");

                    Thread.Sleep(_options.PollIntervalMs);
                }

                return matchedResponse;
            }
            finally
            {
                _parser.PacketReceived -= OnPacket;
            }
        }
    }

    private bool WriteAllBytes(byte[] frame, out Exception? error)
    {
        error = null;
        int offset = 0;

        while (offset < frame.Length)
        {
            int remaining = frame.Length - offset;
            byte[] slice = offset == 0 ? frame : frame.AsSpan(offset, remaining).ToArray();
            uint written = 0;
            var status = _ftdi.Write(slice, remaining, ref written);
            if (status != FTDI.FT_STATUS.FT_OK)
            {
                error = new IOException($"FTDI Write failed with status {status}.");
                return false;
            }

            if (written == 0)
            {
                error = new IOException("FTDI Write returned 0 bytes written.");
                return false;
            }

            offset += (int)written;
        }

        return true;
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[1024];

        while (_running)
        {
            try
            {
                uint available = 0;
                var status = _ftdi.GetRxBytesAvailable(ref available);
                if (status != FTDI.FT_STATUS.FT_OK)
                {
                    HandleFatalIoError(new IOException($"FTDI GetRxBytesAvailable failed with status {status}."));
                    return;
                }

                if (available > 0)
                {
                    uint toRead = Math.Min(available, (uint)buffer.Length);
                    uint bytesRead = 0;
                    status = _ftdi.Read(buffer, toRead, ref bytesRead);
                    if (status != FTDI.FT_STATUS.FT_OK)
                    {
                        HandleFatalIoError(new IOException($"FTDI Read failed with status {status}."));
                        return;
                    }

                    if (bytesRead > 0)
                    {
                        var data = new byte[bytesRead];
                        Buffer.BlockCopy(buffer, 0, data, 0, (int)bytesRead);
                        OnDataReceived?.Invoke(data);
                        lock (_parserLock)
                        {
                            _parser.Feed(data);
                        }
                        continue; // Immediately drain any additional buffered bytes
                    }
                }

                Thread.Sleep(_options.PollIntervalMs);
            }
            catch (Exception ex) when (_running)
            {
                HandleFatalIoError(ex);
                return;
            }
        }
    }

    private void WriteLoop()
    {
        var token = _cts?.Token ?? CancellationToken.None;

        while (_running)
        {
            try
            {
                _txSignal.Wait(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            while (_running && _txQueue.TryDequeue(out var request))
            {
                if (WriteAllBytes(request.Frame, out var error))
                {
                    OnDataSent?.Invoke(request.Frame);
                    request.Completion?.TrySetResult(true);
                }
                else
                {
                    var ioEx = error ?? new IOException("FTDI write failed.");
                    request.Completion?.TrySetException(ioEx);
                    HandleFatalIoError(ioEx);
                    return;
                }
            }
        }
    }

    private void HandleFatalIoError(Exception ex)
    {
        bool shouldNotify = false;
        lock (_lifecycleLock)
        {
            if (_running)
            {
                _running = false;
                shouldNotify = true;
                try { _cts?.Cancel(); } catch { }
            }
        }

        if (DeviceInfo is not null)
            DeviceInfo.IsConnected = false;

        CancelPendingWaiters(ex);

        if (shouldNotify)
        {
            OnError?.Invoke(ex);
            // Dispatch OnDisconnected off the I/O thread so listeners calling Dispose()/RemoveDevice()
            // allow both ReadLoop and WriteLoop to exit cleanly before native handles are disposed.
            var handler = OnDisconnected;
            if (handler is not null)
                _ = Task.Run(() => { try { handler.Invoke(); } catch { } });
        }
    }

    private void CancelPendingWaiters(Exception reason)
    {
        TaskCompletionSource<Esp3Packet>? responseWaiter;
        lock (_pendingResponseLock)
        {
            responseWaiter = _pendingResponseTcs;
            _pendingResponseTcs = null;
        }
        responseWaiter?.TrySetException(reason);

        while (_txQueue.TryDequeue(out var pendingTx))
        {
            pendingTx.Completion?.TrySetException(reason);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();

        if (DeviceInfo is not null)
            DeviceInfo.IsConnected = false;

        _parser.PacketReceived -= HandleParsedPacket;
        _ftdi.Dispose();
        _txSignal.Dispose();
        _commandLock.Dispose();
    }
}

