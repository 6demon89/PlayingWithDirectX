using DataGathering.Model;
using DataGathering.Service;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace DataGathering;

public partial class MainPage : ContentPage, INotifyPropertyChanged
{

    public ObservableCollection<string> Log { get; set; } = new();
    public ObservableCollection<TelegramDescriptor> DecodedSelectedTelegram { get; set; } = new();

    public string LastUpdateTime { get; set; }
    public string Temperature { get; set; }
    public string Humidity { get; set; }

    private STM550BEncoder Encoder = new STM550BEncoder();

    public MainPage()
    {
        InitializeComponent();
        BindingContext = this;
    }

    private void AddLog(string message)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Log.Add(message);
        });
    }

    private void AdvHandling(object? sender, BleAdvertisementEventArgs e)
    {
        AddLog($"📡 Device: {e.DeviceAddress}, RSSI: {e.Rssi}");
        try
        {
            if (e.ManufacturerDataHex is null)
                return;
            if (e.DeviceAddress.StartsWith("E500") || e.DeviceAddress.EndsWith("00E5"))
            {
                try
                {
                    var data = Encoder.Encode(e.ManufacturerDataHex);
                    foreach (var item in data)
                    {
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            DecodedSelectedTelegram.Add(item);
                        });
                    }
                    var tempCollection = DecodedSelectedTelegram.ToList();
                    if (tempCollection.Any(x => x.Property == "TEMPERATURE"))
                    {
                        var _ttemp = tempCollection
                        .Where(x => x.Property == "TEMPERATURE")
                        .Select(x => float.Parse(x.Value.Replace(" °C", string.Empty)))
                        .Average();
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            Temperature = $"{_ttemp:0.00} °C";
                            OnPropertyChanged(nameof(Temperature));
                        });
                    }
                    if (tempCollection.Any(x => x.Property == "HUMIDITY"))
                    {
                        var _thum = tempCollection
                        .Where(x => x.Property == "HUMIDITY")
                        .Select(x => float.Parse(x.Value.Replace(" % r.h.", string.Empty)))
                        .Average();
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            Humidity = $"{_thum}  % r.h.";
                            OnPropertyChanged(nameof(Humidity));
                        });
                    }
                    MainThread.BeginInvokeOnMainThread(() => 
                    {
                        LastUpdateTime = DateTime.Now.ToString("HH:mm:ss:ff");
                        OnPropertyChanged(nameof(LastUpdateTime));
                    });
                }
                catch (Exception ex)
                {
                    AddLog($"Error decoding data: {ex.Message}");
                }
            }

        }
        catch (Exception ex)
        {
            AddLog($"Error decoding data: {ex.Message}");
        }
    }

    private async void ContentPage_Loaded(object sender, EventArgs e)
    {
        await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
#if WINDOWS
        var scanner = new DataGathering.WinUI.BLEControl();
        scanner.AdvertisementReceived += AdvHandling;
        scanner.StartScan();
#elif ANDROID
        var scanner = new BleScanner();
        scanner.AdvertisementReceived += AdvHandling;

        scanner.StartScan();
#endif
    }
}
