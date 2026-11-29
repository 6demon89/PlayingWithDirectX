using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

public interface IEnOceanDataRepository : IDisposable
{
    string DatabasePath { get; }

    Task<IReadOnlyList<EnOceanSenderConfigRecord>> GetAllSenderConfigsAsync(CancellationToken cancellationToken = default);

    Task<SenderAliasSaveResult> UpsertSenderConfigAsync(
        EnOceanSenderConfigRecord config,
        CancellationToken cancellationToken = default);

    Task UpdateSenderSelectionAsync(
        string senderId,
        bool isSelected,
        CancellationToken cancellationToken = default);

    Task UpdateSenderSelectionsBatchAsync(
        IReadOnlyDictionary<string, bool> selections,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredUartChunk>> GetStoredUartChunksAsync(
        DateTime? startUtcInclusive,
        DateTime? endUtcExclusive,
        int maxRows = 50_000,
        CancellationToken cancellationToken = default);
}

