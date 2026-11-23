using DataGathering.DataContext;

namespace TestingConsole;

internal class Program
{
    static async Task Main(string[] args)
    {
        Console.WriteLine("==============================================");
        Console.WriteLine("  EnOcean BLE Telegram Windows Sync Server    ");
        Console.WriteLine("==============================================");

        using var storage = new DataStorage();
        using var syncServer = new HttpSyncServer(storage);
        await syncServer.StartAsync();
    }
}
