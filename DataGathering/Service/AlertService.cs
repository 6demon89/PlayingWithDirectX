// AlertService.cs: Contains shared BLE event models/interfaces and concrete MAUI service implementations
// for Shell page navigation and popup alert/confirmation dialogs.

// Imports the IAlertService and INavigationService interface definitions.
using DataGathering.Interface;

// Places these types inside the DataGathering.Service namespace.
namespace DataGathering.Service;

/// <summary>
/// Cross-platform contract implemented by platform-specific BLE scanners (e.g., Windows BLEControl and Android BleScanner).
/// </summary>
public interface IBLEControl
{
    /// <summary>
    /// Starts scanning for nearby Bluetooth Low Energy (BLE) advertisement packets.
    /// </summary>
    public void StartScan();

    /// <summary>
    /// Stops an active BLE scan to conserve battery and system resources.
    /// </summary>
    public void StopScan();

    /// <summary>
    /// Event raised whenever a BLE advertisement packet is received from a nearby device.
    /// "EventHandler&lt;T&gt;" is the standard .NET pattern for publishing notifications to subscribers.
    /// </summary>
    public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;

}

/// <summary>
/// Event payload containing parsed metadata and raw bytes from a single BLE advertisement packet.
/// Inherits from <see cref="EventArgs"/> so it can be passed through standard .NET events.
/// </summary>
public class BleAdvertisementEventArgs : EventArgs
{
    /// <summary>
    /// Hexadecimal Bluetooth MAC address of the broadcasting device.
    /// </summary>
    public string DeviceAddress { get; set; }

    /// <summary>
    /// Received Signal Strength Indicator (RSSI) in dBm (closer to 0 means stronger signal).
    /// </summary>
    public int Rssi { get; set; }

    /// <summary>
    /// Complete raw BLE advertisement bytes reported by the OS Bluetooth stack.
    /// </summary>
    public byte[] AdvertisementData { get; set; }

    /// <summary>
    /// Manufacturer-specific payload bytes extracted from the advertisement (for EnOcean company ID 0x03DA).
    /// </summary>
    public byte[] ManufacturerDataHex { get; set; }

    /// <summary>
    /// List of advertised GATT service UUIDs (Guid values) included in the packet, if any.
    /// </summary>
    public List<Guid> ServiceUuids { get; set; }
}

/// <summary>
/// Implements <see cref="INavigationService"/> using .NET MAUI's <see cref="Shell.Current"/> router.
/// "internal" restricts visibility to within this project assembly.
/// </summary>
internal class NavigationService : INavigationService
{
    /// <summary>
    /// Navigates to the initial "//Overview" Shell route using an expression-bodied method ("=&gt;").
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous navigation operation.</returns>
    public Task InitializeAsync() => NavigateToAsync("//Overview");

    /// <summary>
    /// Navigates to a registered MAUI Shell route, optionally passing a dictionary of route parameters.
    /// Uses the ternary operator ("condition ? valueIfTrue : valueIfFalse") to choose the overload.
    /// </summary>
    /// <param name="route">Target Shell route path.</param>
    /// <param name="parameters">Optional key-value navigation parameters passed to the destination page.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous navigation operation.</returns>
    public Task NavigateToAsync(string route, IDictionary<string, object> parameters = null)
        => parameters is not null
        ? Shell.Current.GoToAsync(new ShellNavigationState(route), parameters)
        : Shell.Current.GoToAsync(new ShellNavigationState(route));

    /// <summary>
    /// Navigates back one page in the Shell stack using the special ".." relative route.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous backward navigation.</returns>
    public Task PopAsync() => Shell.Current.GoToAsync("..");
}

/// <summary>
/// Implements <see cref="IAlertService"/> by delegating popup dialogs to <c>Application.Current.MainPage</c>.
/// </summary>
internal class AlertService : IAlertService
{
    /// <summary>
    /// Displays an asynchronous alert popup on the active MainPage.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Dialog body message.</param>
    /// <param name="cancel">Dismiss button text (defaults to "OK").</param>
    /// <returns>A <see cref="Task"/> that completes when the user taps the dismiss button.</returns>
    public Task ShowAlertAsync(string title, string message, string cancel = "OK")
    {
        return Application.Current.MainPage.DisplayAlert(title, message, cancel);
    }

    /// <summary>
    /// Displays an asynchronous two-button confirmation popup on the active MainPage.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Confirmation prompt message.</param>
    /// <param name="accept">Confirm button text (defaults to "Yes").</param>
    /// <param name="cancel">Cancel button text (defaults to "No").</param>
    /// <returns>A <see cref="Task{TResult}"/> returning <c>true</c> if accepted, or <c>false</c> if cancelled.</returns>
    public Task<bool> ShowConfirmationAsync(string title, string message, string accept = "Yes", string cancel = "No")
    {
        return Application.Current.MainPage.DisplayAlert(title, message, accept, cancel);
    }

    /// <summary>
    /// Shows an alert without requiring the caller to await it, dispatching execution onto the UI thread.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Dialog body message.</param>
    /// <param name="cancel">Dismiss button text (defaults to "OK").</param>
    public void ShowAlert(string title, string message, string cancel = "OK")
    {
        // Dispatcher.Dispatch schedules the async lambda onto the UI thread so popups work even from background code.
        Application.Current.MainPage.Dispatcher.Dispatch(async () =>
            await ShowAlertAsync(title, message, cancel)
        );
    }

    /// <summary>
    /// Shows a confirmation popup without awaiting and forwards the boolean result to a callback function.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Confirmation prompt message.</param>
    /// <param name="callback">Delegate invoked with the user's true/false choice.</param>
    /// <param name="accept">Confirm button text (defaults to "Yes").</param>
    /// <param name="cancel">Cancel button text (defaults to "No").</param>
    public void ShowConfirmation(string title, string message, Action<bool> callback,
                                 string accept = "Yes", string cancel = "No")
    {
        // Dispatch onto the UI thread, await the user's button tap, then invoke the caller's callback with the result.
        Application.Current.MainPage.Dispatcher.Dispatch(async () =>
        {
            bool answer = await ShowConfirmationAsync(title, message, accept, cancel);
            callback(answer);
        });
    }
}
