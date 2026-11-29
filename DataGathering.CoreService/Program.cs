using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UARTLib;
using UARTLib.Protocols;

namespace DataGathering.CoreService;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.Configure<CoreServiceOptions>(
            builder.Configuration.GetSection(CoreServiceOptions.SectionName));

        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = "DataGatheringCoreService";
        });

        builder.Services.AddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<CoreServiceOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(opts.ProtocolProfilePath))
            {
                string? resolved = File.Exists(opts.ProtocolProfilePath)
                    ? opts.ProtocolProfilePath
                    : ProtocolDefinitionLoader.ResolveBuiltInPath(opts.ProtocolProfilePath);
                if (resolved is not null)
                    return ProtocolDefinitionLoader.LoadFromFile(resolved);
            }
            return ProtocolDefinitionLoader.Default;
        });

        builder.Services.AddSingleton(sp => new FtdiUartManager(
            () => new FtdiDeviceAdapter(),
            new FtdiDeviceEnumeratorAdapter(),
            new FtdiSnifferOptions(),
            sp.GetRequiredService<ProtocolDefinition>()));
        builder.Services.AddSingleton(sp => new DeviceMonitorService(
            new FtdiDeviceEnumeratorAdapter(),
            sp.GetRequiredService<ProtocolDefinition>()));
        builder.Services.AddSingleton<UartDataPersistenceService>();
        builder.Services.AddSingleton<MultiDongleCoordinator>();
        builder.Services.AddSingleton<AndroidSyncHostedService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AndroidSyncHostedService>());
        builder.Services.AddSingleton<LocalBleObserverHostedService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<LocalBleObserverHostedService>());
        builder.Services.AddSingleton<PipeGatewayService>();
        builder.Services.AddHostedService<CoreServiceWorker>();

        builder.Logging.AddConsole();

        var host = builder.Build();
        await host.RunAsync().ConfigureAwait(false);
    }
}

