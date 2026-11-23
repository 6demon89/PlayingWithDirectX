namespace UARTLib;

public interface IEsp3State
{
    IEsp3State Handle(Esp3ParserContext context, byte input);
}

public class SyncState : IEsp3State
{
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        return input == EnOceanConstants.SyncByte ? new HeaderState() : this;
    }
}

public class HeaderState : IEsp3State
{
    private readonly byte[] _header = new byte[4];
    private int _count;

    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        _header[_count++] = input;
        if (_count < 4) return this;

        ctx.HeaderBytes[0] = _header[0];
        ctx.HeaderBytes[1] = _header[1];
        ctx.HeaderBytes[2] = _header[2];
        ctx.HeaderBytes[3] = _header[3];

        ctx.DataLength = (ushort)((_header[0] << 8) | _header[1]);
        ctx.OptionalLength = _header[2];
        ctx.PacketType = _header[3];
        return new CrcHeaderState();
    }
}

public class CrcHeaderState : IEsp3State
{
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        ctx.CRC8H = input;
        byte expectedCrc = Crc8Calculator.CalculateCrc(ctx.HeaderBytes);

        // ESP3 requires valid CRC8H and non-zero total payload (DataLength + OptionalLength > 0)
        if (expectedCrc != ctx.CRC8H || (ctx.DataLength == 0 && ctx.OptionalLength == 0))
        {
            ctx.HeaderCrcErrors++;
            // Replay header bytes + crc byte so any embedded 0x55 sync byte is not lost
            ctx.RequeueForResync(ctx.HeaderBytes, input);
            ctx.ClearCurrentFrameFields();
            return new SyncState();
        }

        if (ctx.DataLength > 0)
            return new DataState(ctx.DataLength);

        // DataLength == 0 and OptionalLength > 0
        ctx.Data = Array.Empty<byte>();
        return new OptionalState(ctx.OptionalLength);
    }
}

public class DataState : IEsp3State
{
    private readonly byte[] _data;
    private int _index;

    public DataState(int length)
    {
        _data = new byte[length];
    }

    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        _data[_index++] = input;
        if (_index < _data.Length) return this;

        ctx.Data = _data;
        if (ctx.OptionalLength > 0)
            return new OptionalState(ctx.OptionalLength);

        ctx.Optional = Array.Empty<byte>();
        return new CrcDataState();
    }
}

public class OptionalState : IEsp3State
{
    private readonly byte[] _optional;
    private int _index;

    public OptionalState(int length)
    {
        _optional = new byte[length];
    }

    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        _optional[_index++] = input;
        if (_index < _optional.Length) return this;

        ctx.Optional = _optional;
        return new CrcDataState();
    }
}

public class CrcDataState : IEsp3State
{
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        ctx.CRC8D = input;

        var combined = new byte[ctx.Data.Length + ctx.Optional.Length];
        Buffer.BlockCopy(ctx.Data, 0, combined, 0, ctx.Data.Length);
        Buffer.BlockCopy(ctx.Optional, 0, combined, ctx.Data.Length, ctx.Optional.Length);

        if (Crc8Calculator.CalculateCrc(combined) != ctx.CRC8D)
        {
            ctx.DataCrcErrors++;
            ctx.ClearCurrentFrameFields();
            return new SyncState();
        }

        ctx.EmitPacket();
        return new SyncState();
    }
}

public class Esp3ParserContext
{
    public event EventHandler<Esp3Packet>? PacketReceived;

    public IEsp3State CurrentState { get; set; } = new SyncState();
    public Queue<byte> Buffer { get; } = new();

    internal byte[] HeaderBytes { get; } = new byte[4];
    public ushort DataLength;
    public byte OptionalLength;
    public byte PacketType;
    public byte CRC8H;
    public byte CRC8D;
    public byte[] Data = Array.Empty<byte>();
    public byte[] Optional = Array.Empty<byte>();

    public int HeaderCrcErrors { get; internal set; }
    public int DataCrcErrors { get; internal set; }

    public void Feed(byte b)
    {
        Buffer.Enqueue(b);
        ProcessBuffer();
    }

    public void Feed(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Feed((ReadOnlySpan<byte>)data);
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
            Buffer.Enqueue(data[i]);
        ProcessBuffer();
    }

    private void ProcessBuffer()
    {
        while (Buffer.Count > 0)
        {
            var nextByte = Buffer.Dequeue();
            CurrentState = CurrentState.Handle(this, nextByte);
        }
    }

    internal void RequeueForResync(byte[] headerBytes, byte crcByte)
    {
        // Preserve already queued bytes AFTER the replayed header/crc bytes
        var remaining = Buffer.Count > 0 ? Buffer.ToArray() : Array.Empty<byte>();
        Buffer.Clear();

        for (int i = 0; i < headerBytes.Length; i++)
            Buffer.Enqueue(headerBytes[i]);
        Buffer.Enqueue(crcByte);

        for (int i = 0; i < remaining.Length; i++)
            Buffer.Enqueue(remaining[i]);
    }

    public void EmitPacket()
    {
        var packet = new Esp3Packet
        {
            PacketType = PacketType,
            Data = Data,
            OptionalData = Optional
        };
        PacketReceived?.Invoke(this, packet);
        ClearCurrentFrameFields();
    }

    internal void ClearCurrentFrameFields()
    {
        DataLength = 0;
        OptionalLength = 0;
        PacketType = 0;
        CRC8H = 0;
        CRC8D = 0;
        Data = Array.Empty<byte>();
        Optional = Array.Empty<byte>();
        Array.Clear(HeaderBytes);
    }

    public void Reset()
    {
        ClearCurrentFrameFields();
        Buffer.Clear();
        CurrentState = new SyncState();
    }
}

