namespace DataGathering.WPF;

public interface IAxisPreprocessor
{
    string DataToText(float rawData);
    string Label { get; }
}
