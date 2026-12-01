// ============================================================================
// File: DataGathering/Service/AlertService.cs
// Purpose: Defines the internal AlertService class, which acts like a
//          popup-dialog messenger forwarding IAlertService calls onto MAUI's
//          Application.Current.MainPage and UI Dispatcher thread.
// Solution Role: Implements IAlertService in DataGathering.Service so pages
//                and ViewModels can show alert and confirmation dialogs safely.
// C# Keywords: using, namespace, internal, class, interface (: IAlertService),
//              Task, Task&lt;bool&gt;, void, Action&lt;bool&gt;, async, await, lambda (=&gt;).
// ============================================================================

// Imports the IAlertService interface definition.
using DataGathering.Interface;

// Places AlertService inside the DataGathering.Service namespace.
namespace DataGathering.Service;

/// <summary>
/// Implements <see cref="IAlertService"/> by delegating popup dialogs to <c>Application.Current.MainPage</c>.
/// </summary>
/// <remarks>
/// Think of <see cref="AlertService"/> as a UI-thread announcer: async methods await the user's
/// button tap directly, while fire-and-forget methods schedule the popup safely via <c>Dispatcher.Dispatch</c>.
/// </remarks>
internal class AlertService : IAlertService
{
    /// <summary>
    /// Displays an asynchronous alert popup on the active MainPage.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Dialog body message.</param>
    /// <param name="cancel">Dismiss button text (defaults to &quot;OK&quot;).</param>
    /// <returns>A <see cref="Task"/> that completes when the user taps the dismiss button.</returns>
    public Task ShowAlertAsync(string title, string message, string cancel = "OK")
    {
        // Forward the popup request directly to the active MAUI MainPage.
        return Application.Current.MainPage.DisplayAlert(title, message, cancel);
    }

    /// <summary>
    /// Displays an asynchronous two-button confirmation popup on the active MainPage.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Confirmation prompt message.</param>
    /// <param name="accept">Confirm button text (defaults to &quot;Yes&quot;).</param>
    /// <param name="cancel">Cancel button text (defaults to &quot;No&quot;).</param>
    /// <returns>A <see cref="Task{TResult}"/> returning <c>true</c> if accepted, or <c>false</c> if cancelled.</returns>
    public Task<bool> ShowConfirmationAsync(string title, string message, string accept = "Yes", string cancel = "No")
    {
        // Forward the two-button confirmation prompt to the active MAUI MainPage.
        return Application.Current.MainPage.DisplayAlert(title, message, accept, cancel);
    }

    /// <summary>
    /// Shows an alert without requiring the caller to await it, dispatching execution onto the UI thread.
    /// </summary>
    /// <param name="title">Dialog title text.</param>
    /// <param name="message">Dialog body message.</param>
    /// <param name="cancel">Dismiss button text (defaults to &quot;OK&quot;).</param>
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
    /// <param name="accept">Confirm button text (defaults to &quot;Yes&quot;).</param>
    /// <param name="cancel">Cancel button text (defaults to &quot;No&quot;).</param>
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
