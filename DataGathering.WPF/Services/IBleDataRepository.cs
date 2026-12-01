// =============================================================================
// File: IBleDataRepository.cs
// Layer: WPF Services (Data Access Contract)
// Purpose:
//   Defines the interface (contract) for reading Bluetooth Low Energy (BLE)
//   sensor advertisements stored by the background data-gathering service.
//   ViewModels depend on this interface rather than a concrete SQLite class,
//   making it easy to swap in fake/mock repositories during testing.
// =============================================================================

using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for querying stored Bluetooth Low Energy (BLE) advertisement packets from a data store (such as SQLite).
/// </summary>
/// <remarks>
/// An <c>interface</c> defines what methods and properties a class must provide without containing the actual code.
/// Inheriting <see cref="IDisposable"/> means any implementation can hold unmanaged resources (like database locks or
/// connections) that must be cleaned up by calling <c>Dispose()</c> when the repository is no longer needed.
/// </remarks>
public interface IBleDataRepository : IDisposable
{
    /// <summary>
    /// Gets the full file system path to the underlying database file used by this repository.
    /// </summary>
    /// <remarks>
    /// <c>{ get; }</c> declares a read-only property: callers can read the path, but cannot reassign it.
    /// </remarks>
    string DatabasePath { get; }

    /// <summary>
    /// Asynchronously fetches the highest primary-key <c>Id</c> currently recorded in the BLE advertisement table.
    /// </summary>
    /// <param name="cancellationToken">
    /// Optional <see cref="CancellationToken"/> that lets the caller cancel the database query early (for example,
    /// when the user closes the window). <c>= default</c> means callers may omit this argument.
    /// </param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> representing ongoing asynchronous work that resolves to the largest existing
    /// advertisement ID, or <c>0</c> if the table is empty.
    /// </returns>
    Task<int> GetMaxAdvertisementIdAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously queries a filtered, ordered list of stored BLE advertisement projections.
    /// </summary>
    /// <param name="startInclusive">
    /// Optional lower timestamp bound (the <c>?</c> on <c>DateTime?</c> means nullable, so <c>null</c> means no start limit).
    /// When provided, only rows received at or after this time are returned.
    /// </param>
    /// <param name="endExclusive">
    /// Optional upper timestamp bound (<c>null</c> means no end limit). When provided, only rows strictly before this time are returned.
    /// </param>
    /// <param name="afterIdExclusive">
    /// Optional incremental polling cursor (<c>null</c> to start from the beginning). Only rows with <c>Id &gt; afterIdExclusive</c> are returned.
    /// </param>
    /// <param name="maxIdInclusive">
    /// Upper ID cap ensuring a snapshot read does not mix in rows written mid-query.
    /// </param>
    /// <param name="cancellationToken">
    /// Optional token to cancel the asynchronous query.
    /// </param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> resolving to an <see cref="IReadOnlyList{T}"/> (a list callers can read and iterate over,
    /// but not modify) of <see cref="BleAdvertisementProjection"/> records.
    /// </returns>
    Task<IReadOnlyList<BleAdvertisementProjection>> GetAdvertisementsAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken = default);
}

