// ============================================================================
// File: IAxisPreprocessor.cs
// Role: Defines the contract ("interface") for converting raw numeric chart
//       coordinates (such as Unix timestamps or raw sensor readings) into
//       human-readable text labels for chart axes, tooltips, and crosshairs.
// Connections: Implemented by TimeAxis, NumericAxis, and UnitAxis in
//       Axes\AxisPreprocessors.cs, and used by chart controls when drawing
//       axis tick labels and hover readouts.
// ============================================================================

namespace DataGathering.Charts;

/// <summary>
/// Defines a pluggable formatter that turns raw numeric axis values into display text.
/// In C#, an <c>interface</c> is a contract: any class that implements it promises to provide
/// these members so the chart renderer can format values without knowing the concrete axis type.
/// </summary>
public interface IAxisPreprocessor
{
    /// <summary>
    /// Converts a raw numeric axis value into a formatted display string using default precision.
    /// </summary>
    /// <param name="rawData">The raw numeric coordinate from the data series (for example, Unix seconds or a voltage value).</param>
    /// <returns>A formatted text string suitable for display on an axis label or tooltip.</returns>
    string DataToText(double rawData);

    /// <summary>
    /// Converts a raw numeric axis value into display text, adapting precision to how wide the visible axis range is.
    /// The <c>=&gt;</c> syntax here defines a C# default interface implementation: if a class does not override
    /// this overload, it automatically forwards to <see cref="DataToText(double)"/>.
    /// </summary>
    /// <param name="rawData">The raw numeric coordinate from the data series.</param>
    /// <param name="visibleSpan">The total width/height currently visible on the axis (max minus min), used to pick decimal places.</param>
    /// <returns>A formatted text string tailored to the current zoom level.</returns>
    string DataToText(double rawData, double visibleSpan) => DataToText(rawData);

    /// <summary>
    /// Gets the title or caption for this axis (for example, "Time" or "Temperature").
    /// <c>{ get; }</c> means this property is read-only through the interface.
    /// </summary>
    string Label { get; }
}

