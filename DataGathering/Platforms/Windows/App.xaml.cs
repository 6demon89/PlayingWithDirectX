// ============================================================================
// File: DataGathering/Platforms/Windows/App.xaml.cs
// Purpose: Defines the Windows-specific App class (code-behind for App.xaml),
//          which acts like the ignition key hosting the WinUI 3 window and
//          bootstrapping the cross-platform MauiApp from MauiProgram.
// Solution Role: Paired with Platforms/Windows/App.xaml to launch the MAUI
//                application on Windows.
// C# Keywords: using, namespace, public, partial, class, inheritance
//              (: MauiWinUIApplication), protected, override, lambda (=&gt;).
// ============================================================================

// Imports WinUI 3 XAML types.
using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

// Uses the DataGathering.WinUI sub-namespace for Windows-specific classes.
namespace DataGathering.WinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    /// <remarks>
    /// Marked <c>partial</c> because C# merges this file with the XAML-generated half of <c>App</c>
    /// defined by <c>Platforms\Windows\App.xaml</c>.
    /// </remarks>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            // Loads the WinUI XAML definitions generated from Platforms\Windows\App.xaml.
            this.InitializeComponent();
        }

        /// <summary>
        /// Creates the shared cross-platform <see cref="MauiApp"/> configured in <see cref="MauiProgram"/>.
        /// </summary>
        /// <returns>The initialized <see cref="MauiApp"/> instance.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
