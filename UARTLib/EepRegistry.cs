// ============================================================================
// File: EepRegistry.cs
// Role in UART / EnOcean Hardware Layer:
//   Implements the EnOcean Equipment Profile (EEP) engine: catalogs supported
//   EEPs, remembers which EEP each sensor Sender ID uses (via Teach-In
//   learning or manual binding), decodes incoming ERP1/ERP2/ESP3 packets into
//   real-world values (°C, % humidity, lux, CO2 ppm, button clicks), and
//   encodes UTE pairing responses and D2-01 smart-plug/dimmer commands.
//
// Everyday Analogy:
//   Think of EepRegistry as a multilingual translator's desk with an address
//   book. The address book remembers which language (EEP profile like
//   "A5-04-01") each sensor ID speaks—either because you wrote it down via
//   BindSenderProfile, or because the sensor introduced itself with a Teach-In
//   pairing button press. Whenever a raw packet arrives, the translator looks
//   up the sensor's profile and translates the raw bytes into °C or %.
//
// C# Language Notes for Beginners:
//   - "ConcurrentDictionary<string, string>": A thread-safe dictionary so
//     background serial-reader threads and UI threads can read/write sensor
//     bindings simultaneously without crashing.
//   - "switch" expression ("rorg switch { ... }"): Concise pattern matching
//     that routes each RORG family to its dedicated decoder method.
//   - "CultureInfo.InvariantCulture": Ensures numbers always format with a dot
//     (".") decimal separator regardless of the user's Windows regional format.
// ============================================================================

using System.Collections.Concurrent;
using System.Globalization;

namespace UARTLib;

/// <summary>
/// Comprehensive EnOcean Equipment Profile (EEP) decoder, encoder, and per-sender profile registry
/// supporting RPS (F6), 1BS (D5), 4BS (A5), VLD (D2), UTE (D4), ERP1, and ERP2 telegrams.
/// </summary>
/// <remarks>
/// Use <see cref="Default"/> for the shared application-wide registry, or instantiate separate
/// <see cref="EepRegistry"/> instances when isolated sender bindings are required (such as in unit tests).
/// </remarks>
public sealed class EepRegistry
{
    // Thread-safe dictionary mapping normalized Sender ID hex (e.g., "01A2B3C4") -> EEP Profile ID (e.g., "A5-04-01").
    private readonly ConcurrentDictionary<string, string> _senderProfileBindings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the shared default singleton <see cref="EepRegistry"/> instance used across the library.
    /// </summary>
    /// <remarks>
    /// A single shared instance ensures that Teach-In profiles learned by one part of the app are immediately
    /// available to decoders everywhere else.
    /// </remarks>
    public static EepRegistry Default { get; } = new();

    /// <summary>
    /// Gets the built-in catalog of supported EnOcean Equipment Profiles (EEPs) with sample payloads.
    /// </summary>
    /// <remarks>
    /// Covers common RPS (F6), 1BS (D5), 4BS (A5), VLD (D2), and UTE (D4) profiles used by switches,
    /// contacts, climate sensors, occupancy sensors, meters, and actuators.
    /// </remarks>
    public static IReadOnlyList<EepProfileInfo> SupportedProfiles { get; } = new EepProfileInfo[]
    {
        // RPS (F6)
        new("F6-02-01", EnOceanRorg.Rps, 0x02, 0x01, "Rocker Switch, 2 Rocker (Application Style 1)", "30"),
        new("F6-02-02", EnOceanRorg.Rps, 0x02, 0x02, "Rocker Switch, 2 Rocker (Application Style 2)", "10"),
        new("F6-03-01", EnOceanRorg.Rps, 0x03, 0x01, "Rocker Switch, 4 Rocker", "10"),
        new("F6-04-01", EnOceanRorg.Rps, 0x04, 0x01, "Key Card Activated Switch", "70"),
        new("F6-10-00", EnOceanRorg.Rps, 0x10, 0x00, "Mechanical Window Handle", "F0"),

        // 1BS (D5)
        new("D5-00-01", EnOceanRorg.OneBs, 0x00, 0x01, "Single Input Contact (Door/Window)", "09"),

        // 4BS (A5)
        new("A5-02-01", EnOceanRorg.FourBs, 0x02, 0x01, "Temperature Sensor (-40°C..0°C)", "00 00 80 08"),
        new("A5-02-05", EnOceanRorg.FourBs, 0x02, 0x05, "Temperature Sensor (0°C..+40°C)", "00 00 70 08"),
        new("A5-02-06", EnOceanRorg.FourBs, 0x02, 0x06, "Temperature Sensor (+10°C..+50°C)", "00 00 80 08"),
        new("A5-02-20", EnOceanRorg.FourBs, 0x02, 0x20, "10-Bit Temperature Sensor (-10°C..+41.2°C)", "00 01 90 08"),
        new("A5-02-30", EnOceanRorg.FourBs, 0x02, 0x30, "10-Bit Temperature Sensor (-40°C..+62.3°C)", "00 02 00 08"),
        new("A5-04-01", EnOceanRorg.FourBs, 0x04, 0x01, "Temperature & Humidity (0..40°C, 0..100%)", "00 80 80 0A"),
        new("A5-04-02", EnOceanRorg.FourBs, 0x04, 0x02, "Temperature & Humidity (-20..60°C, 0..100%)", "00 80 80 0A"),
        new("A5-04-03", EnOceanRorg.FourBs, 0x04, 0x03, "10-Bit Temp & Humidity (-20..60°C, 0..100%)", "80 02 00 08"),
        new("A5-06-01", EnOceanRorg.FourBs, 0x06, 0x01, "Light Sensor (300..60000 lx)", "FF 80 00 09"),
        new("A5-06-02", EnOceanRorg.FourBs, 0x06, 0x02, "Light Sensor (0..1020 lx)", "FF 00 80 08"),
        new("A5-07-01", EnOceanRorg.FourBs, 0x07, 0x01, "Occupancy Sensor with Supply Voltage", "A0 00 80 09"),
        new("A5-07-03", EnOceanRorg.FourBs, 0x07, 0x03, "Occupancy & Illumination Sensor", "A0 80 80 88"),
        new("A5-08-01", EnOceanRorg.FourBs, 0x08, 0x01, "Light, Temp & Occupancy Sensor (0..510 lx, 0..51°C)", "A0 80 80 0A"),
        new("A5-09-04", EnOceanRorg.FourBs, 0x09, 0x04, "CO2, Humidity & Temperature Sensor", "64 50 5A 0A"),
        new("A5-10-03", EnOceanRorg.FourBs, 0x10, 0x03, "Room Operating Panel (Temp + Setpoint)", "00 80 80 08"),
        new("A5-12-01", EnOceanRorg.FourBs, 0x12, 0x01, "Automated Meter Reading (Electricity)", "00 01 23 0C"),
        new("A5-20-01", EnOceanRorg.FourBs, 0x20, 0x01, "HVAC Battery Powered Valve Actuator", "32 00 80 08"),
        new("A5-38-08", EnOceanRorg.FourBs, 0x38, 0x08, "Central Command (Switching / Dimming)", "01 00 00 09"),

        // VLD (D2)
        new("D2-01-01", EnOceanRorg.Vld, 0x01, 0x01, "Electronic Switch / Actuator", "04 60 E4"),
        new("D2-01-0F", EnOceanRorg.Vld, 0x01, 0x0F, "Electronic Switch with Energy Metering", "04 60 E4"),
        new("D2-05-00", EnOceanRorg.Vld, 0x05, 0x00, "Blinds Control Position & Angle", "04 32 1E 00"),
        new("D2-14-41", EnOceanRorg.Vld, 0x14, 0x41, "Multi-Sensor (Temp, Hum, Lux, Accel, Magnet)", "80 80 64 01 7F 7F 7F 01"),
        new("D2-32-00", EnOceanRorg.Vld, 0x32, 0x00, "AC Current Clamp (Single Phase)", "00 00 64"),

        // UTE (D4)
        new("D4-00-00", EnOceanRorg.Ute, 0x00, 0x00, "Universal Bidirectional Teach-In (UTE)", "A0 01 46 00 01 01 D2")
    };

