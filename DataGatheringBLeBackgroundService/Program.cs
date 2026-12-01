// ============================================================================
// File: DataGatheringBLeBackgroundService/Program.cs
// Purpose: Defines the Program entry-point class, which acts like the main
//          switchboard operator configuring Dependency Injection (DI), logging,
//          and Windows Service integration before launching the background host.
// Solution Role: Wires together DataStorage, BLEObservingService, UARTObserver,
//                PipeComService, and Worker so the Windows background service
//                runs cleanly.
// C# Keywords: using, namespace, public, class, static, void, var, lambda (=&gt;).
// ============================================================================

using DataGathering.DataContext;
using Microsoft.Extensions.Logging.Configuration;
using Microsoft.Extensions.Logging.EventLog;
using UARTLib;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Application entry point class that builds and runs the .NET Generic Host
/// (which manages configuration, logging, dependency injection, and Windows Service lifecycle).
/// </summary>
public class Program
{
    /// <summary>
    /// Configures Dependency Injection, logging, and Windows Service support,
    /// then starts the background worker host.
    /// </summary>
    /// <param name="args">Command-line arguments passed when the service starts.</param>
    public static void Main(string[] args)
    {
        // Create the Generic Host builder, which loads appsettings.json, environment variables, and CLI args.
        var builder = Host.CreateApplicationBuilder(args);
        // Configure logging providers using a lambda (loggingBuilder => { ... }) for console and debug output.
        builder.Services.AddLogging(loggingBuilder =>
        {
            loggingBuilder.AddConsole();
            loggingBuilder.AddDebug();
        });
        // Register shared services as Singletons (one shared instance lives for the entire app lifetime).
        builder.Services.AddSingleton<DataStorage>();
        builder.Services.AddSingleton<BLEObservingService>();
        builder.Services.AddSingleton<UARTObserver>();
        builder.Services.AddSingleton<PipeComService>();
        // Register Worker as a HostedService so the host automatically starts its ExecuteAsync loop.
        builder.Services.AddHostedService<Worker>();
        // Enable running this app as a native Windows Service with the configured service name.
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = ".NET Joke Service";
        });
        // Allow Windows Event Log configuration settings to be read from configuration.
        LoggerProviderOptions.RegisterProviderOptions<EventLogSettings, EventLogLoggerProvider>(builder.Services);

        // Build the configured host and run it until shutdown is requested.
        var host = builder.Build();
        host.Run();
    }
}
