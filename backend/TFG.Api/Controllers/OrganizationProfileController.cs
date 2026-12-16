using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TFG.Api.Authorization;
using TFG.Application.Authorization;
using TFG.Domain.Entities;
using TFG.Infrastructure.Persistence;

namespace TFG.Api.Controllers;

[ApiController]
[Route("api/organization/profile")]
[RequireOrganizationPermission(OrganizationPermission.ManageFiscalSettings)]
public sealed class OrganizationProfileController(
    ApplicationDbContext db,
    ICurrentOrganizationAccess access,
    TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OrganizationProfileView>> Get(CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();
        var organization = await db.Organizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == org, ct);
        return organization is null ? NotFound() : Ok(ToView(organization));
    }

    [HttpPut]
    public async Task<ActionResult<OrganizationProfileView>> Update(OrganizationContactUpdate request, CancellationToken ct)
    {
        if (access.OrganizationId is not { } org) return Unauthorized();

        Organization? organization;
        if (db.Database.IsRelational())
        {
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("La actualización requiere la transacción RLS de la petición.");

            // Se compara con los valores más recientes tras adquirir el mismo bloqueo de fila que utiliza la emisión.
            var rows = await db.Organizations
                .FromSqlInterpolated($"""SELECT * FROM public."Organization" WHERE "Id" = {org} FOR UPDATE""")
                .ToListAsync(ct);
            organization = rows.SingleOrDefault();
        }
        else
        {
            organization = await db.Organizations.SingleOrDefaultAsync(x => x.Id == org, ct);
        }
        if (organization is null) return NotFound();

        organization.FiscalAddress = request.FiscalAddress.Trim();
        organization.PostalCode = request.PostalCode.Trim();
        organization.City = request.City.Trim();
        organization.Province = NormalizeOptional(request.Province);
        organization.CountryCode = request.CountryCode.ToUpperInvariant();
        organization.Phone = NormalizeOptional(request.Phone);
        organization.Email = NormalizeOptional(request.Email);

        var changedFields = db.Entry(organization).Properties.Where(x => x.IsModified)
            .Select(x => x.Metadata.Name).Order(StringComparer.Ordinal).ToArray();
        if (changedFields.Length != 0)
        {
            db.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(), OrganizationId = org, EntityId = org, ActorUserId = access.UserId,
                OccurredAt = clock.GetUtcNow(), EventType = "Organization.ContactUpdated",
                DataJson = JsonSerializer.Serialize(new { ChangedFields = changedFields })
            });
            await db.SaveChangesAsync(ct);
        }

        return Ok(ToView(organization));
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static OrganizationProfileView ToView(Organization x)
        => new(x.BusinessName, x.TaxId, x.FiscalAddress, x.PostalCode, x.City, x.Province, x.CountryCode, x.Phone, x.Email);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OrganizationContactUpdate(
    [param: Required, StringLength(250), Display(Name = "Dirección")] string FiscalAddress,
    [param: Required, StringLength(10), Display(Name = "Código postal")] string PostalCode,
    [param: Required, StringLength(100), Display(Name = "Localidad")] string City,
    [param: StringLength(100), Display(Name = "Provincia")] string? Province,
    [param: Required, RegularExpression("[A-Za-z]{2}", ErrorMessage = "El país debe indicarse con dos letras.")] string CountryCode,
    [param: StringLength(30), Display(Name = "Teléfono")] string? Phone,
    [param: EmailAddress(ErrorMessage = "Introduce un correo de contacto válido."), StringLength(150)] string? Email);

public sealed record OrganizationProfileView(
    string BusinessName, string TaxId, string FiscalAddress, string PostalCode,
    string City, string? Province, string CountryCode, string? Phone, string? Email);
