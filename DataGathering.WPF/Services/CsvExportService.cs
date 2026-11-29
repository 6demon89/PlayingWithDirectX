using System.Globalization;
using System.IO;
using System.Text;
using DataGathering.WPF.Models;
using DataGathering.WPF.ViewModels;
using Microsoft.Win32;

namespace DataGathering.WPF.Services;

public interface ICsvExportService
{
    Task<string?> ExportBleTelegramsAsync(
        IndexedLogCollection<LoggedTelegramEntry> collection,
        CancellationToken cancellationToken = default);

    Task<string?> ExportEnOceanTelegramsAsync(
        IReadOnlyList<EnOceanTelegramRow> rows,
        CancellationToken cancellationToken = default);
}

public sealed class WpfCsvExportService : ICsvExportService
{
    public async Task<string?> ExportBleTelegramsAsync(
        IndexedLogCollection<LoggedTelegramEntry> collection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.Count == 0)
            return null;

        var snapshot = new LoggedTelegramEntry[collection.Count];
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i] = collection[i];

        string? filePath = ShowSaveDialog($"ble-telegrams-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        await Task.Run(() =>
        {
            using var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            writer.WriteLine("Timestamp,DeviceAddress,RSSI,Property,Value");

            for (int i = 0; i < snapshot.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LoggedTelegramEntry row = snapshot[i];
                writer.Write(EscapeCsv(row.TimestampDisplay));
                writer.Write(',');
                writer.Write(EscapeCsv(row.DeviceAddress));
                writer.Write(',');
                writer.Write(row.Rssi.ToString(CultureInfo.InvariantCulture));
                writer.Write(',');
                writer.Write(EscapeCsv(row.Property));
                writer.Write(',');
                writer.WriteLine(EscapeCsv(row.Value));
            }
        }, cancellationToken).ConfigureAwait(false);

        return filePath;
    }

    public async Task<string?> ExportEnOceanTelegramsAsync(
        IReadOnlyList<EnOceanTelegramRow> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
            return null;

        var snapshot = rows.ToArray();
        string? filePath = ShowSaveDialog($"enocean-telegrams-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        await Task.Run(() =>
        {
            using var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            writer.WriteLine("Time,Direction,Dongle,Protocol,RORG,SenderAlias,SenderId,EEP,RSSI,Summary,DataHex,RawFrameHex");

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

    private static string? ShowSaveDialog(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Telemetry to CSV",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            DefaultExt = ".csv",
            FileName = defaultFileName,
            AddExtension = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        bool needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}

