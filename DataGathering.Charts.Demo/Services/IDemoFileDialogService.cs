// ============================================================================
// File: IDemoFileDialogService.cs
// What it is: An interface (contract) for asking the user where to save an
//             exported chart PNG image without coupling MainDemoViewModel to
//             Win32 SaveFileDialog or MainWindow.
// Analogy: Like asking an assistant "where should I save this snapshot?" so
//          the benchmark coordinator never touches OS dialog windows directly.
// Who uses it: MainDemoViewModel.ExportPng calls ShowSavePngDialog;
//              App.xaml.cs injects WpfDemoFileDialogService.
// C# keywords:
//   - public interface : Contract declaring the save-path prompt method.
//   - string?          : Nullable string (null if the user pressed Cancel).
// ============================================================================

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// Abstraction for prompting the user for a PNG output path in a ViewModel-friendly way.
/// </summary>
/// <remarks>
/// Keeps Win32 <c>SaveFileDialog</c> calls out of both <see cref="MainWindow"/> code-behind and ViewModels.
/// </remarks>
public interface IDemoFileDialogService
{
    /// <summary>
    /// Displays a Save File dialog configured for <c>.png</c> chart image exports.
    /// </summary>
    /// <param name="defaultFileName">Pre-filled filename suggested to the user.</param>
    /// <returns>The chosen output path, or <c>null</c> if the user canceled the dialog.</returns>
    string? ShowSavePngDialog(string defaultFileName);
}

