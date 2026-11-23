using System.Diagnostics;
using System.IO;

namespace DataGathering.WPF.Services;

public sealed class WpfShellService : IShellService
{
    public void RevealFileInExplorer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                {
                    UseShellExecute = true
                });
                return;
            }

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"")
                {
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("Failed to open folder for '{0}': {1}", filePath, ex);
        }
    }
}

