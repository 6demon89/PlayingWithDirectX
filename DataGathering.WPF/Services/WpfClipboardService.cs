// =============================================================================
// File: WpfClipboardService.cs
// Layer: WPF Services (Clipboard Access Implementation)
// Purpose:
//   Implements IClipboardService using System.Windows.Clipboard on Windows.
// C# keywords used:
//   - "public sealed class": concrete clipboard wrapper class.
// =============================================================================

using System.Windows;

namespace DataGathering.WPF.Services;

/// <summary>
/// WPF implementation of <see cref="IClipboardService"/> delegating to <see cref="Clipboard.SetText(string)"/>.
/// </summary>
/// <remarks>
/// Must be called on the WPF UI (STA) thread, matching standard <see cref="Clipboard"/> requirements.
/// </remarks>
public sealed class WpfClipboardService : IClipboardService
{
    /// <summary>
    /// Copies the supplied text to the Windows system clipboard.
    /// </summary>
    /// <param name="text">Non-null string to copy to the clipboard.</param>
    public void SetText(string text)
    {
        // Guard against null text so Clipboard.SetText never throws an unclear COM error.
        ArgumentNullException.ThrowIfNull(text);
        Clipboard.SetText(text);
    }
}

