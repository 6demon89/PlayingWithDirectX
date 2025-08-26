using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DataGathering.Interface;

public interface IAlertService
{
    Task ShowAlertAsync(string title, string message, string cancel = "OK");

    Task<bool> ShowConfirmationAsync(string title, string message, string accept = "Yes", string cancel = "No");

    void ShowAlert(string title, string message, string cancel = "OK");

    void ShowConfirmation(string title, string message, Action<bool> callback,
                          string accept = "Yes", string cancel = "No");
}

public interface INavigationService
{
    /// <summary>
    /// Performs navigation to one of two pages when the app is launched.
    /// </summary>
    /// <returns></returns>
    Task InitializeAsync();

    /// <summary>
    /// Performs hierarchical navigation to a specified page 
    /// using a registered navigation route.Can optionally
    /// pass named route parameters to use for processing on
    /// the destination page
    /// </summary>
    /// <param name="route"></param>
    /// <param name="routeParameters"></param>
    /// <returns></returns>
    Task NavigateToAsync(string route, IDictionary<string, object> routeParameters = null);

    /// <summary>
    /// Removes the current page from the navigation stack.
    /// </summary>
    /// <returns></returns>
    Task PopAsync();
}

public interface IBLEService
{

}