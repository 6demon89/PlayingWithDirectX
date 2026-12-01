// ============================================================================
// File: AssemblyInfo.cs
// Purpose: Assembly-level configuration for the WPF desktop project.
//          Tells the WPF rendering engine where to look for default control
//          styles and theme resource dictionaries compiled into this app.
// ============================================================================

using System.Windows;

// C# syntax note: "[assembly: ...]" applies an attribute to the entire compiled
// program (.dll/.exe) rather than to a single class or method.
// ThemeInfo tells WPF:
//   1st argument (None): There are no separate Windows-theme-specific dictionaries (e.g., Aero/Luna).
//   2nd argument (SourceAssembly): Generic fallback styles (such as Themes/Generic.xaml) live inside this assembly.
[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,            //where theme specific resource dictionaries are located
                                                //(used if a resource is not found in the page,
                                                // or application resource dictionaries)
    ResourceDictionaryLocation.SourceAssembly   //where the generic resource dictionary is located
                                                //(used if a resource is not found in the page,
                                                // app, or any theme specific resource dictionaries)
)]
