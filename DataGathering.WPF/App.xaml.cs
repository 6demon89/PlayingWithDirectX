using DataGathering.DataContext;
using System.Windows;

namespace DataGathering.WPF
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private HttpSyncServer? _syncServer;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var storage = new DataStorage();
            _syncServer = new HttpSyncServer(storage);
            _ = Task.Run(() => _syncServer.StartAsync());
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _syncServer?.Dispose();
            base.OnExit(e);
        }
    }

}
