// ============================================================================
// File: TroubleshootingEntry.cs
// Role in WPF MVVM Architecture:
//   Defines the TroubleshootingEntry record representing one Problem / Cause /
//   Solution Q&A card displayed in the Help Center's Troubleshooting tab.
// C# keywords used:
//   - "public sealed record": immutable, non-inheritable data carrier whose
//     positional parameters automatically generate read-only properties.
// ============================================================================

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Immutable record representing a common problem, its root cause, and how to fix it.
/// </summary>
/// <remarks>
/// Displayed as structured troubleshooting cards inside <see cref="HelpCenterViewModel"/>
/// so new users can diagnose empty charts, offline CoreService pipes, or missing USB dongles.
/// </remarks>
/// <param name="Problem">Symptom the user sees in the app.</param>
/// <param name="Cause">Why the symptom happens.</param>
/// <param name="Solution">Steps to resolve the issue.</param>
public sealed record TroubleshootingEntry(
    string Problem,
    string Cause,
    string Solution);
