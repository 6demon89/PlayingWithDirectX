// =============================================================================
// File: WpfCsvExportService.cs
// Layer: WPF Services (CSV File Export Implementation)
// Purpose:
//   Implements ICsvExportService for the Windows WPF desktop application.
//   Prompts the user with a Windows Save File dialog, snapshots the current
//   BLE or EnOcean telegram rows on the UI thread, and writes an Excel-friendly
//   UTF-8 CSV file (with BOM and RFC 4180 escaping) on a background thread.
// C# keywords used:
//   - "public sealed class": a concrete class that cannot be subclassed.
//   - "async / await Task<string?>": runs disk writing off the UI thread so the
//     window never freezes during large exports.
//   - "using var": automatically closes and flushes the StreamWriter when the
//     scope ends, even if an exception or cancellation occurs.
// =============================================================================

using System.Globalization;
using System.IO;
using System.Text;
using DataGathering.WPF.Models;
using DataGathering.WPF.ViewModels;
using Microsoft.Win32;

namespace DataGathering.WPF.Services;

/// <summary>
/// WPF implementation of <see cref="ICsvExportService"/> using <see cref="SaveFileDialog"/> and background disk I/O.
/// </summary>
/// <remarks>
/// Emits a UTF-8 Byte Order Mark (BOM) so Microsoft Excel automatically detects degree symbols (°C)
/// and non-ASCII characters without garbling them.
/// </remarks>
public sealed class WpfCsvExportService : ICsvExportService
{
    /// <summary>
    /// Exports decoded BLE telegram entries to a user-selected CSV file.
    /// </summary>
    /// <param name="collection">Source collection of <see cref="LoggedTelegramEntry"/> items.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The written file path, or <c>null</c> if nothing was exported.</returns>
    public async Task<string?> ExportBleTelegramsAsync(
        IndexedLogCollection<LoggedTelegramEntry> collection,
        CancellationToken cancellationToken = default)
    {
        // Guard against null input or an empty log (nothing to export).
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.Count == 0)
            return null;

        // Copy references into a fixed array on the caller (UI) thread so background polling
        // modifying the live collection will not cause race conditions while writing to disk.
        var snapshot = new LoggedTelegramEntry[collection.Count];
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i] = collection[i];

        // Ask the user where to save the file using a timestamped default filename.
        string? filePath = ShowSaveDialog($"ble-telegrams-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        // Offload synchronous file writing to a thread-pool thread so the UI remains responsive.
        await Task.Run(() =>
        {
            // UTF-8 with BOM (encoderShouldEmitUTF8Identifier: true) ensures Excel opens degree symbols (°C) cleanly.
            using var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            // Write the CSV column header row.
            writer.WriteLine("Timestamp,DeviceAddress,RSSI,Property,Value");

            // Write each snapshot row in order, checking for cancellation on every iteration.
            for (int i = 0; i < snapshot.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LoggedTelegramEntry row = snapshot[i];
                writer.Write(EscapeCsv(row.TimestampDisplay));
                writer.Write(',');
                writer.Write(EscapeCsv(row.DeviceAddress));
                writer.Write(',');
                // Format RSSI using InvariantCulture so numbers never contain locale-specific formatting surprises.
                writer.Write(row.Rssi.ToString(CultureInfo.InvariantCulture));
                writer.Write(',');
                writer.Write(EscapeCsv(row.Property));
                writer.Write(',');
                writer.WriteLine(EscapeCsv(row.Value));
            }
        }, cancellationToken).ConfigureAwait(false);

        return filePath;
    }

    /// <summary>
    /// Exports EnOcean telegram rows to a user-selected CSV file.
    /// </summary>
    /// <param name="rows">Source list of <see cref="EnOceanTelegramRow"/> entries.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The written file path, or <c>null</c> if nothing was exported.</returns>
    public async Task<string?> ExportEnOceanTelegramsAsync(
        IReadOnlyList<EnOceanTelegramRow> rows,
        CancellationToken cancellationToken = default)
    {
        // Guard against null or empty input.
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
            return null;

        // Take a thread-safe snapshot of the row references before moving work to a background thread.
        var snapshot = rows.ToArray();
        // Ask the user to pick the output CSV path.
        string? filePath = ShowSaveDialog($"enocean-telegrams-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        // Run file I/O on a background thread pool worker.
        await Task.Run(() =>
        {
            // Emit UTF-8 BOM so spreadsheets detect UTF-8 encoding automatically.
            using var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            // Write the 12-column EnOcean CSV header.
            writer.WriteLine("Time,Direction,Dongle,Protocol,RORG,SenderAlias,SenderId,EEP,RSSI,Summary,DataHex,RawFrameHex");

            // Serialize each telegram row, escaping every text column for valid CSV syntax.
            for (int i = 0; i < snapshot.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnOceanTelegramRow row = snapshot[i];
                writer.Write(EscapeCsv(row.TimeDisplay));
                writer.Write(',');
                writer.Write(EscapeCsv(row.Direction));
                writer.Write(',');
                writer.Write(EscapeCsv(row.SerialNumber));
                writer.Write(',');
                writer.Write(EscapeCsv(row.Protocol));
                writer.Write(',');
                writer.Write(EscapeCsv(row.RorgDisplay));
                writer.Write(',');
                writer.Write(EscapeCsv(row.SenderAlias));
                writer.Write(',');
                writer.Write(EscapeCsv(row.SenderHex));
                writer.Write(',');
                writer.Write(EscapeCsv(row.ProfileId));
                writer.Write(',');
                writer.Write(EscapeCsv(row.RssiDisplay));
                writer.Write(',');
                writer.Write(EscapeCsv(row.Summary));
                writer.Write(',');
                writer.Write(EscapeCsv(row.DataHex));
                writer.Write(',');
                writer.WriteLine(EscapeCsv(row.RawFrameHex));
            }
        }, cancellationToken).ConfigureAwait(false);

        return filePath;
    }

    /// <summary>
    /// Displays the standard Windows Save File dialog configured for <c>.csv</c> exports.
    /// </summary>
    /// <param name="defaultFileName">Pre-filled file name suggested to the user.</param>
    /// <returns>The chosen file path, or <c>null</c> if the user clicked Cancel.</returns>
    private static string? ShowSaveDialog(string defaultFileName)
    {
        // Configure the Win32 SaveFileDialog with CSV filter and automatic .csv extension handling.
        var dialog = new SaveFileDialog
        {
            Title = "Export Telemetry to CSV",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            DefaultExt = ".csv",
            FileName = defaultFileName,
            AddExtension = true
        };

        // ShowDialog() returns bool? (nullable bool); '== true' checks specifically that the user confirmed Save.
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>
    /// Escapes a single CSV field according to RFC 4180 rules: fields containing commas, double quotes,
    /// or line breaks are wrapped in quotes, with internal quotes doubled (<c>"</c> becomes <c>""</c>).
    /// </summary>
    /// <param name="value">Raw field text (may be <c>null</c>).</param>
    /// <returns>A CSV-safe string ready to write between commas.</returns>
    private static string EscapeCsv(string? value)
    {
        // Treat null or empty text as an empty CSV cell.
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        // Check whether the text contains any special CSV delimiter or newline characters.
        bool needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
            return value;

        // Wrap in double quotes and escape every embedded double quote by doubling it.
        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
