// IAlertService.cs: Defines C# interfaces (contracts) for showing alerts, navigating between pages, and BLE services.
// An "interface" declares WHAT methods a service must provide without specifying HOW they are implemented.

// Standard .NET namespaces for core types, collections, LINQ, text, and async Tasks.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

// Places these interfaces inside the DataGathering.Interface namespace.
namespace DataGathering.Interface;

/// <summary>
/// Contract for displaying popup alert and confirmation dialogs to the user.
/// Implemented by <c>AlertService</c> in the Service folder.
/// </summary>
public interface IAlertService
{
    /// <summary>
    /// Asynchronously displays a simple alert popup with a single dismiss button.
    /// "Task" means the caller can "await" until the user closes the popup.
    /// </summary>
    /// <param name="title">The heading text of the popup dialog.</param>
    /// <param name="message">The body text shown inside the popup.</param>
    /// <param name="cancel">Label for the dismiss button (defaults to "OK").</param>
    /// <returns>A <see cref="Task"/> that completes when the user dismisses the alert.</returns>
    Task ShowAlertAsync(string title, string message, string cancel = "OK");

    /// <summary>
    /// Asynchronously displays a yes/no confirmation popup and returns the user's choice.
    /// </summary>
    /// <param name="title">The heading text of the confirmation dialog.</param>
    /// <param name="message">The question or prompt shown to the user.</param>
    /// <param name="accept">Label for the affirmative button (defaults to "Yes").</param>
    /// <param name="cancel">Label for the negative button (defaults to "No").</param>
    /// <returns>A <see cref="Task{TResult}"/> yielding <c>true</c> if accepted, or <c>false</c> if cancelled.</returns>
    Task<bool> ShowConfirmationAsync(string title, string message, string accept = "Yes", string cancel = "No");

    /// <summary>
    /// Fire-and-forget version of <see cref="ShowAlertAsync"/> that dispatches the alert onto the UI thread without returning a Task.
    /// </summary>
    /// <param name="title">The heading text of the popup dialog.</param>
    /// <param name="message">The body text shown inside the popup.</param>
    /// <param name="cancel">Label for the dismiss button (defaults to "OK").</param>
    void ShowAlert(string title, string message, string cancel = "OK");

    /// <summary>
    /// Fire-and-forget confirmation dialog that invokes a callback delegate once the user chooses Yes or No.
    /// "Action&lt;bool&gt;" is a delegate (function reference) taking a bool result and returning nothing.
    /// </summary>
    /// <param name="title">The heading text of the confirmation dialog.</param>
    /// <param name="message">The question or prompt shown to the user.</param>
    /// <param name="callback">Callback function invoked with <c>true</c> (accept) or <c>false</c> (cancel).</param>
    /// <param name="accept">Label for the affirmative button (defaults to "Yes").</param>
    /// <param name="cancel">Label for the negative button (defaults to "No").</param>
    void ShowConfirmation(string title, string message, Action<bool> callback,
                          string accept = "Yes", string cancel = "No");
}

/// <summary>
/// Contract for Shell-based page navigation across the application.
/// </summary>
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

/// <summary>
/// Marker interface reserved for future cross-platform Bluetooth Low Energy (BLE) service abstractions.
/// </summary>
public interface IBLEService
{

}