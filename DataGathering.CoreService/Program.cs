// ============================================================================
// File: Program.cs
// Role in DataGathering.CoreService:
//   Entry point of the CoreService daemon. Configures .NET Dependency Injection
//   (DI), binds configuration from appsettings.json into CoreServiceOptions,
//   registers Windows Service support, wires up all background singletons and
//   hosted services (FTDI manager, SQLite persistence, Android sync, local BLE
//   observer, Named Pipe gateway, and CoreServiceWorker), and runs the host.
// ============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UARTLib;
using UARTLib.Protocols;

namespace DataGathering.CoreService;

/// <summary>
/// Application bootstrap class containing the <see cref="Main"/> entry point.
/// <see langword="static"/> means you never create an instance of <see cref="Program"/>;
/// the runtime calls <see cref="Main"/> directly when the executable launches.
/// </summary>
public static class Program
{
    /// <summary>
    /// Program entry point. Builds and runs the .NET Generic Host until the OS or user requests shutdown.
    /// Returning <see cref="Task"/> with <see langword="async"/> lets the program wait asynchronously
    /// without blocking the OS thread while the service runs.
    /// </summary>
    /// <param name="args">Command-line arguments passed when starting the service or console app.</param>
    /// <returns>A <see cref="Task"/> that completes when the host shuts down.</returns>
    public static async Task Main(string[] args)
    {
        // Create the standard .NET host builder, which automatically loads appsettings.json,
        // environment variables, and command-line flags.
        var builder = Host.CreateApplicationBuilder(args);

        // Bind the "CoreService" JSON section into CoreServiceOptions so any class can inject IOptions<CoreServiceOptions>.
        builder.Services.Configure<CoreServiceOptions>(
            builder.Configuration.GetSection(CoreServiceOptions.SectionName));

        // Enable running this executable as a native Windows Service (while still allowing console debugging).
        // The lambda "options => { ... }" configures the service name shown in Windows Services.
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = "DataGatheringCoreService";
        });

        // Register the active UART/radio ProtocolDefinition as a singleton (one shared instance for the whole app).
        // "sp" is the IServiceProvider (DI container) used to read already-registered options.
        builder.Services.AddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<CoreServiceOptions>>().Value;

            // If the user configured a custom protocol profile path or built-in profile ID, try to resolve and load it.
            if (!string.IsNullOrWhiteSpace(opts.ProtocolProfilePath))
            {
                // Check whether the setting points to a literal file on disk or a built-in profile name.
                string? resolved = File.Exists(opts.ProtocolProfilePath)
                    ? opts.ProtocolProfilePath
                    : ProtocolDefinitionLoader.ResolveBuiltInPath(opts.ProtocolProfilePath);
                if (resolved is not null)
                    return ProtocolDefinitionLoader.LoadFromFile(resolved);
            }

            // Fall back to the built-in default protocol definition (typically EnOcean ESP3).
            return ProtocolDefinitionLoader.Default;
        });

        // Register FtdiUartManager as a singleton using factory lambdas for creating FTDI device adapters
        // and enumerating attached USB FTDI chips with the loaded ProtocolDefinition.
        builder.Services.AddSingleton(sp => new FtdiUartManager(
            () => new FtdiDeviceAdapter(),
            new FtdiDeviceEnumeratorAdapter(),
            new FtdiSnifferOptions(),
            sp.GetRequiredService<ProtocolDefinition>()));

        // Register DeviceMonitorService as a singleton to watch Windows USB plug/unplug events for matching dongles.
        builder.Services.AddSingleton(sp => new DeviceMonitorService(
            new FtdiDeviceEnumeratorAdapter(),
            sp.GetRequiredService<ProtocolDefinition>()));

        // Register the SQLite batch persistence service and multi-dongle coordinator as singletons.
        builder.Services.AddSingleton<UartDataPersistenceService>();
        builder.Services.AddSingleton<MultiDongleCoordinator>();

        // Register AndroidSyncHostedService first as a singleton (so PipeGatewayService can query its status/events)
        // and then also register that exact same singleton instance as an IHostedService so the host runs it.
        builder.Services.AddSingleton<AndroidSyncHostedService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AndroidSyncHostedService>());

        // Same pattern for LocalBleObserverHostedService: shared singleton instance + automatic hosted background execution.
        builder.Services.AddSingleton<LocalBleObserverHostedService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<LocalBleObserverHostedService>());

        // Register the Named Pipe IPC server and the top-level CoreServiceWorker that starts/stops everything.
        builder.Services.AddSingleton<PipeGatewayService>();
        builder.Services.AddHostedService<CoreServiceWorker>();

        // Output log messages to the console (useful when running interactively or captured by service wrappers).
        builder.Logging.AddConsole();

        // Finalize the DI container and host configuration, then run until CTRL+C or Windows Service stop.
        var host = builder.Build();
        await host.RunAsync().ConfigureAwait(false);
    }
}

