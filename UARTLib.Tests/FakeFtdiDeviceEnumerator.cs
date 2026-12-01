// ============================================================================
// File: FakeFtdiDeviceEnumerator.cs
// Role in UART / EnOcean Hardware Test Layer:
//   An in-memory replacement for FtdiDeviceEnumeratorAdapter used in unit
//   tests. Think of it as a "pretend USB port list": tests simply add or
//   remove FtdiDeviceInfo entries in Devices to simulate plugging in or
//   unplugging dongles without touching real Windows USB drivers.
//
// C# Keywords Used Here:
//   - "internal sealed class": Visible inside the test assembly only and
//     cannot be subclassed.
//   - "List<FtdiDeviceInfo>": Mutable list tests populate with fake dongles.
//   - "Devices.ToList()": Creates a shallow snapshot copy so callers iterating
//     the returned list do not crash if a test modifies Devices concurrently.
// ============================================================================

using FTD2XX_NET;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// In-memory fake implementation of <see cref="IFtdiDeviceEnumerator"/> returning a
/// test-controlled list of <see cref="FtdiDeviceInfo"/> descriptors and counting rescans.
/// </summary>
/// <remarks>
/// Lets unit tests simulate hot-plugging and unplugging multiple FTDI dongles deterministically.
/// </remarks>
internal sealed class FakeFtdiDeviceEnumerator : IFtdiDeviceEnumerator
{
    /// <summary>Mutable list of simulated FTDI devices currently "plugged in".</summary>
    public List<FtdiDeviceInfo> Devices { get; } = new();

    /// <summary>Number of times <see cref="Rescan"/> has been invoked.</summary>
    public int RescanCount { get; private set; }

    /// <summary>
    /// Simulates asking the FTDI driver to rescan the USB bus.
    /// </summary>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Rescan()
    {
        // Track rescan invocations so tests can verify bus-rescan behavior.
        RescanCount++;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>
    /// Returns a snapshot copy (<c>.ToList()</c>) of the simulated connected devices.
    /// </summary>
    /// <returns>A read-only snapshot list of <see cref="FtdiDeviceInfo"/> items.</returns>
    public IReadOnlyList<FtdiDeviceInfo> GetDeviceList() => Devices.ToList();
}
