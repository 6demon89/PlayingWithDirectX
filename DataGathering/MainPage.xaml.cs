// MainPage.xaml.cs: The C# code-behind for MainPage.xaml.
// It starts Bluetooth Low Energy (BLE) scanning, filters for EnOcean STM550B sensor advertisements,
// decodes raw sensor bytes into readable values, computes running averages, and updates the UI.

// Imports the STM550BEncoder and TelegramDescriptor types.
using DataGathering.Model;
// Imports BleAdvertisementEventArgs and platform BLE service contracts.
using DataGathering.Service;
// Imports ObservableCollection<T>, a list that automatically notifies the UI when items are added/removed.
using System.Collections.ObjectModel;
// Imports INotifyPropertyChanged, which notifies bound UI Labels when string properties change.
using System.ComponentModel;

// File-scoped namespace declaration: all types in this file belong to DataGathering.
namespace DataGathering;

/// <summary>
/// Code-behind and data-binding source for the app's main sensor monitoring page.
/// "partial" merges this file with XAML-generated code; it inherits from <see cref="ContentPage"/>
/// and implements <see cref="INotifyPropertyChanged"/> for two-way/one-way UI data binding.
/// </summary>
public partial class MainPage : ContentPage, INotifyPropertyChanged
{

    /// <summary>
    /// Stores log messages shown in the bottom ListView.
    /// "new()" is target-typed object creation (short for new ObservableCollection&lt;string&gt;()).
    /// </summary>
    public ObservableCollection<string> Log { get; set; } = new();

    /// <summary>
    /// Stores decoded sensor property/value pairs displayed in the main ListView.
    /// </summary>
    public ObservableCollection<TelegramDescriptor> DecodedSelectedTelegram { get; set; } = new();

    /// <summary>
    /// Formatted timestamp string (HH:mm:ss:ff) of the most recent decoded sensor packet.
    /// </summary>
    public string LastUpdateTime { get; set; }

    /// <summary>
    /// Formatted average temperature reading across received packets (e.g., "23.45 °C").
    /// </summary>
    public string Temperature { get; set; }

    /// <summary>
    /// Formatted average humidity reading across received packets (e.g., "48.5  % r.h.").
    /// </summary>
    public string Humidity { get; set; }

    /// <summary>
    /// Decoder instance that parses raw EnOcean STM550B BLE manufacturer data bytes.
    /// </summary>
    private STM550BEncoder Encoder = new STM550BEncoder();

    /// <summary>
    /// Initializes <see cref="MainPage"/> and sets itself as the XAML BindingContext.
    /// </summary>
    public MainPage()
    {
        // Builds the XAML visual tree declared in MainPage.xaml.
        InitializeComponent();
        // Sets BindingContext = this so XAML {Binding ...} expressions read properties from this MainPage instance.
        BindingContext = this;
    }

