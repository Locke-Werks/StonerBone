using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StonerBone.Core.Cards;

/// <summary>Writes Num as a bare JSON number (digits only). Reads a number or a string of digits.</summary>
public sealed class NumJsonConverter : JsonConverter<Num>
{
    public override Num Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string text;
        if (reader.TokenType == JsonTokenType.Number)
            text = Encoding.UTF8.GetString(reader.HasValueSequence
                ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence)
                : reader.ValueSpan);
        else if (reader.TokenType == JsonTokenType.String)
            text = reader.GetString() ?? "";
        else
            throw new JsonException($"Expected a number or digit string for Num, found {reader.TokenType}.");

        if (!BigInteger.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var v))
            throw new JsonException($"'{text}' is not an integer.");
        return new Num(v);
    }

    public override void Write(Utf8JsonWriter writer, Num value, JsonSerializerOptions options) =>
        writer.WriteRawValue(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
