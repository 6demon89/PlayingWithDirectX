// ============================================================================
// File: ProtocolDefinitionLoader.cs
// Role: Reads, validates, saves, and auto-discovers `.protocol.json` files
//       on disk, turning JSON text into strongly-typed ProtocolDefinition
//       objects and providing shared hex-string cleanup helpers.
// ============================================================================

using System.Text.Json;
using System.Text.Json.Serialization;

namespace UARTLib.Protocols;

/// <summary>
/// Loads, validates, serializes, and discovers <see cref="ProtocolDefinition"/> JSON files.
/// Declared <c>public static class</c>: holds shared utility methods and configuration without needing an instance.
/// </summary>
public static class ProtocolDefinitionLoader
{
    // Constant profile IDs ("const string") baked in at compile time for built-in protocol JSON files.
    /// <summary>Default EnOcean Dolphin ESP3 protocol profile ID.</summary>
    public const string DefaultBuiltInProfileId = "enocean-dolphin-esp3";
    /// <summary>EnOcean Dolphin non-ERP protocol profile ID.</summary>
    public const string NonErpBuiltInProfileId = "enocean-dolphin-non-erp";
    /// <summary>Generic AT-command UART protocol profile ID.</summary>
    public const string GenericAtBuiltInProfileId = "generic-at-uart";

    /// <summary>
    /// Shared <c>System.Text.Json</c> serializer settings configured for friendly camelCase JSON,
    /// case-insensitive matching, JSON comments/trailing commas, pretty-printing, and omitting null fields.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // Lazy<T> defers loading the default JSON file from disk until the first time "Default" is accessed,
    // and caches that single instance in a thread-safe way.
    private static readonly Lazy<ProtocolDefinition> LazyDefault = new(() => LoadBuiltIn(DefaultBuiltInProfileId));

    /// <summary>
    /// Default built-in protocol profile (<c>enocean-dolphin-esp3.protocol.json</c>).
    /// </summary>
    public static ProtocolDefinition Default => LazyDefault.Value;

    /// <summary>
    /// Full path to the <c>Protocols</c> folder next to the compiled application executable.
    /// </summary>
    public static string DefaultProtocolsDirectory =>
        Path.Combine(AppContext.BaseDirectory, "Protocols");

    /// <summary>
    /// Reads a protocol JSON file from <paramref name="path"/>, parses it, and validates its rules.
    /// </summary>
    /// <param name="path">Absolute or relative path to the JSON file.</param>
    /// <returns>The validated <see cref="ProtocolDefinition"/>.</returns>
    public static ProtocolDefinition LoadFromFile(string path)
    {
        // Guard clauses: fail immediately with clear exceptions if path is blank or file does not exist.
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Protocol file path cannot be empty.", nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException($"Protocol JSON file not found: {path}", path);

        // Read the entire file into memory as a string and delegate parsing + validation to LoadFromJson.
        string json = File.ReadAllText(path);
        return LoadFromJson(json);
    }

    /// <summary>
    /// Deserializes a JSON string into a <see cref="ProtocolDefinition"/> and validates all required fields.
    /// </summary>
    /// <param name="json">Raw JSON text.</param>
    /// <returns>The validated <see cref="ProtocolDefinition"/>.</returns>
    public static ProtocolDefinition LoadFromJson(string json)
    {
        // Guard clause: reject empty JSON input before calling the parser.
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException("Protocol JSON content cannot be empty.", nameof(json));

        // Deserialize JSON text into C# objects; "??" (null-coalescing operator) throws if JSON was literally "null".
        var def = JsonSerializer.Deserialize<ProtocolDefinition>(json, JsonOptions)
            ?? throw new InvalidDataException("Failed to deserialize ProtocolDefinition from JSON.");

        // Ensure UART settings, framing fields, and command IDs are valid before returning.
        ValidateOrThrow(def);
        return def;
    }

    /// <summary>
    /// Converts a <see cref="ProtocolDefinition"/> back into formatted JSON text.
    /// </summary>
    /// <param name="definition">Protocol definition object to serialize.</param>
    /// <returns>Indented JSON string.</returns>
    public static string SerializeToJson(ProtocolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return JsonSerializer.Serialize(definition, JsonOptions);
    }

    /// <summary>
    /// Validates <paramref name="definition"/> and writes it as formatted JSON to <paramref name="path"/>,
    /// creating parent directories if they do not exist yet.
    /// </summary>
    /// <param name="definition">Protocol definition to save.</param>
    /// <param name="path">Destination file path.</param>
    public static void SaveToFile(ProtocolDefinition definition, string path)
    {
        // Guard clauses: verify inputs and validate the definition before touching the disk.
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Target file path cannot be empty.", nameof(path));

        ValidateOrThrow(definition);
        // Ensure the parent directory exists before writing the file ("string?" means GetDirectoryName may return null).
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(path, SerializeToJson(definition));
    }

