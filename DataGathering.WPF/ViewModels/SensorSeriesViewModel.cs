using CommunityToolkit.Mvvm.ComponentModel;
using DataGathering.WPF.Resources;
using System.Windows.Media;

namespace DataGathering.WPF.ViewModels;

public sealed partial class SensorSeriesViewModel : ObservableObject
{
    private readonly Action<SensorSeriesViewModel, bool> _onVisibilityChanged;

    public string DeviceAddress { get; }
    public string DisplayName { get; }
    public SolidColorBrush SeriesBrush { get; }

    [ObservableProperty]
    private bool _isVisible = true;

    public SensorSeriesViewModel(
        string deviceAddress,
        int colorIndex,
        Action<SensorSeriesViewModel, bool> onVisibilityChanged)
    {
        DeviceAddress = deviceAddress;
        DisplayName = string.IsNullOrEmpty(deviceAddress) ? "Unknown Sensor" : deviceAddress;
        _onVisibilityChanged = onVisibilityChanged;

        var brush = new SolidColorBrush(RenderResource.Instance.GetSeriesMediaColor(colorIndex));
        brush.Freeze();
        SeriesBrush = brush;
    }

    partial void OnIsVisibleChanged(bool value) => _onVisibilityChanged(this, value);
}

