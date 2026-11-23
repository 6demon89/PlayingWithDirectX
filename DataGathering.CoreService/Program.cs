using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using UARTLib;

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

        builder.Services.AddSingleton<FtdiUartManager>();
        builder.Services.AddSingleton<DeviceMonitorService>();
        builder.Services.AddSingleton<UartDataPersistenceService>();
        builder.Services.AddSingleton<MultiDongleCoordinator>();
        builder.Services.AddSingleton<AndroidSyncHostedService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AndroidSyncHostedService>());
        builder.Services.AddSingleton<PipeGatewayService>();
        builder.Services.AddHostedService<CoreServiceWorker>();

        builder.Logging.AddConsole();

        var host = builder.Build();
        await host.RunAsync().ConfigureAwait(false);
    }
}

