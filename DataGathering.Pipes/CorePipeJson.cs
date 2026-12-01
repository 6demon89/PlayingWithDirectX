// ============================================================================
// File: CorePipeJson.cs
// Role: Static JSON serialization and envelope helper (`CorePipeJson`) used by
//       both CoreService and pipe clients to encode/decode PipeEnvelope messages.
//
// How Named Pipes IPC works in this solution:
//   Windows Named Pipes move plain UTF-8 text, not live C# objects. Think of
//   CorePipeJson as the shared packing/unpacking station at both ends of the
//   pipe: it uses identical camelCase JSON rules (`Options`) to pack outgoing
//   requests, success/error responses, and push events into JSON text, and to
//   unpack incoming JSON envelopes and strongly typed DTO payloads.
//
// C# keywords used in this file:
//   `public static class` (a helper utility class with no instances),
//   `static readonly` (initialized once at startup and reused safely across
//   threads), generic `&lt;T&gt;` (works with any DTO type), nullable `?` (may
//   return null when payload/JSON is missing), and `=>` (expression-bodied
//   one-line methods).
// ============================================================================

using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataGathering.Pipes;

/// <summary>
/// Helper class providing consistent JSON serialization and deserialization for <see cref="PipeEnvelope"/>
/// messages sent between CoreService and pipe clients.
/// </summary>
public static class CorePipeJson
{
    /// <summary>
    /// Shared <see cref="JsonSerializerOptions"/> configured once (<c>static readonly</c>) for camelCase
    /// JSON property names, case-insensitive reading, and omitting <c>null</c> fields to keep messages compact.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Converts a <see cref="PipeEnvelope"/> object into a compact JSON string ready to send over the pipe.
    /// </summary>
    /// <param name="envelope">The envelope to serialize.</param>
    /// <returns>The JSON string representation of <paramref name="envelope"/>.</returns>
    public static string SerializeEnvelope(PipeEnvelope envelope) =>
        JsonSerializer.Serialize(envelope, Options);

    /// <summary>
    /// Parses a JSON string received from the pipe back into a <see cref="PipeEnvelope"/>,
    /// returning <c>null</c> if the input string is empty or whitespace.
    /// </summary>
    /// <param name="json">The raw JSON text received over the pipe.</param>
    /// <returns>The deserialized <see cref="PipeEnvelope"/>, or <c>null</c> if blank/null.</returns>
    public static PipeEnvelope? DeserializeEnvelope(string json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<PipeEnvelope>(json, Options);

    /// <summary>
    /// Builds and serializes a request <see cref="PipeEnvelope"/> with a correlation ID and optional typed payload.
    /// The generic type parameter <c>&lt;T&gt;</c> lets callers pass any DTO type as <paramref name="payload"/>.
    /// </summary>
    /// <typeparam name="T">Type of the request payload DTO.</typeparam>
    /// <param name="action">The action name (from <see cref="PipeActions"/>).</param>
    /// <param name="correlationId">Unique ID to match the eventual response back to this request.</param>
    /// <param name="payload">Optional request DTO (or <c>null</c> if the action needs no parameters).</param>
    /// <param name="serialNumber">Optional target dongle serial number.</param>
    /// <returns>A serialized JSON string ready to transmit over the Named Pipe.</returns>
    public static string CreateRequest<T>(string action, string correlationId, T? payload, string? serialNumber = null)
    {
        // Construct the envelope; if payload is non-null, convert it into a JsonElement so it embeds cleanly.
        var env = new PipeEnvelope
        {
            Action = action,
            CorrelationId = correlationId,
            SerialNumber = serialNumber,
            Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, Options),
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Builds and serializes a successful response <see cref="PipeEnvelope"/> echoing the caller's
    /// <paramref name="correlationId"/>.
    /// </summary>
    /// <typeparam name="T">Type of the response payload DTO.</typeparam>
    /// <param name="action">The action name being answered.</param>
    /// <param name="correlationId">The request's correlation ID so the client can wake the matching waiter.</param>
    /// <param name="payload">Optional result DTO to return to the caller.</param>
    /// <param name="serialNumber">Optional dongle serial number related to the response.</param>
    /// <returns>A serialized JSON string representing the success response.</returns>
    public static string CreateSuccessResponse<T>(string action, string? correlationId, T? payload, string? serialNumber = null)
    {
        // Populate Success = true and serialize any non-null payload into a JsonElement.
        var env = new PipeEnvelope
        {
            Action = action,
            CorrelationId = correlationId,
            SerialNumber = serialNumber,
            Success = true,
            Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, Options),
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Builds and serializes a failure response <see cref="PipeEnvelope"/> with <c>Success = false</c>
    /// and a descriptive <paramref name="error"/> message.
    /// </summary>
    /// <param name="action">The action name that failed.</param>
    /// <param name="correlationId">The request's correlation ID so the client receives the error.</param>
    /// <param name="error">Human-readable description of what failed.</param>
    /// <param name="serialNumber">Optional dongle serial number associated with the failure.</param>
    /// <returns>A serialized JSON string representing the error response.</returns>
    public static string CreateErrorResponse(string action, string? correlationId, string error, string? serialNumber = null)
    {
        // Mark Success = false and attach the error message without a payload.
        var env = new PipeEnvelope
        {
            Action = action,
            CorrelationId = correlationId,
            SerialNumber = serialNumber,
            Success = false,
            Error = error,
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Builds and serializes an unsolicited push-event <see cref="PipeEnvelope"/> (with no correlation ID)
    /// sent from CoreService to subscribed clients.
    /// </summary>
    /// <typeparam name="T">Type of the event payload DTO.</typeparam>
    /// <param name="eventAction">The event action constant (starting with <c>"event."</c>).</param>
    /// <param name="payload">The event data DTO to broadcast.</param>
    /// <param name="serialNumber">Optional dongle serial number that originated the event.</param>
    /// <returns>A serialized JSON string representing the push event.</returns>
    public static string CreateEvent<T>(string eventAction, T payload, string? serialNumber = null)
    {
        // Push events have no CorrelationId because they are not answers to a specific client request.
        var env = new PipeEnvelope
        {
            Action = eventAction,
            SerialNumber = serialNumber,
            Success = true,
            Payload = JsonSerializer.SerializeToElement(payload, Options),
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Extracts and deserializes the inner <see cref="PipeEnvelope.Payload"/> JSON into the strongly typed
    /// DTO <typeparamref name="T"/>, returning <c>default</c> (<c>null</c>) if the payload is missing or JSON null.
    /// </summary>
    /// <typeparam name="T">Target C# DTO type to deserialize the payload into.</typeparam>
    /// <param name="envelope">The received <see cref="PipeEnvelope"/> containing a <see cref="JsonElement"/> payload.</param>
    /// <returns>An instance of <typeparamref name="T"/>, or <c>default</c> if the payload is absent or null.</returns>
    public static T? ReadPayload<T>(PipeEnvelope envelope)
    {
        // Guard clause: return default(T) (null for classes) if no JSON payload is present.
        if (envelope.Payload is null || envelope.Payload.Value.ValueKind == JsonValueKind.Null)
            return default;
        // Deserialize the JsonElement directly into the requested DTO type using the shared JSON options.
        return envelope.Payload.Value.Deserialize<T>(Options);
    }
}
