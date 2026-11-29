// App.xaml.cs: The C# "code-behind" file paired with App.xaml.
// It initializes the global MAUI Application object and creates the app's first window.

// A namespace groups related classes together to avoid naming collisions.
namespace DataGathering
{
    /// <summary>
    /// Represents the cross-platform .NET MAUI application instance.
    /// The "partial" keyword means this class is split across two files: this C# file and code auto-generated from App.xaml.
    /// ": Application" means App inherits built-in lifecycle behavior from MAUI's base Application class.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// Constructor that runs once when the application object is created.
        /// </summary>
        public App()
        {
            // InitializeComponent() reads the compiled App.xaml definitions and loads the merged color/style dictionaries.
            InitializeComponent();
        }

        /// <summary>
        /// Creates and returns the main application window when the app launches.
        /// "protected override" replaces the base Application class's default window-creation method.
        /// The "?" in "IActivationState?" marks the parameter as nullable (it may be null).
        /// </summary>
        /// <param name="activationState">Optional platform activation details passed when the app starts or resumes.</param>
        /// <returns>A new <see cref="Window"/> hosting the <see cref="AppShell"/> navigation container.</returns>
        protected override Window CreateWindow(IActivationState? activationState)
        {
            // Wrap AppShell inside a Window so MAUI has a root screen to display on Windows, Android, iOS, or macOS.
            return new Window(new AppShell());
        }
    }
}