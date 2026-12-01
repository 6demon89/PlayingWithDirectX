// =============================================================================
// File: AppThemePreference.cs
// Layer: WPF Services (Theme Preference Enum)
// Purpose:
//   Defines the AppThemePreference enum representing the user's color theme
//   choice (System, Dark, or Light) for the WPF desktop application.
//   Think of it like a 3-position light switch: "Auto (Follow Windows)",
//   "Always Dark", or "Always Light".
// C# keywords used:
//   - "public enum": defines a fixed, strongly typed set of named integer
//     constants so theme preferences are clear and typo-proof.
// =============================================================================

namespace DataGathering.WPF.Services;

/// <summary>
/// User-selectable application color theme modes.
/// </summary>
/// <remarks>
/// An <c>enum</c> defines a fixed set of named integer constants for readability and type safety.
/// </remarks>
public enum AppThemePreference
{
    /// <summary>Follow the Windows OS "Choose your default app mode" setting.</summary>
    System = 0,
    /// <summary>Force Dark mode regardless of the Windows OS setting.</summary>
    Dark = 1,
    /// <summary>Force Light mode regardless of the Windows OS setting.</summary>
    Light = 2
}
