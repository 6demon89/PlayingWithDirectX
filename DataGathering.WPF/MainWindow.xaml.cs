using DataGathering.Common;
using DataGathering.DataContext;
using DataGathering.WPF.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace DataGathering.WPF;

public class BatchObservableCollection<T> : ObservableCollection<T>
{
    private bool _suppressNotification = false;

    public void AddRange(IEnumerable<T> items)
    {
        if (items == null) throw new ArgumentNullException(nameof(items));
        _suppressNotification = true;
        foreach (var item in items)
        {
            Add(item);
        }
        _suppressNotification = false;
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
    }

    protected override void OnCollectionChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressNotification)
        {
            base.OnCollectionChanged(e);
        }
    }
}

public partial class MainWindow : Window, INotifyPropertyChanged
{
    readonly DataStorage _storage;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DbPath { get; set; }
    DispatcherTimer _timer = new DispatcherTimer();

    public IAxisPreprocessor XAxisTime { get; set; } = new TimeAxis();
    public IAxisPreprocessor YAxisTemperature { get; set; } = new TemperaturAxis();
    public IAxisPreprocessor YAxisHumidity { get; set; } = new HumidityAxis();


    public BatchObservableCollection<string> Log { get; set; } = new();
    public BatchObservableCollection<TelegramDescriptor> DecodedSelectedTelegram { get; set; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsTemperature { get; set; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsHumidity { get; set; } = new();


    public string LastUpdateTime { get; set; }
    public string Temperature { get; set; }
    public string TemperatureLow { get; set; }
    public string TemperatureHigh { get; set; }

    public string Humidity { get; set; }
    public string HumidityLow { get; set; }
    public string HumidityHigh { get; set; }

    private STM550BEncoder Encoder = new STM550BEncoder();

    int lastID = 0;
    int lastRFID = 0;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _storage = new DataStorage();
        DbPath = _storage.Path;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DbPath)));

        _timer.Interval = TimeSpan.FromSeconds(1);

        _timer.Tick += (s, e) => DataFromStorage();
        //TestDataSeed();
        _timer.Start();
        DataFromStorage();
    }

    private void DataFromStorage()
    {
        if (_storage != null)
        {
            var last = _storage.BLEDataSet.OrderByDescending(x => x.Id).FirstOrDefault();
            if (last != null && last.Id > lastID)
            {
                var t = _storage.BLEDataSet
                .Where(x => x.RecievedAt.Date == DateTime.Today || x.RecievedAt.Date == DateTime.Today.AddDays(-1))
                .Where(x => x.Id > lastID)
                .OrderBy(x => x.RecievedAt)
                .Take(300_000)
                .ToList();
                lastID = last.Id;
                foreach (var item in t)
                {
                    if (item.AdvertisementData is not null)
                    {
                        var data = Encoder.Encode(item.AdvertisementData);
                        foreach (var telegram in data)
                        {
                            App.Current.Dispatcher.Invoke(() =>
                            {
                                DecodedSelectedTelegram.Add(telegram);
                                if (telegram.Property == "TEMPERATURE")
                                {
                                    DateTime datetime = DateTime.UtcNow;
                                    DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                                    double unixtimestamp = (item.RecievedAt - epoch).TotalSeconds;
                                    var t = new ChartItem
                                        (
                                        unixtimestamp,
                                        float.Parse(telegram.Value.Replace(" °C", string.Empty)),
                                        item.DeviceAddress,
                                        " °C");
                                    ChartItemsTemperature.Add(t
                                        );
                                }
                                if (telegram.Property == "HUMIDITY")
                                {
                                    DateTime datetime = DateTime.UtcNow;
                                    DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                                    double unixtimestamp = (item.RecievedAt - epoch).TotalSeconds;
                                    var t = new ChartItem
                                        (
                                        unixtimestamp,
                                        float.Parse(telegram.Value.Replace(" % r.h.", string.Empty)),
                                        item.DeviceAddress,
                                        " % r.h."
                                        );
                                    ChartItemsHumidity.Add(t
                                        );
                                }
                            });
                        }
                    }
                }
                UpdateAvegare();
            }
        }
    }

    int counter = 0;
    private void TestDataSeed()
    {
        List<ChartItem> temp = new();
        List<ChartItem> temp1 = new();
        List<ChartItem> temp2 = new();
        DateTime datetime = DateTime.UtcNow;
        DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 50; i++)
        {
            temp.Add(
                new ChartItem(DateTime.Now.Millisecond + counter++, (float)(Math.Sin(counter / 10.0) * 10.0 + 20.0),
                "DemoSensor",
                " °C"));
            temp2.Add(
               new ChartItem(DateTime.Now.Millisecond + counter++, (float)(Math.Sin(counter / 10.0) * 10.0 + 40.0),
               "SecondDemoSensor",
               " °C"));
            temp1.Add(
               new ChartItem(DateTime.Now.Millisecond + counter++, (float)(Math.Sin(counter / 10.0) * 10.0 + 60.0),
               "ThirdDemoSensor",
               " °C"));
        }
        ChartItemsTemperature.AddRange(temp);
        ChartItemsTemperature.AddRange(temp1);
        ChartItemsTemperature.AddRange(temp2);
    }

    public void UpdateAvegare()
    {
        var tempCollection = DecodedSelectedTelegram.ToList();
        if (tempCollection.Any(x => x.Property == "TEMPERATURE"))
        {
            var _ttemp = tempCollection
            .Where(x => x.Property == "TEMPERATURE")
            .Select(x => float.Parse(x.Value.Replace(" °C", string.Empty)))
            .Average();
            var _ttempLow = tempCollection
            .Where(x => x.Property == "TEMPERATURE")
            .Select(x => float.Parse(x.Value.Replace(" °C", string.Empty)))
            .Min();
            var _ttempHigh = tempCollection
           .Where(x => x.Property == "TEMPERATURE")
           .Select(x => float.Parse(x.Value.Replace(" °C", string.Empty)))
           .Max();
            App.Current.Dispatcher.Invoke(() =>
            {
                Temperature = $"{_ttemp:0.00} °C";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Temperature)));

                TemperatureLow = $"{_ttempLow:0.00} °C";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TemperatureLow)));

                TemperatureHigh = $"{_ttempHigh:0.00} °C";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TemperatureHigh)));

            });
        }
        if (tempCollection.Any(x => x.Property == "HUMIDITY"))
        {
            var _thum = tempCollection
            .Where(x => x.Property == "HUMIDITY")
            .Select(x => float.Parse(x.Value.Replace(" % r.h.", string.Empty)))
            .Average();

            var _thumLow = tempCollection
           .Where(x => x.Property == "HUMIDITY")
           .Select(x => float.Parse(x.Value.Replace(" % r.h.", string.Empty)))
           .Min();

            var _thumHigh = tempCollection
           .Where(x => x.Property == "HUMIDITY")
           .Select(x => float.Parse(x.Value.Replace(" % r.h.", string.Empty)))
           .Max();


            App.Current.Dispatcher.Invoke(() =>
            {
                Humidity = $"{_thum}  % r.h.";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Humidity)));
                HumidityLow = $"{_thumLow}  % r.h.";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HumidityLow)));
                HumidityHigh = $"{_thumHigh}  % r.h.";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HumidityHigh)));
            });
        }
        App.Current.Dispatcher.Invoke(() =>
        {
            LastUpdateTime = DateTime.Now.ToString("HH:mm:ss:ff dd.MM.yyyy");
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastUpdateTime)));
        });
    }
}
