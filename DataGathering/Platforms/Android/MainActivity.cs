// ============================================================================
// File: DataGathering/Platforms/Android/MainActivity.cs
// Purpose: Defines the Android MainActivity class, which acts like the main
//          entry door launching the MAUI app screen on Android and asking the
//          user for runtime Bluetooth permissions.
// Solution Role: Entry-point Android Activity registered via [Activity(...)]
//                so Android knows which screen to open when the app icon is
//                tapped.
// C# Keywords: using, namespace, [Activity] attribute, public, class,
//              inheritance (: MauiAppCompatActivity), protected, override, void.
// ============================================================================

// Imports Android OS, permission checking, and Activity lifecycle APIs.
using Android;
using Android.App;
using Android.Content.PM;
using Android.OS;
// Imports AndroidX compatibility helpers (ActivityCompat) for requesting permissions across Android versions.
using AndroidX.Core.App;

namespace DataGathering;

/// <summary>
/// Main Android Activity that launches the MAUI UI and requests Bluetooth runtime permissions on startup.
/// </summary>
/// <remarks>
/// The <c>[Activity(...)]</c> attribute registers Android manifest metadata (theme, launcher flag, and
/// configuration changes that should resize/rotate the existing screen instead of recreating the Activity).
/// </remarks>
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>
    /// Called by Android when the Activity is first created; sets up the MAUI view and checks Bluetooth permissions.
    /// </summary>
    /// <param name="savedInstanceState">Saved UI state bundle if Android is recreating the Activity, or null on fresh start.</param>
    protected override void OnCreate(Bundle savedInstanceState)
    {
        // Always call the base MauiAppCompatActivity.OnCreate first so MAUI initializes the window and UI host.
        base.OnCreate(savedInstanceState);

        // Android 12+ (API > R / Android 11) introduced separate BLUETOOTH_CONNECT and BLUETOOTH_SCAN runtime permissions.
        if (Build.VERSION.SdkInt > Android.OS.BuildVersionCodes.R && ActivityCompat.CheckSelfPermission(this, Manifest.Permission.BluetoothConnect) != Permission.Granted)
        {
            // Prompt the user for BLUETOOTH_CONNECT permission (request code 102 identifies this request).
            ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.BluetoothConnect }, 102);
        }
        // Prompt for BLUETOOTH_SCAN permission so the app can discover nearby BLE advertisements.
        ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.BluetoothScan }, 102);


        // Android 11 and older (API <= R) use the legacy BLUETOOTH permission instead.
        if (Build.VERSION.SdkInt <= Android.OS.BuildVersionCodes.R && ActivityCompat.CheckSelfPermission(this, Manifest.Permission.Bluetooth) != Permission.Granted)
        {
            ActivityCompat.RequestPermissions(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity, new string[] { Android.Manifest.Permission.Bluetooth }, 102);
        }
    }
}