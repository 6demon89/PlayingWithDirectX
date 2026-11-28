using System.Text.Json;
using System.Text.Json.Serialization;

namespace UARTLib.Protocols;

/// <summary>
/// Loads, validates, serializes, and discovers <see cref="ProtocolDefinition"/> JSON files.
/// </summary>
public static class ProtocolDefinitionLoader
{
    public const string DefaultBuiltInProfileId = "enocean-dolphin-esp3";
    public const string NonErpBuiltInProfileId = "enocean-dolphin-non-erp";
    public const string GenericAtBuiltInProfileId = "generic-at-uart";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Lazy<ProtocolDefinition> LazyDefault = new(() => LoadBuiltIn(DefaultBuiltInProfileId));

    /// <summary>
    /// Default built-in protocol profile (<c>enocean-dolphin-esp3.protocol.json</c>).
    /// </summary>
    public static ProtocolDefinition Default => LazyDefault.Value;

    public static string DefaultProtocolsDirectory =>
        Path.Combine(AppContext.BaseDirectory, "Protocols");

    public static ProtocolDefinition LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Protocol file path cannot be empty.", nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException($"Protocol JSON file not found: {path}", path);

        string json = File.ReadAllText(path);
        return LoadFromJson(json);
    }

    public static ProtocolDefinition LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException("Protocol JSON content cannot be empty.", nameof(json));

        var def = JsonSerializer.Deserialize<ProtocolDefinition>(json, JsonOptions)
            ?? throw new InvalidDataException("Failed to deserialize ProtocolDefinition from JSON.");

        ValidateOrThrow(def);
        return def;
    }

    public static string SerializeToJson(ProtocolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return JsonSerializer.Serialize(definition, JsonOptions);
    }

    public static void SaveToFile(ProtocolDefinition definition, string path)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Target file path cannot be empty.", nameof(path));

        ValidateOrThrow(definition);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(path, SerializeToJson(definition));
    }

    public static ProtocolDefinition LoadBuiltIn(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileId));

        string? resolvedPath = ResolveBuiltInPath(profileId);
        if (resolvedPath is not null)
            return LoadFromFile(resolvedPath);

        throw new FileNotFoundException(
            $"Built-in protocol profile '{profileId}' was not found in '{DefaultProtocolsDirectory}'.");
    }

    public static string? ResolveBuiltInPath(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return null;

        string dir = DefaultProtocolsDirectory;
        if (!Directory.Exists(dir))
            return null;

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
            }
        }

        return null;
    }

    /// <summary>
    /// Discovers all valid protocol JSON files inside <paramref name="directory"/> (or the default <c>Protocols</c> folder).
    /// </summary>
    public static IReadOnlyList<(string FilePath, ProtocolDefinition Definition)> DiscoverProfiles(string? directory = null)
    {
        string dir = string.IsNullOrWhiteSpace(directory) ? DefaultProtocolsDirectory : directory;
        if (!Directory.Exists(dir))
            return Array.Empty<(string, ProtocolDefinition)>();

        var results = new List<(string FilePath, ProtocolDefinition Definition)>();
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

    public static IReadOnlyList<string> Validate(ProtocolDefinition? definition)
    {
        var errors = new List<string>();
        if (definition is null)
        {
            errors.Add("ProtocolDefinition cannot be null.");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(definition.Id))
            errors.Add("Protocol 'id' is required.");

        if (string.IsNullOrWhiteSpace(definition.Name))
            errors.Add("Protocol 'name' is required.");

        if (definition.Communication is null)
        {
            errors.Add("Protocol 'communication' section is required.");
            return errors;
        }

        if (definition.Communication.Uart.BaudRate == 0)
            errors.Add("UART baudRate must be greater than 0.");

        if (definition.Communication.Uart.DataBits is not (7 or 8))
            errors.Add("UART dataBits must be 7 or 8.");

        if (definition.Communication.Uart.StopBits is not (1 or 2))
            errors.Add("UART stopBits must be 1 or 2.");

        var framing = definition.Communication.Framing;
        if (framing.MaxPayloadLength <= 0)
            errors.Add("Framing maxPayloadLength must be positive.");

        switch (framing.Mode)
        {
            case ProtocolFramingMode.SyncLengthCrc:
                if (!TryParseHex(framing.SyncBytesHex, out byte[] syncBytes) || syncBytes.Length == 0)
                    errors.Add("SyncLengthCrc framing requires valid non-empty syncBytesHex.");
                if (framing.HeaderLength <= 0)
                    errors.Add("SyncLengthCrc framing requires headerLength > 0.");
                if (framing.DataLengthField is null && framing.OptionalLengthField is null)
                    errors.Add("SyncLengthCrc framing requires dataLengthField or optionalLengthField.");
                break;

            case ProtocolFramingMode.LengthPrefixed:
                if (framing.HeaderLength <= 0 || framing.DataLengthField is null)
                    errors.Add("LengthPrefixed framing requires headerLength > 0 and dataLengthField.");
                break;

            case ProtocolFramingMode.Delimiter:
                if (!TryParseHex(framing.DelimiterHex, out byte[] delim) || delim.Length == 0)
                    errors.Add("Delimiter framing requires valid non-empty delimiterHex.");
                break;

            case ProtocolFramingMode.FixedLength:
                if (framing.FixedFrameLength <= 0)
                    errors.Add("FixedLength framing requires fixedFrameLength > 0.");
                break;
        }

        if (definition.Identification.RequireProbeSuccess && definition.Identification.Probes.Count == 0)
            errors.Add("Identification requires probe success but defines no probes.");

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

    public static void ValidateOrThrow(ProtocolDefinition definition)
    {
        var errors = Validate(definition);
        if (errors.Count > 0)
            throw new InvalidDataException($"Invalid protocol definition: {string.Join("; ", errors)}");
    }

    internal static bool TryParseHex(string? hex, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(hex))
            return true;

        string cleaned = CleanHex(hex);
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

    internal static byte[] ParseHexOrEmpty(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Array.Empty<byte>();
        return Convert.FromHexString(CleanHex(hex));
    }

    internal static string CleanHex(string? hex) =>
        string.IsNullOrWhiteSpace(hex)
            ? string.Empty
            : hex.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim();
}

