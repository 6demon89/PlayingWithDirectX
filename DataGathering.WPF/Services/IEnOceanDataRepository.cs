// =============================================================================
// File: IEnOceanDataRepository.cs
// Layer: WPF Services (EnOcean Data Access Contract)
// Purpose:
//   Defines the repository interface for EnOcean USB/UART telemetry and sender
//   configuration: reading raw UART chunks recorded from FTDI dongles and
//   saving/loading per-sender aliases, EEP profiles, and selection checkboxes.
// =============================================================================

using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for reading persisted EnOcean UART telemetry chunks and managing EnOcean sender configurations
/// (friendly aliases, EnOcean Equipment Profiles / EEP overrides, and chart filter selection flags).
/// </summary>
/// <remarks>
/// Implements <see cref="IDisposable"/> so implementations holding database locks or connections can release
/// resources cleanly on shutdown.
/// </remarks>
public interface IEnOceanDataRepository : IDisposable
{
    /// <summary>
    /// Gets the file path to the primary SQLite telemetry database.
    /// </summary>
    string DatabasePath { get; }

    /// <summary>
    /// Asynchronously loads all saved EnOcean sender configurations (aliases, EEP overrides, and selection states).
    /// </summary>
    /// <param name="cancellationToken">Optional token to cancel the database read.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> returning a read-only list of <see cref="EnOceanSenderConfigRecord"/> entries.
    /// </returns>
    Task<IReadOnlyList<EnOceanSenderConfigRecord>> GetAllSenderConfigsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously inserts or updates ("upserts") a sender's configuration while enforcing 1-to-1 alias uniqueness.
    /// </summary>
    /// <param name="config">The sender configuration record to save.</param>
    /// <param name="cancellationToken">Optional token to cancel the database write.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> returning a <see cref="SenderAliasSaveResult"/> indicating whether the save succeeded
    /// or failed due to a duplicate alias conflict.
    /// </returns>
    Task<SenderAliasSaveResult> UpsertSenderConfigAsync(
        EnOceanSenderConfigRecord config,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously updates whether a single EnOcean sender is selected (checked) in the UI filter/chart view.
    /// </summary>
    /// <param name="senderId">The 8-hex-character EnOcean sender ID (e.g., <c>"0512AA01"</c>).</param>
    /// <param name="isSelected"><c>true</c> to include this sender in charts/views; <c>false</c> to hide it.</param>
    /// <param name="cancellationToken">Optional token to cancel the database update.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous save operation.</returns>
    Task UpdateSenderSelectionAsync(
        string senderId,
        bool isSelected,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously updates the selection state of multiple EnOcean senders in a single database transaction.
    /// </summary>
    /// <param name="selections">
    /// An <see cref="IReadOnlyDictionary{TKey, TValue}"/> mapping each sender ID (<c>string</c>) to its desired
    /// selected state (<c>bool</c>).
    /// </param>
    /// <param name="cancellationToken">Optional token to cancel the batch update.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous batch operation.</returns>
    Task UpdateSenderSelectionsBatchAsync(
        IReadOnlyDictionary<string, bool> selections,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously queries persisted raw UART byte chunks from SQLite for historical EnOcean ESP3 decoding.
    /// </summary>
    /// <param name="startUtcInclusive">
    /// Optional inclusive UTC start timestamp (<c>null</c> means no lower time bound).
    /// </param>
    /// <param name="endUtcExclusive">
    /// Optional exclusive UTC end timestamp (<c>null</c> means no upper time bound).
    /// </param>
    /// <param name="maxRows">
    /// Maximum number of database rows to fetch (defaults to <c>50_000</c>; underscores in C# number literals are
    /// purely visual digit separators).
    /// </param>
    /// <param name="cancellationToken">Optional token to cancel the query.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> returning chronologically ordered <see cref="StoredUartChunk"/> records.
    /// </returns>
    Task<IReadOnlyList<StoredUartChunk>> GetStoredUartChunksAsync(
        DateTime? startUtcInclusive,
        DateTime? endUtcExclusive,
        int maxRows = 50_000,
        CancellationToken cancellationToken = default);
}

