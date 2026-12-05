// ============================================================================
// File: WpfDemoFileDialogService.cs
// What it is: Production WPF implementation of IDemoFileDialogService that opens
//             the standard Windows SaveFileDialog owned by MainWindow.
// Who uses it: Created in App.xaml.cs and injected into MainDemoViewModel.
// C# keywords:
//   - public sealed class : Concrete service class that cannot be subclassed.
//   - Application.Current?.MainWindow : Safely gets the active main window owner.
// ============================================================================

using System.Windows;
using Microsoft.Win32;

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// WPF implementation of <see cref="IDemoFileDialogService"/> backed by <see cref="SaveFileDialog"/>.
/// </summary>
/// <remarks>
/// Sets <see cref="Application.MainWindow"/> as the dialog owner when available so the file picker
/// centers cleanly over the active desktop window.
/// </remarks>
public sealed class WpfDemoFileDialogService : IDemoFileDialogService
{
    /// <summary>
    /// Opens a Windows Save File dialog configured for <c>.png</c> images.
    /// </summary>
    /// <param name="defaultFileName">Suggested PNG filename pre-populated in the dialog.</param>
    /// <returns>The selected file path, or <c>null</c> if the user canceled.</returns>
    public string? ShowSavePngDialog(string defaultFileName)
    {
        // Configure SaveFileDialog with PNG extension filter.
        var dialog = new SaveFileDialog
        {
            Title = "Export Chart Benchmark PNG",
            FileName = defaultFileName,
            Filter = "PNG Image (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true
        };

        // Pass the current MainWindow as owner when running inside a WPF Application.
        Window? owner = Application.Current?.MainWindow;
        bool? confirmed = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return confirmed == true ? dialog.FileName : null;
    }
}

