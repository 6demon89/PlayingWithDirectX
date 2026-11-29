namespace DataGathering.DataContext;

/// <summary>
/// Persisted 1-to-1 configuration for an EnOcean sender device (Sender ID ↔ unique Alias, EEP profile, and visibility).
/// </summary>
public class EnOceanSenderConfig
{
    public int Id { get; set; }
    public string SenderId { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public string? EepProfileId { get; set; }
    public bool IsSelected { get; set; } = true;
    public string? Notes { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

