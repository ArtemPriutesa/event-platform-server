using EventCatalog.Bll.Events;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Platform.Contracts;
using Platform.ServiceDefaults.Authorization;
using Platform.ServiceDefaults.Caching;

namespace EventCatalog.Api.Grpc;

[Authorize]
[RequirePermission("products.read")]
public sealed class CatalogGrpcService(IEventService events, IHybridCache cache) : CatalogGrpc.CatalogGrpcBase
{
    public override async Task<EventReply> GetEvent(GetEventRequest request, ServerCallContext context)
    {
        if (request.Id <= 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "id must be greater than zero."));

        var item = await cache.GetOrCreateAsync<EventResponse?>(
            $"catalog:event:{request.Id}",
            token => events.GetByIdAsync(request.Id, token),
            cancellationToken: context.CancellationToken);
        if (item is null)
            throw new RpcException(new Status(StatusCode.NotFound, $"Event {request.Id} was not found."));

        return new EventReply
        {
            Id = item.Id,
            PublicId = item.PublicId.ToString(),
            Title = item.Title,
            Status = item.Status,
            StartsAt = item.StartsAt.ToString("O"),
            EndsAt = item.EndsAt.ToString("O")
        };
    }
}
