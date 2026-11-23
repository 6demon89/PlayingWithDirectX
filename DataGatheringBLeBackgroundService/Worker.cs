using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using DataGathering.DataContext;
using Microsoft.EntityFrameworkCore;

namespace DataGatheringBLeBackgroundService;

public class RequestBLEDataMessage : AsyncRequestMessage<List<BleAdvertisement>>
{

}

public class Worker : BackgroundService
{
    readonly DataStorage _dataStorage;


    private readonly ILogger<Worker> _logger;
    private readonly BLEObservingService _bLEObservingService;
    private readonly UARTObserver _uARTObserverService;
    private readonly PipeComService _pipe;



    public Worker(ILogger<Worker> logger, BLEObservingService bLEObservingService, UARTObserver uARTObserver, PipeComService pipe, DataStorage dataStorage)
    {
        _dataStorage = dataStorage;
        _logger = logger;
        _bLEObservingService = bLEObservingService;
        _uARTObserverService = uARTObserver;
        _pipe = pipe;
        WeakReferenceMessenger.Default.Register<RequestBLEDataMessage>(this, async (r, m) =>
        {
            var _ = await _dataStorage.BLEDataSet
                .Where(x => x.RecievedAt.Date == DateTime.Today || x.RecievedAt.Date == DateTime.Today.AddDays(-1))
                .OrderBy(x => x.RecievedAt)
                .Take(300_000)
                .ToListAsync();
            // simulate async work

            m.Reply(_);
        });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _uARTObserverService.StartScan();
        _bLEObservingService.StartScan();
    }
}
