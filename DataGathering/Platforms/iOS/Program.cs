// Program.cs (iOS): Contains the native C# Main() entry point that starts the iOS application event loop.

// Imports Apple Objective-C runtime interop and iOS UIKit framework (UIApplication).
using ObjCRuntime;
using UIKit;

namespace DataGathering
{
    /// <summary>
    /// Entry-point class for the iOS target.
    /// </summary>
    public class Program
    {
        /// <summary>
        /// The first method executed by the OS when the iOS app launches.
        /// "static void" means the runtime calls Main directly on the Program type without creating an object first.
        /// </summary>
        /// <param name="args">Command-line launch arguments passed by iOS.</param>
        // This is the main entry point of the application.
        static void Main(string[] args)
        {
            // if you want to use a different Application Delegate class from "AppDelegate"
            // you can specify it here.
            // Starts the iOS UIApplication run loop using DataGathering.AppDelegate as the lifecycle handler.
            UIApplication.Main(args, null, typeof(AppDelegate));
        }
    }
}
