// ============================================================================
// File: QuickStartStep.cs
// Role in WPF MVVM Architecture:
//   Defines the QuickStartStep record representing one numbered onboarding
//   card in the Help Center's Quick Start guides for BLE Telemetry and
//   EnOcean Live.
// C# keywords used:
//   - "public sealed record": immutable, non-inheritable record type that
//     automatically creates read-only properties from constructor parameters.
// ============================================================================

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Immutable record representing one numbered step in a Quick Start guide.
/// </summary>
/// <remarks>
/// Keeps onboarding copy cleanly structured with a step badge number, short heading,
/// and plain-English instructions for XAML card templates.
/// </remarks>
/// <param name="StepNumber">Step badge text ("1", "2", etc.).</param>
/// <param name="Title">Short step heading.</param>
/// <param name="Description">Actionable instructions for the user.</param>
public sealed record QuickStartStep(
    string StepNumber,
    string Title,
    string Description);
