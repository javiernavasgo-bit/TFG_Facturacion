using Microsoft.AspNetCore.Mvc;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Application.Products;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/products")]
[RequireOrganizationPermission(OrganizationPermission.ManageProducts)]
public sealed class ProductsController(
    ProductService productService,
    ICurrentOrganizationAccess currentAccess) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProductView>>> List(CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        return Ok(await productService.ListAsync(organizationId, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProductView>> Get(Guid id, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        var product = await productService.GetAsync(organizationId, id, cancellationToken);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpPost]
    public async Task<ActionResult<ProductView>> Create(ProductRequest request, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var product = await productService.CreateAsync(organizationId, request.ToData(), cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = product.Id }, product);
        }
        catch (ProductValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
        catch (ProductConflictException exception)
        {
            return Conflict(new { error = exception.Message, field = nameof(ProductData.Code) });
        }
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProductView>> Update(Guid id, ProductRequest request, CancellationToken cancellationToken)
    {
        if (currentAccess.OrganizationId is not { } organizationId) return Unauthorized();
        try
        {
            var product = await productService.UpdateAsync(organizationId, id, request.ToData(), cancellationToken);
            return product is null ? NotFound() : Ok(product);
        }
        catch (ProductValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)));
        }
        catch (ProductConflictException exception)
        {
            return Conflict(new { error = exception.Message, field = nameof(ProductData.Code) });
        }
    }
}

public sealed class ProductRequest
{
    public string Code { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;

    public ProductData ToData() => new(Code, Description, IsEnabled);
}
