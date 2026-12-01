// =============================================================================
// File: ICsvExportService.cs
// Layer: WPF Services (CSV File Export Contract)
// Purpose:
//   Defines the ICsvExportService interface (contract) for exporting BLE or
//   EnOcean telegram logs to a comma-separated values (CSV) file. Keeping this
//   interface separate from its WPF SaveFileDialog implementation lets
//   ViewModels export files without tightly coupling to Windows UI dialogs
//   (making unit testing with fake exporters easy).
// C# keywords used:
//   - "public interface": defines a contract of methods that any concrete
//     exporter class must implement.
//   - "Task<string?>": represents an asynchronous operation that eventually
//     produces a nullable string (the saved file path, or null if canceled).
//   - "CancellationToken": allows callers to cancel a long disk write safely.
// =============================================================================

using DataGathering.WPF.Models;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for exporting BLE or EnOcean telegram logs to a comma-separated values (CSV) file.
/// </summary>
/// <remarks>
/// Implementations are expected to capture any live-collection snapshots safely on the caller
/// thread before performing disk I/O asynchronously so background updates do not cause race conditions.
/// </remarks>
public interface ICsvExportService
{
    /// <summary>
    /// Prompts the user for a destination path and exports BLE telegram log entries as CSV.
    /// </summary>
    /// <param name="collection">The indexed collection of decoded BLE log entries to export.</param>
    /// <param name="cancellationToken">Optional token to cancel file writing mid-export.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> resolving to the saved file path, or <c>null</c> if the collection is empty
    /// or the user canceled the Save dialog.
    /// </returns>
    Task<string?> ExportBleTelegramsAsync(
        IndexedLogCollection<LoggedTelegramEntry> collection,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Prompts the user for a destination path and exports EnOcean telegram table rows as CSV.
    /// </summary>
    /// <param name="rows">The read-only list of EnOcean telegram rows currently shown to the user.</param>
    /// <param name="cancellationToken">Optional token to cancel file writing mid-export.</param>
    /// <returns>
    /// A <see cref="Task{TResult}"/> resolving to the saved file path, or <c>null</c> if there are no rows
    /// or the user canceled the Save dialog.
    /// </returns>
    Task<string?> ExportEnOceanTelegramsAsync(
        IReadOnlyList<EnOceanTelegramRow> rows,
        CancellationToken cancellationToken = default);
}
