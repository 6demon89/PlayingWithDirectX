using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using DataGathering.DataContext;
using DataGathering.Pipes;
using DView.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Configuration;
using Microsoft.Extensions.Logging.EventLog;
using System.Text;
using System.Text.Json;

namespace DataGatheringBLeBackgroundService;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddLogging(loggingBuilder =>
        {
            loggingBuilder.AddConsole();
            loggingBuilder.AddDebug();
        });
        builder.Services.AddSingleton<DataStorage>();
        builder.Services.AddSingleton<BLEObservingService>();
        builder.Services.AddSingleton<UARTObserver>();
        builder.Services.AddSingleton<PipeComService>();
        builder.Services.AddHostedService<Worker>();
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = ".NET Joke Service";
        });
        LoggerProviderOptions.RegisterProviderOptions<EventLogSettings, EventLogLoggerProvider>(builder.Services);

        var host = builder.Build();
        host.Run();
    }
}

public class PipeComService
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PipeComService> _logger;

    private PipeServer pipeServer;
    private PipeMessageHandler pipeMessageHandler;

    private Dictionary<EnOceanDongleDevice, List<string>> _subscribedClients = new();
    private Dictionary<string, int> _deviceIDToDBID = new();
    private Dictionary<uint, string> _availableDolphinSerialConnections = new();

    public PipeComService(ILogger<PipeComService> logger,
        ILogger<PipeServer> pipelogger,
        ILoggerFactory loggerFactory)
    {
        _logger = logger;
        _loggerFactory = loggerFactory;
        _logger.LogInformation("Pipe starting");
        var pipeName = PipeServerNames.PipeName;
        pipeServer = new PipeServer($"{pipeName}", pipelogger, loggerFactory);
        pipeServer.Start();
        _logger.LogInformation("Pipe started");

        pipeServer.MessageReceivedEvent += OnMessageReceived;
        pipeServer.ClientConnectedEvent += OnClientConnected;
        pipeServer.ClientDisconnectedEvent += OnClientDisconnected;

        //WeakReferenceMessenger.Default.Register<EnOceanDongleDeviceMessage>(this, (r, m) => 
        //{

        //});

    }

    private async void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        if (pipeMessageHandler is null)
            pipeMessageHandler = new PipeMessageHandler(_loggerFactory.CreateLogger<PipeMessageHandler>());
        await pipeMessageHandler.HandleMessageAsync(e, pipeServer, e.ClientID);
    }

    private async void OnClientConnected(object? sender, ClientConnectedEventArgs e)
    {
        _logger.LogInformation($"Client connected: {e.ClientId}");
        await pipeServer.SendMessage($"ClientId: {e.ClientId}.", e.ClientId);
    }

    private void OnClientDisconnected(object? sender, ClientDisconnectedEventArgs e)
    {
        _logger.LogInformation($"Client disconnected: {e.ClientId}");
    }
}

internal class EnOceanDongleDeviceMessage : RequestMessage<List<EnOceanDongleDevice>>
{
    public List<EnOceanDongleDevice> Connections { get; set; }
    public EnOceanDongleDeviceMessage(List<EnOceanDongleDevice> connections) => Connections = connections;
}

public class PipeMessageHandler : IMessageHandler
{
    private readonly ILogger<PipeMessageHandler> _logger;

    public PipeMessageHandler(
    ILogger<PipeMessageHandler> logger
        )
    {
        _logger = logger;
    }

    public async Task HandleMessageAsync(MessageReceivedEventArgs e, PipeServer pipeServer, string clientId)
    {
        if (e is null || string.IsNullOrEmpty(e.Message) || clientId is null || string.IsNullOrEmpty(e.ClientID))
        {
            _logger.LogWarning("Received empty message or client ID.");
            return;
        }
        _logger.LogDebug($"{clientId ?? "Client ID missing"} {e.Message}");

        switch (e.Message.ToLower())
        {
            case "ble":
                var result = await WeakReferenceMessenger.Default.Send(new RequestBLEDataMessage());
                if (result != null)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (var item in result)
                        sb.Append(item.ToString());
                    await pipeServer.SendMessage(sb.ToString(), clientId);
                }
                else
                    await pipeServer.SendMessage("Could not get the data from the storage", clientId);
                break;
        }
        //string commandString = e.Message.Split(':')[0];
        //if (!Enum.TryParse(commandString, out PIPE_COMMAND_TYPE command))
        //{
        //    await pipeServer.SendMessage($"Unknown command received: {e.Message}.", e.ClientID);
        //    return;
        //}

        //try
        //{
        //    switch (command)
        //    {
        //        case PIPE_COMMAND_TYPE.GET_VERSION:
        //            await HandleGetVersion(pipeServer,clientId!);
        //            break;
        //        case PIPE_COMMAND_TYPE.GET_AVAILABLE_CONNECTION:
        //            await HandleGetAvailableConnection(pipeServer,clientId!);
        //            break;
        //        default:                    
        //            await HandleUnknownCommand(e.Message, pipeServer, clientId!);
        //            break;
        //    }
        //}
        //catch (Exception ex)
        //{
        //    _logger.LogError(ex, "Error processing message: {Message}", e.Message);
        //    await pipeServer.SendMessage($"Error processing message: {ex.Message}", e.ClientID);
        //    return;
        //}
    }

    private async Task HandleGetAvailableConnection(PipeServer pipeServer, string clientId)
    {

    }

    private async Task HandleGetVersion(PipeServer pipeServer, string clientId)
        => await pipeServer.SendMessage("Version:" +
            System.Reflection.Assembly.GetEntryAssembly()?.GetName()?.Version?.ToString(),
            clientId);

    private async Task HandleUnknownCommand(string message, PipeServer pipeServer, string clientId)
        => await pipeServer.SendMessage($"Unknown command received: {message}.", clientId);
}
