using System.Text.Json;
using System.Text.Json.Serialization;

namespace Karry.SharedKernel.Units;

/// <summary>
/// A quantity on the wire (US-P1-UNI-01 AC4): <c>{"value": 18.562, "unit": "m3", "state": "loose"}</c>; <c>state</c> is
/// null for every unit but m³. The value is a JSON number read and written as decimal, never through double.
/// </summary>
public sealed class QuantityJsonConverter : JsonConverter<Quantity>
{
    public override Quantity Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("A quantity is an object {value, unit, state}.");
        }

        var fields = new Fields();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            fields.Read(name, ref reader);
        }

        return fields.Build();
    }

    /// <summary>The members of a quantity as they are read, in any order.</summary>
    private sealed class Fields
    {
        private decimal? value;
        private string? unit;
        private string? state;

        public void Read(string? name, ref Utf8JsonReader reader)
        {
            switch (name, reader.TokenType)
            {
                case ("value", JsonTokenType.Number):
                    value = reader.GetDecimal();
                    break;
                case ("unit", JsonTokenType.String):
                    unit = reader.GetString();
                    break;
                case ("state", JsonTokenType.String):
                    state = reader.GetString();
                    break;
                case ("state", JsonTokenType.Null):
                    state = null;
                    break;
                default:
                    throw new JsonException($"Unexpected '{name}' in a quantity.");
            }
        }

        public Quantity Build()
        {
            var parsedUnit = Unit.Find(unit) ?? throw new JsonException($"Unknown unit '{unit}'.");
            var parsedState = StateOf(state);
            return value is { } number && parsedUnit.HasState == parsedState.HasValue
                ? new Quantity(number, parsedUnit, parsedState)
                : throw new JsonException("A quantity needs a value, and a state exactly when the unit is m3.");
        }

        private static MaterialState? StateOf(string? code) =>
            code is null ? null : MaterialStates.Find(code) ?? throw new JsonException($"Unknown material state '{code}'.");
    }

    public override void Write(Utf8JsonWriter writer, Quantity value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteNumber("value", value.Value);
        writer.WriteString("unit", value.Unit.Code);
        if (value.State is { } state)
        {
            writer.WriteString("state", MaterialStates.Code(state));
        }
        else
        {
            writer.WriteNull("state");
        }

        writer.WriteEndObject();
    }
}
