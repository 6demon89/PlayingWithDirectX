namespace DataGathering.WPF.Models;

public enum SensorAuthStatus : byte
{
    Unencrypted = 0,
    MissingKey = 1,
    Authenticated = 2
}

