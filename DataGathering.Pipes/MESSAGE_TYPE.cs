namespace DataGathering.Pipes;

public enum PIPE_COMMAND_APPLICATION_TYPE
{
    UNKNOWN,
    GET_VERSION,
    GET_AVAILABLE_CONNECTION,
    SUBSCRIBE_TO_CONNECTION,
    GET_STORED_DATA,
}

public enum COMMAND_TYPE
{
    UNKNOWN,
    APPLICATION,
    UART,
}


public interface IPipeCommand
{
    COMMAND_TYPE CommandType { get; }

}

public class PipeComman:IPipeCommand
{
    public COMMAND_TYPE CommandType => COMMAND_TYPE.APPLICATION;
    public PIPE_COMMAND_APPLICATION_TYPE REQUEST { get; set; }


}
