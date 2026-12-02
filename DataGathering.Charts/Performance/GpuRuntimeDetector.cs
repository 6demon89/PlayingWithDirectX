// =============================================================================
// File: GpuRuntimeDetector.cs
// Layer: DataGathering.Charts Performance / GPU Detection
// Purpose:
//   Queries Windows DXGI (DirectX Graphics Infrastructure) to identify the
//   highest-performance hardware GPU on the system and detect hybrid multi-GPU
//   setups (e.g., an integrated AMD/Intel GPU paired with a discrete NVIDIA RTX GPU).
//   Knowing this upfront lets the UI latency guard apply NVIDIA-specific rules
//   and ensures Direct3D 11 renders on the discrete GPU instead of an iGPU.
// C# Keywords Used:
//   - public: Visible to other assemblies (including DataGathering.Charts.Demo).
//   - static: Stateless helper class; call GpuRuntimeDetector.Detect() directly.
//   - using var: Automatically disposes COM GPU interfaces when leaving scope.
//   - ? (nullable): Safely handles optional COM interfaces on older Windows builds.
// =============================================================================

using Vortice.DXGI;

namespace DataGathering.Charts.Performance;

/// <summary>
/// Inspects available DXGI display adapters to identify the primary high-performance GPU
/// and whether the system is a hybrid multi-GPU configuration.
/// </summary>
public static class GpuRuntimeDetector
{
    /// <summary>
    /// Probes DXGI adapters ordered by <see cref="GpuPreference.HighPerformance"/> and returns a <see cref="GpuRuntimeProfile"/>.
    /// </summary>
    /// <returns>
    /// A populated <see cref="GpuRuntimeProfile"/> for the strongest hardware GPU, or a safe fallback profile
    /// if DXGI enumeration fails in a headless/virtualized environment.
    /// </returns>
    public static GpuRuntimeProfile Detect()
    {
        try
        {
            using var factory2 = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
            using var factory6 = factory2.QueryInterfaceOrNull<IDXGIFactory6>();

            string bestName = "Default Hardware GPU";
            uint bestVendorId = 0;
            ulong bestVram = 0;
            bool foundPrimary = false;
            int hardwareAdapterCount = 0;

            if (factory6 is not null)
            {
                // Enumerate adapters ordered from highest performance (discrete RTX/Radeon) down to iGPUs.
                for (uint idx = 0; ; idx++)
                {
                    var hr = factory6.EnumAdapterByGpuPreference<IDXGIAdapter1>(
                        idx,
                        GpuPreference.HighPerformance,
                        out IDXGIAdapter1? adapter);

                    if (hr.Failure || adapter is null)
                        break;

                    using (adapter)
                    {
                        AdapterDescription1 desc = adapter.Description1;

                        // Ignore Microsoft Basic Render Driver (WARP software rasterizer).
                        if ((desc.Flags & AdapterFlags.Software) != 0)
                            continue;

                        hardwareAdapterCount++;
                        if (!foundPrimary)
                        {
                            foundPrimary = true;
                            bestName = string.IsNullOrWhiteSpace(desc.Description) ? "Hardware GPU" : desc.Description.Trim();
                            bestVendorId = (uint)desc.VendorId;
                            bestVram = (ulong)desc.DedicatedVideoMemory;
                        }
                    }
                }
            }
            else
            {
                // Fallback for older DXGI 1.1 systems without IDXGIFactory6.
                for (uint idx = 0; factory2.EnumAdapters1(idx, out IDXGIAdapter1? adapter).Success && adapter is not null; idx++)
                {
                    using (adapter)
                    {
                        AdapterDescription1 desc = adapter.Description1;
                        if ((desc.Flags & AdapterFlags.Software) != 0)
                            continue;

                        hardwareAdapterCount++;
                        if (!foundPrimary)
                        {
                            foundPrimary = true;
                            bestName = string.IsNullOrWhiteSpace(desc.Description) ? "Hardware GPU" : desc.Description.Trim();
                            bestVendorId = (uint)desc.VendorId;
                            bestVram = (ulong)desc.DedicatedVideoMemory;
                        }
                    }
                }
            }

            return new GpuRuntimeProfile(
                AdapterName: bestName,
                VendorId: bestVendorId,
                IsHybridMultiGpu: hardwareAdapterCount > 1,
                DedicatedVideoMemoryBytes: bestVram);
        }
        catch
        {
            // Never fail app startup because of adapter probing; return a neutral fallback.
            return new GpuRuntimeProfile("Default Hardware GPU", 0, false, 0);
        }
    }
}
