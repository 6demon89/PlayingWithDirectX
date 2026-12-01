// ============================================================================
// File: ShortcutGuideItem.cs
// Role in WPF MVVM Architecture:
//   Defines the ShortcutGuideItem record representing one keyboard or mouse
//   shortcut row displayed in the Help Center's Charts & Shortcuts guide
//   (such as "Ctrl + Wheel" -> "Zoom Time Only").
// C# keywords used:
//   - "public sealed record": immutable, non-inheritable data record whose
//     positional parameters become public read-only properties.
// ============================================================================

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Immutable record describing a keyboard or mouse shortcut displayed in the Help Center.
/// </summary>
/// <remarks>
/// Used by <see cref="HelpCenterViewModel"/> to populate both chart-navigation shortcuts
/// and global application hotkeys in XAML lists.
/// </remarks>
/// <param name="Keys">Key combination or mouse gesture label (e.g. "Ctrl + Wheel").</param>
/// <param name="Action">Short action title (e.g. "Zoom Time Only").</param>
/// <param name="Description">Explanation of what the shortcut does.</param>
public sealed record ShortcutGuideItem(
    string Keys,
    string Action,
    string Description);
