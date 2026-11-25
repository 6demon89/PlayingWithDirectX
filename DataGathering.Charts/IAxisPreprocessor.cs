namespace DataGathering.Charts;

public interface IAxisPreprocessor
{
    string DataToText(double rawData);
    string DataToText(double rawData, double visibleSpan) => DataToText(rawData);
    string Label { get; }
}

