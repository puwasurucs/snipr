namespace Snipr.Data;

/// <summary>One followed link, as sent through Event Hubs.</summary>
public sealed record Click(string Code, DateTimeOffset At)
{
    public const string HubName = "clicks";

    /// <summary>The most the Standard tier allows. It cannot be changed once the hub exists.</summary>
    public const int PartitionCount = 32;
}
