
using DataGathering.Pipes;
using Microsoft.AspNetCore.SignalR;
using System.Diagnostics.Contracts;

namespace DataGathering.API;

public class BLEData
{

}

public class LocalPipeClient
{
    public LocalPipeClient()
    {
        var client = new PipeClient(PipeServerNames.PipeName);
        client.MessageReceivedEvent += PipeClient_MessageReceivedEvent;
        client.Start();
        Console.WriteLine("Initializing Pipe Complete");
        bool isQuitRequested = false;
        while (!isQuitRequested)
        {
            var command = Console.ReadLine();
            if (string.IsNullOrEmpty(command))
                continue;
            if (command == "quit")
                isQuitRequested = true;
            else
                client.SendMessage(command);
        }
    }


    private static void PipeClient_MessageReceivedEvent(object? sender, MessageReceivedEventArgs e)
    {
        Console.WriteLine(e.Message);
    }
}
public class ChatHub : Hub
{
    public async Task SendMessage(string user, string message)
        => await Clients.All.SendAsync("ReceiveMessage", user, message);
}
public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSignalR();

        // Add services to the container.

        builder.Services.AddControllers();
        //// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        builder.Services.AddOpenApi();
        var app = builder.Build();
        app.MapHub<ChatHub>("/Chat");
        //app.MapGet("/todoitems", async (BLEData db) =>
        //    await db.Todos.ToListAsync());


        //// Configure the HTTP request pipeline.
        if (app.Environment.IsDevelopment())
        //{
            app.MapOpenApi();
        //}

        app.UseHttpsRedirection();

        ////app.UseAuthorization();


        app.MapControllers();

        app.MapGet("/", () => "Hello world!");

        app.Run();
    }
}
