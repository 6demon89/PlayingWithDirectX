// =============================================================================
// File: GpuRuntimeProfile.cs
// Layer: DataGathering.Charts Performance / GPU Detection
// Purpose:
//   Stores basic identity and hardware capabilities of the active DXGI graphics
//   adapter (GPU) selected for Direct3D 11 rendering. Knowing whether the GPU is
//   NVIDIA, AMD, or Intel—and whether an integrated GPU (iGPU) is also present—
//   lets the latency guard and swap-chain initializer apply vendor-specific
//   safeguards (such as NVIDIA multi-core driver headroom and frame-latency caps).
// C# Keywords Used:
//   - public: Visible to other assemblies (including DataGathering.Charts.Demo).
//   - sealed: Prevents other classes from inheriting this record.
//   - record: Concise immutable data container with value-based equality.
//   - =&gt;: Expression-bodied read-only computed property.
// =============================================================================

namespace DataGathering.Charts.Performance;

/// <summary>
/// Describes the primary high-performance DXGI GPU adapter detected for Direct3D 11 rendering.
/// </summary>
/// <remarks>
/// Created by <see cref="GpuRuntimeDetector.Detect"/> at startup so <see cref="UiCcdLatencyGuard"/>
/// can apply NVIDIA-specific multi-core CCD and driver latency safeguards when an NVIDIA adapter is active.
/// </remarks>
/// <param name="AdapterName">Human-readable GPU model name reported by DXGI (e.g., "NVIDIA GeForce RTX 4090").</param>
/// <param name="VendorId">PCI vendor ID reported by DXGI (<c>0x10DE</c> = NVIDIA, <c>0x1002</c> = AMD, <c>0x8086</c> = Intel).</param>
/// <param name="IsHybridMultiGpu"><c>true</c> when more than one hardware GPU is present (e.g., Ryzen iGPU + discrete RTX GPU).</param>
/// <param name="DedicatedVideoMemoryBytes">Dedicated GPU VRAM capacity in bytes.</param>
public sealed record GpuRuntimeProfile(
    string AdapterName,
    uint VendorId,
    bool IsHybridMultiGpu,
    ulong DedicatedVideoMemoryBytes)
{
    /// <summary>Gets <c>true</c> when the selected high-performance GPU uses NVIDIA's PCI vendor ID (<c>0x10DE</c>).</summary>
    public bool IsNvidia => VendorId == 0x10DE;

    /// <summary>Gets <c>true</c> when the selected high-performance GPU uses AMD's PCI vendor ID (<c>0x1002</c>).</summary>
    public bool IsAmd => VendorId == 0x1002;

    /// <summary>Gets <c>true</c> when the selected high-performance GPU uses Intel's PCI vendor ID (<c>0x8086</c>).</summary>
    public bool IsIntel => VendorId == 0x8086;

    /// <summary>
    /// Gets a friendly GPU vendor label ("NVIDIA", "AMD", "Intel", or "Hardware GPU") for status badges.
    /// </summary>
    public string VendorName => VendorId switch
    {
        0x10DE => "NVIDIA",
        0x1002 => "AMD",
        0x8086 => "Intel",
        _ => "Hardware GPU"
    };
}

