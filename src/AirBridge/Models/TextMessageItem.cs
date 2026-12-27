using System;

namespace AirBridge.Models;

public sealed class TextMessageItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Content { get; init; } = string.Empty;
    public string Sender { get; init; } = "Windows"; // "Windows" or "iPhone"
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
}

public sealed class TextMessageDto
{
    public string Id { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public string Sender { get; init; } = string.Empty;
    public long CreatedAtUnixMs { get; init; }
}
