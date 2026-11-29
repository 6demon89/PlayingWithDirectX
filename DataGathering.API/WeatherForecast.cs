// ============================================================================
// File: DataGathering.API/WeatherForecast.cs
// Purpose: Data transfer model representing a single weather forecast item
//          returned by the sample WeatherForecastController endpoint.
// Connections: Used by DataGathering.API/Controllers/WeatherForecastController.cs.
// ============================================================================

namespace DataGathering.API;

/// <summary>
/// Represents one day's weather forecast from the default ASP.NET Core API template.
/// </summary>
public class WeatherForecast
{
    /// <summary>
    /// Gets or sets the calendar date (<c>DateOnly</c> stores a date without a time of day).
    /// </summary>
    public DateOnly Date { get; set; }

    /// <summary>
    /// Gets or sets the temperature in degrees Celsius.
    /// </summary>
    public int TemperatureC { get; set; }

    /// <summary>
    /// Gets the temperature converted to degrees Fahrenheit.
    /// The <c>=&gt;</c> syntax defines a read-only computed property evaluated on the fly.
    /// </summary>
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);

    /// <summary>
    /// Gets or sets a short text description of the weather (e.g., "Warm").
    /// <c>string?</c> means this property is nullable and may hold <c>null</c>.
    /// </summary>
    public string? Summary { get; set; }
}
