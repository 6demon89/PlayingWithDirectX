// ============================================================================
// File: DataGathering/Service/NavigationService.cs
// Purpose: Defines the internal NavigationService class, which acts like the
//          app's page-routing chauffeur translating INavigationService calls
//          into .NET MAUI Shell.Current.GoToAsync transitions.
// Solution Role: Implements INavigationService for Dependency Injection inside
//                the DataGathering MAUI assembly.
// C# Keywords: using, namespace, internal, class, interface (: INavigationService),
//              Task, IDictionary&lt;string, object&gt;, is not null, ternary (? :), =&gt;.
// ============================================================================

// Imports the INavigationService interface definition.
using DataGathering.Interface;

// Places NavigationService inside the DataGathering.Service namespace.
namespace DataGathering.Service;

/// <summary>
/// Implements <see cref="INavigationService"/> using .NET MAUI's <see cref="Shell.Current"/> router.
/// &quot;internal&quot; restricts visibility to within this project assembly.
/// </summary>
/// <remarks>
/// Think of <see cref="NavigationService"/> as a thin wrapper around MAUI's <see cref="Shell.Current"/>:
/// ViewModels ask to go to a route or pop back, without ever referencing <see cref="Shell"/> directly.
/// </remarks>
internal class NavigationService : INavigationService
{
    /// <summary>
    /// Navigates to the initial &quot;//Overview&quot; Shell route using an expression-bodied method (&quot;=&gt;&quot;).
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous navigation operation.</returns>
    public Task InitializeAsync() => NavigateToAsync("//Overview");

    /// <summary>
    /// Navigates to a registered MAUI Shell route, optionally passing a dictionary of route parameters.
    /// Uses the ternary operator (&quot;condition ? valueIfTrue : valueIfFalse&quot;) to choose the overload.
    /// </summary>
    /// <param name="route">Target Shell route path.</param>
    /// <param name="parameters">Optional key-value navigation parameters passed to the destination page.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous navigation operation.</returns>
    public Task NavigateToAsync(string route, IDictionary<string, object> parameters = null)
        => parameters is not null
        ? Shell.Current.GoToAsync(new ShellNavigationState(route), parameters)
        : Shell.Current.GoToAsync(new ShellNavigationState(route));

    /// <summary>
    /// Navigates back one page in the Shell stack using the special &quot;..&quot; relative route.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous backward navigation.</returns>
    public Task PopAsync() => Shell.Current.GoToAsync("..");
}
