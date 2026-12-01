// ============================================================================
// File: NotificationSeverity.cs
// Role in WPF MVVM Architecture:
//   Defines the NotificationSeverity enum used by EnOceanWorkbenchViewModel to
//   color-code the top notification banner (InfoBar): blue for informational
//   status updates, amber/yellow for warnings, and red for errors.
// C# keywords used:
//   - "public enum": defines a fixed set of named constant values so banner
//     severity levels are strongly typed and easy to read.
// ============================================================================

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Severity levels for the workbench's top notification banner (Fluent InfoBar).
/// </summary>
/// <remarks>
/// An <c>enum</c> defines a fixed set of named constant values.
/// </remarks>
public enum NotificationSeverity
{
    /// <summary>Informational status message (neutral/blue banner).</summary>
    Info,
    /// <summary>Non-fatal warning message (yellow/amber banner).</summary>
    Warning,
    /// <summary>Error message indicating a failed operation or connection issue (red banner).</summary>
    Error
}
