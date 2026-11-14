namespace DataGathering.WPF;

public interface IAxisPreprocessor
{
    string DataToText(double rawData);
    string Label { get; }
}
