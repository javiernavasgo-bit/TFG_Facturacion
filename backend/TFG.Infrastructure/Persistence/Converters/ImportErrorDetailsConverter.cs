using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TFG.Domain.Entities;

namespace TFG.Infrastructure.Persistence.Converters;

public sealed class ImportErrorDetailsConverter : ValueConverter<List<ImportErrorDetail>, string>
{
    public ImportErrorDetailsConverter()
        : base(
            value => ImportErrorDetailsJson.Serialize(value)!,
            json => ImportErrorDetailsJson.Deserialize(json)!)
    {
    }
}

public static class ImportErrorDetailsJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string? Serialize(List<ImportErrorDetail>? details)
        => details is null ? null : JsonSerializer.Serialize(details, Options);

    public static List<ImportErrorDetail>? Deserialize(string? json)
        => json is null ? null : JsonSerializer.Deserialize<List<ImportErrorDetail>>(json, Options);

    public static bool AreEqual(List<ImportErrorDetail>? left, List<ImportErrorDetail>? right)
        => string.Equals(Serialize(left), Serialize(right), StringComparison.Ordinal);

    public static int GetValueHashCode(List<ImportErrorDetail>? details)
        => details is null ? 0 : StringComparer.Ordinal.GetHashCode(Serialize(details)!);

    public static List<ImportErrorDetail>? Snapshot(List<ImportErrorDetail>? details)
        => details is null ? null : [.. details];
}
