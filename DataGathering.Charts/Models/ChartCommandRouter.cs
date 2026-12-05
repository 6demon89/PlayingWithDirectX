// ============================================================================
// File: ChartCommandRouter.cs
// What it is: A remote-control "button box" (command hub) that lets ViewModels,
//             menus, or toolbars ask a chart to zoom, pan, undo/redo, clear
//             overlays, or export a PNG image without needing a direct pointer
//             to the chart UI control.
// Analogy: Like a TV remote control: pressing "Zoom In" broadcasts a signal
//          (C# event) that the chart listens for and acts upon, so the button
//          and the chart stay cleanly separated (MVVM pattern).
// Who uses it: Host applications/ViewModels call Request* methods, and chart
//              controls (such as D3DChartHost) subscribe to the *Requested events.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - event Action? : Nullable multicast delegate event fired to zero or more listeners.
//   - ?. (null-conditional) : Safely invokes the event only if at least one listener is attached.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Event-based command hub that lets external ViewModels or toolbars trigger chart actions
/// (zoom, pan, reset, undo/redo, clear overlays, PNG export) without holding a direct UI reference.
/// </summary>
/// <remarks>
/// The <c>sealed</c> keyword prevents other classes from inheriting from <see cref="ChartCommandRouter"/>.
/// Each <c>Request*</c> method raises its matching <c>*Requested</c> event if any subscriber is listening.
/// </remarks>
public sealed class ChartCommandRouter
{
    /// <summary>Raised when <see cref="RequestZoomIn"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by zooming in toward the center or cursor.</remarks>
    public event Action? ZoomInRequested;

    /// <summary>Raised when <see cref="RequestZoomOut"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by zooming out.</remarks>
    public event Action? ZoomOutRequested;

    /// <summary>Raised when <see cref="RequestResetView"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by restoring full data bounds.</remarks>
    public event Action? ResetViewRequested;

    /// <summary>Raised when <see cref="RequestPanLeft"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by shifting the view left along X.</remarks>
    public event Action? PanLeftRequested;

    /// <summary>Raised when <see cref="RequestPanRight"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by shifting the view right along X.</remarks>
    public event Action? PanRightRequested;

    /// <summary>Raised when <see cref="RequestPanUp"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by shifting the view up along Y.</remarks>
    public event Action? PanUpRequested;

    /// <summary>Raised when <see cref="RequestPanDown"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by shifting the view down along Y.</remarks>
    public event Action? PanDownRequested;

    /// <summary>Raised when <see cref="RequestFitYToVisible"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by auto-scaling Y to the visible X window.</remarks>
    public event Action? FitYToVisibleRequested;

    /// <summary>Raised when <see cref="RequestUndoZoom"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by popping the previous viewport from history.</remarks>
    public event Action? UndoZoomRequested;

    /// <summary>Raised when <see cref="RequestRedoZoom"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by stepping forward in zoom history.</remarks>
    public event Action? RedoZoomRequested;

    /// <summary>Raised when <see cref="RequestClearMeasurements"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by deleting all active ruler measurements.</remarks>
    public event Action? ClearMeasurementsRequested;

    /// <summary>Raised when <see cref="RequestClearAnnotations"/> is called.</summary>
    /// <remarks>The attached chart control handles this event by removing all placed pin annotations.</remarks>
    public event Action? ClearAnnotationsRequested;

    /// <summary>Raised when <see cref="RequestExportPng"/> or <see cref="RequestExportPngWithResult"/> is called, passing the target file path.</summary>
    /// <remarks>The <see cref="string"/> payload specifies the destination PNG path on disk.</remarks>
    public event Action<string>? ExportPngRequested;

    /// <summary>Raised when <see cref="RequestAddReferenceLine"/> is called with a line definition.</summary>
    /// <remarks>Allows ViewModels to add horizontal/vertical threshold lines without a control reference.</remarks>
    public event Action<ChartReferenceLine>? AddReferenceLineRequested;

    /// <summary>Raised when <see cref="RequestClearReferenceLines"/> is called.</summary>
    /// <remarks>Removes all threshold/reference lines on the attached chart.</remarks>
    public event Action? ClearReferenceLinesRequested;

    /// <summary>Raised when <see cref="RequestAddAnnotation"/> is called with an annotation callout.</summary>
    /// <remarks>Allows ViewModels to place pinned annotations without holding a reference to the chart control.</remarks>
    public event Action<ChartAnnotation>? AddAnnotationRequested;

