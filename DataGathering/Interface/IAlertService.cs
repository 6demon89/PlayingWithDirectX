// ============================================================================
// File: DataGathering/Interface/IAlertService.cs
// Purpose: Defines the IAlertService interface (contract), which acts like a
//          standardized announcement request form for showing popup alerts and
//          yes/no confirmation dialogs to the user.
// Solution Role: Implemented by AlertService in DataGathering.Service so
//                ViewModels and pages can display popups without coupling to
//                MAUI Page internals.
// C# Keywords: using, namespace, public, interface, Task, Task&lt;bool&gt;,
//              void, Action&lt;bool&gt;.
// ============================================================================

// Standard .NET namespaces for core types, collections, LINQ, text, and async Tasks.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

// Places this interface inside the DataGathering.Interface namespace.
namespace DataGathering.Interface;

/// <summary>
/// Contract for displaying popup alert and confirmation dialogs to the user.
/// Implemented by <c>AlertService</c> in the Service folder.
/// </summary>
public interface IAlertService
{
    /// <summary>
    /// Asynchronously displays a simple alert popup with a single dismiss button.
    /// &quot;Task&quot; means the caller can &quot;await&quot; until the user closes the popup.
    /// </summary>
    /// <param name="title">The heading text of the popup dialog.</param>
    /// <param name="message">The body text shown inside the popup.</param>
    /// <param name="cancel">Label for the dismiss button (defaults to &quot;OK&quot;).</param>
    /// <returns>A <see cref="Task"/> that completes when the user dismisses the alert.</returns>
    Task ShowAlertAsync(string title, string message, string cancel = "OK");

    /// <summary>
    /// Asynchronously displays a yes/no confirmation popup and returns the user's choice.
    /// </summary>
    /// <param name="title">The heading text of the confirmation dialog.</param>
    /// <param name="message">The question or prompt shown to the user.</param>
    /// <param name="accept">Label for the affirmative button (defaults to &quot;Yes&quot;).</param>
    /// <param name="cancel">Label for the negative button (defaults to &quot;No&quot;).</param>
    /// <returns>A <see cref="Task{TResult}"/> yielding <c>true</c> if accepted, or <c>false</c> if cancelled.</returns>
    Task<bool> ShowConfirmationAsync(string title, string message, string accept = "Yes", string cancel = "No");

    /// <summary>
    /// Fire-and-forget version of <see cref="ShowAlertAsync"/> that dispatches the alert onto the UI thread without returning a Task.
    /// </summary>
    /// <param name="title">The heading text of the popup dialog.</param>
    /// <param name="message">The body text shown inside the popup.</param>
    /// <param name="cancel">Label for the dismiss button (defaults to &quot;OK&quot;).</param>
    void ShowAlert(string title, string message, string cancel = "OK");

    /// <summary>
    /// Fire-and-forget confirmation dialog that invokes a callback delegate once the user chooses Yes or No.
    /// &quot;Action&lt;bool&gt;&quot; is a delegate (function reference) taking a bool result and returning nothing.
    /// </summary>
    /// <param name="title">The heading text of the confirmation dialog.</param>
    /// <param name="message">The question or prompt shown to the user.</param>
    /// <param name="callback">Callback function invoked with <c>true</c> (accept) or <c>false</c> (cancel).</param>
    /// <param name="accept">Label for the affirmative button (defaults to &quot;Yes&quot;).</param>
    /// <param name="cancel">Label for the negative button (defaults to &quot;No&quot;).</param>
    void ShowConfirmation(string title, string message, Action<bool> callback,
                          string accept = "Yes", string cancel = "No");
}