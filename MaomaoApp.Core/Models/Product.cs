namespace MaomaoApp.Core.Models;

public sealed class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Platform { get; set; } = "ozon";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

