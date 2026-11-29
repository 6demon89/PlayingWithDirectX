using DataGathering.Charts.Axes;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using DataGathering.WPF.ViewModels;
using DataGathering.WPF.Views;
using System.Windows;

namespace DataGathering.WPF;

public partial class App : Application
{
    private CoreServicePipeClient? _coreServiceClient;
    private MainViewModel? _mainViewModel;

    /// <summary>
    /// Shared NamedPipe client connected to DataGathering.CoreService for multi-dongle FTDI/ESP3 control and streaming.
    /// Android HTTP synchronization now runs inside DataGathering.CoreService.
    /// </summary>
    public ICoreServiceClient? CoreServiceClient => _coreServiceClient;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemePaletteManager.Initialize(this);

        _coreServiceClient = new CoreServicePipeClient(PipeServerNames.PipeName, TimeSpan.FromSeconds(15));

        IBleDataRepository repository = new SqliteBleDataRepository(coreServiceClient: _coreServiceClient);
        IEnOceanDataRepository enOceanRepository = new SqliteEnOceanDataRepository();
        IBleTelegramDecoder decoder = new Stm550bTelegramDecoder();
        IDispatcherService dispatcher = new WpfDispatcherService(Dispatcher);
        IPeriodicTimerService timer = new WpfPeriodicTimerService();
        IShellService shellService = new WpfShellService();
        ICsvExportService csvExportService = new WpfCsvExportService();

        _mainViewModel = new MainViewModel(
            repository,
            decoder,
            dispatcher,
            timer,
            new TimeAxis(),
            new TemperaturAxis(),
            new HumidityAxis(),
            shellService,
            coreServiceClient: _coreServiceClient,
            csvExportService: csvExportService,
            enOceanRepository: enOceanRepository);

        var mainWindow = new MainWindow(_mainViewModel);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        _mainViewModel = null;

        _coreServiceClient?.Dispose();
        _coreServiceClient = null;

        ThemePaletteManager.Shutdown();
        base.OnExit(e);
    }
}
