// ============================================================================
// File: WpfDemoThemeService.cs
// What it is: Production WPF implementation of IDemoThemeService delegating to
//             App.ApplyTheme(isLight).
// Who uses it: Created in App.xaml.cs and injected into MainDemoViewModel.
// C# keywords:
//   - public sealed class : Concrete implementation class that cannot be inherited.
// ============================================================================

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// WPF implementation of <see cref="IDemoThemeService"/> that forwards theme changes to <see cref="App.ApplyTheme"/>.
/// </summary>
/// <remarks>
/// Updates both WPF dynamic XAML brushes and the Direct3D/Direct2D <c>RenderResource</c> palette.
/// </remarks>
public sealed class WpfDemoThemeService : IDemoThemeService
{
    /// <summary>
    /// Switches the running demo application and Direct3D charts between Light and Dark themes.
    /// </summary>
    /// <param name="isLight"><c>true</c> for Light mode; <c>false</c> for Dark mode.</param>
    public void ApplyTheme(bool isLight)
    {
        // Forward to the composition root's theme dictionary updater.
        App.ApplyTheme(isLight);
    }
}

