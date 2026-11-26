using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using System.Diagnostics;
using System.Windows;

namespace DataGathering.WPF.ViewModels;

public sealed partial class TelegramInspectorViewModel : ObservableObject, IDisposable
{
    private const int FilterDebounceMs = 150;
    private const int ParallelFilterThreshold = 8_192;

    private readonly IDispatcherService _dispatcher;
    private readonly ICsvExportService? _csvExportService;
    private readonly IndexedLogCollection<LoggedTelegramEntry> _telegrams = new();
    private CancellationTokenSource? _filterCts;
    private bool _disposed;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    private int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    [NotifyPropertyChangedFor(nameof(HasNoRows))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    private int _displayedCount;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _isFiltering;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilter))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    private string _filterText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilter))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    private string _selectedCategory = "All Fields";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEntry))]
    private LoggedTelegramEntry? _selectedEntry;

    [ObservableProperty]
    private string _actionFeedback = string.Empty;

    public IndexedLogCollection<LoggedTelegramEntry> DisplayedTelegrams => _telegrams;
    public IndexedLogCollection<LoggedTelegramEntry> AllTelegrams => _telegrams;

    public bool HasActiveFilter =>
        !string.IsNullOrWhiteSpace(FilterText)
        || (!string.Equals(SelectedCategory, "All Fields", StringComparison.Ordinal)
            && !string.Equals(SelectedCategory, "All", StringComparison.Ordinal));

    public bool HasNoRows => DisplayedCount == 0;
    public bool HasSelectedEntry => SelectedEntry.HasValue;
    public bool CanExport => DisplayedCount > 0 && _csvExportService is not null;

    public string RowCountSummary => HasActiveFilter
        ? $"{DisplayedCount:N0} / {TotalCount:N0}"
        : $"{TotalCount:N0} rows";

    public string EmptyStateText => TotalCount == 0
        ? "No BLE telegrams in this time window. Switch to Week / All Data, or load Sample Data."
        : "No BLE telegrams match your current search or category filter.";

    public TelegramInspectorViewModel(IDispatcherService dispatcher, ICsvExportService? csvExportService = null)
    {
        _dispatcher = dispatcher;
        _csvExportService = csvExportService;
    }

    public void ReplaceAll(IReadOnlyList<LoggedTelegramEntry> telegrams)
    {
        CancelPendingFilter();
        _telegrams.ReplaceAll(telegrams);
        TotalCount = _telegrams.TotalCount;
        SelectedEntry = null;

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

    public void AppendRange(IReadOnlyList<LoggedTelegramEntry> telegrams)
    {
        if (telegrams.Count == 0)
            return;

        int startSourceIndex = _telegrams.AddRange(telegrams);
        TotalCount = _telegrams.TotalCount;

        if (!HasActiveFilter)
        {
            DisplayedCount = _telegrams.Count;
            return;
        }

        string query = FilterText.Trim();
        string category = SelectedCategory;
        _telegrams.AppendFilteredMatches(startSourceIndex, item => item.Matches(query, category));
        DisplayedCount = _telegrams.Count;
    }

    partial void OnFilterTextChanged(string value) => TriggerFilter();

    partial void OnSelectedCategoryChanged(string value) => TriggerFilter();

    private void TriggerFilter()
    {
        if (!HasActiveFilter)
        {
            CancelPendingFilter();
            IsFiltering = false;
            _telegrams.ApplyFilter(null, 0);
            DisplayedCount = _telegrams.Count;
            return;
        }

        ScheduleFilter(FilterText, SelectedCategory);
    }

    [RelayCommand]
    private void SelectCategory(string? category)
    {
        if (!string.IsNullOrEmpty(category))
            SelectedCategory = category;
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ClearFilter()
    {
        FilterText = string.Empty;
        SelectedCategory = "All Fields";
    }

    [RelayCommand]
    private void CopySelectedRow()
    {
        if (!SelectedEntry.HasValue)
            return;

        LoggedTelegramEntry entry = SelectedEntry.Value;
        string text = $"{entry.TimestampDisplay}\t{entry.DeviceAddress}\t{entry.RssiDisplay}\t{entry.Property}\t{entry.Value}";
        try
        {
            Clipboard.SetText(text);
            ActionFeedback = "Copied";
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (_csvExportService is null || _telegrams.Count == 0)
            return;

        try
        {
            string? path = await _csvExportService.ExportBleTelegramsAsync(_telegrams, CancellationToken.None).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(path))
            {
                await _dispatcher.InvokeAsync(() =>
                    ActionFeedback = $"Exported {_telegrams.Count:N0}").ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError("CSV export failed: {0}", ex);
            await _dispatcher.InvokeAsync(() => ActionFeedback = "Export failed").ConfigureAwait(false);
        }
    }

    private void ScheduleFilter(string rawQuery, string category)
    {
        if (_disposed)
            return;

        CancelPendingFilter();
        var cts = new CancellationTokenSource();
        _filterCts = cts;
        string query = rawQuery.Trim();
        (LoggedTelegramEntry[] items, int count) = _telegrams.CaptureSnapshot();
        IsFiltering = true;

        _ = RunFilterAsync(items, count, query, category, cts.Token);
    }

    private async Task RunFilterAsync(
        LoggedTelegramEntry[] items,
        int count,
        string query,
        string category,
        CancellationToken ct)
    {
        try
        {
            await Task.Delay(FilterDebounceMs, ct).ConfigureAwait(false);

            (int[]? indices, int matchedCount) = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (count == 0)
                    return (Array.Empty<int>(), 0);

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
                        if ((i & 4095) == 0)
                            ct.ThrowIfCancellationRequested();

                        if (items[i].Matches(query, category))
                            local.Add(i);
                    }

                    chunkMatches[chunkIndex] = local.Count > 0 ? local.ToArray() : Array.Empty<int>();
                });

                int totalMatched = 0;
                for (int c = 0; c < chunkCount; c++)
                    totalMatched += chunkMatches[c].Length;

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
        }
    }

    private void CancelPendingFilter()
    {
        if (_filterCts is not null)
        {
            _filterCts.Cancel();
            _filterCts.Dispose();
            _filterCts = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        CancelPendingFilter();
    }
}
