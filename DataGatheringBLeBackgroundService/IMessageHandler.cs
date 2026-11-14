using DataGathering.Pipes;

namespace DataGatheringBLeBackgroundService;

public interface IMessageHandler
{
    Task HandleMessageAsync(MessageReceivedEventArgs e, PipeServer pipeServer, string clientId);
}
