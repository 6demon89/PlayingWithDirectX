using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

public interface IBleDataRepository : IDisposable
{
    string DatabasePath { get; }

    Task<int> GetMaxAdvertisementIdAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BleAdvertisementProjection>> GetAdvertisementsAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken = default);
}

