using DataGathering.Interface;

namespace DataGathering.Service;

public interface IBLEControl
{
    public void StartScan();
    public void StopScan();
    public event EventHandler<BleAdvertisementEventArgs> AdvertisementReceived;

}

public class BleAdvertisementEventArgs : EventArgs
{
    public string DeviceAddress { get; set; }
    public int Rssi { get; set; }
    public byte[] AdvertisementData { get; set; }
    public byte[] ManufacturerDataHex { get; set; }
    public List<Guid> ServiceUuids { get; set; }
}
internal class NavigationService : INavigationService
{
    public Task InitializeAsync() => NavigateToAsync("//Overview");

    public Task NavigateToAsync(string route, IDictionary<string, object> parameters = null)
        => parameters is not null
        ? Shell.Current.GoToAsync(new ShellNavigationState(route), parameters)
        : Shell.Current.GoToAsync(new ShellNavigationState(route));

    public Task PopAsync() => Shell.Current.GoToAsync("..");
}

internal class AlertService : IAlertService
{
    public Task ShowAlertAsync(string title, string message, string cancel = "OK")
    {
        return Application.Current.MainPage.DisplayAlert(title, message, cancel);
    }

    public Task<bool> ShowConfirmationAsync(string title, string message, string accept = "Yes", string cancel = "No")
    {
        return Application.Current.MainPage.DisplayAlert(title, message, accept, cancel);
    }

    public void ShowAlert(string title, string message, string cancel = "OK")
    {
        Application.Current.MainPage.Dispatcher.Dispatch(async () =>
            await ShowAlertAsync(title, message, cancel)
        );
    }

    public void ShowConfirmation(string title, string message, Action<bool> callback,
                                 string accept = "Yes", string cancel = "No")
    {
        Application.Current.MainPage.Dispatcher.Dispatch(async () =>
        {
            bool answer = await ShowConfirmationAsync(title, message, accept, cancel);
            callback(answer);
        });
    }
}
