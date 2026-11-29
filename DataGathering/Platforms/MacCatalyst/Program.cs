// Program.cs (MacCatalyst): Contains the C# Main() entry point that boots the macOS Mac Catalyst app.

// Imports Apple Objective-C runtime interop and UIKit (UIApplication).
using ObjCRuntime;
using UIKit;

namespace DataGathering
{
    /// <summary>
    /// Entry-point class for the Mac Catalyst target.
    /// </summary>
    public class Program
    {
        /// <summary>
        /// The first method executed when the Mac Catalyst application process starts.
        /// </summary>
        /// <param name="args">Command-line arguments passed by macOS.</param>
        // This is the main entry point of the application.
        static void Main(string[] args)
        {
            // if you want to use a different Application Delegate class from "AppDelegate"
            // you can specify it here.
            // Launches the UIKit main event loop and attaches AppDelegate to handle lifecycle callbacks.
            UIApplication.Main(args, null, typeof(AppDelegate));
        }
    }
}
