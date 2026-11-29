// ============================================================================
// File: TestingConsole/Program.cs
// Purpose: Standalone console application entry point used to launch and test
//          the EnOcean BLE Telegram Windows HTTP Sync Server locally.
// Connections: Uses DataStorage and HttpSyncServer from DataGathering.DataContext
//              to expose locally captured sensor data over HTTP for syncing.
// ============================================================================

using DataGathering.DataContext;

namespace TestingConsole;

/// <summary>
/// Console application entry class. <c>internal</c> means this class is only
/// accessible inside the TestingConsole project itself.
/// </summary>
internal class Program
{
    /// <summary>
    /// The starting point of the TestingConsole executable.
    /// <c>static</c> means .NET can call it without creating a <c>Program</c> object first,
    /// and <c>async Task</c> lets the method use <c>await</c> for asynchronous server work.
    /// </summary>
    /// <param name="args">Command-line arguments passed when launching the console app.</param>
    /// <returns>A <see cref="Task"/> representing the lifetime of the running sync server.</returns>
    static async Task Main(string[] args)
    {
        // Print a startup banner to the terminal window so the operator knows which tool is running.
        Console.WriteLine("==============================================");
        Console.WriteLine("  EnOcean BLE Telegram Windows Sync Server    ");
        Console.WriteLine("==============================================");

        // "using var" creates a DataStorage database context and guarantees its Dispose() cleanup
        // method runs automatically when Main exits (because DataStorage implements IDisposable).
        using var storage = new DataStorage();
        // Create the HTTP sync server wired to that storage, also auto-disposed on exit.
        using var syncServer = new HttpSyncServer(storage);
        // Start the HTTP server and asynchronously wait ("await") without freezing the thread until it stops.
        await syncServer.StartAsync();
    }
}
