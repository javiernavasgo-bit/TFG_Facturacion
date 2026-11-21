namespace TFG.Domain.Entities;

public class Organization
{
    public Guid Id { get; set; }

    public string BusinessName { get; set; } = null!;

    public string TaxId { get; set; } = null!;

    public string FiscalAddress { get; set; } = null!;

    public string PostalCode { get; set; } = null!;

    public string City { get; set; } = null!;

    public string? Province { get; set; }

    public string CountryCode { get; set; } = "ES";

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public DateTime CreatedAt { get; set; }

    public bool IsActive { get; set; } = true;

    public ICollection<OrganizationMembership> Memberships { get; set; }
        = new List<OrganizationMembership>();
}