    /// <summary>
    /// Safely appends a status or error message to the <see cref="Log"/> collection on the UI thread.
    /// </summary>
    /// <param name="message">The text line to append to the on-screen log.</param>
    private void AddLog(string message)
    {
        // BLE callbacks arrive on background threads, so UI-bound collections must be updated via MainThread.
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Log.Add(message);
        });
    }

    /// <summary>
    /// Event handler invoked whenever the platform BLE scanner receives an advertisement packet.
    /// "object? sender" may be null; "BleAdvertisementEventArgs e" carries the packet address, RSSI, and payload.
    /// </summary>
    /// <param name="sender">The BLE scanner instance that raised the event.</param>
    /// <param name="e">Captured BLE advertisement details (address, signal strength, and raw payload bytes).</param>
    private void AdvHandling(object? sender, BleAdvertisementEventArgs e)
    {
        // Log every received BLE device address and signal strength (RSSI in dBm) using string interpolation ($"...").
        AddLog($"📡 Device: {e.DeviceAddress}, RSSI: {e.Rssi}");
        try
        {
            // Skip advertisements that do not contain EnOcean manufacturer-specific payload bytes.
            if (e.ManufacturerDataHex is null)
                return;
            // Filter by expected STM550B device address prefix/suffix ("E500" or "00E5" depending on byte order).
            if (e.DeviceAddress.StartsWith("E500") || e.DeviceAddress.EndsWith("00E5"))
            {
                try
                {
                    // Decode the raw manufacturer bytes into a list of TelegramDescriptor (Property, Value) pairs.
                    var data = Encoder.Encode(e.ManufacturerDataHex);
                    // Append each decoded sensor reading to the UI-bound ObservableCollection on the main thread.
                    foreach (var item in data)
                    {
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            DecodedSelectedTelegram.Add(item);
                        });
                    }
                    // Take a snapshot copy (.ToList()) so LINQ queries below iterate safely without concurrent modification.
                    var tempCollection = DecodedSelectedTelegram.ToList();
                    // Check if at least one decoded entry is a temperature measurement.
                    if (tempCollection.Any(x => x.Property == "TEMPERATURE"))
                    {
                        // Filter temperature rows, strip the " °C" unit suffix, parse each to float, and compute the mean.
                        var _ttemp = tempCollection
                        .Where(x => x.Property == "TEMPERATURE")
                        .Select(x => float.Parse(x.Value.Replace(" °C", string.Empty)))
                        .Average();
                        // Update the Temperature property on the UI thread and notify XAML bindings to refresh.
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            Temperature = $"{_ttemp:0.00} °C";
                            OnPropertyChanged(nameof(Temperature));
                        });
                    }
                    // Check if at least one decoded entry is a humidity measurement.
                    if (tempCollection.Any(x => x.Property == "HUMIDITY"))
                    {
                        // Filter humidity rows, strip the " % r.h." unit suffix, parse each to float, and compute the mean.
                        var _thum = tempCollection
                        .Where(x => x.Property == "HUMIDITY")
                        .Select(x => float.Parse(x.Value.Replace(" % r.h.", string.Empty)))
                        .Average();
                        // Update the Humidity property on the UI thread and notify XAML bindings to refresh.
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            Humidity = $"{_thum}  % r.h.";
                            OnPropertyChanged(nameof(Humidity));
                        });
                    }
                    // Record the current local time (hours:minutes:seconds:hundredths) and refresh the UI label.
                    MainThread.BeginInvokeOnMainThread(() => 
                    {
                        LastUpdateTime = DateTime.Now.ToString("HH:mm:ss:ff");
                        OnPropertyChanged(nameof(LastUpdateTime));
                    });
                }
                // Catch any parsing or decoding exception for this packet so the app keeps scanning.
                catch (Exception ex)
                {
                    AddLog($"Error decoding data: {ex.Message}");
                }
            }

        }
        // Outer catch handles unexpected errors while inspecting the advertisement event arguments.
        catch (Exception ex)
        {
            AddLog($"Error decoding data: {ex.Message}");
        }
    }

    /// <summary>
    /// Event handler triggered automatically when MainPage finishes loading onto the screen.
    /// "async void" is used specifically for UI event handlers so we can "await" permission prompts without freezing the UI.
    /// </summary>
    /// <param name="sender">The <see cref="ContentPage"/> that fired the Loaded event.</param>
    /// <param name="e">Standard event data.</param>
    private async void ContentPage_Loaded(object sender, EventArgs e)
    {
        // Request runtime location permission, which mobile OSes require before returning BLE scan results.
        await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
// Preprocessor "#if WINDOWS / #elif ANDROID" compiles only the scanner implementation matching the target OS.
#if WINDOWS
        // Instantiate the Windows WinUI BLE watcher, attach AdvHandling to its event, and start scanning.
        var scanner = new DataGathering.WinUI.BLEControl();
        scanner.AdvertisementReceived += AdvHandling;
        scanner.StartScan();
#elif ANDROID
        // Instantiate the Android BleScanner, attach AdvHandling to its event, and start scanning.
        var scanner = new BleScanner();
        scanner.AdvertisementReceived += AdvHandling;

        scanner.StartScan();
#endif
    }
}
