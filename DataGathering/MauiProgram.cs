// MauiProgram.cs: The shared cross-platform startup configuration for the .NET MAUI app.
// Every platform (Android, iOS, MacCatalyst, Windows, Tizen) calls CreateMauiApp() here to build and launch the app.

// Imports the logging namespace so debug logs can be configured on the app builder.
using Microsoft.Extensions.Logging;

// Declares the root namespace for the DataGathering project.
namespace DataGathering
{
    /// <summary>
    /// Static factory class responsible for configuring and building the <see cref="MauiApp"/> instance.
    /// A "static class" cannot be instantiated with "new"; its methods are called directly via the class name.
    /// </summary>
    public static class MauiProgram
    {
        /// <summary>
        /// Creates, configures, and builds the cross-platform MAUI application.
        /// </summary>
        /// <returns>The fully configured <see cref="MauiApp"/> ready to run on the current device.</returns>
        public static MauiApp CreateMauiApp()
        {
            // Create a builder object used to register the root App class, fonts, services, and logging.
            var builder = MauiApp.CreateBuilder();
            // Method chaining: each call returns the same builder so configuration calls can be chained cleanly.
            builder
                // Tell MAUI that "App" (from App.xaml / App.xaml.cs) is the main application class.
                .UseMauiApp<App>()
                // Register custom TrueType font files using a lambda expression ("fonts => { ... }").
                .ConfigureFonts(fonts =>
                {
                    // Map the font filename to a friendly alias ("OpenSansRegular") used in Styles.xaml.
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    // Map the semibold font file to the "OpenSansSemibold" alias.
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

// "#if DEBUG" is a preprocessor directive: this block is compiled ONLY in Debug builds, not in Release builds.
#if DEBUG
            // Send debug log output to the attached IDE/debugger console during development.
    		builder.Logging.AddDebug();
#endif

            // Finalize all registrations and return the constructed MauiApp instance.
            return builder.Build();
        }
    }
}
