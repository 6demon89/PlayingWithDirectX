using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Common;
using DataGathering.WPF.Services;

namespace DataGathering.WPF.ViewModels;

public sealed partial class TelegramInspectorViewModel : ObservableObject, IDisposable
{
    private const int FilterDebounceMs = 200;

    private readonly IDispatcherService _dispatcher;
    private readonly BatchObservableCollection<TelegramDescriptor> _allTelegrams = new();
    private readonly BatchObservableCollection<TelegramDescriptor> _filteredTelegrams = new();
    private CancellationTokenSource? _filterCts;
    private bool _disposed;

    [ObservableProperty]
    private BatchObservableCollection<TelegramDescriptor> _displayedTelegrams;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _displayedCount;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _isFiltering;

    [ObservableProperty]
    private string _filterText = string.Empty;

    public BatchObservableCollection<TelegramDescriptor> AllTelegrams => _allTelegrams;

    public TelegramInspectorViewModel(IDispatcherService dispatcher)
    {
        _dispatcher = dispatcher;
        _displayedTelegrams = _allTelegrams;
    }

    public void ReplaceAll(IReadOnlyList<TelegramDescriptor> telegrams)
    {
        _allTelegrams.ReplaceAll(telegrams);
        TotalCount = _allTelegrams.Count;

        if (string.IsNullOrWhiteSpace(FilterText))
        {
            DisplayedTelegrams = _allTelegrams;
            DisplayedCount = TotalCount;
        }
        else
        {
            ScheduleFilter(FilterText);
        }
    }

    public void AppendRange(IReadOnlyList<TelegramDescriptor> telegrams)
    {
        if (telegrams.Count == 0)
            return;

        _allTelegrams.AddRange(telegrams);
        TotalCount = _allTelegrams.Count;

        if (string.IsNullOrWhiteSpace(FilterText))
        {
            DisplayedTelegrams = _allTelegrams;
            DisplayedCount = TotalCount;
        }
        else
        {
            string query = FilterText.Trim();
            var matched = new List<TelegramDescriptor>();
            for (int i = 0; i < telegrams.Count; i++)
            {
                if (Matches(telegrams[i], query))
                    matched.Add(telegrams[i]);
            }
            if (matched.Count > 0)
            {
                _filteredTelegrams.AddRange(matched);
                DisplayedCount = _filteredTelegrams.Count;
            }
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            CancelPendingFilter();
            IsFiltering = false;
            DisplayedTelegrams = _allTelegrams;
            DisplayedCount = _allTelegrams.Count;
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
        TelegramDescriptor[] snapshot = _allTelegrams.ToArray();
        IsFiltering = true;

        _ = RunFilterAsync(snapshot, query, cts.Token);
    }

    private async Task RunFilterAsync(TelegramDescriptor[] snapshot, string query, CancellationToken ct)
    {
        try
        {
            await Task.Delay(FilterDebounceMs, ct).ConfigureAwait(false);

            List<TelegramDescriptor> matches = await Task.Run(() =>
            {
                var results = new List<TelegramDescriptor>(Math.Min(snapshot.Length, 4096));
                for (int i = 0; i < snapshot.Length; i++)
                {
                    if ((i & 4095) == 0)
                        ct.ThrowIfCancellationRequested();

                    if (Matches(snapshot[i], query))
                        results.Add(snapshot[i]);
                }
                return results;
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            await _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _disposed)
                    return;

                _filteredTelegrams.ReplaceAll(matches);
                DisplayedTelegrams = _filteredTelegrams;
                DisplayedCount = _filteredTelegrams.Count;
                IsFiltering = false;
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool Matches(TelegramDescriptor item, string query) =>
        item.Property.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Value.Contains(query, StringComparison.OrdinalIgnoreCase);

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

