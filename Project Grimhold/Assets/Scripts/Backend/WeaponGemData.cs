using System;
using Newtonsoft.Json;

namespace Grimhold.Backend
{
    /// <summary>
    /// One entry of a weapon's wire <c>modifiers.gems</c>: a bare LootId string (schema v3, the Raid boundary and local
    /// caches written before gem instances) or the schema v4 object <c>{ instanceId, lootId, origin, secondaryEffect? }</c>.
    /// Only <see cref="WeaponGemDataJsonConverter"/> understands the union.
    /// </summary>
    [Serializable]
    [JsonConverter(typeof(WeaponGemDataJsonConverter))]
    public sealed class WeaponGemData
    {
        public string instanceId;
        public string lootId;
        public string origin;
        public string secondaryEffect;
        public LootTraceabilityData traceability;

        public bool HasInstance => instanceId != null || origin != null || secondaryEffect != null || traceability != null;

        public static WeaponGemData FromLootId(string lootId) => lootId == null ? null : new WeaponGemData { lootId = lootId };

        /// <param name="includeIdentity">False emits the id-free LootId form used at the Raid boundary.</param>
        public static WeaponGemData FromSocket(WeaponGemSocket socket, bool includeIdentity)
        {
            if (!socket.IsOccupied) return null;
            GemInstance instance = socket.Instance;
            if (!includeIdentity) return FromLootId(socket.GemLootId.Value);
            if (!instance.IsPresent)
            {
                return socket.TryGetTraceability(out LootTraceability socketTrace)
                    ? new WeaponGemData
                    {
                        lootId = socket.GemLootId.Value,
                        traceability = LootTraceabilityData.FromTraceabilityOrNull(socketTrace)
                    }
                    : FromLootId(socket.GemLootId.Value);
            }

            return new WeaponGemData
            {
                instanceId = instance.InstanceId, lootId = socket.GemLootId.Value,
                origin = GemInstance.OriginToken(instance.Origin),
                secondaryEffect = instance.HasSecondaryEffect ? GemCatalogRules.GetTypeToken(instance.SecondaryEffect) : null,
                traceability = LootTraceabilityData.FromTraceabilityOrNull(instance.Traceability)
            };
        }

        /// <summary>Parses the gem identity block; <paramref name="requireIdentity"/> rejects the id-free (LootId only) form.</summary>
        public static bool TryParseInstance(string instanceId, string origin, string secondaryEffect, bool requireIdentity,
            out GemInstance instance, out string error) =>
            TryParseInstance(instanceId, origin, secondaryEffect, null, requireIdentity, out instance, out error);

        /// <summary>Parses the gem identity block plus optional schema 8 traceability.</summary>
        public static bool TryParseInstance(string instanceId, string origin, string secondaryEffect,
            LootTraceabilityData traceabilityData, bool requireIdentity, out GemInstance instance, out string error)
        {
            instance = default;
            error = null;
            if (instanceId == null && origin == null && secondaryEffect == null && traceabilityData == null)
            {
                if (!requireIdentity) return true;
                error = "A gem requires an instance with id and origin.";
                return false;
            }
            GemType secondary = GemType.None;
            if (secondaryEffect != null && !GemCatalogRules.TryParseTypeToken(secondaryEffect, out secondary))
            {
                error = "Invalid gem secondary effect.";
                return false;
            }
            if (!GemInstance.TryParseOrigin(origin, out GemOrigin parsedOrigin))
            {
                error = "A gem instance requires a 'town' or 'dungeon' origin.";
                return false;
            }
            LootTraceability parsedTrace = default;
            if (traceabilityData != null && !traceabilityData.TryToTraceability(out parsedTrace, out error))
            {
                return false;
            }
            return GemInstance.TryCreate(instanceId, parsedOrigin, secondary, parsedTrace, out instance, out error);
        }