    /// <summary>
    /// Associates a sensor's radio Sender ID with a specific EEP profile ID for future decoding.
    /// </summary>
    /// <remarks>
    /// Normalizes both the sender hex string (removing spaces, dashes, and colons) and the profile ID
    /// (uppercased and trimmed) before storing them in the thread-safe binding table.
    /// </remarks>
    /// <param name="senderHex">The 4-byte sender radio ID in hex (spaces, hyphens, or colons are stripped).</param>
    /// <param name="profileId">The EEP profile code (for example, <c>"A5-04-01"</c>).</param>
    public void BindSenderProfile(string senderHex, string profileId)
    {
        // Ignore blank inputs so incomplete UI/config values never pollute the registry.
        if (string.IsNullOrWhiteSpace(senderHex) || string.IsNullOrWhiteSpace(profileId))
            return;

        // Normalize the sender hex key and store the uppercase profile ID.
        _senderProfileBindings[NormalizeHex(senderHex)] = profileId.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Looks up a previously learned or manually bound EEP profile ID for <paramref name="senderHex"/>.
    /// </summary>
    /// <remarks>
    /// Normalizes <paramref name="senderHex"/> before lookup so formatted IDs like <c>"01-A2-B3-C4"</c>
    /// match compact keys like <c>"01A2B3C4"</c>.
    /// </remarks>
    /// <param name="senderHex">The sender radio ID in hex.</param>
    /// <param name="profileId">Receives the bound profile ID if found; otherwise <c>null</c>.</param>
    /// <returns><c>true</c> if a binding exists for this sender; otherwise <c>false</c>.</returns>
    public bool TryGetSenderProfile(string senderHex, out string? profileId)
    {
        // Return false immediately when no sender ID was provided.
        if (string.IsNullOrWhiteSpace(senderHex))
        {
            profileId = null;
            return false;
        }

        // Look up the normalized hex key in the thread-safe dictionary.
        return _senderProfileBindings.TryGetValue(NormalizeHex(senderHex), out profileId);
    }

    /// <summary>
    /// Returns a snapshot copy of all current Sender ID to EEP Profile ID bindings.
    /// </summary>
    /// <remarks>
    /// Creates a fresh dictionary copy so callers can enumerate or serialize bindings safely while
    /// background threads continue learning new sensors.
    /// </remarks>
    /// <returns>A read-only case-insensitive dictionary of sender hex -&gt; profile ID.</returns>
    public IReadOnlyDictionary<string, string> GetAllSenderBindings() =>
        new Dictionary<string, string>(_senderProfileBindings, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Decodes ANY ESP3 packet (ERP1, ERP2, CommonCommand, Response, Event, SmartAck, RemoteMan).
    /// Automatically applies learned or manually bound EEP profiles by Sender ID.
    /// </summary>
    /// <remarks>
    /// Tries ERP1 first, then ERP2, and finally falls back to describing non-radio ESP3 control
    /// frames via <see cref="Esp3CommandFactory.DescribePacket"/>.
    /// </remarks>
    /// <param name="packet">The parsed ESP3 packet to decode.</param>
    /// <param name="explicitProfileId">Optional EEP profile override (used instead of bound/default profile).</param>
    /// <returns>A fully populated <see cref="EepDecodedTelegram"/>.</returns>
    public EepDecodedTelegram DecodeEsp3(Esp3Packet packet, string? explicitProfileId = null)
    {
        // Validate that the caller supplied a non-null packet object.
        ArgumentNullException.ThrowIfNull(packet);

        // First try parsing as a classic ERP1 radio telegram (PacketType 0x01).
        if (Erp1Telegram.TryParse(packet, out var erp1) && erp1 is not null)
        {
            return DecodeRadio("ERP1", erp1.Rorg, erp1.Payload, erp1.SenderHex, erp1.DestinationHex, erp1.Status, erp1.RssiDbm, explicitProfileId);
        }

        // Next try parsing as a compact ERP2 radio telegram (PacketType 0x0A).
        if (Erp2Telegram.TryParse(packet, out var erp2) && erp2 is not null)
        {
            return DecodeRadio("ERP2", erp2.MappedRorg, erp2.Payload, erp2.OriginatorHex, erp2.DestinationHex, 0, erp2.RssiDbm, explicitProfileId);
        }

        // Non-radio ESP3 packet (Response, Event, CommonCommand, etc.): format via Esp3CommandFactory.
        string desc = Esp3CommandFactory.DescribePacket(packet);
        return new EepDecodedTelegram
        {
            Protocol = "ESP3",
            RorgHex = $"0x{packet.PacketType:X2}",
            RorgName = packet.KnownPacketType.ToString(),
            ProfileId = packet.KnownPacketType.ToString(),
            ProfileTitle = packet.KnownPacketType.ToString(),
            SenderHex = string.Empty,
            StatusByte = packet.Status,
            Summary = desc,
            Fields = new[]
            {
                new EepFieldValue("PacketType", $"{packet.KnownPacketType} (0x{packet.PacketType:X2})", string.Empty),
                new EepFieldValue("Data", Convert.ToHexString(packet.Data), "hex"),
                new EepFieldValue("OptionalData", Convert.ToHexString(packet.OptionalData), "hex")
            }
        };
    }

    /// <summary>
    /// Decodes a radio telegram payload given its protocol name, RORG, sender/destination IDs, status, and optional RSSI.
    /// </summary>
    /// <remarks>
    /// Resolves the EEP profile from <paramref name="explicitProfileId"/> first, or from any previously
    /// learned/bound profile for <paramref name="senderHex"/>, then dispatches to the RORG-specific decoder.
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="rorg">The telegram's RORG family.</param>
    /// <param name="payload">Raw sensor/actuator payload bytes.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destinationHex">Destination radio ID in hex (defaults to broadcast <c>"FFFFFFFF"</c>).</param>
    /// <param name="status">ERP1 status byte (0 for ERP2).</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="explicitProfileId">Optional EEP profile override; when <c>null</c>, looks up any learned binding for <paramref name="senderHex"/>.</param>
    /// <returns>A decoded <see cref="EepDecodedTelegram"/>.</returns>
    public EepDecodedTelegram DecodeRadio(
        string protocol,
        EnOceanRorg rorg,
        byte[] payload,
        string senderHex,
        string destinationHex = "FFFFFFFF",
        byte status = 0,
        int? rssiDbm = null,
        string? explicitProfileId = null)
    {
        // Use the caller's explicit profile if given; otherwise check if we previously learned one for this sender.
        string? profileId = explicitProfileId;
        if (string.IsNullOrWhiteSpace(profileId))
            TryGetSenderProfile(senderHex, out profileId);

        // Route to the specialized decoder for the telegram's RORG family.
        return rorg switch
        {
            EnOceanRorg.Rps => DecodeRps(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.OneBs => Decode1Bs(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.FourBs => Decode4Bs(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.Vld => DecodeVld(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.Ute => DecodeUte(protocol, payload, senderHex, destinationHex, status, rssiDbm),
            _ => BuildGenericRadio(protocol, rorg, payload, senderHex, destinationHex, status, rssiDbm, profileId)
        };
    }

    /// <summary>
    /// Decodes a 1-byte RPS (RORG <c>0xF6</c>) telegram used by batteryless rocker switches, key-card switches, and window handles.
    /// </summary>
    /// <remarks>
    /// Supports <c>F6-10-00</c> window handles, <c>F6-04-01</c> key-card switches, and standard
    /// <c>F6-02-xx</c> / <c>F6-03-01</c> rocker switches (defaults to <c>F6-02-01</c>).
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="payload">Raw 1-byte RPS payload.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="profileId">Optional resolved EEP profile ID.</param>
    /// <returns>A decoded <see cref="EepDecodedTelegram"/> describing the switch or handle state.</returns>
    private EepDecodedTelegram DecodeRps(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        // Default to standard 2-rocker switch (F6-02-01) if no profile was explicitly specified or bound.
        string resolved = string.IsNullOrWhiteSpace(profileId) ? "F6-02-01" : profileId;
        var fields = new List<EepFieldValue>();
        byte b = payload.Length > 0 ? payload[0] : (byte)0;

        // Profile F6-10-00: Mechanical window handle encodes handle position in the upper 4 bits (b & 0xF0).
        if (resolved == "F6-10-00")
        {
            // Map the upper nibble codes to Closed, Tilted, Open, or raw hex.
            string pos = (b & 0xF0) switch
            {
                0xF0 => "Closed",
                0xD0 => "Tilted",
                0xC0 or 0xE0 => "Open",
                _ => $"0x{b:X2}"
            };
            fields.Add(new("Window Handle", pos, string.Empty, null, pos == "Closed" ? TELEGRAM_DATA_TYPES.ContactClosed : TELEGRAM_DATA_TYPES.ContactOpen));
            return CreateRadioResult(protocol, EnOceanRorg.Rps, resolved, "Mechanical Window Handle", senderHex, destHex, status, rssiDbm, false, null, $"Handle: {pos}", fields);
        }

        // Profile F6-04-01: Hotel key-card switch reports 0x70 when inserted.
        if (resolved == "F6-04-01")
        {
            // Value 0x70 means card inserted; other values mean card removed.
            bool inserted = b == 0x70;
            fields.Add(new("Key Card", inserted ? "Inserted" : "Removed", string.Empty, inserted ? 1 : 0,
                inserted ? TELEGRAM_DATA_TYPES.KeyCardInserted : TELEGRAM_DATA_TYPES.KeyCardRemoved));
            return CreateRadioResult(protocol, EnOceanRorg.Rps, resolved, "Key Card Switch", senderHex, destHex, status, rssiDbm, false, null, $"Key Card: {(inserted ? "Inserted" : "Removed")}", fields);
        }

        // Default RPS Rocker Switch (F6-02-01 / F6-02-02 / F6-03-01)
        // Bit 4 (0x10) is the Energy Bow flag (1 = pressed, 0 = released); bits 7..5 select rocker button AI/AO/BI/BO.
        bool energyBowPressed = (b & 0x10) != 0;
        int rocker1 = (b >> 5) & 0x07;
        string buttonName = rocker1 switch
        {
            0 => "AI",
            1 => "AO",
            2 => "BI",
            3 => "BO",
            _ => $"Btn{rocker1}"
        };
        string action = energyBowPressed ? $"Pressed ({buttonName})" : "Released";

        // Populate structured fields for button action, energy bow state, and raw byte inspection.
        fields.Add(new("Rocker Action", action, string.Empty, energyBowPressed ? 1 : 0,
            energyBowPressed ? TELEGRAM_DATA_TYPES.ButtonPress : TELEGRAM_DATA_TYPES.ButtonRelease));
        fields.Add(new("Energy Bow", energyBowPressed ? "Pressed" : "Released", string.Empty));
        fields.Add(new("Raw Byte", $"0x{b:X2}", string.Empty));

        return CreateRadioResult(protocol, EnOceanRorg.Rps, resolved, "Rocker Switch", senderHex, destHex, status, rssiDbm, false, null, $"Switch {action}", fields);
    }

    /// <summary>
    /// Decodes a 1-byte 1BS (RORG <c>0xD5</c>) single-input contact sensor telegram (for example, door/window sensor).
    /// </summary>
    /// <remarks>
    /// Bit 3 (<c>0x08</c>) indicates Teach-In when cleared (<c>0</c>), and bit 0 (<c>0x01</c>) indicates
    /// whether the magnetic contact is closed (<c>1</c>) or open (<c>0</c>).
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="payload">Raw 1-byte 1BS payload.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="profileId">Optional resolved EEP profile ID.</param>
    /// <returns>A decoded <see cref="EepDecodedTelegram"/> describing the contact state or Teach-In event.</returns>
    private EepDecodedTelegram Decode1Bs(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        // Default to D5-00-01 (Single Input Contact) when no profile was bound.
        string resolved = string.IsNullOrWhiteSpace(profileId) ? "D5-00-01" : profileId;
        byte b = payload.Length > 0 ? payload[0] : (byte)0;

        // In 1BS: bit 3 (0x08) == 0 means Teach-In button pressed; bit 0 (0x01) == 1 means contact closed.
        bool isTeachIn = (b & 0x08) == 0;
        bool closed = (b & 0x01) != 0;

        // Record contact open/closed status and whether the learn button was pressed.
        var fields = new List<EepFieldValue>
        {
            new("Contact", closed ? "Closed" : "Open", string.Empty, closed ? 1 : 0,
                closed ? TELEGRAM_DATA_TYPES.ContactClosed : TELEGRAM_DATA_TYPES.ContactOpen),
            new("Learn Button", isTeachIn ? "Teach-In" : "Data", string.Empty)
        };

        string summary = isTeachIn ? "1BS Teach-In" : $"Contact: {(closed ? "Closed" : "Open")}";
        return CreateRadioResult(protocol, EnOceanRorg.OneBs, resolved, "Single Input Contact", senderHex, destHex, status, rssiDbm, isTeachIn, null, summary, fields);
    }

    /// <summary>
    /// Decodes a 4-byte 4BS (RORG <c>0xA5</c>) sensor or actuator telegram, including automatic 4BS Teach-In profile learning.
    /// </summary>
    /// <remarks>
    /// When the Learn bit (bit 3 of DB0) is <c>0</c>, unpacks the announced EEP Func/Type and Manufacturer ID
    /// and binds it to <paramref name="senderHex"/>. Otherwise decodes data using the bound or fallback profile.
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="payload">Raw 4-byte 4BS payload (<c>DB3..DB0</c>).</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="profileId">Optional resolved EEP profile ID.</param>
    /// <returns>A decoded <see cref="EepDecodedTelegram"/> containing the parsed sensor readings or Teach-In info.</returns>
    private EepDecodedTelegram Decode4Bs(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        // 4BS telegrams always carry 4 payload bytes (DB3, DB2, DB1, DB0). Fall back if shorter.
        if (payload.Length < 4)
            return BuildGenericRadio(protocol, EnOceanRorg.FourBs, payload, senderHex, destHex, status, rssiDbm, profileId);

        // Name the 4 bytes using EnOcean convention: DB3 is byte 0 down to DB0 at byte 3.
        byte db3 = payload[0], db2 = payload[1], db1 = payload[2], db0 = payload[3];

        // Bit 3 (0x08) of DB0 is the LRN (Learn) bit: 0 = Teach-In telegram, 1 = normal data telegram.
        bool isTeachIn = (db0 & 0x08) == 0;

        if (isTeachIn)
        {
            // Bit 7 (0x80) of DB0 indicates whether the sensor included its EEP Func/Type and Manufacturer ID.
            bool hasEepInfo = (db0 & 0x80) != 0;

            // Unpack 6-bit Func (DB3 bits 7..2), 7-bit Type (DB3 bits 1..0 + DB2 bits 7..3), and 11-bit Manufacturer ID (DB2 bits 2..0 + DB1).
            byte func = (byte)((db3 >> 2) & 0x3F);
            byte type = (byte)(((db3 & 0x03) << 5) | ((db2 >> 3) & 0x1F));
            ushort mfr = (ushort)(((db2 & 0x07) << 8) | db1);
            string learned = hasEepInfo ? $"A5-{func:X2}-{type:X2}" : "A5-00-00";

            // Automatically bind this sender's radio ID to the learned EEP for future data telegrams.
            if (hasEepInfo && !string.IsNullOrWhiteSpace(senderHex))
                BindSenderProfile(senderHex, learned);

            var tf = new List<EepFieldValue>
            {
                new("Teach-In Type", hasEepInfo ? "With EEP & Manufacturer" : "Without EEP", string.Empty, null, TELEGRAM_DATA_TYPES.DeviceTeachIn),
                new("EEP Profile", learned, string.Empty),
                new("Manufacturer ID", $"0x{mfr:X3}", string.Empty, mfr)
            };

            return CreateRadioResult(protocol, EnOceanRorg.FourBs, learned, "4BS Teach-In", senderHex, destHex, status, rssiDbm, true, learned,
                $"4BS Teach-In → {learned} (Mfr 0x{mfr:X3})", tf);
        }

        // Normal 4BS data telegram: default to A5-04-01 if the sender's profile is unknown.
        string resolved = string.IsNullOrWhiteSpace(profileId) ? "A5-04-01" : profileId.ToUpperInvariant();
        var fields = new List<EepFieldValue>();

        // A5-02-xx Temperature Sensors
        if (resolved.StartsWith("A5-02-", StringComparison.Ordinal))
        {
            double tempC = DecodeA502Temperature(resolved, db2, db1);
            fields.Add(new("Temperature", tempC.ToString("F2", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Temperature Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F2} °C", tempC), fields);
        }

        // A5-04-01 / A5-04-02 / A5-04-03 Temperature & Humidity
        if (resolved is "A5-04-01" or "A5-04-02" or "A5-04-03")
        {
            double humidity;
            double tempC;
            if (resolved == "A5-04-03")
            {
                // A5-04-03 uses 8-bit humidity in DB3 and 10-bit temperature across DB2[1:0] + DB1[7:0].
                humidity = db3 * 100.0 / 255.0;
                int rawT = ((db2 & 0x03) << 8) | db1;
                tempC = -20.0 + rawT * 80.0 / 1023.0;
            }
            else
            {
                // A5-04-01 (0..40°C) and A5-04-02 (-20..60°C) scale 0..250 raw counts in DB2 (humidity) and DB1 (temp).
                humidity = db2 * 100.0 / 250.0;
                double minT = resolved == "A5-04-02" ? -20.0 : 0.0;
                double span = resolved == "A5-04-02" ? 80.0 : 40.0;
                tempC = minT + db1 * span / 250.0;
            }

            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Humidity", humidity.ToString("F1", CultureInfo.InvariantCulture), "% r.h.", humidity, TELEGRAM_DATA_TYPES.Humidity));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Temp & Humidity Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Humidity: {1:F1} %", tempC, humidity), fields);
        }

        // A5-06-01 / A5-06-02 Light Sensors
        if (resolved is "A5-06-01" or "A5-06-02")
        {
            // DB3 measures solar/storage supply voltage (0..5.1V); DB0 bit 0 selects range 1 vs range 2 on A5-06-01.
            double supplyV = db3 * 5.1 / 255.0;
            double lux = resolved == "A5-06-01"
                ? ((db0 & 0x01) != 0 ? 300.0 + db2 * (30000.0 - 300.0) / 255.0 : 600.0 + db1 * (60000.0 - 600.0) / 255.0)
                : db1 * 1020.0 / 255.0;

            fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Supply Voltage", supplyV.ToString("F2", CultureInfo.InvariantCulture), "V", supplyV, TELEGRAM_DATA_TYPES.Voltage));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Light Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Light: {0:F0} lx, Supply: {1:F2} V", lux, supplyV), fields);
        }

        // A5-07-01 / A5-07-03 Occupancy
        if (resolved is "A5-07-01" or "A5-07-03")
        {
            double supplyV = db3 * 5.0 / 250.0;
            // A5-07-01 signals PIR motion via DB1 >= 128; A5-07-03 uses bit 7 of DB0 and packs 10-bit lux in DB2 + DB1[7:6].
            bool occupied = resolved == "A5-07-01" ? db1 >= 128 : (db0 & 0x80) != 0;
            double lux = resolved == "A5-07-03" ? (((db2 << 2) | (db1 >> 6)) * 1000.0 / 1000.0) : 0;

            fields.Add(new("Occupancy", occupied ? "Occupied" : "Unoccupied", string.Empty, occupied ? 1 : 0, TELEGRAM_DATA_TYPES.Occupancy));
            if (resolved == "A5-07-03")
                fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Supply Voltage", supplyV.ToString("F2", CultureInfo.InvariantCulture), "V", supplyV, TELEGRAM_DATA_TYPES.Voltage));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Occupancy Sensor", senderHex, destHex, status, rssiDbm, false, null,
                $"Occupancy: {(occupied ? "Yes" : "No")}" + (resolved == "A5-07-03" ? $", Light: {lux:F0} lx" : string.Empty), fields);
        }

        // A5-08-01 Light, Temp & Occupancy
        if (resolved == "A5-08-01")
        {
            // Scale DB3 (supply voltage), DB2 (0..510 lx), DB1 (0..51 °C), and DB0 bit 1 (0 = occupied).
            double supplyV = db3 * 5.1 / 255.0;
            double lux = db2 * 510.0 / 255.0;
            double tempC = db1 * 51.0 / 255.0;
            bool occupied = (db0 & 0x02) == 0;

            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Occupancy", occupied ? "Occupied" : "Unoccupied", string.Empty, occupied ? 1 : 0, TELEGRAM_DATA_TYPES.Occupancy));
            fields.Add(new("Supply Voltage", supplyV.ToString("F2", CultureInfo.InvariantCulture), "V", supplyV, TELEGRAM_DATA_TYPES.Voltage));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Light/Temp/Occupancy", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Light: {1:F0} lx, Occ: {2}", tempC, lux, occupied ? "Yes" : "No"), fields);
        }

        // A5-09-04 CO2, Humidity & Temperature
        if (resolved == "A5-09-04")
        {
            // Direct linear scaling: 0.5% per count for humidity, 10 ppm per count for CO2, 0.2°C per count for temp.
            double humidity = db3 * 0.5;
            double co2 = db2 * 10.0;
            double tempC = db1 * 0.2;

            fields.Add(new("CO2", co2.ToString("F0", CultureInfo.InvariantCulture), "ppm", co2, TELEGRAM_DATA_TYPES.CO2));
            fields.Add(new("Humidity", humidity.ToString("F1", CultureInfo.InvariantCulture), "% r.h.", humidity, TELEGRAM_DATA_TYPES.Humidity));
            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "CO2/Humidity/Temp", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "CO2: {0:F0} ppm, Temp: {1:F1} °C, Hum: {2:F1} %", co2, tempC, humidity), fields);
        }

