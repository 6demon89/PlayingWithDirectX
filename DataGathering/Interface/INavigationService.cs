// ============================================================================
// File: DataGathering/Interface/INavigationService.cs
// Purpose: Defines the INavigationService interface (contract), which acts
//          like a GPS routing specification describing how ViewModels or pages
//          can initialize, navigate to Shell routes, and pop back without
//          knowing MAUI Shell internals.
// Solution Role: Implemented by NavigationService in DataGathering.Service and
//                injected via Dependency Injection across pages/ViewModels.
// C# Keywords: using, namespace, public, interface, Task, IDictionary&lt;string, object&gt;, null.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DataGathering.Interface;

/// <summary>
/// Contract for Shell-based page navigation across the application.
/// </summary>
/// <remarks>
/// An <c>interface</c> acts like a job description: it declares WHAT navigation methods exist
/// without specifying HOW MAUI Shell performs the screen transition.
/// </remarks>
public interface INavigationService
{
    /// <summary>
    /// Performs navigation to one of two pages when the app is launched.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous startup navigation.</returns>
    Task InitializeAsync();

    /// <summary>
    /// Performs hierarchical navigation to a specified page
    /// using a registered navigation route. Can optionally
    /// pass named route parameters to use for processing on
    /// the destination page.
    /// </summary>
    /// <param name="route">The registered MAUI Shell route string (for example, <c>&quot;//Overview&quot;</c>).</param>
    /// <param name="routeParameters">Optional dictionary of key/value parameters passed to the target page, or <c>null</c>.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous navigation operation.</returns>
    Task NavigateToAsync(string route, IDictionary<string, object> routeParameters = null);

    /// <summary>
    /// Removes the current page from the navigation stack.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous backward navigation.</returns>
    Task PopAsync();
}
