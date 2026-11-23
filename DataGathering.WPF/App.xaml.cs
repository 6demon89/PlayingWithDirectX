using DataGathering.DataContext;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using DataGathering.WPF.ViewModels;
using DataGathering.WPF.Views;
using System.Diagnostics;
using System.Windows;

namespace DataGathering.WPF;

public partial class App : Application
{
    private DataStorage? _syncStorage;
    private HttpSyncServer? _syncServer;
    private MainViewModel? _mainViewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _syncStorage = new DataStorage();
        _syncServer = new HttpSyncServer(_syncStorage);
        _ = StartSyncServerAsync(_syncServer);

        IBleDataRepository repository = new SqliteBleDataRepository();
        IBleTelegramDecoder decoder = new Stm550bTelegramDecoder();
        IDispatcherService dispatcher = new WpfDispatcherService(Dispatcher);
        IPeriodicTimerService timer = new WpfPeriodicTimerService();
        IShellService shellService = new WpfShellService();

        _mainViewModel = new MainViewModel(
            repository,
            decoder,
            dispatcher,
            timer,
            new TimeAxis(),
            new TemperaturAxis(),
            new HumidityAxis(),
            shellService);

        var mainWindow = new MainWindow(_mainViewModel);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private static async Task StartSyncServerAsync(HttpSyncServer syncServer)
    {
        try
        {
            await Task.Run(() => syncServer.StartAsync()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceError("HTTP sync server terminated with error: {0}", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        _mainViewModel = null;

        _syncServer?.Dispose();
        _syncServer = null;

        _syncStorage?.Dispose();
        _syncStorage = null;

        base.OnExit(e);
    }
}