        /// <summary>
        /// True for one of the retired placeholder gems of caches and v3 documents written before TASK-343
        /// (<see cref="GemCatalogRules.LegacyV3GemIds"/>). Such ids are only ever kept losslessly until the next hydration;
        /// any other id that is not a socketable catalog gem stays invalid.
        /// </summary>
        public bool IsLegacySocket() => GemCatalogRules.IsLegacyV3GemId(lootId);

        /// <summary>
        /// Classifies this socket for the legacy tolerance: a legacy id sets <paramref name="hasLegacy"/>, any other gem that
        /// <see cref="TryToSocket"/> would reject against <paramref name="catalog"/> sets <paramref name="hasInvalid"/>.
        /// </summary>
        public void ScanLegacyTolerance(LootDefinitionCatalog catalog, ref bool hasLegacy, ref bool hasInvalid)
        {
            if (IsLegacySocket()) hasLegacy = true;
            else if (!TryToSocket(catalog, false, out _, out _)) hasInvalid = true;
        }

        /// <summary>Validates against the catalog: the gem must be socketable and a secondary effect legal for its definition.</summary>
        public bool TryToSocket(LootDefinitionCatalog catalog, bool requireIdentity, out WeaponGemSocket socket, out string error,
            bool allowTraceability = false)
        {
            socket = default;
            if (string.IsNullOrEmpty(lootId)) { error = "Installed gem has no LootId."; return false; }
            if (traceability != null && !allowTraceability)
            {
                error = "Installed gem traceability requires inventory schema 8.";
                return false;
            }
            if (!TryParseInstance(instanceId, origin, secondaryEffect, traceability, requireIdentity, out GemInstance instance, out error)) return false;
            if (catalog != null)
            {
                if (!catalog.TryGet(lootId, out LootDefinition definition) || !definition.IsSocketableGem)
                { error = "Installed gem is not a catalog gem."; return false; }
                if (!instance.TryValidateFor(definition.GemDefinition, out error)) return false;
            }
            return WeaponGemSocket.TryCreateOccupied(new LootId(lootId), instance, out socket, out error);
        }
    }

    public sealed class WeaponGemDataJsonConverter : JsonConverter<WeaponGemData>
    {
        public override WeaponGemData ReadJson(JsonReader reader, Type objectType, WeaponGemData existingValue,
            bool hasExistingValue, JsonSerializer serializer)
        {
            switch (reader.TokenType)
            {
                case JsonToken.Null: return null;
                case JsonToken.String: return WeaponGemData.FromLootId((string)reader.Value);
                case JsonToken.StartObject:
                    var json = Newtonsoft.Json.Linq.JObject.Load(reader);
                    var traceToken = json["traceability"];
                    return new WeaponGemData
                    {
                        instanceId = json.Value<string>("instanceId"), lootId = json.Value<string>("lootId"),
                        origin = json.Value<string>("origin"), secondaryEffect = json.Value<string>("secondaryEffect"),
                        traceability = traceToken != null && traceToken.Type != Newtonsoft.Json.Linq.JTokenType.Null
                            ? traceToken.ToObject<LootTraceabilityData>(serializer)
                            : null
                    };
                default: throw new JsonSerializationException("Invalid weapon gem entry.");
            }
        }

        public override void WriteJson(JsonWriter writer, WeaponGemData value, JsonSerializer serializer)
        {
            if (value == null) { writer.WriteNull(); return; }
            if (!value.HasInstance || string.IsNullOrEmpty(value.instanceId)) { writer.WriteValue(value.lootId); return; }
            writer.WriteStartObject();
            writer.WritePropertyName("instanceId"); writer.WriteValue(value.instanceId);
            writer.WritePropertyName("lootId"); writer.WriteValue(value.lootId);
            writer.WritePropertyName("origin"); writer.WriteValue(value.origin);
            if (value.secondaryEffect != null) { writer.WritePropertyName("secondaryEffect"); writer.WriteValue(value.secondaryEffect); }
            if (value.traceability != null)
            {
                writer.WritePropertyName("traceability");
                serializer.Serialize(writer, value.traceability);
            }
            writer.WriteEndObject();
        }
    }
}
