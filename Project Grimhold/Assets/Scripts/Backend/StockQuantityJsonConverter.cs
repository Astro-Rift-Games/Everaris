using System;
using Newtonsoft.Json;

namespace Grimhold.Backend
{
    /// <summary>
    /// Reads the stock of a shop offer: the backend sends a number for a finite stock and the string "unlimited" for an offer that never
    /// runs out (the General merchant's consumables). The string reads as <see cref="MerchantStockItem.UnlimitedQuantity"/>.
    /// </summary>
    public sealed class StockQuantityJsonConverter : JsonConverter<int>
    {
        public const string UnlimitedText = "unlimited";

        public override int ReadJson(JsonReader reader, Type objectType, int existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            switch (reader.TokenType)
            {
                case JsonToken.Null:
                    return 0;
                case JsonToken.Integer:
                    return Convert.ToInt32(reader.Value);
                case JsonToken.Float:
                    return (int)Math.Floor(Convert.ToDouble(reader.Value));
                case JsonToken.String when string.Equals((string)reader.Value, UnlimitedText, StringComparison.OrdinalIgnoreCase):
                    return MerchantStockItem.UnlimitedQuantity;
                default:
                    throw new JsonSerializationException($"A shop stock must be a number or \"{UnlimitedText}\", not {reader.TokenType} '{reader.Value}'.");
            }
        }

        public override void WriteJson(JsonWriter writer, int value, JsonSerializer serializer) => writer.WriteValue(value);
    }
}
