using System.Globalization;

namespace Snipr.Data;

/// <summary>Clicks on one link in one UTC day from one stream partition. A link's daily total is the sum over all partitions.</summary>
public sealed record DailyClicks
{
    public required string Id { get; init; }

    public required string Code { get; init; }

    public required DateOnly Day { get; init; }

    public required long Clicks { get; init; }

    /// <summary>The last event included in <see cref="Clicks"/>. Saved together with it, so a replay can tell what is already counted.</summary>
    public required long LastSequence { get; init; }

    public static string IdFor(string code, DateOnly day, string partition) =>
        string.Create(CultureInfo.InvariantCulture, $"{code}|{day:yyyy-MM-dd}|p{int.Parse(partition, CultureInfo.InvariantCulture):00}");
}
