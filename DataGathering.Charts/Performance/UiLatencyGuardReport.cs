// =============================================================================
// File: UiLatencyGuardReport.cs
// Layer: DataGathering.Charts Performance / Diagnostics
// Purpose:
//   Captures a complete snapshot of everything UiCcdLatencyGuard applied at
//   startup (how many CCDs exist, which CCD was chosen, whether NVIDIA mode
//   is active, which Win32 affinity/timer/MMCSS/power flags succeeded, and how
//   many background seeder workers fit cleanly inside the chosen CCD).
// C# Keywords Used:
//   - public: Visible to the demo ViewModel and unit tests.
//   - sealed: Prevents subclassing.
//   - record: Immutable snapshot class carrying startup diagnostic results.
// =============================================================================

namespace DataGathering.Charts.Performance;

/// <summary>
/// Diagnostic summary produced by <see cref="UiCcdLatencyGuard.InitializeForCurrentUiThread"/>.
/// </summary>
/// <remarks>
/// Bound to the demo header badge and tooltip so users can verify at a glance which CCD,
/// GPU, and low-latency OS scheduling safeguards are active.
/// </remarks>
/// <param name="TotalCcdCount">Total number of CPU CCD / L3 cache domains detected on this machine.</param>
/// <param name="SelectedCcd">The chosen CCD where the process and UI/render threads are pinned, or <c>null</c> if unavailable.</param>
/// <param name="Gpu">Detected high-performance GPU profile.</param>
/// <param name="ProcessCpuSetApplied"><c>true</c> if <c>SetProcessDefaultCpuSets</c> succeeded.</param>
/// <param name="ProcessHardAffinityApplied"><c>true</c> if <c>SetProcessAffinityMask</c> strictly confined the process to one CCD.</param>
/// <param name="UiThreadAffinityApplied"><c>true</c> if <c>SetThreadGroupAffinity</c> pinned the UI thread to the selected CCD.</param>
/// <param name="UiIdealProcessorApplied"><c>true</c> if <c>SetThreadIdealProcessorEx</c> steered the UI thread away from Core 0 DPCs.</param>
/// <param name="HighResolutionTimerEnabled"><c>true</c> if 1 ms OS timer resolution (<c>timeBeginPeriod(1)</c>) succeeded.</param>
/// <param name="PowerThrottlingDisabled"><c>true</c> if Windows EcoQoS and timer throttling were disabled for the process.</param>
/// <param name="MmcssRegistered"><c>true</c> if the UI thread registered with MMCSS (<c>"Games"</c> profile).</param>
/// <param name="NvidiaMultiCoreHeadroomVerified"><c>true</c> if either non-NVIDIA or the selected CCD has &gt;= 2 physical cores for NVIDIA driver threads.</param>
/// <param name="RecommendedSeederWorkers">Recommended background seeder thread count that fits inside the selected CCD without starving UI/NVIDIA threads.</param>
/// <param name="SummaryBadge">Short text label for the header status pill.</param>
/// <param name="DetailedTooltip">Multi-line explanation displayed when hovering the header status pill.</param>
public sealed record UiLatencyGuardReport(
    int TotalCcdCount,
    CcdTopologyNode? SelectedCcd,
    GpuRuntimeProfile Gpu,
    bool ProcessCpuSetApplied,
    bool ProcessHardAffinityApplied,
    bool UiThreadAffinityApplied,
    bool UiIdealProcessorApplied,
    bool HighResolutionTimerEnabled,
    bool PowerThrottlingDisabled,
    bool MmcssRegistered,
    bool NvidiaMultiCoreHeadroomVerified,
    int RecommendedSeederWorkers,
    string SummaryBadge,
    string DetailedTooltip);

