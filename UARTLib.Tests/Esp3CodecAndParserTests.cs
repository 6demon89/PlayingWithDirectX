// ============================================================================
// File: Esp3CodecAndParserTests.cs
// Purpose: Unit tests for the ESP3 frame encoder (Esp3Codec), the stateful
//          byte-stream parser (Esp3ParserContext), and the Esp3Packet /
//          A50703Telegram / D21441SensorStatus data models.
// ============================================================================

using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// MSTest suite testing ESP3 frame construction, byte-by-byte streaming parsing,
/// CRC error recovery, and typed telegram model parsing.
/// </summary>
[TestClass]
public class Esp3CodecAndParserTests
{
    /// <summary>
    /// Verifies that <see cref="Esp3ParserContext"/> correctly parses ESP3 Response packets
    /// that have zero optional bytes (<c>OptionalLength == 0</c>), ensuring the state machine
    /// transitions directly from Data to DataCRC without consuming the CRC8D byte as optional data.
    /// </summary>
    [TestMethod]
    public void Parser_ParsesResponseWithZeroOptionalLength()
    {
        // Arrange: Create a stateful ESP3 parser and record every completed packet into a list.
        // Regression test: previously OptionalLength == 0 consumed CRC8D and dropped EVERY ESP3 RESPONSE packet!
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        // `(_, p)` is a lambda where `_` discards the sender parameter and `p` is the parsed Esp3Packet.
        parser.PacketReceived += (_, p) => packets.Add(p);

        // Act: Build a minimal 1-byte OK response frame (0 optional bytes) and feed it into the parser.
        var frame = Esp3Codec.BuildFrame(Esp3PacketType.Response, new byte[] { (byte)Esp3ReturnCode.Ok });
        parser.Feed(frame);

        // Assert: Exactly one Response packet with return code Ok and empty OptionalData must be emitted.
        Assert.AreEqual(1, packets.Count);
        Assert.AreEqual(Esp3PacketType.Response, packets[0].KnownPacketType);
        Assert.IsTrue(packets[0].IsResponse);
        Assert.AreEqual(Esp3ReturnCode.Ok, packets[0].ReturnCode);
        CollectionAssert.AreEqual(new byte[] { 0x00 }, packets[0].Data);
        Assert.AreEqual(0, packets[0].OptionalData.Length);
    }

    /// <summary>
    /// Verifies that <see cref="Esp3ParserContext"/> handles packets with zero main data bytes
    /// (<c>DataLength == 0</c>) and a non-empty optional data section.
    /// </summary>
    [TestMethod]
    public void Parser_ParsesPacketWithZeroDataLengthAndNonZeroOptional()
    {
        // Arrange: Set up parser and output packet list.
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        // Act: Build an Event frame using ReadOnlySpan<byte>.Empty for main Data and 3 bytes of OptionalData.
        var frame = Esp3Codec.BuildFrame(Esp3PacketType.Event, ReadOnlySpan<byte>.Empty, new byte[] { 0x01, 0x02, 0x03 });
        parser.Feed(frame);

        // Assert: Verify Data is empty and the 3 optional bytes survived intact.
        Assert.AreEqual(1, packets.Count);
        Assert.AreEqual(0, packets[0].Data.Length);
        CollectionAssert.AreEqual(new byte[] { 0x01, 0x02, 0x03 }, packets[0].OptionalData);
    }

