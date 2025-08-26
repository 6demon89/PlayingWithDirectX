using DataGathering.Common;
using DataGathering.DataContext;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace DataGathering.WPF;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window, INotifyPropertyChanged
{
    readonly DataStorage _storage;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DbPath { get; set; }
    DispatcherTimer _timer = new DispatcherTimer();

    public ObservableCollection<string> Log { get; set; } = new();
    public ObservableCollection<TelegramDescriptor> DecodedSelectedTelegram { get; set; } = new();
    public ObservableCollection<ChartItem> ChartItemsTemperature { get; set; } = new();
    public ObservableCollection<ChartItem> ChartItemsHumidity { get; set; } = new();
    public ObservableCollection<ChartItem> ChartItemsPerformance { get; set; } = new();


    public string LastUpdateTime { get; set; }
    public string Temperature { get; set; }
    public string TemperatureLow { get; set; }
    public string TemperatureHigh { get; set; }
    
    public string Humidity { get; set; }
    public string HumidityLow { get; set; }
    public string HumidityHigh { get; set; }

    private STM550BEncoder Encoder = new STM550BEncoder();

    int lastID = 0;
    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _storage = new DataStorage();
        DbPath = _storage.Path;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DbPath)));

        _timer.Interval = TimeSpan.FromMilliseconds(25);

        _timer.Tick += (s, e) =>
        {
            App.Current.Dispatcher.Invoke(() =>
            {
                DateTime dateTime = DateTime.UtcNow;
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                float unixTimestamp = (float)(DateTime.Now - epoch).TotalSeconds;
                ChartItemsPerformance.Add(new ChartItem(unixTimestamp, (float)ChartItemsPerformance.Count(), "00EE00FF", " MB"));
                ChartItemsPerformance.Add(new ChartItem(unixTimestamp, (float)ChartItemsPerformance.Count(), "00EE00F0", " MB"));
            });
            return;
            if (_storage != null)
            {
                var last = _storage.BLEDataSet.OrderByDescending(x => x.Id).FirstOrDefault();
                if (last.Id > lastID)
                {
                    var t = _storage.BLEDataSet
                    .Where(x => x.RecievedAt.Date == DateTime.Today)
                    .Where(x => x.Id > lastID)
                    .OrderBy(x=>x.RecievedAt)
                    .ToList();
                    lastID = last.Id;
                    foreach (var item in t)
                    {
                        if (item.AdvertisementData is not null)
                        {
                            var data = Encoder.Encode(item.AdvertisementData);
                            foreach (var telegram in data)
                            {
                                App.Current.Dispatcher.Invoke((Delegate)(() =>
                                {
                                    DecodedSelectedTelegram.Add(telegram);
                                    if (telegram.Property == "TEMPERATURE")
                                    {
                                        DateTime dateTime = DateTime.UtcNow;
                                        DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                                        float unixTimestamp = (float)(item.RecievedAt - epoch).TotalSeconds;
                                        var t = new ChartItem
                                            (
                                            unixTimestamp,
                                            float.Parse(telegram.Value.Replace(" °C", string.Empty)),
                                            item.DeviceAddress,
                                            " °C\"");
                                        ChartItemsTemperature.Add(t
                                            );
                                    }
                                    if(telegram.Property == "HUMIDITY")
                                    {
                                        DateTime dateTime = DateTime.UtcNow;
                                        DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                                        float unixTimestamp = (float)(item.RecievedAt - epoch).TotalSeconds;
                                        var t = new ChartItem
                                            (
                                            unixTimestamp,
                                            float.Parse(telegram.Value.Replace(" % r.h.", string.Empty)),
                                            item.DeviceAddress,
                                            " % r.h."
                                            );
                                        ChartItemsHumidity.Add(t
                                            );
                                    }
                                }));
                            }
                        }
                    }

                    UpdateAvegare();
                }
            }
        };
        //_timer.Interval = TimeSpan.FromSeconds(10);
        _timer.Start();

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


public readonly struct ChartItem
{
    public readonly float XValue { get; init; }
    public readonly float YValue { get; init; }

    public readonly string SenderID { get; init; }
    public readonly string LabelXPostfix { get; init; }

    public ChartItem(float xValue, float yValue,string id, string label)
    {
        XValue = xValue;
        YValue = yValue;
        SenderID = id;
        LabelXPostfix = label;
    }
}
