// Main.cs (Tizen): The entry point and application host for Samsung Tizen devices (TVs, watches, appliances).

// Imports core .NET types and Tizen MAUI hosting classes.
using System;
using Microsoft.Maui;
using Microsoft.Maui.Hosting;

namespace DataGathering
{
    /// <summary>
    /// Tizen-specific <see cref="MauiApplication"/> host that starts the app and creates the shared <see cref="MauiApp"/>.
    /// "internal" restricts visibility to within the DataGathering assembly.
    /// </summary>
    internal class Program : MauiApplication
    {
        /// <summary>
        /// Builds and returns the shared cross-platform <see cref="MauiApp"/> configured in <see cref="MauiProgram"/>.
        /// </summary>
        /// <returns>The initialized <see cref="MauiApp"/> instance.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

        /// <summary>
        /// Standard C# Main() entry point invoked by the Tizen OS when the app starts.
        /// </summary>
        /// <param name="args">Command-line arguments passed by the Tizen runtime.</param>
        static void Main(string[] args)
        {
            // Instantiate the Tizen MauiApplication wrapper and start its main event loop.
            var app = new Program();
            app.Run(args);
        }
    }
}
