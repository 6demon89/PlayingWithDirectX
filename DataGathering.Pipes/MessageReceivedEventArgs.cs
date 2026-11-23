namespace DataGathering.Pipes;

public class MessageReceivedEventArgs : EventArgs
{
    public string ClientID { get; set; }
    public string Message { get; set; }
}
