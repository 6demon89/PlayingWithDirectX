namespace DataGatheringBLeBackgroundService
{
    public class Worker : BackgroundService
    {
        private readonly ILogger<Worker> _logger;
        BLEObservingService bLEObservingService;
        public Worker(ILogger<Worker> logger, BLEObservingService bLEObservingService)
        {
            _logger = logger;
            this.bLEObservingService = bLEObservingService;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            bLEObservingService.StartScan();
        }
    }
}
