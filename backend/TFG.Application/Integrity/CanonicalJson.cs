using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TFG.Application.Integrity;

// Este formato pertenece a RF-09; no modifica la canonicalización de duplicados.
internal static class CanonicalJson
{
    internal abstract record Value;
    internal sealed record ObjectValue(IReadOnlyDictionary<string, Value> Properties) : Value;
    internal sealed record ArrayValue(IReadOnlyList<Value> Items) : Value;
    private sealed record TextValue(string Text) : Value;
    private sealed record IntegerValue(long Number) : Value;
    private sealed record BooleanValue(bool Boolean) : Value;
    private sealed record NullValue : Value;

    internal static ObjectValue Object(params (string Name, Value Value)[] properties)
    {
        var copy = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var (name, value) in properties)
        {
            ValidateText(name);
            if (!copy.TryAdd(name, value))
                throw new ArgumentException("El objeto canónico contiene claves duplicadas.");
        }
        return new(new ReadOnlyDictionary<string, Value>(copy));
    }

    internal static ArrayValue Array(IEnumerable<Value> values) => new(values.ToArray());

    internal static Value RequiredText(string? value)
        => Of(value ?? throw new ArgumentException("Falta una cadena obligatoria del contrato."));

    internal static Value Of(object? value) => value switch
    {
        null => new NullValue(),
        string text => Text(text),
        Guid id => Text(id.ToString("D").ToLowerInvariant()),
        bool boolean => new BooleanValue(boolean),
        short number => new IntegerValue(number),
        int number => new IntegerValue(number),
        long number => new IntegerValue(number),
        Enum number => new IntegerValue(Convert.ToInt64(number, CultureInfo.InvariantCulture)),
        decimal number => Text(number.ToString("0.############################", CultureInfo.InvariantCulture)),
        DateOnly date => Text(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        DateTimeOffset instant => Instant(instant),
        _ => throw new ArgumentException("Tipo no admitido en el contrato canónico.")
    };

    private static Value Text(string text)
    {
        ValidateText(text);
        return new TextValue(text);
    }

    private static Value Instant(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        if (utc.Ticks % 10 != 0)
            throw new ArgumentException("El instante debe estar alineado a microsegundos.");
        return Text(utc.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture));
    }

    internal static Value Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        ValidateText(json);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        ValidateEscapedUnicode(json);
        return Read(document.RootElement);
    }

    internal static ObjectValue ParseObject(string json)
        => Parse(json) as ObjectValue
            ?? throw new ArgumentException("El JSON de auditoría debe ser un objeto.");

    internal static ArrayValue ParseRows(string json)
    {
        var value = Parse(json) as ArrayValue
            ?? throw new ArgumentException("Las filas de origen deben ser un array.");
        if (value.Items.Any(x => x is not IntegerValue { Number: >= int.MinValue and <= int.MaxValue }))
            throw new ArgumentException("Las filas de origen deben contener enteros Int32.");
        return value;
    }

    internal static Value ParseErrors(string? json)
    {
        var value = json is null ? Of(null) : Parse(json);
        if (value is NullValue) return value;
        if (value is not ArrayValue array)
            throw new ArgumentException("Los detalles de error deben ser un array o null.");
        foreach (var item in array.Items)
        {
            if (item is not ObjectValue obj || obj.Properties.Count != 4
                || !obj.Properties.TryGetValue("code", out var code) || code is not TextValue
                || !obj.Properties.TryGetValue("message", out var message) || message is not TextValue
                || !obj.Properties.TryGetValue("field", out var field) || field is not (TextValue or NullValue)
                || !obj.Properties.TryGetValue("rowNumber", out var row)
                || row is not (NullValue or IntegerValue { Number: >= int.MinValue and <= int.MaxValue }))
                throw new ArgumentException("El detalle de error no corresponde al esquema de RF-09 v1.");
        }
        return value;
    }

    private static Value Read(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => Object(element.EnumerateObject()
            .Select(x => (x.Name, Read(x.Value))).ToArray()),
        JsonValueKind.Array => Array(element.EnumerateArray().Select(Read)),
        JsonValueKind.String => Text(element.GetString()!),
        JsonValueKind.True => Of(true),
        JsonValueKind.False => Of(false),
        JsonValueKind.Null => Of(null),
        JsonValueKind.Number when element.TryGetInt64(out var number) => Of(number),
        _ => throw new ArgumentException("El JSON solo admite números enteros Int64.")
    };

    internal static byte[] Encode(Value value)
    {
        var output = new StringBuilder();
        Write(output, value);
        return new UTF8Encoding(false, true).GetBytes(output.ToString());
    }

    private static void Write(StringBuilder output, Value value)
    {
        switch (value)
        {
            case ObjectValue obj:
                output.Append('{');
                var first = true;
                foreach (var property in obj.Properties.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    if (!first) output.Append(',');
                    first = false;
                    WriteText(output, property.Key);
                    output.Append(':');
                    Write(output, property.Value);
                }
                output.Append('}');
                break;
            case ArrayValue array:
                output.Append('[');
                for (var i = 0; i < array.Items.Count; i++)
                {
                    if (i != 0) output.Append(',');
                    Write(output, array.Items[i]);
                }
                output.Append(']');
                break;
            case TextValue text: WriteText(output, text.Text); break;
            case IntegerValue number: output.Append(number.Number.ToString(CultureInfo.InvariantCulture)); break;
            case BooleanValue boolean: output.Append(boolean.Boolean ? "true" : "false"); break;
            case NullValue: output.Append("null"); break;
            default: throw new ArgumentException("Valor canónico desconocido.");
        }
    }

    private static void WriteText(StringBuilder output, string text)
    {
        output.Append('"');
        foreach (var character in text)
        {
            output.Append(character switch
            {
                '"' => "\\\"", '\\' => "\\\\", '\b' => "\\b", '\t' => "\\t",
                '\n' => "\\n", '\f' => "\\f", '\r' => "\\r",
                < ' ' => "\\u" + ((int)character).ToString("x4", CultureInfo.InvariantCulture),
                _ => character.ToString()
            });
        }
        output.Append('"');
    }

    private static void ValidateText(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\0') throw new ArgumentException("No se admite NUL en el contrato canónico.");
            if (char.IsHighSurrogate(text[i]))
            {
                if (++i >= text.Length || !char.IsLowSurrogate(text[i]))
                    throw new ArgumentException("La cadena contiene UTF-16 inválido.");
            }
            else if (char.IsLowSurrogate(text[i]))
                throw new ArgumentException("La cadena contiene UTF-16 inválido.");
        }
    }

    // Se valida antes de GetString para no aceptar sustituciones de escapes inválidos.
    private static void ValidateEscapedUnicode(string json)
    {
        var inside = false;
        for (var i = 0; i < json.Length; i++)
        {
            if (json[i] == '"') { inside = !inside; continue; }
            if (!inside || json[i] != '\\') continue;
            if (json[++i] != 'u') continue;
            var code = int.Parse(json.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            i += 4;
            if (code == 0 || char.IsLowSurrogate((char)code))
                throw new ArgumentException("El JSON contiene un escape Unicode no admitido.");
            if (!char.IsHighSurrogate((char)code)) continue;
            if (i + 6 >= json.Length || json[i + 1] != '\\' || json[i + 2] != 'u'
                || !char.IsLowSurrogate((char)int.Parse(json.AsSpan(i + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)))
                throw new ArgumentException("El JSON contiene un par sustituto inválido.");
            i += 6;
        }
    }
}
