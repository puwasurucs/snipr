namespace Snipr.Data;

public sealed record Link
{
    public required string Id { get; init; }

    public required string Url { get; init; }

    /// <summary>Identifies the create call that made this link, so a retry can recognise its own earlier insert.</summary>
    public required string CreationId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public bool Disabled { get; init; }

    /// <summary>Seconds until Cosmos DB deletes the item, which is some time after <see cref="ExpiresAt"/>.</summary>
    public int? Ttl { get; init; }

    public bool IsActive(DateTimeOffset now) => !Disabled && !(ExpiresAt <= now);
}
