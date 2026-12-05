// ============================================================================
// File: App.xaml.cs
// Purpose: Main entry point and composition root for the WPF desktop application.
//          When the program starts, this file creates the background services
//          (database repositories, pipe client to the core service, decoders,
//          timers, and chart axes), wires them into the MainViewModel, and
//          opens the main application window. When the program closes, it
//          cleanly shuts down and disposes those shared resources.
// ============================================================================

using DataGathering.Charts.Axes;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using DataGathering.WPF.ViewModels;
using DataGathering.WPF.Views;
using System.Windows;

namespace DataGathering.WPF;

/// <summary>
/// Represents the running WPF desktop application (<see cref="Application"/> subclass).
/// C# syntax note: <c>public partial class App : Application</c> means this class is
/// split across two files (this C# code-behind file and <c>App.xaml</c>, which WPF
/// compiles into generated C# code) and inherits built-in desktop app lifecycle
/// behavior from <see cref="Application"/>.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// Holds the Named Pipe IPC client used to talk to the background CoreService process.
    /// The <c>?</c> in <c>CoreServicePipeClient?</c> means this field is nullable (it starts
    /// as <c>null</c> before startup and returns to <c>null</c> after shutdown).
    /// </summary>
    private CoreServicePipeClient? _coreServiceClient;

    /// <summary>
    /// Holds the root view model that drives the main window's UI state and commands.
    /// Nullable (<c>?</c>) because it only exists while the application is running.
    /// </summary>
    private MainViewModel? _mainViewModel;

    /// <summary>
    /// Shared NamedPipe client connected to DataGathering.CoreService for multi-dongle FTDI/ESP3 control and streaming.
    /// Android HTTP synchronization now runs inside DataGathering.CoreService.
    /// C# syntax note: <c>=&gt;</c> defines a read-only expression-bodied property that returns <c>_coreServiceClient</c>.
    /// </summary>
    public ICoreServiceClient? CoreServiceClient => _coreServiceClient;

    /// <summary>
    /// Runs automatically when WPF finishes initializing the application, before any window is shown.
    /// Builds all services (manual Dependency Injection / composition root) and shows <see cref="MainWindow"/>.
    /// </summary>
    /// <param name="e">Startup arguments passed to the application (such as command-line arguments).</param>
    protected override void OnStartup(StartupEventArgs e)
    {
        // Let the base WPF Application class run its standard startup logic first.
        base.OnStartup(e);

        // Initialize the app's light/dark color palette manager so XAML theme resources are ready.
        ThemePaletteManager.Initialize(this);

        // Create the Named Pipe client that communicates with DataGathering.CoreService,
        // waiting up to 15 seconds when connecting or sending requests.
        _coreServiceClient = new CoreServicePipeClient(PipeServerNames.PipeName, TimeSpan.FromSeconds(15));

        // Create the concrete service implementations (typed by their interfaces so the
        // MainViewModel stays decoupled from specific database or UI implementations).
        IBleDataRepository repository = new SqliteBleDataRepository(coreServiceClient: _coreServiceClient);
        IEnOceanDataRepository enOceanRepository = new SqliteEnOceanDataRepository();
        IBleTelegramDecoder decoder = new Stm550bTelegramDecoder();
        IDispatcherService dispatcher = new WpfDispatcherService(Dispatcher);
        IPeriodicTimerService timer = new WpfPeriodicTimerService();
        IShellService shellService = new WpfShellService();
        ICsvExportService csvExportService = new WpfCsvExportService();
        IFileDialogService fileDialogService = new WpfFileDialogService();
        IClipboardService clipboardService = new WpfClipboardService();

        // Construct the root MainViewModel, passing in all required services and chart axis formatters.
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
            enOceanRepository: enOceanRepository,
            fileDialogService: fileDialogService,
            clipboardService: clipboardService);

        // Create the main application window with a pure parameterless constructor and bind its DataContext.
        var mainWindow = new MainWindow
        {
            DataContext = _mainViewModel
        };
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    /// <summary>
    /// Runs automatically when the application is shutting down so background timers,
    /// database handles, pipe connections, and theme listeners are cleanly released.
    /// </summary>
    /// <param name="e">Exit event data containing the application's exit code.</param>
    protected override void OnExit(ExitEventArgs e)
    {
        // Safely dispose the MainViewModel if it was created (the "?." null-conditional
        // operator skips calling Dispose() if _mainViewModel is already null), then clear the field.
        _mainViewModel?.Dispose();
        _mainViewModel = null;

        // Safely close and dispose the Named Pipe client connection to CoreService, then clear the field.
        _coreServiceClient?.Dispose();
        _coreServiceClient = null;

        // Tear down theme change listeners registered during OnStartup.
        ThemePaletteManager.Shutdown();

        // Call the base WPF Application exit handler to complete shutdown.
        base.OnExit(e);
    }
}
