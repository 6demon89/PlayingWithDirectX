namespace DataGathering.Pipes;

public class ClientDisconnectedEventArgs : EventArgs
{
    public string ClientId { get; set; }
}