    /// <summary>
    /// Loads a built-in protocol profile by its ID from <see cref="DefaultProtocolsDirectory"/>.
    /// </summary>
    /// <param name="profileId">Profile ID such as "enocean-dolphin-esp3".</param>
    /// <returns>The loaded and validated <see cref="ProtocolDefinition"/>.</returns>
    public static ProtocolDefinition LoadBuiltIn(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileId));

        // Look up the matching file path on disk; "is not null" is C# pattern matching for a non-null value.
        string? resolvedPath = ResolveBuiltInPath(profileId);
        if (resolvedPath is not null)
            return LoadFromFile(resolvedPath);

        throw new FileNotFoundException(
            $"Built-in protocol profile '{profileId}' was not found in '{DefaultProtocolsDirectory}'.");
    }

    /// <summary>
    /// Searches <see cref="DefaultProtocolsDirectory"/> for a JSON file matching <paramref name="profileId"/>
    /// either by conventional filename or by inspecting each file's <c>Id</c> property.
    /// </summary>
    /// <param name="profileId">Protocol profile ID or filename.</param>
    /// <returns>Full path to the matching file, or <c>null</c> if not found.</returns>
    public static string? ResolveBuiltInPath(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return null;

        string dir = DefaultProtocolsDirectory;
        if (!Directory.Exists(dir))
            return null;

        // First check predictable file naming patterns to avoid parsing every file in the directory.
        string[] candidates =
        {
            Path.Combine(dir, $"{profileId}.protocol.json"),
            Path.Combine(dir, $"{profileId}.json"),
            Path.Combine(dir, profileId)
        };

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        // Fallback: scan every .json file in the Protocols folder and match by its internal Id field.
        foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var def = LoadFromFile(file);
                if (string.Equals(def.Id, profileId, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
            catch
            {
                // Ignore malformed or unrelated JSON files while scanning for a matching profile ID.
            }
        }

        return null;
    }

    /// <summary>
    /// Discovers all valid protocol JSON files inside <paramref name="directory"/> (or the default <c>Protocols</c> folder).
    /// Returns a read-only list of value tuples pairing each file path with its parsed definition.
    /// </summary>
    /// <param name="directory">Optional folder path; defaults to <see cref="DefaultProtocolsDirectory"/>.</param>
    /// <returns>Sorted list of discovered <c>(FilePath, Definition)</c> pairs.</returns>
    public static IReadOnlyList<(string FilePath, ProtocolDefinition Definition)> DiscoverProfiles(string? directory = null)
    {
        string dir = string.IsNullOrWhiteSpace(directory) ? DefaultProtocolsDirectory : directory;
        if (!Directory.Exists(dir))
            return Array.Empty<(string, ProtocolDefinition)>();

        var results = new List<(string FilePath, ProtocolDefinition Definition)>();
        // Enumerate and sort *.json files alphabetically using a lambda "f => f".
        foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var def = LoadFromFile(file);
                results.Add((file, def));
            }
            catch
            {
                // Skip invalid files during discovery; explicit LoadFromFile surfaces exact validation errors.
            }
        }

        return results;
    }

    /// <summary>
    /// Checks a <see cref="ProtocolDefinition"/> for structural and logical errors
    /// (missing IDs, invalid UART settings, incomplete framing config, duplicate command IDs).
    /// </summary>
    /// <param name="definition">Definition to validate (may be null).</param>
    /// <returns>A list of human-readable error messages; empty when valid.</returns>
    public static IReadOnlyList<string> Validate(ProtocolDefinition? definition)
    {
        var errors = new List<string>();
        // If the entire object is null, record the error and stop early to avoid NullReferenceException.
        if (definition is null)
        {
            errors.Add("ProtocolDefinition cannot be null.");
            return errors;
        }

        // Validate top-level identity fields.
        if (string.IsNullOrWhiteSpace(definition.Id))
            errors.Add("Protocol 'id' is required.");

        if (string.IsNullOrWhiteSpace(definition.Name))
            errors.Add("Protocol 'name' is required.");

        // Validate that the communication section exists before inspecting nested properties.
        if (definition.Communication is null)
        {
            errors.Add("Protocol 'communication' section is required.");
            return errors;
        }

        // Validate physical UART settings (baud rate > 0, 7 or 8 data bits, 1 or 2 stop bits).
        if (definition.Communication.Uart.BaudRate == 0)
            errors.Add("UART baudRate must be greater than 0.");

        if (definition.Communication.Uart.DataBits is not (7 or 8))
            errors.Add("UART dataBits must be 7 or 8.");

        if (definition.Communication.Uart.StopBits is not (1 or 2))
            errors.Add("UART stopBits must be 1 or 2.");

        // Validate framing configuration according to the selected ProtocolFramingMode.
        var framing = definition.Communication.Framing;
        if (framing.MaxPayloadLength <= 0)
            errors.Add("Framing maxPayloadLength must be positive.");

        switch (framing.Mode)
        {
            case ProtocolFramingMode.SyncLengthCrc:
                // Sync+Length+CRC mode needs valid sync byte(s), positive header size, and at least one length field.
                if (!TryParseHex(framing.SyncBytesHex, out byte[] syncBytes) || syncBytes.Length == 0)
                    errors.Add("SyncLengthCrc framing requires valid non-empty syncBytesHex.");
                if (framing.HeaderLength <= 0)
                    errors.Add("SyncLengthCrc framing requires headerLength > 0.");
                if (framing.DataLengthField is null && framing.OptionalLengthField is null)
                    errors.Add("SyncLengthCrc framing requires dataLengthField or optionalLengthField.");
                break;

            case ProtocolFramingMode.LengthPrefixed:
                // Length-prefixed mode needs a positive header size and a DataLengthField slice.
                if (framing.HeaderLength <= 0 || framing.DataLengthField is null)
                    errors.Add("LengthPrefixed framing requires headerLength > 0 and dataLengthField.");
                break;

            case ProtocolFramingMode.Delimiter:
                // Delimiter mode needs non-empty delimiter hex (e.g., "0D0A").
                if (!TryParseHex(framing.DelimiterHex, out byte[] delim) || delim.Length == 0)
                    errors.Add("Delimiter framing requires valid non-empty delimiterHex.");
                break;

            case ProtocolFramingMode.FixedLength:
                // Fixed-length mode needs a positive frame byte count.
                if (framing.FixedFrameLength <= 0)
                    errors.Add("FixedLength framing requires fixedFrameLength > 0.");
                break;
        }

        // If startup probing is required, at least one probe step must be configured.
        if (definition.Identification.RequireProbeSuccess && definition.Identification.Probes.Count == 0)
            errors.Add("Identification requires probe success but defines no probes.");

        // Ensure every command has a non-empty, unique ID (HashSet.Add returns false on duplicates).
        var seenCommandIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in definition.Commands)
        {
            if (string.IsNullOrWhiteSpace(cmd.Id))
            {
                errors.Add("Every command must have a non-empty 'id'.");
                continue;
            }
            if (!seenCommandIds.Add(cmd.Id))
                errors.Add($"Duplicate command id '{cmd.Id}'.");
        }

        return errors;
    }

    /// <summary>
    /// Runs <see cref="Validate"/> and throws an <see cref="InvalidDataException"/> if any errors are found.
    /// </summary>
    /// <param name="definition">Protocol definition to validate.</param>
    public static void ValidateOrThrow(ProtocolDefinition definition)
    {
        var errors = Validate(definition);
        if (errors.Count > 0)
            throw new InvalidDataException($"Invalid protocol definition: {string.Join("; ", errors)}");
    }

    /// <summary>
    /// Attempts to parse a hex string (spaces/dashes/colons allowed) into a byte array.
    /// Declared <c>internal</c> so other classes inside <c>UARTLib</c> can call it.
    /// </summary>
    /// <param name="hex">Hexadecimal string (null/whitespace yields an empty array and returns <c>true</c>).</param>
    /// <param name="bytes">Output byte array populated on success.</param>
    /// <returns><c>true</c> if valid hex (or empty); <c>false</c> if odd length or invalid characters.</returns>
    internal static bool TryParseHex(string? hex, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(hex))
            return true;

        string cleaned = CleanHex(hex);
        // Bitwise check "(cleaned.Length & 1) != 0": valid hex has 2 characters per byte, so odd length is invalid.
        if ((cleaned.Length & 1) != 0)
            return false;

        try
        {
            bytes = Convert.FromHexString(cleaned);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Parses a hex string into a byte array, returning an empty array if <paramref name="hex"/> is null or blank.
    /// Throws <see cref="FormatException"/> if non-empty text contains invalid hex characters.
    /// </summary>
    /// <param name="hex">Hexadecimal text.</param>
    /// <returns>Decoded byte array.</returns>
    internal static byte[] ParseHexOrEmpty(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Array.Empty<byte>();
        return Convert.FromHexString(CleanHex(hex));
    }

    /// <summary>
    /// Strips common visual separators (spaces, hyphens, colons) from a hex string so it can be parsed cleanly.
    /// </summary>
    /// <param name="hex">Raw hex text such as "55 00-07:07".</param>
    /// <returns>Compact hex text such as "55000707", or empty string if null/blank.</returns>
    internal static string CleanHex(string? hex) =>
        string.IsNullOrWhiteSpace(hex)
            ? string.Empty
            : hex.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim();
}

