namespace UARTLib;

/// <summary>
/// Calculates EnOcean ESP3 CRC-8 checksums (polynomial 0x07, initial value 0x00).
/// </summary>
public static class Crc8Calculator
{
    private static readonly byte[] LookupTable = CreateLookupTable();

    private static byte[] CreateLookupTable()
    {
        var table = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            byte crc = (byte)i;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
            }
            table[i] = crc;
        }
        return table;
    }

    public static byte CalculateCrc(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return CalculateCrc((ReadOnlySpan<byte>)data);
    }

    public static byte CalculateCrc(ReadOnlySpan<byte> data)
    {
        byte crc = 0;
        for (int i = 0; i < data.Length; i++)
        {
            crc = LookupTable[crc ^ data[i]];
        }
        return crc;
    }
}

