using Microsoft.VisualStudio.TestTools.UnitTesting;
using UARTLib;

namespace UARTLib.Tests;

[TestClass]
public class Esp3CodecAndParserTests
{
    [TestMethod]
    public void Parser_ParsesResponseWithZeroOptionalLength()
    {
        // Regression test: previously OptionalLength == 0 consumed CRC8D and dropped EVERY ESP3 RESPONSE packet!
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        var frame = Esp3Codec.BuildFrame(Esp3PacketType.Response, new byte[] { (byte)Esp3ReturnCode.Ok });
        parser.Feed(frame);

        Assert.AreEqual(1, packets.Count);
        Assert.AreEqual(Esp3PacketType.Response, packets[0].KnownPacketType);
        Assert.IsTrue(packets[0].IsResponse);
        Assert.AreEqual(Esp3ReturnCode.Ok, packets[0].ReturnCode);
        CollectionAssert.AreEqual(new byte[] { 0x00 }, packets[0].Data);
        Assert.AreEqual(0, packets[0].OptionalData.Length);
    }

    [TestMethod]
    public void Parser_ParsesPacketWithZeroDataLengthAndNonZeroOptional()
    {
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        var frame = Esp3Codec.BuildFrame(Esp3PacketType.Event, ReadOnlySpan<byte>.Empty, new byte[] { 0x01, 0x02, 0x03 });
        parser.Feed(frame);

        Assert.AreEqual(1, packets.Count);
        Assert.AreEqual(0, packets[0].Data.Length);
        CollectionAssert.AreEqual(new byte[] { 0x01, 0x02, 0x03 }, packets[0].OptionalData);
    }

