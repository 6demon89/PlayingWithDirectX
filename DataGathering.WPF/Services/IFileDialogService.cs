// =============================================================================
// File: IFileDialogService.cs
// Layer: WPF Services (File Picker Dialog Contract)
// Purpose:
//   Defines the IFileDialogService interface so ViewModels can ask the user to
//   choose an existing file to open or a destination path to save without directly
//   creating Microsoft.Win32.OpenFileDialog or SaveFileDialog windows.
// Analogy: Like a receptionist at an office: the ViewModel asks "please let the
//          user pick a JSON file to load" without knowing how Windows draws
//          file picker windows, making automated unit tests easy to run headless.
// C# keywords used:
//   - "public interface": contract listing methods any implementation provides.
//   - "string?": nullable string (returns null when the user clicks Cancel).
// =============================================================================

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for prompting the user to select files to open or save in a ViewModel-safe manner.
/// </summary>
/// <remarks>
/// Production code uses <see cref="WpfFileDialogService"/>, while unit tests can pass a fake
/// implementation that returns fixed file paths without opening OS dialog windows.
/// </remarks>
public interface IFileDialogService
{
    /// <summary>
    /// Prompts the user to select an existing file to open.
    /// </summary>
    /// <param name="title">Caption shown in the file-picker window title bar.</param>
    /// <param name="filter">WPF/Win32 file extension filter (e.g., <c>"Protocol JSON (*.json)|*.json"</c>).</param>
    /// <param name="initialDirectory">Optional starting folder path shown if it exists on disk.</param>
    /// <returns>The chosen file path, or <c>null</c> if the user canceled the dialog.</returns>
    string? ShowOpenFileDialog(string title, string filter, string? initialDirectory = null);

    /// <summary>
    /// Prompts the user to choose a destination file path for saving data.
    /// </summary>
    /// <param name="title">Caption shown in the Save dialog title bar.</param>
    /// <param name="filter">WPF/Win32 file extension filter.</param>
    /// <param name="defaultFileName">Optional pre-filled file name suggested to the user.</param>
    /// <param name="defaultExt">Optional default extension appended automatically when omitted.</param>
    /// <returns>The chosen file path, or <c>null</c> if the user canceled the dialog.</returns>
    string? ShowSaveFileDialog(
        string title,
        string filter,
        string? defaultFileName = null,
        string? defaultExt = null);
}

