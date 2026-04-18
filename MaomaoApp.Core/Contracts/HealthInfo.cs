namespace MaomaoApp.Core.Contracts;

public sealed class HealthInfo
{
    public string Status { get; set; } = "ok";
    public DateTimeOffset ServerTime { get; set; } = DateTimeOffset.UtcNow;
}

