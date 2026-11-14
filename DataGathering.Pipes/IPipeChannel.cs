namespace DataGathering.Pipes;

public interface IPipeChannel
{
    /// <summary>
    /// Starts the communication channel
    /// </summary>
    void Start();

    /// <summary>
    /// Stops the communication channel
    /// </summary>
    void Stop();
}