    [TestMethod]
    public void Parser_ParsesByteByByteAndBackToBackPackets()
    {
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        var p1 = Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x30 }, new byte[] { 0x01, 0x02, 0x03, 0x04 }, 0x30);
        var p2 = Esp3Codec.CreateRadioErp2Packet(new byte[] { 0x20, 0x01, 0x02, 0x03, 0x04, 0x10 });
        var combined = p1.ToBytes().Concat(p2.ToBytes()).ToArray();

        foreach (var b in combined)
            parser.Feed(b);

        Assert.AreEqual(2, packets.Count);
        Assert.AreEqual(Esp3PacketType.RadioErp1, packets[0].KnownPacketType);
        CollectionAssert.AreEqual(new byte[] { 0x01, 0x02, 0x03, 0x04 }, packets[0].Sender);
        Assert.AreEqual((byte)0x30, packets[0].Status);

        Assert.AreEqual(Esp3PacketType.RadioErp2, packets[1].KnownPacketType);
        CollectionAssert.AreEqual(new byte[] { 0x20, 0x01, 0x02, 0x03, 0x04, 0x10 }, packets[1].Data);
    }

    [TestMethod]
    public void Parser_ResynchronizesAfterFalseSyncByteInsideNoise()
    {
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        var validFrame = EnOceanConstants.InitCommand();
        // False 0x55 followed by 1 garbage byte, then the real 0x55 frame starts INSIDE what HeaderState read!
        var stream = new byte[] { 0xAA, 0x55, 0x99 }.Concat(validFrame).ToArray();

        parser.Feed(stream);

        Assert.AreEqual(1, packets.Count);
        Assert.IsTrue(parser.HeaderCrcErrors >= 1);
        Assert.AreEqual((byte)Esp3PacketType.CommonCommand, packets[0].PacketType);
        CollectionAssert.AreEqual(new byte[] { (byte)EnOceanCommonCommand.CoRdVersion }, packets[0].Data);
    }

    [TestMethod]
    public void Parser_RejectsInvalidHeaderCrc_InvalidDataCrc_AndZeroLengthFrame()
    {
        var parser = new Esp3ParserContext();
        var packets = new List<Esp3Packet>();
        parser.PacketReceived += (_, p) => packets.Add(p);

        // 1. Corrupt CRC8D
        var badDataCrc = EnOceanConstants.InitCommand();
        badDataCrc[^1] ^= 0xFF;
        parser.Feed(badDataCrc);
        Assert.AreEqual(0, packets.Count);
        Assert.AreEqual(1, parser.DataCrcErrors);

        // 2. Zero DataLength & Zero OptionalLength with valid CRC8H (00 00 00 02 -> CRC8H)
        var zeroHeader = new byte[] { 0x00, 0x00, 0x00, 0x02 };
        var zeroFrame = new byte[] { 0x55, 0x00, 0x00, 0x00, 0x02, Crc8Calculator.CalculateCrc(zeroHeader), 0x00 };
        parser.Feed(zeroFrame);
        Assert.AreEqual(0, packets.Count);
        Assert.AreEqual(1, parser.HeaderCrcErrors);

        // 3. Valid packet immediately after errors still parses cleanly
        parser.Feed(EnOceanConstants.GetVersionCommand());
        Assert.AreEqual(1, packets.Count);

        // 4. Reset clears partial state
        parser.Feed(new byte[] { 0x55, 0x00, 0x01 });
        parser.Reset();
        Assert.IsInstanceOfType(parser.CurrentState, typeof(SyncState));
        Assert.AreEqual(0, parser.Buffer.Count);
    }

    [TestMethod]
    public void Esp3Codec_ValidatesArguments()
    {
        Assert.ThrowsException<ArgumentNullException>(() => Esp3Codec.BuildFrame(null!));
        Assert.ThrowsException<ArgumentException>(() => Esp3Codec.BuildFrame(Esp3PacketType.Response, ReadOnlySpan<byte>.Empty));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => Esp3Codec.BuildFrame(Esp3PacketType.Response, new byte[65536]));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => Esp3Codec.BuildFrame(Esp3PacketType.Response, new byte[] { 1 }, new byte[256]));
        Assert.ThrowsException<ArgumentException>(() => Esp3Codec.CreateRadioErp1Packet(0xF6, new byte[] { 0x10 }, new byte[] { 1, 2, 3 }));
        Assert.ThrowsException<ArgumentException>(() => Esp3Codec.CreateRadioErp2Packet(ReadOnlySpan<byte>.Empty));
    }

    [TestMethod]
    public void Esp3Packet_HandlesShortEmptyNullDataAndToStringProfiles()
    {
        // Null & empty data must not throw
        var emptyPacket = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = null! };
        Assert.AreEqual(0, emptyPacket.Data.Length);
        Assert.IsNull(emptyPacket.ReturnCode);
        Assert.AreEqual(0xFFFFFFFFu, emptyPacket.ReadSender);
        StringAssert.Contains(emptyPacket.ToString(), "Type:2");

        // Short 1-byte response
        var okPacket = new Esp3Packet { PacketType = (byte)Esp3PacketType.Response, Data = new byte[] { 0x00 } };
        Assert.AreEqual(Esp3ReturnCode.Ok, okPacket.ReturnCode);
        Assert.AreEqual((byte)0x00, okPacket.Status);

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

        // D2-14-41 telegram
        var d2Data = new byte[] { 0xD2, 128, 128, 100, 1, 127, 127, 127, 0x01, 0x01, 0x02, 0x03, 0x04, 0x20, 0x01 };
        var d2Packet = new Esp3Packet { PacketType = (byte)Esp3PacketType.RadioErp1, Data = d2Data };
        var d2Parsed = D21441SensorStatus.Parse(d2Data);
        Assert.IsTrue(d2Parsed.MagnetOpen);
        StringAssert.Contains(d2Packet.ToString(), "Magnet: Open");

        // Invalid A5/D2 falls back to generic ToString safely
        var shortA5 = new Esp3Packet { PacketType = (byte)Esp3PacketType.RadioErp1, Data = new byte[] { 0xA5, 0x01 } };
        StringAssert.Contains(shortA5.ToString(), "Type:1");

        Assert.ThrowsException<ArgumentException>(() => A50703Telegram.Parse(new byte[] { 0xF6, 0, 0, 0 }, Array.Empty<byte>()));
        Assert.ThrowsException<ArgumentException>(() => D21441SensorStatus.Parse(new byte[] { 0xD2, 0, 1 }));

        // A5 with null optional does not throw
        var a5NoOpt = A50703Telegram.Parse(new byte[] { 0xA5, 0x00, 0x00, 0x00 }, null!);
        Assert.IsFalse(a5NoOpt.PresenceDetected);
        Assert.AreEqual((byte)0, a5NoOpt.StatusByte);
    }
}

