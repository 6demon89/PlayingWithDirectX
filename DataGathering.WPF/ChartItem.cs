namespace DataGathering.WPF;

public readonly struct ChartItem
{
    public readonly float XValue { get; init; }
    public readonly float YValue { get; init; }

    public readonly string SenderID { get; init; }
    public readonly string LabelXPostfix { get; init; }

    public ChartItem(float xValue, float yValue, string id, string label)
    {
        XValue = xValue;
        YValue = yValue;
        SenderID = id;
        LabelXPostfix = label;
    }
}
