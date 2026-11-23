namespace DataGathering.WPF.Models;

public readonly struct SensorStatistics
{
    public int Count { get; }
    public double Sum { get; }
    public float Min { get; }
    public float Max { get; }

    public bool HasData => Count > 0;
    public double Average => Count > 0 ? Sum / Count : 0d;

    private SensorStatistics(int count, double sum, float min, float max)
    {
        Count = count;
        Sum = sum;
        Min = min;
        Max = max;
    }

    public static SensorStatistics Empty => default;

    public SensorStatistics Add(float value)
    {
        if (Count == 0)
            return new SensorStatistics(1, value, value, value);

        return new SensorStatistics(
            Count + 1,
            Sum + value,
            value < Min ? value : Min,
            value > Max ? value : Max);
    }

    public SensorStatistics Merge(SensorStatistics other)
    {
        if (!other.HasData)
            return this;
        if (!HasData)
            return other;

        return new SensorStatistics(
            Count + other.Count,
            Sum + other.Sum,
            Min < other.Min ? Min : other.Min,
            Max > other.Max ? Max : other.Max);
    }
}

