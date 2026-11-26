namespace DataGathering.WPF.Models;

public readonly record struct SensorStatistics
{
    public int Count { get; }
    public double Sum { get; }
    public float Min { get; }
    public float Max { get; }
    public float Latest { get; }
    public DateTime LatestAt { get; }

    public bool HasData => Count > 0;
    public double Average => Count > 0 ? Sum / Count : 0d;

    private SensorStatistics(int count, double sum, float min, float max, float latest, DateTime latestAt)
    {
        Count = count;
        Sum = sum;
        Min = min;
        Max = max;
        Latest = latest;
        LatestAt = latestAt;
    }

    public static SensorStatistics Empty => default;

    public SensorStatistics Add(float value, DateTime timestamp = default)
    {
        if (Count == 0)
            return new SensorStatistics(1, value, value, value, value, timestamp);

        bool takeNewLatest = timestamp == default || LatestAt == default || timestamp >= LatestAt;
        return new SensorStatistics(
            Count + 1,
            Sum + value,
            value < Min ? value : Min,
            value > Max ? value : Max,
            takeNewLatest ? value : Latest,
            takeNewLatest ? timestamp : LatestAt);
    }

    public SensorStatistics Merge(SensorStatistics other)
    {
        if (!other.HasData)
            return this;
        if (!HasData)
            return other;

        bool takeOtherLatest = other.LatestAt >= LatestAt;
        return new SensorStatistics(
            Count + other.Count,
            Sum + other.Sum,
            Min < other.Min ? Min : other.Min,
            Max > other.Max ? Max : other.Max,
            takeOtherLatest ? other.Latest : Latest,
            takeOtherLatest ? other.LatestAt : LatestAt);
    }
}
