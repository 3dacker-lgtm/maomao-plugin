namespace MaomaoApp.Core.Models;

public sealed class OzonAccount
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string SellerId { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public bool IsCurrent { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
