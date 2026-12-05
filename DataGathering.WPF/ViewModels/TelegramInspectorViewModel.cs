// ============================================================================
// File: TelegramInspectorViewModel.cs
// Role in WPF MVVM Architecture:
//   ViewModel for the collapsible bottom BLE Telegram Log drawer. Manages
//   potentially huge lists of decoded BLE telegram entries using an
//   IndexedLogCollection, supports debounced/parallel text and category
//   filtering on background threads, clipboard row copying, and CSV export.
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using System.Diagnostics;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Manages the BLE telegram log table, including category chips, debounced search filtering,
/// row selection/copying, and CSV export.
/// Implements <see cref="IDisposable"/> so any in-flight background filter task is cleanly cancelled
/// when the application shuts down.
/// </summary>
public sealed partial class TelegramInspectorViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Delay (150 ms) after the user stops typing before starting a background filter pass (debouncing).
    /// </summary>
    private const int FilterDebounceMs = 150;

    /// <summary>
    /// Row count threshold above which filtering splits work across multiple CPU cores via <see cref="Parallel.For"/>.
    /// </summary>
    private const int ParallelFilterThreshold = 8_192;

    /// <summary>
    /// Abstraction over the WPF UI Dispatcher, allowing background tasks to safely update UI-bound properties.
    /// </summary>
    private readonly IDispatcherService _dispatcher;

    /// <summary>
    /// Optional service used to export visible telegram rows to a CSV file.
    /// </summary>
    private readonly ICsvExportService? _csvExportService;

    /// <summary>
    /// Clipboard helper used to copy formatted telegram rows without calling static UI APIs directly.
    /// </summary>
    private readonly IClipboardService _clipboardService;

    /// <summary>
    /// Backing collection storing all loaded telegrams plus an index map for fast, allocation-free filtering.
    /// </summary>
    private readonly IndexedLogCollection<LoggedTelegramEntry> _telegrams = new();

    /// <summary>
    /// Cancellation token source for the currently scheduled/running filter operation so stale searches can be aborted.
    /// </summary>
    private CancellationTokenSource? _filterCts;

    /// <summary>
    /// Tracks whether <see cref="Dispose"/> has been called to prevent scheduling new work after shutdown.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Fixed list of category filter chip labels displayed above the BLE telegram grid.
    /// </summary>
    public IReadOnlyList<string> CategoryOptions { get; } =
    [
        "All Fields",
        "Temperature",
        "Humidity",
        "Illumination",
        "Power",
        "Motion & Magnet",
        "Security"
    ];

    /// <summary>
    /// Total number of unfiltered BLE telegram rows currently loaded.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    private int _totalCount;

    /// <summary>
    /// Number of rows currently visible after applying search/category filters.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    [NotifyPropertyChangedFor(nameof(HasNoRows))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    private int _displayedCount;

    /// <summary>
    /// Whether the bottom Telegram Inspector drawer is expanded (visible) or collapsed.
    /// </summary>
    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>
    /// True while a background filter task is running (shows a subtle progress/busy indicator).
    /// </summary>
    [ObservableProperty]
    private bool _isFiltering;

    /// <summary>
    /// User-entered search text used to filter telegram rows by device, property, or value.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilter))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    private string _filterText = string.Empty;

    /// <summary>
    /// Currently selected category chip (defaults to "All Fields").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilter))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    private string _selectedCategory = "All Fields";

    /// <summary>
    /// Currently selected row in the DataGrid (<c>LoggedTelegramEntry?</c> is a nullable struct).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEntry))]
    private LoggedTelegramEntry? _selectedEntry;

    /// <summary>
    /// Short transient feedback string (e.g. "Copied", "Exported 1,200").
    /// </summary>
    [ObservableProperty]
    private string _actionFeedback = string.Empty;

    /// <summary>
    /// Filtered view of telegram rows bound to the WPF DataGrid.
    /// </summary>
    public IndexedLogCollection<LoggedTelegramEntry> DisplayedTelegrams => _telegrams;

    /// <summary>
    /// Alias exposing the underlying indexed collection.
    /// </summary>
    public IndexedLogCollection<LoggedTelegramEntry> AllTelegrams => _telegrams;

    /// <summary>
    /// True if either a non-blank search string or a specific category filter is active.
    /// </summary>
    public bool HasActiveFilter =>
        !string.IsNullOrWhiteSpace(FilterText)
        || (!string.Equals(SelectedCategory, "All Fields", StringComparison.Ordinal)
            && !string.Equals(SelectedCategory, "All", StringComparison.Ordinal));

    /// <summary>
    /// True when zero rows match (or zero rows are loaded), used to display the empty-state message.
    /// </summary>
    public bool HasNoRows => DisplayedCount == 0;

    /// <summary>
    /// True when a grid row is selected (enables the Copy Row button).
    /// </summary>
    public bool HasSelectedEntry => SelectedEntry.HasValue;

    /// <summary>
    /// True when there is at least one visible row and a CSV export service is available.
    /// </summary>
    public bool CanExport => DisplayedCount > 0 && _csvExportService is not null;

    /// <summary>
    /// Compact row counter badge (e.g. "45 / 1,200" when filtered, or "1,200 rows" when unfiltered).
    /// </summary>
    public string RowCountSummary => HasActiveFilter
        ? $"{DisplayedCount:N0} / {TotalCount:N0}"
        : $"{TotalCount:N0} rows";

    /// <summary>
    /// Context-aware empty-state hint explaining why no rows are shown.
    /// </summary>
    public string EmptyStateText => TotalCount == 0
        ? "No BLE telegrams in this time window. Switch to Week / All Data, or load Sample Data."
        : "No BLE telegrams match your current search or category filter.";

    /// <summary>
    /// Initializes a new <see cref="TelegramInspectorViewModel"/>.
    /// </summary>
    /// <param name="dispatcher">UI dispatcher service for thread marshalling.</param>
    /// <param name="csvExportService">Optional CSV export helper.</param>
    /// <param name="dispatcher">UI dispatcher service for thread marshalling.</param>
    /// <param name="csvExportService">Optional CSV export helper.</param>
    /// <param name="clipboardService">Optional clipboard helper for copying selected rows.</param>
    public TelegramInspectorViewModel(
        IDispatcherService dispatcher,
        ICsvExportService? csvExportService = null,
        IClipboardService? clipboardService = null)
    {
        // Store injected services.
        _dispatcher = dispatcher;
        _csvExportService = csvExportService;
        _clipboardService = clipboardService ?? new WpfClipboardService();
    }

    /// <summary>
    /// Replaces the entire telegram log with a new dataset and reapplies any active filter.
    /// </summary>
    /// <param name="telegrams">Full list of telegram entries for the newly loaded time range.</param>
    public void ReplaceAll(IReadOnlyList<LoggedTelegramEntry> telegrams)
    {
        // Cancel any previous background filter pass since the underlying data is being replaced.
        CancelPendingFilter();
        _telegrams.ReplaceAll(telegrams);
        TotalCount = _telegrams.TotalCount;
        SelectedEntry = null;

        // If no filter is active, show all rows immediately; otherwise schedule an async filter over the new data.
        if (!HasActiveFilter)
        {
            IsFiltering = false;
            DisplayedCount = _telegrams.Count;
        }
        else
        {
            DisplayedCount = _telegrams.Count;
            ScheduleFilter(FilterText, SelectedCategory);
        }
    }

    /// <summary>
    /// Appends newly arrived live/polled telegrams to the log, incrementally filtering only the new rows
    /// if a filter is currently active.
    /// </summary>
    /// <param name="telegrams">New telegram entries to append.</param>
    public void AppendRange(IReadOnlyList<LoggedTelegramEntry> telegrams)
    {
        // Nothing to do if the batch is empty.
        if (telegrams.Count == 0)
            return;

        // Append all new entries to the backing store and remember where the new slice starts.
        int startSourceIndex = _telegrams.AddRange(telegrams);
        TotalCount = _telegrams.TotalCount;

        // If unfiltered, every newly added row is automatically visible.
        if (!HasActiveFilter)
        {
            DisplayedCount = _telegrams.Count;
            return;
        }

        // Otherwise, test only the newly appended rows against the current filter without rescanning old rows.
        string query = FilterText.Trim();
        string category = SelectedCategory;
        _telegrams.AppendFilteredMatches(startSourceIndex, item => item.Matches(query, category));
        DisplayedCount = _telegrams.Count;
    }

    /// <summary>
    /// Source-generated partial hook called whenever <see cref="FilterText"/> changes.
    /// </summary>
    /// <param name="value">Updated search string.</param>
    partial void OnFilterTextChanged(string value) => TriggerFilter();

    /// <summary>
    /// Source-generated partial hook called whenever <see cref="SelectedCategory"/> changes.
    /// </summary>
    /// <param name="value">Updated category string.</param>
    partial void OnSelectedCategoryChanged(string value) => TriggerFilter();

    /// <summary>
    /// Immediately clears filtering if no filter is active, or schedules a debounced background filter.
    /// </summary>
    private void TriggerFilter()
    {
        // If both search text and category are back to default, clear the filter index immediately.
        if (!HasActiveFilter)
        {
            CancelPendingFilter();
            IsFiltering = false;
            _telegrams.ApplyFilter(null, 0);
            DisplayedCount = _telegrams.Count;
            return;
        }

        // Otherwise start a debounced async filter pass.
        ScheduleFilter(FilterText, SelectedCategory);
    }

    /// <summary>
    /// Command bound to category filter chips; switches <see cref="SelectedCategory"/>.
    /// </summary>
    /// <param name="category">Category name passed from XAML CommandParameter.</param>
    [RelayCommand]
    private void SelectCategory(string? category)
    {
        // Ignore null/empty parameters.
        if (!string.IsNullOrEmpty(category))
            SelectedCategory = category;
    }

    /// <summary>
    /// Command bound to the drawer header toggle button; expands or collapses the inspector panel.
    /// </summary>
    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>
    /// Command bound to the Clear Filter button; resets search text and category to defaults.
    /// </summary>
    [RelayCommand]
    private void ClearFilter()
    {
        // Resetting both properties triggers On...Changed -> TriggerFilter(), restoring all rows.
        FilterText = string.Empty;
        SelectedCategory = "All Fields";
    }

    /// <summary>
    /// Command bound to the Copy Row button; copies the selected telegram row as tab-separated text to the Windows clipboard.
    /// </summary>
    [RelayCommand]
    private void CopySelectedRow()
    {
        // Guard: do nothing if no row is selected.
        if (!SelectedEntry.HasValue)
            return;

        // Format the row fields as tab-separated values so they paste cleanly into Excel or text editors.
        LoggedTelegramEntry entry = SelectedEntry.Value;
        string text = $"{entry.TimestampDisplay}\t{entry.DeviceAddress}\t{entry.RssiDisplay}\t{entry.Property}\t{entry.Value}";
        try
        {
            _clipboardService.SetText(text);
            ActionFeedback = "Copied";
        }
        catch (Exception ex)
        {
            // Clipboard access can fail temporarily if another process holds the clipboard lock.
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Async command bound to the Export CSV button; writes currently visible telegrams to a CSV file.
    /// <c>[RelayCommand]</c> automatically prevents re-entrant clicks while the export Task is running.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous export operation.</returns>
    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        // Guard: skip if export service isn't wired up or there are no visible rows.
        if (_csvExportService is null || _telegrams.Count == 0)
            return;

        try
        {
            // Run export off the UI synchronization context (ConfigureAwait(false)).
            string? path = await _csvExportService.ExportBleTelegramsAsync(_telegrams, CancellationToken.None).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(path))
            {
                // Marshal back to the UI thread to update the feedback label.
                await _dispatcher.InvokeAsync(() =>
                    ActionFeedback = $"Exported {_telegrams.Count:N0}").ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Log error and inform the user via ActionFeedback on the UI thread.
            Trace.TraceError("CSV export failed: {0}", ex);
            await _dispatcher.InvokeAsync(() => ActionFeedback = "Export failed").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Cancels any previous pending filter, captures a thread-safe snapshot of the backing array,
    /// and starts <see cref="RunFilterAsync"/> in the background.
    /// </summary>
    /// <param name="rawQuery">Untrimmed search text.</param>
    /// <param name="category">Selected category filter.</param>
    private void ScheduleFilter(string rawQuery, string category)
    {
        // Do not start background work if this ViewModel has already been disposed.
        if (_disposed)
            return;

        // Abort any earlier filter task so only the latest keystroke's filter completes.
        CancelPendingFilter();
        var cts = new CancellationTokenSource();
        _filterCts = cts;
        string query = rawQuery.Trim();
        // Capture the underlying array snapshot before jumping to a worker thread.
        (LoggedTelegramEntry[] items, int count) = _telegrams.CaptureSnapshot();
        IsFiltering = true;

        // Fire-and-forget ("_ =") is safe here because RunFilterAsync handles cancellation internally.
        _ = RunFilterAsync(items, count, query, category, cts.Token);
    }

    /// <summary>
    /// Debounces for 150 ms, scans <paramref name="items"/> sequentially or in parallel depending on size,
    /// and applies the matched index list back on the UI thread.
    /// </summary>
    /// <param name="items">Snapshot array of telegram entries.</param>
    /// <param name="count">Valid element count within <paramref name="items"/>.</param>
    /// <param name="query">Trimmed search query.</param>
    /// <param name="category">Active category filter.</param>
    /// <param name="ct">Cancellation token aborted if the user types again or the ViewModel is disposed.</param>
    /// <returns>A <see cref="Task"/> representing the filter workflow.</returns>
    private async Task RunFilterAsync(
        LoggedTelegramEntry[] items,
        int count,
        string query,
        string category,
        CancellationToken ct)
    {
        try
        {
            // Wait 150 ms so rapid typing only triggers one actual scan after the user pauses.
            await Task.Delay(FilterDebounceMs, ct).ConfigureAwait(false);

            // Offload CPU-bound scanning onto the thread pool so the WPF UI stays responsive.
            (int[]? indices, int matchedCount) = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (count == 0)
                    return (Array.Empty<int>(), 0);

                // For smaller datasets (< 8,192 rows), a simple single-threaded loop is faster than parallel overhead.
                if (count < ParallelFilterThreshold)
                {
                    var matched = new List<int>(Math.Min(count, 1024));
                    for (int i = 0; i < count; i++)
                    {
                        if (items[i].Matches(query, category))
                            matched.Add(i);
                    }
                    return (matched.ToArray(), matched.Count);
                }

                // For large datasets, divide the array into chunks across CPU cores while preserving order.
                int targetChunks = Math.Max(2, Environment.ProcessorCount * 4);
                int chunkSize = Math.Max(4096, (count + targetChunks - 1) / targetChunks);
                int chunkCount = (count + chunkSize - 1) / chunkSize;
                var chunkMatches = new int[chunkCount][];

                Parallel.For(0, chunkCount, new ParallelOptions { CancellationToken = ct }, chunkIndex =>
                {
                    int start = chunkIndex * chunkSize;
                    int end = Math.Min(start + chunkSize, count);
                    var local = new List<int>(Math.Min(512, end - start));
                    for (int i = start; i < end; i++)
                    {
                        // Check for cancellation every 4,096 items using a fast bitwise AND.
                        if ((i & 4095) == 0)
                            ct.ThrowIfCancellationRequested();

                        if (items[i].Matches(query, category))
                            local.Add(i);
                    }

                    chunkMatches[chunkIndex] = local.Count > 0 ? local.ToArray() : Array.Empty<int>();
                });

                // Count total matches across all chunks so we can allocate one exact-size output array.
                int totalMatched = 0;
                for (int c = 0; c < chunkCount; c++)
                    totalMatched += chunkMatches[c].Length;

                // Merge each chunk's matching indices sequentially to preserve original row ordering.
                var merged = new int[totalMatched];
                int offset = 0;
                for (int c = 0; c < chunkCount; c++)
                {
                    int[] part = chunkMatches[c];
                    if (part.Length == 0)
                        continue;

                    Array.Copy(part, 0, merged, offset, part.Length);
                    offset += part.Length;
                }

                return (merged, totalMatched);
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            // Marshal back to the WPF UI thread to update the ObservableCollection/IndexedLogCollection and properties.
            await _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _disposed)
                    return;

                _telegrams.ApplyFilter(indices, matchedCount);
                DisplayedCount = _telegrams.Count;
                IsFiltering = false;
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected whenever a newer keystroke supersedes this filter pass or Dispose() runs.
        }
    }

    /// <summary>
    /// Cancels and disposes the active <see cref="CancellationTokenSource"/> if one exists.
    /// </summary>
    private void CancelPendingFilter()
    {
        // Clean up the previous CancellationTokenSource so no stale filter overwrites newer results.
        if (_filterCts is not null)
        {
            _filterCts.Cancel();
            _filterCts.Dispose();
            _filterCts = null;
        }
    }

    /// <summary>
    /// Releases resources and cancels any active background filtering when the ViewModel is torn down.
    /// </summary>
    public void Dispose()
    {
        // Make Dispose idempotent (safe if called more than once).
        if (_disposed)
            return;
        _disposed = true;
        CancelPendingFilter();
    }
}
