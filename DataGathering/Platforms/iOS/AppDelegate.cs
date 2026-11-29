// AppDelegate.cs (iOS): Connects Apple's iOS UIKit application lifecycle to .NET MAUI.
// On iOS, the AppDelegate responds to app launch, backgrounding, and system events.

// Imports Apple Foundation types, including the [Register] attribute used for Objective-C runtime interop.
using Foundation;

namespace DataGathering
{
    /// <summary>
    /// iOS application delegate inheriting from <see cref="MauiUIApplicationDelegate"/>.
    /// "[Register("AppDelegate")]" exposes this C# class to the native iOS Objective-C runtime under the name "AppDelegate".
    /// </summary>
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        /// <summary>
        /// Called by MAUI during iOS startup to build the shared cross-platform <see cref="MauiApp"/>.
        /// </summary>
        /// <returns>The configured <see cref="MauiApp"/> returned by <see cref="MauiProgram.CreateMauiApp"/>.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
