// ============================================================================
// File: DataGathering.API/Controllers/WeatherForecastController.cs
// Purpose: Default ASP.NET Core sample HTTP GET endpoint that generates 5 random
//          weather forecast entries as JSON.
// Connections: Automatically discovered by app.MapControllers() in DataGathering.API/Program.cs
//              and returns instances of WeatherForecast.
// ============================================================================

using Microsoft.AspNetCore.Mvc;

namespace DataGathering.API.Controllers;

/// <summary>
/// Sample REST API controller responding to HTTP requests at <c>/WeatherForecast</c>.
/// Attributes in square brackets (<c>[ApiController]</c>, <c>[Route]</c>) tell ASP.NET Core
/// how to route web requests to this class.
/// </summary>
[ApiController]
[Route("[controller]")]
public class WeatherForecastController : ControllerBase
{
    /// <summary>
    /// Shared list of possible weather descriptions.
    /// <c>static</c> means one copy is shared by all requests; <c>readonly</c> means the field
    /// cannot be reassigned after startup. <c>[ ... ]</c> is C# collection expression syntax.
    /// </summary>
    private static readonly string[] Summaries =
    [
        "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
    ];

    /// <summary>
    /// Handles HTTP GET requests and returns 5 randomly generated daily forecasts.
    /// <c>IEnumerable&lt;WeatherForecast&gt;</c> means any sequence of <see cref="WeatherForecast"/> objects.
    /// </summary>
    /// <returns>An array of 5 <see cref="WeatherForecast"/> objects serialized as JSON.</returns>
    [HttpGet(Name = "GetWeatherForecast")]
    public IEnumerable<WeatherForecast> Get()
    {
        // Generate numbers 1..5, use LINQ .Select() with a lambda (index => ...) to build a forecast
        // for each future day with a random temperature and summary, then materialize into an array.
        return Enumerable.Range(1, 5).Select(index => new WeatherForecast
        {
            Date = DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            TemperatureC = Random.Shared.Next(-20, 55),
            Summary = Summaries[Random.Shared.Next(Summaries.Length)]
        })
        .ToArray();
    }
}
