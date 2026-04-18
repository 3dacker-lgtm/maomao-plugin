namespace MaomaoApp.Core.Models;

public sealed class PurchaseLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Sku { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public decimal? UnitCost { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

