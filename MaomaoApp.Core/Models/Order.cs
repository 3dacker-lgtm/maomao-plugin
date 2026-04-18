namespace MaomaoApp.Core.Models;

public sealed class Order
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Platform { get; set; } = "ozon";
    public string ExternalOrderId { get; set; } = string.Empty;
    public string Status { get; set; } = "new";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

