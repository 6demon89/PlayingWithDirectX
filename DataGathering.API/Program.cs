// ============================================================================
// File: DataGathering.API/Program.cs
// Purpose: Defines the Program entry-point class, which acts like the main
//          control tower configuring Dependency Injection (DI), REST
//          controllers, OpenAPI docs, and the SignalR "/Chat" hub before
//          starting the ASP.NET Core web server.
// Solution Role: Bootstraps DataGathering.API and maps HTTP endpoints and
//                ChatHub for incoming web/client connections.
// C# Keywords: namespace, public, class, static, void, var, lambda (() =&gt;).
// ============================================================================

namespace DataGathering.API;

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
