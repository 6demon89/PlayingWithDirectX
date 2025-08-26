using Microsoft.EntityFrameworkCore;

namespace DataGathering.DataContext;

public class DataStorage: DbContext
{
    public string Path { get; private set; } = string.Empty;
    public DbSet<BleAdvertisement> BLEDataSet { get; set; }

    public DataStorage()
    {
        string pathForSystem = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!System.IO.Directory.Exists(System.IO.Path.Combine(pathForSystem, "DataGathering")))
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(pathForSystem, "DataGathering"));
        }
        var dbPath = System.IO.Path.Combine(pathForSystem, "DataGathering", "products.db");
        Path = dbPath;

        Database.EnsureCreated();
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
       
        optionsBuilder.UseSqlite($"Data Source={Path}");
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }
}