    /// <summary>
    /// Raised when <see cref="RequestExportPngWithResult"/> is called, returning whether the PNG write succeeded.
    /// </summary>
    /// <remarks>Preferred over <see cref="ExportPngRequested"/> when callers need a pass/fail status.</remarks>
    public event Func<string, bool>? ExportPngWithResultRequested;

    /// <summary>Asks the attached chart to zoom in toward the center or cursor.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestZoomIn()
    {
        // Broadcast the zoom-in request to any subscribed chart control.
        ZoomInRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to zoom out.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestZoomOut()
    {
        // Broadcast the zoom-out request to any subscribed chart control.
        ZoomOutRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to reset zoom and pan back to the full data bounds.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestResetView()
    {
        // Broadcast the reset-view request to any subscribed chart control.
        ResetViewRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to pan left along the X axis.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestPanLeft()
    {
        // Broadcast the pan-left request to any subscribed chart control.
        PanLeftRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to pan right along the X axis.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestPanRight()
    {
        // Broadcast the pan-right request to any subscribed chart control.
        PanRightRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to pan up along the Y axis.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestPanUp()
    {
        // Broadcast the pan-up request to any subscribed chart control.
        PanUpRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to pan down along the Y axis.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestPanDown()
    {
        // Broadcast the pan-down request to any subscribed chart control.
        PanDownRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to auto-fit the Y axis to only the currently visible X window.</summary>
    /// <remarks>Useful after zooming into a narrow X range where Y values span a small sub-range.</remarks>
    public void RequestFitYToVisible()
    {
        // Broadcast the fit-Y request to any subscribed chart control.
        FitYToVisibleRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to step back to the previous zoom/pan viewport in history.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestUndoZoom()
    {
        // Broadcast the undo-zoom request to any subscribed chart control.
        UndoZoomRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to step forward to the next zoom/pan viewport in history.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestRedoZoom()
    {
        // Broadcast the redo-zoom request to any subscribed chart control.
        RedoZoomRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to clear all interactive ruler measurements.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestClearMeasurements()
    {
        // Broadcast the clear-measurements request to any subscribed chart control.
        ClearMeasurementsRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to clear all chart annotations.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestClearAnnotations()
    {
        // Broadcast the clear-annotations request to any subscribed chart control.
        ClearAnnotationsRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to render and save a PNG image to <paramref name="filePath"/>.</summary>
    /// <param name="filePath">Destination file path on disk for the exported PNG.</param>
    /// <remarks>Forwards <paramref name="filePath"/> to the attached chart's export handler.</remarks>
    public void RequestExportPng(string filePath)
    {
        // Broadcast the PNG export request along with the target file path.
        ExportPngRequested?.Invoke(filePath);
    }

    /// <summary>Asks the attached chart to add a threshold/reference line overlay.</summary>
    /// <param name="line">Reference line configuration (value, label, orientation, color, style).</param>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestAddReferenceLine(ChartReferenceLine line)
    {
        // Forward the reference line definition to any attached chart control.
        AddReferenceLineRequested?.Invoke(line);
    }

    /// <summary>Asks the attached chart to remove all custom reference/threshold lines.</summary>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestClearReferenceLines()
    {
        // Broadcast the clear-reference-lines signal to any subscribed chart control.
        ClearReferenceLinesRequested?.Invoke();
    }

    /// <summary>Asks the attached chart to add a pinned annotation callout.</summary>
    /// <param name="annotation">Annotation coordinates, title, subtitle, and series key.</param>
    /// <remarks>Safe to call even when no chart is currently subscribed.</remarks>
    public void RequestAddAnnotation(ChartAnnotation annotation)
    {
        // Forward the annotation object to any attached chart control.
        AddAnnotationRequested?.Invoke(annotation);
    }

    /// <summary>
    /// Asks the attached chart to render and save a PNG image to <paramref name="filePath"/> and reports
    /// whether the export succeeded.
    /// </summary>
    /// <param name="filePath">Destination file path on disk for the exported PNG.</param>
    /// <returns><c>true</c> if the export succeeded; <c>false</c> if the chart surface was unavailable or not attached.</returns>
    public bool RequestExportPngWithResult(string filePath)
    {
        // Prefer the bool-returning handler when attached so the caller receives exact GPU export success feedback.
        if (ExportPngWithResultRequested is not null)
            return ExportPngWithResultRequested.Invoke(filePath);

        // Fall back to the legacy void event if only legacy listeners are subscribed.
        if (ExportPngRequested is not null)
        {
            ExportPngRequested.Invoke(filePath);
            return true;
        }

        return false;
    }
}
