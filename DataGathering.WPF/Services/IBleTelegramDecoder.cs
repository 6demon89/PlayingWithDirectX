using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

public interface IBleTelegramDecoder
{
    DecodedSensorBatch Decode(IReadOnlyList<BleAdvertisementProjection> advertisements);
}

