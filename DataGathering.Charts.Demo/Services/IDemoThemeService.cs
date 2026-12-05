// ============================================================================
// File: IDemoThemeService.cs
// What it is: An interface (contract) that allows MainDemoViewModel to switch
//             between Light and Dark themes without referencing the static
//             WPF Application class (App.ApplyTheme).
// Analogy: Like a light switch on the wall wired to the breaker box: the person
//          flipping the switch (ViewModel) only says "Light or Dark", while the
//          breaker box service (WpfDemoThemeService) updates the actual brushes.
// Who uses it: MainDemoViewModel calls ApplyTheme; App.xaml.cs supplies
//              WpfDemoThemeService at startup.
// C# keywords:
//   - public interface : Contract declaring the theme-switching method.
// ============================================================================

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// Abstraction allowing ViewModels in the demo app to switch Light and Dark color palettes
/// without referencing WPF <see cref="System.Windows.Application"/> resources directly.
/// </summary>
/// <remarks>
/// Keeps <see cref="ViewModels.MainDemoViewModel"/> pure and easy to test without a running WPF Application.
/// </remarks>
public interface IDemoThemeService
{
    /// <summary>
    /// Applies either the Light or Dark application and Direct3D chart color palette.
    /// </summary>
    /// <param name="isLight"><c>true</c> for Light mode; <c>false</c> for Dark mode.</param>
    void ApplyTheme(bool isLight);
}

