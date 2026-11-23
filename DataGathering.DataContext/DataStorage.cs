using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DataGathering.DataContext;


public class DataStorage: DbContext
{
    public string Path { get; private set; } = string.Empty;

    public DbSet<BleAdvertisement> BLEDataSet { get; set; }
    public DbSet<UartData> UartDatas { get; set; }
    public DbSet<FTDIDevice> FTDIDevices { get; set; }

    public async Task<int> AddFTDIDevice
        (
        string deviceSerialNumber,
        string appName,
        string appVer,
        string frequency,
        string eurID
        )
    {
        var device = await FTDIDevices.FirstOrDefaultAsync(x => x.SerialNumber == deviceSerialNumber);
        if (device is null)
        {
            device = new FTDIDevice() { SerialNumber = deviceSerialNumber };
            var result = await FTDIDevices.AddAsync(new() 
            { 
                SerialNumber = deviceSerialNumber,
                AppName = appName,
                AppVersion = appVer,
                Frequency = frequency,
                EurID = eurID,
                Data = new()
            });
            await SaveChangesAsync();
        }
        return device.Id;
    }

    public async Task<bool> AddUartData(byte[] data,string ftdiSeril,DateTime dateTime)
    {
        var device = await FTDIDevices.FirstOrDefaultAsync(x => x.SerialNumber == ftdiSeril);
        if (device is null)
            return false;
        await UartDatas.AddAsync(new UartData() { RawData = data, RecievedAt = dateTime ,FTDIDeviceId = device.Id});
        //device.Data.Add(new UartData() { RawData = data, RecievedAt = dateTime });
        await SaveChangesAsync();
        return true;
    }

    public DataStorage(string? databasePath = null)
    {
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            string? directory = System.IO.Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(directory) && !System.IO.Directory.Exists(directory))
                System.IO.Directory.CreateDirectory(directory);
            Path = databasePath;
        }
        else
        {
            string pathForSystem = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dataDirectory = System.IO.Path.Combine(pathForSystem, "DataGathering");
            if (!System.IO.Directory.Exists(dataDirectory))
                System.IO.Directory.CreateDirectory(dataDirectory);
            Path = System.IO.Path.Combine(dataDirectory, "products.db");
        }

        Database.EnsureCreated();
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        var connection = new SqliteConnection($"Data Source={Path}");
        connection.Open();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL;";
        cmd.ExecuteNonQuery();

        optionsBuilder.UseSqlite($"Data Source={Path}");
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }
}
