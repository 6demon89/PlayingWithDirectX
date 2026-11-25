using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;

namespace DataGathering.WPF.ViewModels;

public sealed partial class TelegramInspectorViewModel : ObservableObject, IDisposable
{
    private const int FilterDebounceMs = 150;
    private const int ParallelFilterThreshold = 8_192;

    private readonly IDispatcherService _dispatcher;
    private readonly IndexedLogCollection<LoggedTelegramEntry> _telegrams = new();
    private CancellationTokenSource? _filterCts;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    private int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    private int _displayedCount;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _isFiltering;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowCountSummary))]
    private string _filterText = string.Empty;

    public IndexedLogCollection<LoggedTelegramEntry> DisplayedTelegrams => _telegrams;

    public IndexedLogCollection<LoggedTelegramEntry> AllTelegrams => _telegrams;

    public string RowCountSummary => string.IsNullOrWhiteSpace(FilterText)
        ? $"{TotalCount:N0} rows"
        : $"{DisplayedCount:N0} / {TotalCount:N0} rows";

    public TelegramInspectorViewModel(IDispatcherService dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void ReplaceAll(IReadOnlyList<LoggedTelegramEntry> telegrams)
    {
        CancelPendingFilter();
        _telegrams.ReplaceAll(telegrams);
        TotalCount = _telegrams.TotalCount;

        if (string.IsNullOrWhiteSpace(FilterText))
        {
            IsFiltering = false;
            DisplayedCount = _telegrams.Count;
        }
        else
        {
            DisplayedCount = _telegrams.Count;
            ScheduleFilter(FilterText);
        }
    }

    public void AppendRange(IReadOnlyList<LoggedTelegramEntry> telegrams)
    {
        if (telegrams.Count == 0)
            return;

        int startSourceIndex = _telegrams.AddRange(telegrams);
        TotalCount = _telegrams.TotalCount;

        if (string.IsNullOrWhiteSpace(FilterText))
        {
            DisplayedCount = _telegrams.Count;
            return;
        }

        string query = FilterText.Trim();
        _telegrams.AppendFilteredMatches(startSourceIndex, item => item.Matches(query));
        DisplayedCount = _telegrams.Count;
    }

    partial void OnFilterTextChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            CancelPendingFilter();
            IsFiltering = false;
            _telegrams.ApplyFilter(null, 0);
            DisplayedCount = _telegrams.Count;
            return;
        }

        ScheduleFilter(value);
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    private void ScheduleFilter(string rawQuery)
    {
        if (_disposed)
            return;

        CancelPendingFilter();
        var cts = new CancellationTokenSource();
        _filterCts = cts;
        string query = rawQuery.Trim();
        (LoggedTelegramEntry[] items, int count) = _telegrams.CaptureSnapshot();
        IsFiltering = true;

        _ = RunFilterAsync(items, count, query, cts.Token);
    }

    private async Task RunFilterAsync(LoggedTelegramEntry[] items, int count, string query, CancellationToken ct)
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
                        if (items[i].Matches(query))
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

                        if (items[i].Matches(query))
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

