// AppShell.xaml.cs: The C# code-behind file paired with AppShell.xaml.
// It initializes the Shell navigation container declared in XAML.

// Groups this class under the main DataGathering namespace.
namespace DataGathering
{
    /// <summary>
    /// Represents the app's navigation shell, combining XAML layout with C# initialization logic.
    /// "partial" merges this class with the code auto-generated from AppShell.xaml; ": Shell" inherits MAUI Shell features.
    /// </summary>
    public partial class AppShell : Shell
    {
        /// <summary>
        /// Initializes a new instance of <see cref="AppShell"/>.
        /// </summary>
        public AppShell()
        {
            // Loads and connects the ShellContent and visual elements defined in AppShell.xaml.
            InitializeComponent();
        }
    }
}
