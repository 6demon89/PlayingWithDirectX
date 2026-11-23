using DataGathering.DataContext;
using DataGathering.WPF.Models;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.WPF.Services;

public sealed class SqliteBleDataRepository : IBleDataRepository
{
    private readonly DataStorage _storage;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private int _disposed;

    public string DatabasePath => _storage.Path;

    public SqliteBleDataRepository(string? databasePath = null)
        : this(new DataStorage(databasePath))
    {
    }

    public SqliteBleDataRepository(DataStorage storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        _storage = storage;
    }

    public async Task<int> GetMaxAdvertisementIdAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return await _storage.BLEDataSet
                .Select(item => (int?)item.Id)
                .MaxAsync(cancellationToken)
                .ConfigureAwait(false) ?? 0;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<BleAdvertisementProjection>> GetAdvertisementsAsync(
        DateTime? startInclusive,
        DateTime? endExclusive,
        int? afterIdExclusive,
        int maxIdInclusive,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            IQueryable<BleAdvertisement> query = _storage.BLEDataSet;
            if (startInclusive.HasValue)
                query = query.Where(item => item.RecievedAt >= startInclusive.Value);
            if (endExclusive.HasValue)
                query = query.Where(item => item.RecievedAt < endExclusive.Value);
            if (afterIdExclusive.HasValue)
                query = query.Where(item => item.Id > afterIdExclusive.Value);

            return await query
                .Where(item => item.Id <= maxIdInclusive)
                .OrderBy(item => item.RecievedAt)
                .Select(item => new BleAdvertisementProjection(
                    item.Id,
                    item.RecievedAt,
                    item.DeviceAddress,
                    item.Rssi,
                    item.AdvertisementData))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _dbLock.Wait();
        try
        {
            _storage.Dispose();
        }
        finally
        {
            _dbLock.Release();
            _dbLock.Dispose();
        }
    }
}

