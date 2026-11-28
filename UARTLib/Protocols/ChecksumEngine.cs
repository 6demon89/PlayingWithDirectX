using System.Collections.Concurrent;
using System.Globalization;

namespace UARTLib.Protocols;

/// <summary>
/// Parameterized checksum and CRC engine supporting CRC-8, CRC-16/Modbus, CRC-16/CCITT, XOR-8, and Sum-8.
/// </summary>
public static class ChecksumEngine
{
    private static readonly ConcurrentDictionary<(byte Poly, bool ReflectIn), byte[]> Crc8Tables = new();

    public static int GetChecksumByteLength(ChecksumDefinition? def)
    {
        if (def is null || string.IsNullOrWhiteSpace(def.Algorithm))
            return 0;

        return def.Algorithm.Trim().ToUpperInvariant() switch
        {
            "NONE" => 0,
            "CRC8" or "CRC-8" or "XOR8" or "SUM8" => 1,
            "CRC16" or "CRC16MODBUS" or "CRC-16-MODBUS" or "CRC16CCITT" or "CRC-16-CCITT" => 2,
            _ => 0
        };
    }

    public static byte[] Compute(ChecksumDefinition? def, ReadOnlySpan<byte> data)
    {
        if (def is null || string.IsNullOrWhiteSpace(def.Algorithm))
            return Array.Empty<byte>();

        string algo = def.Algorithm.Trim().ToUpperInvariant();
        return algo switch
        {
            "NONE" => Array.Empty<byte>(),
            "CRC8" or "CRC-8" => new[] { ComputeCrc8(def, data) },
            "XOR8" => new[] { ComputeXor8(def, data) },
            "SUM8" => new[] { ComputeSum8(def, data) },
            "CRC16" or "CRC16MODBUS" or "CRC-16-MODBUS" => ComputeCrc16Modbus(data),
            "CRC16CCITT" or "CRC-16-CCITT" => ComputeCrc16Ccitt(def, data),
            _ => throw new NotSupportedException($"Unsupported checksum algorithm '{def.Algorithm}'.")
        };
    }

    public static bool Verify(ChecksumDefinition? def, ReadOnlySpan<byte> data, ReadOnlySpan<byte> actualChecksum)
    {
        int expectedLen = GetChecksumByteLength(def);
        if (expectedLen == 0)
            return true;
        if (actualChecksum.Length != expectedLen)
            return false;

        byte[] expected = Compute(def, data);
        return actualChecksum.SequenceEqual(expected);
    }

    private static byte ComputeCrc8(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        byte poly = ParseByteHex(def.PolynomialHex, 0x07);
        byte init = ParseByteHex(def.InitHex, 0x00);
        byte xorOut = ParseByteHex(def.XorOutHex, 0x00);

        if (poly == 0x07 && init == 0x00 && xorOut == 0x00 && !def.ReflectIn && !def.ReflectOut)
            return Crc8Calculator.CalculateCrc(data);

        byte[] table = Crc8Tables.GetOrAdd((poly, def.ReflectIn), static key => BuildCrc8Table(key.Poly, key.ReflectIn));
        byte crc = init;
        for (int i = 0; i < data.Length; i++)
        {
            byte b = def.ReflectIn ? ReverseBits(data[i]) : data[i];
            crc = table[crc ^ b];
        }
        if (def.ReflectOut != def.ReflectIn)
            crc = ReverseBits(crc);
        return (byte)(crc ^ xorOut);
    }

    private static byte[] BuildCrc8Table(byte poly, bool reflect)
    {
        var table = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            byte crc = (byte)i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ poly) : (byte)(crc << 1);
            table[i] = crc;
        }
        _ = reflect;
        return table;
    }

    private static byte ComputeXor8(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        byte acc = ParseByteHex(def.InitHex, 0x00);
        for (int i = 0; i < data.Length; i++)
            acc ^= data[i];
        return (byte)(acc ^ ParseByteHex(def.XorOutHex, 0x00));
    }

    private static byte ComputeSum8(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        byte sum = ParseByteHex(def.InitHex, 0x00);
        for (int i = 0; i < data.Length; i++)
            sum = unchecked((byte)(sum + data[i]));
        return (byte)(sum ^ ParseByteHex(def.XorOutHex, 0x00));
    }

    private static byte[] ComputeCrc16Modbus(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x0001) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        // Modbus standard transmits CRC16 little-endian (low byte first)
        return new[] { (byte)(crc & 0xFF), (byte)(crc >> 8) };
    }

    private static byte[] ComputeCrc16Ccitt(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        ushort crc = ParseUInt16Hex(def.InitHex, 0xFFFF);
        ushort poly = ParseUInt16Hex(def.PolynomialHex, 0x1021);
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= (ushort)(data[i] << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ poly) : (ushort)(crc << 1);
        }
        crc ^= ParseUInt16Hex(def.XorOutHex, 0x0000);
        return new[] { (byte)(crc >> 8), (byte)(crc & 0xFF) };
    }

    private static byte ParseByteHex(string? hex, byte fallback)
    {
        string clean = ProtocolDefinitionLoader.CleanHex(hex);
        return byte.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte val) ? val : fallback;
    }

    private static ushort ParseUInt16Hex(string? hex, ushort fallback)
    {
        string clean = ProtocolDefinitionLoader.CleanHex(hex);
        return ushort.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort val) ? val : fallback;
    }

    private static byte ReverseBits(byte b)
    {
        byte res = 0;
        for (int i = 0; i < 8; i++)
        {
            res = (byte)((res << 1) | (b & 1));
            b >>= 1;
        }
        return res;
    }
}