        // A5-10-03 Room Operating Panel
        if (resolved == "A5-10-03")
        {
            // DB2 is dial setpoint (0..100%); DB1 is inverted temperature (255 = 0°C, 0 = 40°C).
            double setpoint = db2 * 100.0 / 255.0;
            double tempC = 40.0 - db1 * 40.0 / 255.0;
            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Setpoint", setpoint.ToString("F0", CultureInfo.InvariantCulture), "%", setpoint, TELEGRAM_DATA_TYPES.HvacSetpoint));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Room Operating Panel", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Setpoint: {1:F0} %", tempC, setpoint), fields);
        }

        // A5-12-01 Automated Meter Reading
        if (resolved == "A5-12-01")
        {
            // Combine DB3, DB2, DB1 into a 24-bit integer; DB0 bits 1..0 give power-of-10 divisor, bit 2 selects W vs kWh.
            int rawVal = (db3 << 16) | (db2 << 8) | db1;
            int divCode = db0 & 0x03;
            double divisor = Math.Pow(10, divCode);
            bool isPower = (db0 & 0x04) != 0;
            double reading = rawVal / divisor;
            string unit = isPower ? "W" : "kWh";
            fields.Add(new(isPower ? "Power" : "Energy", reading.ToString("F2", CultureInfo.InvariantCulture), unit, reading,
                isPower ? TELEGRAM_DATA_TYPES.PowerMeter : TELEGRAM_DATA_TYPES.EnergyConsumption));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Electricity Meter", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Meter: {0:F2} {1}", reading, unit), fields);
        }

        // A5-20-01 HVAC Actuator
        if (resolved == "A5-20-01")
        {
            // DB3 gives current valve opening (0..100%); DB1 gives temperature (0..40°C).
            double valvePct = db3;
            double tempC = db1 * 40.0 / 255.0;
            fields.Add(new("Valve Position", valvePct.ToString("F0", CultureInfo.InvariantCulture), "%", valvePct, TELEGRAM_DATA_TYPES.ValvePosition));
            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "HVAC Valve Actuator", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Valve: {0:F0} %, Temp: {1:F1} °C", valvePct, tempC), fields);
        }

        // A5-38-08 Central Command
        if (resolved == "A5-38-08")
        {
            // DB3 is the sub-command ID (e.g., 0x01 Switching); DB0 bit 0 is ON/OFF state.
            byte cmdId = db3;
            bool on = (db0 & 0x01) != 0;
            fields.Add(new("Command ID", $"0x{cmdId:X2}", string.Empty, cmdId));
            fields.Add(new("Switch State", on ? "ON" : "OFF", string.Empty, on ? 1 : 0, TELEGRAM_DATA_TYPES.SwitchLevel));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Central Command", senderHex, destHex, status, rssiDbm, false, null,
                $"Central Cmd 0x{cmdId:X2}: {(on ? "ON" : "OFF")}", fields);
        }

        // Fallback when the 4BS profile ID is not one of the specialized handlers above.
        return BuildGenericRadio(protocol, EnOceanRorg.FourBs, payload, senderHex, destHex, status, rssiDbm, resolved);
    }

    /// <summary>
    /// Decodes 8-bit or 10-bit temperature values for the <c>A5-02-xx</c> family of EnOcean temperature sensors.
    /// </summary>
    /// <remarks>
    /// In EnOcean <c>A5-02-xx</c> profiles, raw counts are inverted: <c>0</c> represents the top of the
    /// range and <c>255</c> (or <c>1023</c> for 10-bit models) represents the bottom of the range.
    /// </remarks>
    /// <param name="profileId">The specific <c>A5-02-xx</c> profile code.</param>
    /// <param name="db2">Payload byte DB2 (holds upper 2 bits for 10-bit profiles A5-02-20 / A5-02-30).</param>
    /// <param name="db1">Payload byte DB1 (holds 8-bit temperature or lower 8 bits of 10-bit temperature).</param>
    /// <returns>The decoded temperature in degrees Celsius.</returns>
    private static double DecodeA502Temperature(string profileId, byte db2, byte db1) => profileId switch
    {
        "A5-02-01" => 0.0 - db1 * 40.0 / 255.0,
        "A5-02-02" => 10.0 - db1 * 40.0 / 255.0,
        "A5-02-03" => 20.0 - db1 * 40.0 / 255.0,
        "A5-02-04" => 30.0 - db1 * 40.0 / 255.0,
        "A5-02-05" => 40.0 - db1 * 40.0 / 255.0,
        "A5-02-06" => 50.0 - db1 * 40.0 / 255.0,
        "A5-02-20" => 41.2 - (((db2 & 0x03) << 8) | db1) * 51.2 / 1023.0,
        "A5-02-30" => 62.3 - (((db2 & 0x03) << 8) | db1) * 102.3 / 1023.0,
        _ => 40.0 - db1 * 40.0 / 255.0
    };

    /// <summary>
    /// Decodes Variable Length Data (VLD, RORG <c>0xD2</c>) telegrams used by multi-sensors, dimmers, blinds, and current clamps.
    /// </summary>
    /// <remarks>
    /// Supports <c>D2-14-41</c>/<c>D2-14-40</c> multi-sensors, <c>D2-01-xx</c> actuators,
    /// <c>D2-05-00</c> blinds, and <c>D2-32-xx</c> current clamps.
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="payload">Variable-length VLD payload bytes.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="profileId">Optional resolved EEP profile ID.</param>
    /// <returns>A decoded <see cref="EepDecodedTelegram"/> for the VLD payload.</returns>
    private EepDecodedTelegram DecodeVld(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        // If no profile is bound, infer D2-14-41 when payload has 8+ bytes; otherwise default to D2-01-01 actuator.
        string resolved = string.IsNullOrWhiteSpace(profileId)
            ? (payload.Length >= 8 ? "D2-14-41" : "D2-01-01")
            : profileId.ToUpperInvariant();

        var fields = new List<EepFieldValue>();

        // D2-14-41 / D2-14-40 Multi-Sensor (Temp, Humidity, Light, Magnet, 3-axis Accelerometer).
        if (resolved is "D2-14-41" or "D2-14-40" && payload.Length >= 8)
        {
            // Scale temperature, humidity, lux, contact magnet, and 3-axis g-force bytes.
            double tempC = payload[0] * 40.0 / 255.0;
            double hum = payload[1] * 100.0 / 255.0;
            double lux = payload[2] * 1024.0 / 255.0;
            bool magnetOpen = payload[3] == 1;
            double ax = (payload[4] - 127) * 2.0 / 127.0;
            double ay = (payload[5] - 127) * 2.0 / 127.0;
            double az = (payload[6] - 127) * 2.0 / 127.0;

            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Humidity", hum.ToString("F1", CultureInfo.InvariantCulture), "% r.h.", hum, TELEGRAM_DATA_TYPES.Humidity));
            fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Magnet", magnetOpen ? "Open" : "Closed", string.Empty, magnetOpen ? 1 : 0,
                magnetOpen ? TELEGRAM_DATA_TYPES.ContactOpen : TELEGRAM_DATA_TYPES.ContactClosed));
            fields.Add(new("Acceleration", string.Format(CultureInfo.InvariantCulture, "X={0:F2} Y={1:F2} Z={2:F2}", ax, ay, az), "g"));

            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "Multi-Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Hum: {1:F1} %, Light: {2:F0} lx, Magnet: {3}",
                    tempC, hum, lux, magnetOpen ? "Open" : "Closed"), fields);
        }

        // D2-01-xx Electronic Switch / Dimmer Actuator.
        if (resolved.StartsWith("D2-01-", StringComparison.Ordinal) && payload.Length >= 3)
        {
            // Mask command ID (low 4 bits), I/O channel (low 5 bits), and output percentage 0..100 (low 7 bits).
            int cmd = payload[0] & 0x0F;
            int channel = payload[1] & 0x1F;
            int outputValue = payload[2] & 0x7F;
            string cmdName = cmd switch
            {
                1 => "Actuator Set Output",
                3 => "Actuator Status Query",
                4 => "Actuator Status Response",
                6 => "Actuator Measurement Query",
                7 => "Actuator Measurement Response",
                _ => $"CMD 0x{cmd:X2}"
            };

            fields.Add(new("Command", cmdName, string.Empty, cmd));
            fields.Add(new("Channel", channel.ToString(CultureInfo.InvariantCulture), string.Empty, channel));
            fields.Add(new("Output Level", outputValue.ToString(CultureInfo.InvariantCulture), "%", outputValue, TELEGRAM_DATA_TYPES.SwitchLevel));

            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "Electronic Switch/Dimmer", senderHex, destHex, status, rssiDbm, false, null,
                $"{cmdName} · Ch {channel} · {outputValue}%", fields);
        }

        // D2-05-00 Blinds / Shutter Control (position % and slat angle %).
        if (resolved == "D2-05-00" && payload.Length >= 4)
        {
            byte pos = payload[1];
            byte angle = payload[2];
            fields.Add(new("Blind Position", pos.ToString(CultureInfo.InvariantCulture), "%", pos, TELEGRAM_DATA_TYPES.MotorControl));
            fields.Add(new("Slat Angle", angle.ToString(CultureInfo.InvariantCulture), "%", angle));
            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "Blinds Control", senderHex, destHex, status, rssiDbm, false, null,
                $"Blinds Pos={pos}%, Angle={angle}%", fields);
        }

        // D2-32-xx AC Current Clamp (12-bit current value scaled by 0.1 A per count).
        if (resolved.StartsWith("D2-32-", StringComparison.Ordinal) && payload.Length >= 3)
        {
            double currentA = (((payload[1] << 8) | payload[2]) & 0x0FFF) * 0.1;
            fields.Add(new("Current", currentA.ToString("F1", CultureInfo.InvariantCulture), "A", currentA, TELEGRAM_DATA_TYPES.Current));
            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "AC Current Clamp", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Current: {0:F1} A", currentA), fields);
        }

        // Fall back to generic display if the VLD profile or length did not match.
        return BuildGenericRadio(protocol, EnOceanRorg.Vld, payload, senderHex, destHex, status, rssiDbm, resolved);
    }

    /// <summary>
    /// Decodes a 7-byte Universal Teach-In (UTE, RORG <c>0xD4</c>) pairing request/response and automatically
    /// binds the announced EEP profile to the sender's radio ID.
    /// </summary>
    /// <remarks>
    /// UTE telegrams allow modern EnOcean actuators and sensors to announce their exact RORG-FUNC-TYPE
    /// and channel count during pairing.
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="payload">Raw 7-byte UTE payload.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <returns>A decoded <see cref="EepDecodedTelegram"/> marked with <see cref="EepDecodedTelegram.IsTeachIn"/>.</returns>
    private EepDecodedTelegram DecodeUte(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm)
    {
        // UTE payloads must be at least 7 bytes; fall back to generic display if truncated.
        if (payload.Length < 7)
            return BuildGenericRadio(protocol, EnOceanRorg.Ute, payload, senderHex, destHex, status, rssiDbm, "D4-00-00");

        // Unpack header flags (DB6), channel count (DB5), 11-bit Manufacturer ID (DB3..DB4), and EEP (Type, Func, RORG).
        byte db6 = payload[0];
        bool bidirectional = (db6 & 0x80) != 0;
        bool responseExpected = (db6 & 0x40) == 0;
        int requestType = (db6 >> 4) & 0x03;
        byte channels = payload[1];
        ushort mfr = (ushort)(((payload[3] & 0x07) << 8) | payload[2]);
        byte type = payload[4];
        byte func = payload[5];
        byte rorgByte = payload[6];

        // Format and remember the announced RORG-FUNC-TYPE profile for this sender.
        string learned = $"{rorgByte:X2}-{func:X2}-{type:X2}";
        if (!string.IsNullOrWhiteSpace(senderHex))
            BindSenderProfile(senderHex, learned);

        var fields = new List<EepFieldValue>
        {
            new("EEP Profile", learned, string.Empty, null, TELEGRAM_DATA_TYPES.DeviceTeachIn),
            new("Communication", bidirectional ? "Bidirectional" : "Unidirectional", string.Empty),
            new("Response Expected", responseExpected ? "Yes" : "No", string.Empty),
            new("Channels", channels.ToString(CultureInfo.InvariantCulture), string.Empty, channels),
            new("Manufacturer ID", $"0x{mfr:X3}", string.Empty, mfr),
            new("Request Code", requestType.ToString(CultureInfo.InvariantCulture), string.Empty, requestType)
        };

        return CreateRadioResult(protocol, EnOceanRorg.Ute, learned, "Universal Teach-In (UTE)", senderHex, destHex, status, rssiDbm, true, learned,
            $"UTE Teach-In → {learned} ({(bidirectional ? "Bidir" : "Unidir")}, Mfr 0x{mfr:X3})", fields);
    }

    /// <summary>
    /// Builds a generic decoded result displaying raw RORG, payload hex, and status when no specialized EEP decoder matches.
    /// </summary>
    /// <remarks>
    /// Ensures unknown or custom manufacturer-specific payloads still surface cleanly in logs and UI views.
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="rorg">The telegram's RORG family.</param>
    /// <param name="payload">Raw payload bytes.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="profileId">Optional profile ID to preserve in the output.</param>
    /// <returns>A generic <see cref="EepDecodedTelegram"/> containing raw hex fields.</returns>
    private static EepDecodedTelegram BuildGenericRadio(
        string protocol, EnOceanRorg rorg, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        // Populate basic RORG, raw hex payload, and status fields for inspection.
        var fields = new List<EepFieldValue>
        {
            new("RORG", $"{rorg} (0x{(byte)rorg:X2})", string.Empty),
            new("Payload", Convert.ToHexString(payload), "hex"),
            new("Status", $"0x{status:X2}", string.Empty)
        };

        return CreateRadioResult(protocol, rorg, profileId ?? $"{(byte)rorg:X2}-00-00", rorg.ToString(),
            senderHex, destHex, status, rssiDbm, false, null,
            $"{protocol} {rorg} · {Convert.ToHexString(payload)}", fields);
    }

    /// <summary>
    /// Shared factory helper that appends RSSI (when available) to <paramref name="fields"/> and constructs
    /// an <see cref="EepDecodedTelegram"/>.
    /// </summary>
    /// <remarks>
    /// Centralizes construction of <see cref="EepDecodedTelegram"/> so every RORG decoder populates
    /// consistent metadata fields and RSSI telemetry.
    /// </remarks>
    /// <param name="protocol">Protocol label (<c>"ERP1"</c> or <c>"ERP2"</c>).</param>
    /// <param name="rorg">The telegram's RORG family.</param>
    /// <param name="profileId">Resolved EEP profile code.</param>
    /// <param name="profileTitle">Human-readable profile title.</param>
    /// <param name="senderHex">Sender radio ID in hex.</param>
    /// <param name="destHex">Destination radio ID in hex.</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="rssiDbm">Optional signal strength in dBm.</param>
    /// <param name="isTeachIn">Whether this packet is a Teach-In pairing frame.</param>
    /// <param name="learnedProfileId">Learned EEP profile ID if Teach-In succeeded; otherwise <c>null</c>.</param>
    /// <param name="summary">One-line summary string.</param>
    /// <param name="fields">List of decoded field values (RSSI will be appended if present).</param>
    /// <returns>A newly constructed <see cref="EepDecodedTelegram"/>.</returns>
    private static EepDecodedTelegram CreateRadioResult(
        string protocol,
        EnOceanRorg rorg,
        string profileId,
        string profileTitle,
        string senderHex,
        string destHex,
        byte status,
        int? rssiDbm,
        bool isTeachIn,
        string? learnedProfileId,
        string summary,
        List<EepFieldValue> fields)
    {
        // Append signal strength as a standard field whenever the dongle reported an RSSI value.
        if (rssiDbm.HasValue)
            fields.Add(new("RSSI", rssiDbm.Value.ToString(CultureInfo.InvariantCulture), "dBm", rssiDbm.Value));

        // Assemble and return the immutable EepDecodedTelegram object.
        return new EepDecodedTelegram
        {
            Protocol = protocol,
            RorgHex = $"0x{(byte)rorg:X2}",
            RorgName = rorg.ToString(),
            ProfileId = profileId,
            ProfileTitle = profileTitle,
            SenderHex = senderHex,
            DestinationHex = destHex,
            RssiDbm = rssiDbm,
            StatusByte = status,
            IsTeachIn = isTeachIn,
            LearnedProfileId = learnedProfileId,
            Summary = summary,
            Fields = fields
        };
    }

    /// <summary>
    /// Encodes a UTE Teach-In Response (RORG 0xD4) for bidirectional actuator pairing.
    /// </summary>
    /// <remarks>
    /// Copies bytes 1..6 (channels, manufacturer ID, and EEP) from the incoming request and sets
    /// byte 0 to indicate bidirectional response with acceptance or rejection status.
    /// </remarks>
    /// <param name="teachInRequestPayload">The 7-byte UTE teach-in query payload received from the actuator.</param>
    /// <param name="accepted"><c>true</c> to accept pairing; <c>false</c> to reject it.</param>
    /// <returns>The 7-byte UTE response payload ready to transmit back to the device.</returns>
    public static byte[] BuildUteResponsePayload(byte[] teachInRequestPayload, bool accepted = true)
    {
        // Guard against null or truncated UTE request payloads.
        if (teachInRequestPayload is null || teachInRequestPayload.Length < 7)
            throw new ArgumentException("UTE request payload must be 7 bytes.", nameof(teachInRequestPayload));

        // Echo bytes 1..6 (channels, manufacturer ID, and EEP) unchanged from the incoming request.
        var resp = new byte[7];
        Buffer.BlockCopy(teachInRequestPayload, 0, resp, 0, 7);
        // Bit 7: Bidirectional (1), Bit 6: Response (0), Bits 5..4: 01 = Accepted / 00 = Not accepted, Bits 3..0: CMD = 0x1 (Response)
        resp[0] = (byte)(0x81 | (accepted ? 0x10 : 0x00));
        return resp;
    }

    /// <summary>
    /// Encodes a D2-01 Actuator Set Output (CMD 0x01) payload for turning EnOcean smart plugs/dimmers ON or OFF.
    /// </summary>
    /// <remarks>
    /// Packs the command ID, 3-bit dimming ramp speed, 5-bit channel number, and clamped 0..100% output level
    /// into the 3-byte <c>D2-01</c> VLD frame format.
    /// </remarks>
    /// <param name="channel">Target output channel (0..31; 30 targets all channels on some actuators).</param>
    /// <param name="outputPercent">Desired output level (0 = OFF, 1..100 = ON / dim %).</param>
    /// <param name="dimValue">Dimming ramp speed code (0..7, packed into the upper 3 bits of byte 1).</param>
    /// <returns>The 3-byte <c>D2-01</c> VLD command payload.</returns>
    public static byte[] BuildD201SetOutputPayload(byte channel, byte outputPercent, byte dimValue = 0)
    {
        // Build the 3-byte VLD Set Output command payload.
        return new byte[]
        {
            0x01, // CMD 0x01: Actuator Set Output
            // Pack 3-bit dimValue into bits 7..5 and 5-bit channel into bits 4..0.
            (byte)(((dimValue & 0x07) << 5) | (channel & 0x1F)),
            // Clamp percentage to 0..100% so out-of-range inputs cannot corrupt the VLD frame.
            (byte)Math.Clamp((int)outputPercent, 0, 100)
        };
    }

    /// <summary>
    /// Normalizes a hexadecimal ID string by removing spaces, hyphens, and colons and converting to uppercase.
    /// </summary>
    /// <remarks>
    /// Allows sender IDs entered in different display formats (such as <c>"01:A2:B3:C4"</c> or
    /// <c>"01 A2 B3 C4"</c>) to resolve to the same dictionary key.
    /// </remarks>
    /// <param name="hex">The raw hexadecimal string to normalize.</param>
    /// <returns>A compact uppercase hex string with separators removed.</returns>
    private static string NormalizeHex(string hex) =>
        hex.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim().ToUpperInvariant();
}
