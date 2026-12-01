// =============================================================================
// File: IShellService.cs
// Layer: WPF Services (Operating System Shell Integration Contract)
// Purpose:
//   Defines a small interface for interacting with the Windows desktop shell
//   (specifically opening Windows File Explorer to highlight an exported file).
// =============================================================================

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for operating-system shell actions, such as revealing exported files in Windows File Explorer.
/// </summary>
/// <remarks>
/// Wrapping shell process launches behind an <c>interface</c> keeps ViewModels testable without actually spawning
/// <c>explorer.exe</c> windows during automated tests.
/// </remarks>
public interface IShellService
{
    /// <summary>
    /// Opens Windows File Explorer and highlights the specified file (or opens its parent folder if the file is missing).
    /// </summary>
    /// <param name="filePath">Full path to the file that was saved or exported.</param>
    void RevealFileInExplorer(string filePath);
}

