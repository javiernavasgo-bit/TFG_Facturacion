namespace TFG.Domain.Entities;

public sealed class Product
{
    public Guid Id { get; set; }

    public Guid OrganizationId { get; set; }

    public Organization Organization { get; set; } = null!;

    public string Code { get; set; } = null!;

    public string Description { get; set; } = null!;

    public bool IsEnabled { get; set; } = true;
}
