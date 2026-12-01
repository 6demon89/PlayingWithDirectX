// SharedChartMemoryLayout.cs: Internal binary wire-format specification and mutex/header validation helpers
// shared by `SharedChartDataWriter` and `SharedChartDataReader`.
// Think of it like the shared blueprint and security rulebook agreed upon by both the writer and reader processes:
// it specifies the exact byte offsets of the 24-byte header, the 116-byte point records, and how the named Mutex works.
// Fits in DataGathering.Charts.Ipc as an `internal static class` visible inside the `DataGathering.Charts` assembly.
// C# keywords used: `internal` (accessible only within this assembly), `static class` (non-instantiable helper container),
// `const` (compile-time constants), `checked` (overflow-safe multiplication), and nullable value type (`int?`).

using DataGathering.Charts.Models;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;

namespace DataGathering.Charts.Ipc;

/// <summary>
/// Internal binary protocol constants and mutex/validation helpers shared by
/// <see cref="SharedChartDataWriter"/> and <see cref="SharedChartDataReader"/>.
/// </summary>
/// <remarks>
/// Binary layout: 24-byte header (Magic, Version, Capacity, Count, Generation) followed by
/// 116-byte fixed records (<c>double X</c> + <c>float Y</c> + <c>int senderLen</c> + 64B UTF-8 sender +
/// <c>int postfixLen</c> + 32B UTF-8 postfix).
/// </remarks>
internal static class SharedChartMemoryLayout
{
    /// <summary>4-byte ASCII magic signature (<c>"DSCH"</c> = <c>0x44534348</c>) identifying valid chart shared memory.</summary>
    internal const uint Magic = 0x44534348;

    /// <summary>Binary layout version expected by both writer and reader.</summary>
    internal const int Version = 2;

    /// <summary>Byte offset of the 4-byte <see cref="Magic"/> field in the header.</summary>
    internal const int MagicOffset = 0;

    /// <summary>Byte offset of the 4-byte <see cref="Version"/> field in the header.</summary>
    internal const int VersionOffset = 4;

    /// <summary>Byte offset of the 4-byte maximum record capacity field in the header.</summary>
    internal const int CapacityOffset = 8;

    /// <summary>Byte offset of the 4-byte active point count field in the header.</summary>
    internal const int CountOffset = 12;

    /// <summary>Byte offset of the 8-byte monotonic snapshot generation counter in the header.</summary>
    internal const int GenerationOffset = 16;

    /// <summary>Total size in bytes of the fixed header before record 0 begins.</summary>
    internal const int HeaderSize = 24;

    /// <summary>Maximum UTF-8 byte budget reserved for <c>ChartItem.SenderID</c> per record.</summary>
    internal const int SenderIdBytes = 64;

    /// <summary>Maximum UTF-8 byte budget reserved for <c>ChartItem.LabelXPostfix</c> per record.</summary>
    internal const int LabelPostfixBytes = 32;

    /// <summary>Total fixed size in bytes of one serialized <see cref="ChartItem"/> record (8 + 4 + 4 + 64 + 4 + 32 = 116).</summary>
    internal const int RecordSize = 116;

    /// <summary>
    /// Validates that the shared-memory name is non-empty and capacity is strictly positive.
    /// </summary>
    /// <param name="name">Memory-mapped file name.</param>
    /// <param name="capacity">Maximum point capacity.</param>
    internal static void ValidateNameAndCapacity(string name, int capacity)
    {
        // Reject blank names and non-positive capacities immediately before touching OS APIs.
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A named shared-memory mapping is required.", nameof(name));
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
    }

    /// <summary>
    /// Computes the total byte size required for a mapping holding <paramref name="capacity"/> records,
    /// using <c>checked</c> arithmetic to catch integer overflow.
    /// </summary>
    /// <param name="capacity">Maximum number of points.</param>
    /// <returns>Total mapping size in bytes.</returns>
    internal static long GetMapSize(int capacity) => checked(HeaderSize + (long)capacity * RecordSize);

    /// <summary>
    /// Derives a safe, collision-resistant Windows <c>Local\</c> mutex name from <paramref name="mappingName"/>
    /// by hashing it with SHA-256 (avoiding invalid backslash characters in mutex names).
    /// </summary>
    /// <param name="mappingName">Original memory-mapped file name.</param>
    /// <returns>A valid Windows named mutex identifier.</returns>
    internal static string GetMutexName(string mappingName)
    {
        // Hash the arbitrary mapping name into fixed hex characters safe for Windows kernel object names.
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(mappingName));
        return $"Local\\DataGatheringChart-{Convert.ToHexString(hash)}";
    }

    /// <summary>
    /// Attempts to enter the cross-process <paramref name="mutex"/> within <paramref name="timeoutMs"/> milliseconds,
    /// treating an <see cref="AbandonedMutexException"/> (from a crashed previous process) as successfully acquired.
    /// </summary>
    /// <param name="mutex">The mutex to lock.</param>
    /// <param name="timeoutMs">Timeout in milliseconds.</param>
    /// <returns><c>true</c> if the current thread now owns the mutex; otherwise <c>false</c>.</returns>
    internal static bool TryAcquire(Mutex mutex, int timeoutMs)
    {
        try
        {
            return mutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            // If another process crashed while holding the mutex, .NET still grants ownership to us here.
            return true;
        }
    }

    /// <summary>
    /// Acquires <paramref name="mutex"/> with a 2-second default timeout during initialization.
    /// </summary>
    /// <param name="mutex">The mutex to lock.</param>
    internal static void Acquire(Mutex mutex) => TryAcquire(mutex, 2000);

    /// <summary>
    /// Verifies that the shared-memory header contains the expected magic signature, version number,
    /// and (optionally) capacity, throwing <see cref="InvalidDataException"/> on mismatch.
    /// </summary>
    /// <param name="view">Memory accessor positioned at the start of the mapping.</param>
    /// <param name="expectedCapacity">Optional capacity the caller requires, or <c>null</c> to accept any positive capacity.</param>
    /// <returns>The validated capacity stored in the header.</returns>
    internal static int ValidateHeader(MemoryMappedViewAccessor view, int? expectedCapacity)
    {
        // Confirm the 4-byte magic signature and format version match our protocol.
        if (view.ReadUInt32(MagicOffset) != Magic || view.ReadInt32(VersionOffset) != Version)
            throw new InvalidDataException("The shared-memory mapping is not a supported chart data mapping.");

        // Read the stored capacity and verify it is valid (and matches expectedCapacity when provided).
        int capacity = view.ReadInt32(CapacityOffset);
        if (capacity <= 0 || (expectedCapacity.HasValue && capacity != expectedCapacity.Value))
            throw new InvalidDataException("The shared chart mapping capacity does not match the requested capacity.");
        return capacity;
    }
}
