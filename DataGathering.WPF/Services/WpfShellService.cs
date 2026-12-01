// =============================================================================
// File: WpfShellService.cs
// Layer: WPF Services (Operating System Shell Integration Implementation)
// Purpose:
//   Implements IShellService using Windows Process.Start to open Windows File
//   Explorer and select a newly exported CSV file (or open its folder).
// =============================================================================

using System.Diagnostics;
using System.IO;

namespace DataGathering.WPF.Services;

/// <summary>
/// Windows desktop implementation of <see cref="IShellService"/> that launches <c>explorer.exe</c>.
/// </summary>
public sealed class WpfShellService : IShellService
{
    /// <summary>
    /// Opens Windows File Explorer with <paramref name="filePath"/> highlighted, or opens its parent directory
    /// if the exact file does not exist.
    /// </summary>
    /// <param name="filePath">Full path to the file to reveal.</param>
    public void RevealFileInExplorer(string filePath)
    {
        // Guard clause: ignore empty or whitespace-only paths safely.
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            // Preferred path: if the file exists, pass "/select,<path>" to explorer.exe so the file is highlighted.
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                {
                    // UseShellExecute = true tells Windows to launch via the OS shell rather than direct child process piping.
                    UseShellExecute = true
                });
                return;
            }

            // Fallback path: if the file itself isn't there, try opening its containing folder if it exists.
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
            // Shell launches are non-critical UI conveniences; log any failure instead of crashing the app.
            Trace.TraceError("Failed to open folder for '{0}': {1}", filePath, ex);
        }
    }
}

