// AppDelegate.cs (MacCatalyst): Connects macOS (via Apple Mac Catalyst) UIKit lifecycle events to .NET MAUI.
// Mac Catalyst lets iOS/UIKit-based MAUI apps run natively on macOS desktop.

// Imports Apple Foundation types, including [Register] for Objective-C interop.
using Foundation;

namespace DataGathering
{
    /// <summary>
    /// Mac Catalyst application delegate inheriting from <see cref="MauiUIApplicationDelegate"/>.
    /// "[Register("AppDelegate")]" exposes this C# class to Apple's Objective-C runtime as "AppDelegate".
    /// </summary>
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        /// <summary>
        /// Called during macOS launch to build the shared cross-platform <see cref="MauiApp"/>.
        /// </summary>
        /// <returns>The configured <see cref="MauiApp"/> returned by <see cref="MauiProgram.CreateMauiApp"/>.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
