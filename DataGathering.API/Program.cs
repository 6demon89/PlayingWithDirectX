// ============================================================================
// File: DataGathering.API/Program.cs
// Purpose: Configures and starts the ASP.NET Core Web API server, including
//          REST controllers, SignalR real-time hub, OpenAPI docs, and an
//          experimental Named Pipe client helper for talking to the background service.
// Connections: Connects to DataGathering.Pipes (Named Pipe IPC with
//              DataGatheringBLeBackgroundService) and hosts SignalR/HTTP endpoints.
// ============================================================================


using DataGathering.Pipes;
using Microsoft.AspNetCore.SignalR;
using System.Diagnostics.Contracts;

namespace DataGathering.API;

/// <summary>
/// Placeholder class intended for BLE data access or models in the API project.
/// </summary>
public class BLEData
{

}

/// <summary>
/// Interactive console-based client that connects to the background service over a
/// Windows Named Pipe (a fast local inter-process communication channel between two apps
/// on the same machine).
/// </summary>
public class LocalPipeClient
{
    /// <summary>
    /// Opens a connection to the named pipe server, prints incoming replies, and reads
    /// text commands typed into the console until the user enters "quit".
    /// </summary>
    public LocalPipeClient()
    {
        // Create a pipe client targeting the shared pipe name defined in DataGathering.Pipes.
        var client = new PipeClient(PipeServerNames.PipeName);
        // Subscribe ("+=") our handler method so it runs whenever the server sends a message back.
        client.MessageReceivedEvent += PipeClient_MessageReceivedEvent;
        // Connect to the background service's pipe server and start listening.
        client.Start();
        Console.WriteLine("Initializing Pipe Complete");
        // Loop continuously until the user types "quit".
        bool isQuitRequested = false;
        while (!isQuitRequested)
        {
            // Wait for a line of text typed by the user in the console.
            var command = Console.ReadLine();
            // Skip blank lines or null input and prompt again on the next iteration.
            if (string.IsNullOrEmpty(command))
                continue;
            // Exit the loop if the user requested to quit; otherwise send the text over the pipe.
            if (command == "quit")
                isQuitRequested = true;
            else
                client.SendMessage(command);
        }
    }


    /// <summary>
    /// Event callback executed whenever a message arrives from the Named Pipe server.
    /// <c>object? sender</c> uses a nullable reference type (<c>?</c>), meaning <c>sender</c> may be <c>null</c>.
    /// </summary>
    /// <param name="sender">The object that raised the event (may be null).</param>
    /// <param name="e">Event data containing the received message text.</param>
    private static void PipeClient_MessageReceivedEvent(object? sender, MessageReceivedEventArgs e)
    {
        // Print the server's response directly to the console.
        Console.WriteLine(e.Message);
    }
}
/// <summary>
/// SignalR Hub enabling real-time, two-way WebSocket-style messaging between the API
/// server and connected web/desktop clients at the "/Chat" endpoint.
/// </summary>
public class ChatHub : Hub
{
    /// <summary>
    /// Broadcasts a message to every currently connected SignalR client.
    /// The <c>=&gt;</c> syntax is an expression-bodied method shorthand for a single-statement method.
    /// </summary>
    /// <param name="user">Display name of the sender.</param>
    /// <param name="message">The text message to broadcast.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous broadcast operation.</returns>
    public async Task SendMessage(string user, string message)
        => await Clients.All.SendAsync("ReceiveMessage", user, message);
}
/// <summary>
/// Main entry point class for the ASP.NET Core Web API application.
/// </summary>
public class Program
{
    /// <summary>
    /// Builds the dependency injection container, configures the HTTP request pipeline,
    /// and starts the web server.
    /// </summary>
    /// <param name="args">Command-line arguments passed at startup.</param>
    public static void Main(string[] args)
    {
        // Create the ASP.NET Core builder, which loads configuration and prepares Dependency Injection (DI).
        var builder = WebApplication.CreateBuilder(args);
        // Register SignalR services so ChatHub can push real-time updates to clients.
        builder.Services.AddSignalR();

        // Add services to the container.

        // Register MVC API controller classes (such as WeatherForecastController).
        builder.Services.AddControllers();
        //// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        // Register OpenAPI/Swagger document generation for exploring API endpoints.
        builder.Services.AddOpenApi();
        // Finalize service registration and build the runnable WebApplication instance.
        var app = builder.Build();
        // Expose ChatHub at the URL path "/Chat".
        app.MapHub<ChatHub>("/Chat");
        //app.MapGet("/todoitems", async (BLEData db) =>
        //    await db.Todos.ToListAsync());


        //// Configure the HTTP request pipeline.
        // Only expose the OpenAPI JSON endpoint when running in the Development environment.
        if (app.Environment.IsDevelopment())
        //{
            app.MapOpenApi();
        //}

        // Automatically redirect plain HTTP requests to encrypted HTTPS.
        app.UseHttpsRedirection();

        ////app.UseAuthorization();


        // Wire up attribute-routed controller endpoints (e.g., /WeatherForecast).
        app.MapControllers();

        // Define a minimal GET "/" endpoint using a lambda expression (() => ...) that returns "Hello world!".
        app.MapGet("/", () => "Hello world!");

        // Start listening for incoming HTTP requests and block until the app shuts down.
        app.Run();
    }
}