    /// <summary>
    /// Verifies that the parser works identically when bytes arrive one at a time (simulating
    /// slow UART serial reads) and when two back-to-back packets (ERP1 followed by ERP2) are concatenated.
    /// </summary>
    [TestMethod]
    public void Parser_ParsesByteByByteAndBackToBackPackets()
    {
        // Arrange: Concatenate one ERP1 radio packet and one ERP2 radio packet into a single stream.
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        var p1 = Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x30 }, new byte[] { 0x01, 0x02, 0x03, 0x04 }, 0x30);
        var p2 = Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x01, 0x02, 0x03, 0x04, 0x10 });
        // LINQ `.Concat(...).ToArray()` joins the two serialized byte arrays back-to-back.
        var combined = p1.ToBytes().Concat(p2.ToBytes()).ToArray();

        // Act: Feed each byte individually to exercise state persistence across single-byte calls.
        foreach (var b in combined)
            parser.Feed(b);

        // Assert: Both packets must be recovered in order with their expected fields.
        Assert.AreEqual(2, packets.Count);
        Assert.AreEqual(Esp3PacketType.RadioErp1, packets[0].KnownPacketType);
        CollectionAssert.AreEqual(new byte[] { 0x01, 0x02, 0x03, 0x04 }, packets[0].Sender);
        Assert.AreEqual((byte)0x30, packets[0].Status);

        Assert.AreEqual(Esp3PacketType.RadioErp2, packets[1].KnownPacketType);
        CollectionAssert.AreEqual(new byte[] { 0x20, 0x01, 0x02, 0x03, 0x04, 0x10 }, packets[1].Data);
    }

    /// <summary>
    /// Verifies that if random noise contains a false <c>0x55</c> sync byte and the real
    /// <c>0x55</c> header starts inside those misread header bytes, the parser detects the bad
    /// header CRC and re-synchronizes onto the real frame without losing it.
    /// </summary>
    [TestMethod]
    public void Parser_ResynchronizesAfterFalseSyncByteInsideNoise()
    {
        // Arrange: Prefix a valid InitCommand frame with garbage containing a deceptive 0x55 byte.
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        var validFrame = EnOceanConstants.InitCommand();
        // False 0x55 followed by 1 garbage byte, then the real 0x55 frame starts INSIDE what HeaderState read!
        var stream = new byte[] { 0xAA, 0x55, 0x99 }.Concat(validFrame).ToArray();

        // Act: Feed the noisy stream.
        parser.Feed(stream);

        // Assert: Parser must log at least one header CRC error, recover, and emit the valid InitCommand packet.
        Assert.AreEqual(1, packets.Count);
        Assert.IsTrue(parser.HeaderCrcErrors >= 1);
        Assert.AreEqual((byte)Esp3PacketType.CommonCommand, packets[0].PacketType);
        CollectionAssert.AreEqual(new byte[] { (byte)EnOceanCommonCommand.CoRdVersion }, packets[0].Data);
    }

    /// <summary>
    /// Verifies that the parser increments error counters and drops frames with invalid Data CRC
    /// or zero Data+Optional length, continues parsing subsequent valid packets, and clears
    /// partial buffers on <see cref="Esp3ParserContext.Reset"/>.
    /// </summary>
    [TestMethod]
    public void Parser_RejectsInvalidHeaderCrc_InvalidDataCrc_AndZeroLengthFrame()
    {
        // Arrange: Initialize parser and packet collector.
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        // Act & Assert 1: Flip all bits of the last byte (`^1` is index-from-end; `^= 0xFF` is bitwise XOR) to corrupt CRC8D.
        // 1. Corrupt CRC8D
        var badDataCrc = EnOceanConstants.InitCommand();
        badDataCrc[^1] ^= 0xFF;
        parser.Feed(badDataCrc);
        Assert.AreEqual(0, packets.Count);
        Assert.AreEqual(1, parser.DataCrcErrors);

        // Act & Assert 2: Frame with DataLength=0 and OptionalLength=0 is invalid in ESP3 even with a matching CRC8H.
        // 2. Zero DataLength & Zero OptionalLength with valid CRC8H (00 00 00 02 -> CRC8H)
        var zeroHeader = new byte[] { 0x00, 0x00, 0x00, 0x02 };
        var zeroFrame = new byte[] { 0x55, 0x00, 0x00, 0x00, 0x02, Crc8Calculator.CalculateCrc(zeroHeader), 0x00 };
        parser.Feed(zeroFrame);
        Assert.AreEqual(0, packets.Count);
        Assert.AreEqual(1, parser.HeaderCrcErrors);

        // Act & Assert 3: Feeding a valid frame right after corrupted frames must still succeed.
        // 3. Valid packet immediately after errors still parses cleanly
        parser.Feed(EnOceanConstants.GetVersionCommand());
        Assert.AreEqual(1, packets.Count);

        // Act & Assert 4: Feeding partial bytes and calling Reset() returns the state machine to SyncState with an empty buffer.
        // 4. Reset clears partial state
        parser.Feed(new byte[] { 0x55, 0x00, 0x01 });
        parser.Reset();
        Assert.IsInstanceOfType(parser.CurrentState, typeof(SyncState));
        Assert.AreEqual(0, parser.Buffer.Count);
    }

    /// <summary>
    /// Verifies that <see cref="Esp3Codec"/> validates null packets, empty payloads, oversized
    /// data/optional arrays, and invalid ERP1 sender lengths before encoding frames.
    /// </summary>
    [TestMethod]
    public void Esp3Codec_ValidatesArguments()
    {
        // Act & Assert: Each invalid input must throw the specific argument exception expected by callers.
        Assert.ThrowsException<ArgumentNullException>(() => Esp3Codec.BuildFrame(null!));
        Assert.ThrowsException<ArgumentException>(() => Esp3Codec.BuildFrame(Esp3PacketType.Response, ReadOnlySpan<byte>.Empty));
        // DataLength is 16-bit (max 65535 bytes); 65536 overflows and must throw ArgumentOutOfRangeException.
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => Esp3Codec.BuildFrame(Esp3PacketType.Response, new byte[65536]));
        // OptionalLength is 8-bit (max 255 bytes); 256 overflows and must throw ArgumentOutOfRangeException.
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => Esp3Codec.BuildFrame(Esp3PacketType.Response, new byte[] { 1 }, new byte[256]));
        // ERP1 sender ID must be 4 bytes; 3 bytes must throw ArgumentException.
        Assert.ThrowsException<ArgumentException>(() => Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x10 }, new byte[] { 1, 2, 3 }));
        Assert.ThrowsException<ArgumentException>(() => Esp3Codec.CreateRadioErp2Packet(ReadOnlySpan<byte>.Empty));
    }

    /// <summary>
    /// Verifies defensive handling of null/empty/short <see cref="Esp3Packet"/> data, safe
    /// fallback in <see cref="Esp3Packet.ToString"/>, and typed parsing for <see cref="A50703Telegram"/>
    /// (occupancy) and <see cref="D21441SensorStatus"/> (multi-sensor magnet contact).
    /// </summary>
    [TestMethod]
    public void Esp3Packet_HandlesShortEmptyNullDataAndToStringProfiles()
    {
        // Act & Assert: Null Data normalizes to empty array, ReturnCode is null, and ToString() does not throw.
        // Null & empty data must not throw
        var emptyPacket = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = null! };
        Assert.AreEqual(0, emptyPacket.Data.Length);
        Assert.IsNull(emptyPacket.ReturnCode);
        Assert.AreEqual(0xFFFFFFFFu, emptyPacket.ReadSender);
        StringAssert.Contains(emptyPacket.ToString(), "Type:2");

        // Act & Assert: 1-byte OK Response exposes ReturnCode.Ok and Status 0x00.
        // Short 1-byte response
        var okPacket = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = new byte[] { 0x00 } };
        Assert.AreEqual(Esp3ReturnCode.Ok, okPacket.ReturnCode);
        Assert.AreEqual((byte)0x00, okPacket.Status);

        // Act & Assert: A5-07-03 occupancy telegram parses presence and populates DataCollection + ToString summary.
        // A5-07-03 telegram
        var a5Data = new byte[] { 0xA5, 0x80, 0x80, 0x08, 0x01, 0x02, 0x03, 0x04, 0x00 };
        var a5Opt = new byte[] { 0x01, 0xAA, 0xBB, 0xCC, 0xDD, 0x30 };
        var a5Packet = new Esp3Packet { PacketType = (byte)Esp3PacketType.RadioErp1, Data = a5Data, OptionalData = a5Opt };
        var a5Parsed = A50703Telegram.Parse(a5Data, a5Opt);
        Assert.IsTrue(a5Parsed.PresenceDetected);
        Assert.AreEqual(2, a5Parsed.DataCollection.Count);
        Assert.AreEqual(TELEGRAM_DATA_TYPES.Occupancy, a5Parsed.DataCollection[0].Type);
        Assert.AreEqual(1.0, a5Parsed.DataCollection[0].Data);
        StringAssert.Contains(a5Packet.ToString(), "Presence: Yes");

        // Act & Assert: D2-14-41 multi-sensor telegram parses open magnet contact state.
        // D2-14-41 telegram
        var d2Data = new byte[] { 0xD2, 128, 128, 100, 1, 127, 127, 127, 0x01, 0x01, 0x02, 0x03, 0x04, 0x20, 0x01 };
        var d2Packet = new Esp3Packet { PacketType = (byte)Esp3PacketType.RadioErp1, Data = d2Data };
        var d2Parsed = D21441SensorStatus.Parse(d2Data);
        Assert.IsTrue(d2Parsed.MagnetOpen);
        StringAssert.Contains(d2Packet.ToString(), "Magnet: Open");

        // Act & Assert: Truncated A5 packet falls back safely in ToString(), while direct Parse() rejects wrong RORG/length.
        // Invalid A5/D2 falls back to generic ToString safely
        var shortA5 = new Esp3Packet { PacketType = (byte)Esp3PacketType.RadioErp1, Data = new byte[] { 0xA5, 0x01 } };
        StringAssert.Contains(shortA5.ToString(), "Type:1");

        Assert.ThrowsException<ArgumentException>(() => A50703Telegram.Parse(new byte[] { 0xF6, 0, 0, 0 }, Array.Empty<byte>()));
        Assert.ThrowsException<ArgumentException>(() => D21441SensorStatus.Parse(new byte[] { 0xD2, 0, 1 }));

        // Act & Assert: Passing null OptionalData to A50703Telegram.Parse is handled gracefully with default StatusByte = 0.
        // A5 with null optional does not throw
        var a5NoOpt = A50703Telegram.Parse(new byte[] { 0xA5, 0x00, 0x00, 0x00 }, null!);
        Assert.IsFalse(a5NoOpt.PresenceDetected);
        Assert.AreEqual((byte)0, a5NoOpt.StatusByte);
    }
}

