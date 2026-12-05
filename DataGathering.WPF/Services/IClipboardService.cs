// =============================================================================
// File: IClipboardService.cs
// Layer: WPF Services (Clipboard Access Contract)
// Purpose:
//   Defines a minimal interface for copying text strings to the system clipboard
//   so ViewModels never depend directly on System.Windows.Clipboard.
// Analogy: Like handing a sticky note to a courier instead of walking over to the
//          Windows clipboard yourself, keeping business logic easy to unit-test.
// C# keywords used:
//   - "public interface": defines a clean service contract for text copying.
// =============================================================================

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for copying plain text to the desktop clipboard without coupling ViewModels to WPF static UI classes.
/// </summary>
/// <remarks>
/// Production code delegates to <see cref="WpfClipboardService"/>; tests can substitute an in-memory stub.
/// </remarks>
public interface IClipboardService
{
    /// <summary>
    /// Copies <paramref name="text"/> onto the system clipboard.
    /// </summary>
    /// <param name="text">The plain-text string to place on the clipboard.</param>
    void SetText(string text);
}

