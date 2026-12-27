using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Azure.Cosmos;
using Snipr.Data;

namespace Snipr.Links;

public delegate string GenerateCode();

public sealed record NewLink(string Url, string? Alias, DateTimeOffset? ExpiresAt);

public enum CreateStatus
{
    Created,
    AliasTaken,
    KeyUsedForAnotherRequest,
}

public sealed record CreateResult(CreateStatus Status, Link? Link = null);

public sealed class LinkCreator(CosmosClient cosmos, GenerateCode generateCode)
{
    private const int MaxAttempts = 5;

    // After expiry the code stays reserved and answers 410, so nobody can claim an alias that is already in print.
    private static readonly TimeSpan GracePeriod = TimeSpan.FromDays(30);

    private readonly Container _links = cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Links);
    private readonly Container _idempotency = cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Idempotency);

    public async Task<CreateResult> CreateAsync(NewLink request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var requestHash = Hash(JsonSerializer.Serialize(request));
        var firstCode = request.Alias ?? generateCode();

        // The code is stored under the key before the link exists. A retry after a crash then continues with the
        // same code instead of creating a second link.
        var reservation = idempotencyKey is null
            ? new Reservation(Guid.NewGuid().ToString("N"), requestHash, firstCode)
            : await ReserveAsync(new Reservation(Hash(idempotencyKey), requestHash, firstCode), cancellationToken);

        if (reservation.RequestHash != requestHash)
        {
            return new CreateResult(CreateStatus.KeyUsedForAnotherRequest);
        }

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var link = BuildLink(request, reservation);
            if (await TryInsertAsync(_links, link, cancellationToken) is not null)
            {
                return new CreateResult(CreateStatus.Created, link);
            }

            var existing = await ReadAsync<Link>(_links, link.Id, cancellationToken);
            if (existing is null)
            {
                continue;
            }

            if (existing.Resource.CreationId == reservation.Id)
            {
                return new CreateResult(CreateStatus.Created, existing.Resource);
            }

            if (request.Alias is not null)
            {
                return new CreateResult(CreateStatus.AliasTaken);
            }

            reservation = await ChangeCodeAsync(reservation, isStored: idempotencyKey is not null, cancellationToken);
        }

        throw new InvalidOperationException($"No free short code after {MaxAttempts} attempts.");
    }

    private static Link BuildLink(NewLink request, Reservation reservation)
    {
        var now = DateTimeOffset.UtcNow;
        return new Link
        {
            Id = reservation.Code,
            Url = request.Url,
            CreationId = reservation.Id,
            CreatedAt = now,
            ExpiresAt = request.ExpiresAt,
            Ttl = request.ExpiresAt is { } expiresAt ? (int)(expiresAt - now + GracePeriod).TotalSeconds : null,
        };
    }

    private async Task<Reservation> ReserveAsync(Reservation reservation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var response = await TryInsertAsync(_idempotency, reservation, cancellationToken)
                ?? await ReadAsync<Reservation>(_idempotency, reservation.Id, cancellationToken);
            if (response is not null)
            {
                return response.Resource with { ETag = response.ETag };
            }
        }

        throw new InvalidOperationException("Could not reserve the idempotency key.");
    }

    private async Task<Reservation> ChangeCodeAsync(Reservation reservation, bool isStored, CancellationToken cancellationToken)
    {
        var changed = reservation with { Code = generateCode() };
        if (!isStored)
        {
            return changed;
        }

        try
        {
            var response = await _idempotency.ReplaceItemAsync(
                changed,
                changed.Id,
                new PartitionKey(changed.Id),
                new ItemRequestOptions { IfMatchEtag = reservation.ETag },
                cancellationToken);
            return changed with { ETag = response.ETag };
        }
        catch (CosmosException exception) when (exception.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound)
        {
            // A concurrent retry with the same key already changed the code. Both must use that one.
            return await ReserveAsync(changed, cancellationToken);
        }
    }

    private static async Task<ItemResponse<T>?> TryInsertAsync<T>(Container container, T item, CancellationToken cancellationToken)
    {
        try
        {
            return await container.CreateItemAsync(item, cancellationToken: cancellationToken);
        }
        catch (CosmosException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            return null;
        }
    }

    private static async Task<ItemResponse<T>?> ReadAsync<T>(Container container, string id, CancellationToken cancellationToken)
    {
        try
        {
            return await container.ReadItemAsync<T>(id, new PartitionKey(id), cancellationToken: cancellationToken);
        }
        catch (CosmosException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record Reservation(string Id, string RequestHash, string Code)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string? ETag { get; init; }
    }
}
