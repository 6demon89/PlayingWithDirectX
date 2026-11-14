using DataGathering.Pipes;

namespace TestingConsole;

internal class Program
{
    static void Main(string[] args)
    {
        Console.WriteLine("Starting application");
        Console.WriteLine("Initializing Pipe");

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
