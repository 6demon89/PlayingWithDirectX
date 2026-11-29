// MainApplication.cs: The Android Application class that boots .NET MAUI when the Android process starts.
// Android creates MainApplication before any Activity (like MainActivity) is displayed.

// Imports Android's [Application] attribute and Java Native Interface (JNI) interop types.
using Android.App;
using Android.Runtime;

namespace DataGathering
{
    /// <summary>
    /// Android-specific <see cref="MauiApplication"/> subclass that connects the Android OS application lifecycle to <see cref="MauiProgram"/>.
    /// The "[Application]" attribute tells the Android build tools to generate the &lt;application&gt; entry in AndroidManifest.xml.
    /// </summary>
    [Application]
    public class MainApplication : MauiApplication
    {
        /// <summary>
        /// Constructor required by .NET for Android to bind this managed C# instance to its underlying Java Application object.
        /// ": base(handle, ownership)" forwards the native JNI pointer and ownership mode to the parent MauiApplication class.
        /// </summary>
        /// <param name="handle">Native Java object pointer passed by the Android runtime.</param>
        /// <param name="ownership">Describes how the garbage collector manages the native Java reference.</param>
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
        }

        /// <summary>
        /// Builds and returns the shared cross-platform <see cref="MauiApp"/> defined in <see cref="MauiProgram"/>.
        /// </summary>
        /// <returns>The initialized <see cref="MauiApp"/> instance.</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
