using EventCatalog.Bll.Events;
using EventCatalog.Domain.Catalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EventCatalog.Api.Controllers;

[ApiController]
[Route("api")]
[Authorize]
public sealed class CatalogController(IEventService eventService) : ControllerBase
{
    [HttpGet("categories")]
    [Authorize(Policy = "products.read")]
    [ProducesResponseType<IReadOnlyList<CatalogItem>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<CatalogItem>> GetCategories(CancellationToken cancellationToken)
        => eventService.GetCategoriesAsync(cancellationToken);

    [HttpGet("organizers")]
    [Authorize(Policy = "products.read")]
    [ProducesResponseType<IReadOnlyList<CatalogItem>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<CatalogItem>> GetOrganizers(CancellationToken cancellationToken)
        => eventService.GetOrganizersAsync(cancellationToken);

    [HttpGet("tags")]
    [Authorize(Policy = "products.read")]
    [ProducesResponseType<IReadOnlyList<CatalogItem>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<CatalogItem>> GetTags(CancellationToken cancellationToken)
        => eventService.GetTagsAsync(cancellationToken);
}
