// =============================================================================
// File: WpfFileDialogService.cs
// Layer: WPF Services (File Picker Dialog Implementation)
// Purpose:
//   Implements IFileDialogService using standard Windows OpenFileDialog and
//   SaveFileDialog dialogs so ViewModels stay free of Microsoft.Win32 UI code.
// C# keywords used:
//   - "public sealed class": concrete service class that cannot be inherited.
//   - "object initializer { ... }": sets dialog properties inline on creation.
// =============================================================================

using System.IO;
using Microsoft.Win32;

namespace DataGathering.WPF.Services;

/// <summary>
/// Windows Presentation Foundation implementation of <see cref="IFileDialogService"/> backed
/// by <see cref="OpenFileDialog"/> and <see cref="SaveFileDialog"/>.
/// </summary>
/// <remarks>
/// Automatically checks that <paramref name="initialDirectory"/> exists before assigning it
/// to avoid Win32 dialog errors on clean machines.
/// </remarks>
public sealed class WpfFileDialogService : IFileDialogService
{
    /// <summary>
    /// Opens a Windows file-picker dialog for choosing an existing file on disk.
    /// </summary>
    /// <param name="title">Dialog window title.</param>
    /// <param name="filter">Extension filter pattern (for example, <c>"JSON (*.json)|*.json"</c>).</param>
    /// <param name="initialDirectory">Optional starting directory path.</param>
    /// <returns>The full path of the chosen file, or <c>null</c> if canceled.</returns>
    public string? ShowOpenFileDialog(string title, string filter, string? initialDirectory = null)
    {
        // Configure an OpenFileDialog that verifies the chosen file exists on disk.
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true
        };

        // Only set InitialDirectory when the directory exists so Windows opens cleanly.
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;

        // ShowDialog() returns bool? (nullable bool); '== true' specifically detects confirmation.
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>
    /// Opens a Windows Save File dialog for choosing an output file path.
    /// </summary>
    /// <param name="title">Dialog window title.</param>
    /// <param name="filter">Extension filter pattern.</param>
    /// <param name="defaultFileName">Optional suggested filename.</param>
    /// <param name="defaultExt">Optional default extension (e.g., <c>".json"</c>).</param>
    /// <returns>The full destination file path, or <c>null</c> if canceled.</returns>
    public string? ShowSaveFileDialog(
        string title,
        string filter,
        string? defaultFileName = null,
        string? defaultExt = null)
    {
        // Configure SaveFileDialog with automatic extension appending when defaultExt is supplied.
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            AddExtension = true
        };

        if (!string.IsNullOrWhiteSpace(defaultFileName))
            dialog.FileName = defaultFileName;

        if (!string.IsNullOrWhiteSpace(defaultExt))
            dialog.DefaultExt = defaultExt;

        // Return the selected path on Save, or null if the user canceled.
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

