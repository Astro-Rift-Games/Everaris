using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Wire <c>instance</c> block of one inventory entry. Equipment carries <c>modifiers</c>; a schema v4 gem carries
    /// <c>origin</c> and optionally <c>secondaryEffect</c> (TASK-343), never <c>modifiers</c>. Schema v5 (TASK-344) adds gem
    /// sockets to every piece, up to the piece maximum: <c>pieceSockets</c> on the parsers selects that schema, and the
    /// default stays the strict schema v4 contract. Schema v6 (TASK-348, US-95 T7) adds the optional elemental <c>imbue</c> to weapons, shields,
    /// armor pieces and necklaces; <c>imbue</c> on the parsers selects it, and without it an <c>imbue</c> block is rejected explicitly.
    /// </summary>
    [Serializable]
    public sealed class EquipmentInstanceData
    {
        public string instanceId;
        public WeaponInstanceModifiersData modifiers;

        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string origin;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string secondaryEffect;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public LootTraceabilityData traceability;

        /// <summary>Gem entries have no weapon modifiers; equipment keeps writing <c>modifiers</c> even when null.</summary>
        public bool ShouldSerializemodifiers() => modifiers != null || origin == null;

        /// <summary>The block of an inventory entry: the gem identity or the equipment instance, whichever it holds.</summary>
        public static EquipmentInstanceData FromItem(StashItem item) =>
            item.GemInstance.IsPresent ? FromGem(item.GemInstance) : FromInstance(item.Instance);

        public static EquipmentInstanceData FromGem(GemInstance gem) => !gem.IsPresent ? null : new()
        {
            instanceId = gem.InstanceId, origin = GemInstance.OriginToken(gem.Origin),
            secondaryEffect = gem.HasSecondaryEffect ? GemCatalogRules.GetTypeToken(gem.SecondaryEffect) : null,
            traceability = LootTraceabilityData.FromTraceabilityOrNull(gem.Traceability)
        };

        /// <summary>Gem identity of an inventory entry. A catalog definition also validates the secondary effect.</summary>
        public bool TryToGemInstance(LootDefinition definition, out GemInstance gem, out string error, bool allowTraceability = false)
        {
            gem = default;
            if (modifiers != null) { error = "A gem instance cannot carry weapon modifiers."; return false; }
            if (traceability != null && !allowTraceability)
            {
                error = "Gem traceability requires inventory schema 8.";
                return false;
            }
            if (!WeaponGemData.TryParseInstance(instanceId, origin, secondaryEffect, traceability, true, out gem, out error)) return false;
            if (definition != null && !gem.TryValidateFor(definition.GemDefinition, out error)) { gem = default; return false; }
            return true;
        }

        /// <inheritdoc cref="WeaponInstanceModifiersData.ScanLegacyTolerance"/>
        public void ScanLegacyTolerance(LootDefinitionCatalog catalog, ref bool hasLegacy, ref bool hasInvalid) =>
            modifiers?.ScanLegacyTolerance(catalog, ref hasLegacy, ref hasInvalid);

        public static EquipmentInstanceData FromInstance(EquipmentInstance instance) => instance == null ? null : new()
        {
            instanceId = instance.InstanceId,
            traceability = LootTraceabilityData.FromTraceabilityOrNull(instance.Traceability),
            modifiers = instance.Modifiers.HasValue ? WeaponInstanceModifiersData.FromModifiers(instance.Modifiers.Value, includeGemIdentity: true)
                : instance.GemSockets.Count > 0 ? WeaponInstanceModifiersData.FromPieceSockets(instance.GemSockets, instance.ArmorUpgradeLevel, includeGemIdentity: true, imbue: instance.Imbue)
                : instance.HasImbue && (instance.PieceKind == GemSocketPieceKind.Shield || instance.PieceKind == GemSocketPieceKind.Necklace)
                    ? WeaponInstanceModifiersData.FromShieldImbue(instance.Imbue)
                : WeaponInstanceModifiersData.FromArmorLevel(instance.ArmorUpgradeLevel, instance.Imbue)
        };

        /// <param name="pieceSockets">Backend inventory schema 5: sockets on every piece up to its maximum, and up to four on a
        /// weapon. False is the strict schema 4 contract (two weapon sockets, none on any other piece).</param>
        /// <param name="imbue">Backend inventory schema 6: an elemental imbuing on a weapon, a shield, an armor piece or a necklace.
        /// False rejects an <c>imbue</c> block explicitly instead of dropping it.</param>
        /// <param name="allowTraceability">Backend inventory schema 8: optional per-unit traceability block on equipment and installed gems.</param>
        public bool TryToInstance(LootDefinition definition, bool requireIdentity, out EquipmentInstance instance, out string error,
            LootDefinitionCatalog catalog = null, bool requireGemIdentity = false, bool pieceSockets = false, bool imbue = false,
            bool allowTraceability = false)
        {
            instance = null;
            error = "Invalid equipment instance.";
            if (!EquipmentInstance.IsEquipment(definition) ||
                (requireIdentity ? !EquipmentInstance.IsValidId(instanceId) : !string.IsNullOrEmpty(instanceId) && !EquipmentInstance.IsValidId(instanceId))) return false;
            LootTraceability parsedTrace = default;
            if (traceability != null)
            {
                if (!allowTraceability) { error = "Equipment traceability requires inventory schema 8."; return false; }
                if (!traceability.TryToTraceability(out parsedTrace, out error)) return false;
            }
            WeaponInstanceModifiers? value = null;
            int armorLevel = 0;
            GemSocketSet sockets = default;
            EquipmentImbue pieceImbue = default;
            GemSocketPieceKind? pieceKind = null;
            if (modifiers != null && EquipmentInstance.IsArmorPiece(definition))
            {
                GemSocketRules.TryGetPieceKind(definition.Category, out GemSocketPieceKind kind);
                pieceKind = kind;
                if (pieceSockets)
                {
                    if (!modifiers.TryToArmorShape(kind, catalog, requireGemIdentity, out armorLevel, out sockets, out pieceImbue, out error, imbue, allowTraceability)) return false;
                }
                else if (!modifiers.TryToArmorLevel(out armorLevel, out error)) return false;
            }
            else if (modifiers != null && definition.Category == LootCategory.Necklace)
            {
                // The necklace shape is { gemSocketCount, gems }, { imbue } or both: no level, no scaling, at most one socket. Its imbuing is
                // independent of the socket and needs schema 6 (the same rule as a shield).
                if (!pieceSockets) { error = "A necklace carries no modifiers before inventory schema 5."; return false; }
                pieceKind = GemSocketPieceKind.Necklace;
                if (!modifiers.TryToNecklaceSockets(catalog, requireGemIdentity, out sockets, out pieceImbue, out error, imbue, allowTraceability)) return false;
            }
            else if (modifiers != null && definition.Category == LootCategory.Shield)
            {
                if (!pieceSockets) { error = "A shield carries no modifiers before inventory schema 5."; return false; }
                pieceKind = GemSocketPieceKind.Shield;
                if (!modifiers.TryToShieldSockets(catalog, requireGemIdentity, out sockets, out pieceImbue, out error, imbue, allowTraceability)) return false;
            }
            else if (modifiers != null)
            {
                if (modifiers.IsArmorShape ||
                    definition.Category != LootCategory.Weapon || definition.WeaponDefinition == null ||
                    !modifiers.TryToModifiers(definition.WeaponDefinition.NaturalScalingAttribute, out var parsed, out error, catalog, requireGemIdentity, pieceSockets, imbue, allowTraceability))
                    return false;
                if (parsed.HasImbue && !GemImbuingRules.IsEligible(definition))
                {
                    error = "A training weapon cannot carry an elemental imbuing.";
                    return false;
                }
                value = parsed;
            }
            instance = new EquipmentInstance(instanceId, value, armorLevel, sockets, pieceImbue, pieceKind, parsedTrace);
            error = null;
            return true;
        }

        /// <summary>
        /// Transport shape only (no template): weapon modifiers or an armor level, never both. <paramref name="pieceSockets"/>
        /// (persisted schema 5 caches) admits sockets without a catalog definition and <paramref name="imbue"/> (schema 6 caches) an
        /// elemental imbuing; the default is the Raid contract, which carries neither yet and rejects them explicitly.
        /// </summary>
        public static bool TryToTransportInstance(string instanceId, WeaponInstanceModifiersData modifiers,
            out EquipmentInstance instance, out string error, bool pieceSockets = false, bool imbue = false,
            LootTraceabilityData traceability = null, bool allowTraceability = false)
        {
            instance = null;
            error = null;
            LootTraceability parsedTrace = default;
            if (traceability != null)
            {
                if (!allowTraceability) { error = "Equipment traceability requires inventory schema 8."; return false; }
                if (!traceability.TryToTraceability(out parsedTrace, out error)) return false;
            }
            WeaponInstanceModifiers? weapon = null;
            int armorLevel = 0;
            GemSocketSet sockets = default;
            EquipmentImbue pieceImbue = default;
            GemSocketPieceKind? pieceKind = null;
            if (modifiers != null && modifiers.IsArmorShape)
            {
                // Without a definition the piece is unknown, so the largest piece bounds the count; the definition re-checks later.
                if (pieceSockets
                    ? !modifiers.TryToArmorShape(GemSocketPieceKind.Chest, null, false, out armorLevel, out sockets, out pieceImbue, out error, imbue, allowTraceability)
                    : !modifiers.TryToArmorLevel(out armorLevel, out error)) return false;
                pieceKind = GemSocketPieceKind.Chest;
            }
            else if (modifiers != null && modifiers.IsShieldImbueShape)
            {
                if (!modifiers.TryToShieldSockets(null, false, out sockets, out pieceImbue, out error, imbue, allowTraceability)) return false;
                pieceKind = GemSocketPieceKind.Shield;
            }
            else if (modifiers != null)
            {
                if (!modifiers.TryToTransportModifiers(out var parsed, out error, pieceSockets, imbue, allowTraceability)) return false;
                weapon = parsed;
            }
            instance = new EquipmentInstance(instanceId, weapon, armorLevel, sockets, pieceImbue, pieceKind, parsedTrace);
            return true;
        }
    }

    /// <summary>Strict reader of <see cref="EquipmentImbueData"/>: exactly an <c>element</c> string. A level or any other key fails the read.</summary>
    public sealed class EquipmentImbueJsonConverter : Newtonsoft.Json.JsonConverter<EquipmentImbueData>
    {
        public override EquipmentImbueData ReadJson(Newtonsoft.Json.JsonReader reader, Type objectType, EquipmentImbueData existingValue,
            bool hasExistingValue, Newtonsoft.Json.JsonSerializer serializer)
        {
            if (reader.TokenType == Newtonsoft.Json.JsonToken.Null) return null;
            if (reader.TokenType != Newtonsoft.Json.JsonToken.StartObject)
                throw new Newtonsoft.Json.JsonSerializationException("An imbuing must be an object with an element.");
            var json = Newtonsoft.Json.Linq.JObject.Load(reader);
            foreach (var property in json.Properties())
                if (property.Name != "element")
                    throw new Newtonsoft.Json.JsonSerializationException($"An imbuing holds only an element (it has no level), not '{property.Name}'.");
            var element = json["element"];
            if (element == null || element.Type != Newtonsoft.Json.Linq.JTokenType.String)
                throw new Newtonsoft.Json.JsonSerializationException("An imbuing needs a string element.");
            return new EquipmentImbueData { element = (string)element };
        }

        public override void WriteJson(Newtonsoft.Json.JsonWriter writer, EquipmentImbueData value, Newtonsoft.Json.JsonSerializer serializer)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("element"); writer.WriteValue(value.element);
            writer.WriteEndObject();
        }
    }

    [Serializable]
    [Newtonsoft.Json.JsonConverter(typeof(WeaponScalingModifierJsonConverter))]
    public sealed class WeaponScalingModifierData
    {
        public string attribute;
        public string grade;

        public bool TryToModifier(out WeaponScalingModifier modifier, out string error)
        {
            modifier = default;
            error = "Invalid weapon scaling attribute or grade.";
            // Enum.TryParse alone accepts numeric strings and is not a wire-format validator.
            if (!Enum.TryParse(attribute, true, out CharacterAttribute parsedAttribute) ||
                parsedAttribute.ToString().ToLowerInvariant() != attribute ||
                !Enum.TryParse(grade, out WeaponScalingGrade parsedGrade) || parsedGrade.ToString() != grade)
                return false;
            return WeaponScalingModifier.TryCreate(parsedAttribute, parsedGrade, out modifier, out error);
        }

        public static WeaponScalingModifierData FromModifier(WeaponScalingModifier value) => !value.IsPresent ? null : new()
        { attribute = value.Attribute.ToString().ToLowerInvariant(), grade = value.Grade.ToString() };
    }

    /// <summary>
    /// Wire <c>modifiers.imbue</c> (schema 6): <c>{ element: "FIRE" | "ICE" | "LIGHTNING" | "TOXIC" }</c> (TASK-363: imbuings have
    /// no level). The reader is strict like the backend: an object with exactly the one <c>element</c> key and a string value, else
    /// the document is not read; a stored <c>{ element, level }</c> is the removed shape and is refused, never read without its level.
    /// </summary>
    [Serializable]
    [Newtonsoft.Json.JsonConverter(typeof(EquipmentImbueJsonConverter))]
    public sealed class EquipmentImbueData
    {
        public string element;

        public static EquipmentImbueData FromImbue(EquipmentImbue value) =>
            !value.IsPresent ? null : new EquipmentImbueData { element = GemImbuingRules.GetElementToken(value.Element) };

        /// <summary>The exact elemental token (case-sensitive); anything else is rejected, never corrected.</summary>
        public bool TryToImbue(out EquipmentImbue value, out string error)
        {
            value = default;
            if (!GemImbuingRules.TryParseElementToken(element, out ImbueElement parsed))
            {
                error = $"'{element}' is not an imbuing element (FIRE, ICE, LIGHTNING or TOXIC).";
                return false;
            }
            return EquipmentImbue.TryCreate(parsed, out value, out error);
        }
    }

    /// <summary>
    /// Wire <c>modifiers</c> of one equipment instance: the weapon shape, <c>{ upgradeLevel }</c> for armor pieces
    /// (ItemInstanceArchitecture 4.4) and, from inventory schema 5 (TASK-344), gem sockets on every piece:
    /// <c>{ upgradeLevel, gemSocketCount?, gems? }</c> for armor (the socket fields are omitted with 0 sockets, so a plain
    /// armor serializes exactly as before) and <c>{ gemSocketCount, gems }</c> alone for a shield. <c>upgradeLevel</c> is
    /// omitted for weapons so their JSON is unchanged. From inventory schema 6 (TASK-348) any of the shapes may end with the optional
    /// <c>imbue { element }</c>; a shield without sockets that holds one is <c>{ imbue }</c> alone, and an absent
    /// imbuing writes nothing.
    /// </summary>
    [Serializable]
    public sealed class WeaponInstanceModifiersData
    {
        public WeaponScalingModifierData primary;
        public WeaponScalingModifierData secondary;
        [Newtonsoft.Json.JsonIgnore] public int gemSocketCount;
        [Newtonsoft.Json.JsonIgnore] public WeaponGemData[] gems;

        // Presence tracking: the C# defaults of the two socket fields cannot tell an absent field from an explicit 0 or null.
        // Armor and shield sockets have one canonical form (both fields, or neither), so a lone field must be rejected.
        [NonSerialized] private bool _socketCountPresent;
        [NonSerialized] private bool _gemsPresent;

        /// <summary>Wire <c>gemSocketCount</c>; the setter records that the field was present, even as an explicit 0 or null.</summary>
        [Newtonsoft.Json.JsonProperty("gemSocketCount", Order = 1)]
        public int? WireGemSocketCount
        {
            get => gemSocketCount;
            set { gemSocketCount = value ?? 0; _socketCountPresent = true; }
        }

        /// <summary>Wire <c>gems</c>; the setter records that the field was present, even as an explicit null.</summary>
        [Newtonsoft.Json.JsonProperty("gems", Order = 2)]
        public WeaponGemData[] WireGems
        {
            get => gems;
            set { gems = value; _gemsPresent = true; }
        }

        private bool HasSocketCountField => _socketCountPresent || gemSocketCount != 0;
        private bool HasGemsField => _gemsPresent || gems != null;

        /// <summary>Elemental imbuing of the piece (schema 6); null means none and writes no key.</summary>
        [Newtonsoft.Json.JsonIgnore] public EquipmentImbueData imbue;

        // Presence tracking, as for the socket fields: an explicit <c>"imbue": null</c> is a second spelling of "none", so it is
        // rejected instead of being read as an absent field.
        [NonSerialized] private bool _imbuePresent;

        /// <summary>Wire <c>imbue</c>; the setter records that the field was present, even as an explicit null.</summary>
        [Newtonsoft.Json.JsonProperty("imbue", Order = 3)]
        public EquipmentImbueData WireImbue
        {
            get => imbue;
            set { imbue = value; _imbuePresent = true; }
        }

        public bool ShouldSerializeWireImbue() => imbue != null;

        /// <summary>
        /// The shape of a shield or a necklace without sockets that holds an imbuing: <c>{ imbue }</c> and nothing else. The wire cannot tell
        /// the two apart; the template decides.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool IsShieldImbueShape =>
            imbue != null && !upgradeLevel.HasValue && primary == null && secondary == null && !HasSocketCountField && !HasGemsField;

        /// <summary>
        /// Reads the optional <c>imbue</c> block. Without <paramref name="allowImbue"/> a present block is an explicit error, never
        /// ignored, so a contract that cannot carry it fails loudly instead of losing the imbuing.
        /// </summary>
        private bool TryReadImbue(bool allowImbue, out EquipmentImbue value, out string error)
        {
            value = default;
            error = null;
            if (imbue == null && !_imbuePresent) return true;
            if (!allowImbue)
            {
                error = "An elemental imbuing is not carried by this inventory schema or by the Raid transport yet.";
                return false;
            }
            if (imbue == null)
            {
                error = "An imbuing must be an object with an element, not null.";
                return false;
            }
            return imbue.TryToImbue(out value, out error);
        }

        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore, Order = -2)]
        public int? upgradeLevel;

        /// <summary>Set by <see cref="FromPieceSockets"/> for a shield: only the socket fields are written.</summary>
        [NonSerialized]
        private bool _socketFieldsOnly;

        [Newtonsoft.Json.JsonIgnore]
        public bool IsArmorShape => upgradeLevel.HasValue;

        public bool ShouldSerializeprimary() => !IsArmorShape && !_socketFieldsOnly;
        public bool ShouldSerializesecondary() => !IsArmorShape && !_socketFieldsOnly;
        public bool ShouldSerializeWireGemSocketCount() => gemSocketCount > 0 || (!IsArmorShape && !_socketFieldsOnly);
        public bool ShouldSerializeWireGems() => gemSocketCount > 0 || (!IsArmorShape && !_socketFieldsOnly);

        /// <summary>
        /// Accumulates, over every installed gem, whether a legacy placeholder id is present and whether any other socket would
        /// be rejected against <paramref name="catalog"/>. Legacy tolerance may only apply when the second flag stays false.
        /// </summary>
        public void ScanLegacyTolerance(LootDefinitionCatalog catalog, ref bool hasLegacy, ref bool hasInvalid)
        {
            if (gems == null) return;
            foreach (WeaponGemData gem in gems)
                gem?.ScanLegacyTolerance(catalog, ref hasLegacy, ref hasInvalid);
        }

        /// <summary>
        /// Armor shape without sockets: exactly <c>{ upgradeLevel: 0..3 }</c>. This is the schema 4 contract and the only armor
        /// shape the Raid transport carries.
        /// </summary>
        public bool TryToArmorLevel(out int level, out string error)
        {
            level = 0;
            error = "Invalid armor upgrade modifiers.";
            if (!upgradeLevel.HasValue || upgradeLevel < 0 || upgradeLevel > EquipmentInstance.MaxArmorUpgradeLevel ||
                primary != null || secondary != null) return false;
            if (HasSocketCountField || HasGemsField)
            {
                error = "Armor gem sockets are not carried by this schema or by the Raid transport yet.";
                return false;
            }
            if (!TryReadImbue(false, out _, out error)) return false;
            level = upgradeLevel.Value;
            error = null;
            return true;
        }

        /// <summary>
        /// Schema 5 armor shape: <c>upgradeLevel</c> 0..3 plus, only when the piece has sockets, <c>gemSocketCount</c> 1..max of
        /// <paramref name="kind"/> and exactly that many <c>gems</c> entries. An <c>imbue</c> block is rejected explicitly.
        /// </summary>
        public bool TryToArmorShape(GemSocketPieceKind kind, LootDefinitionCatalog catalog, bool requireGemIdentity,
            out int level, out GemSocketSet sockets, out string error) =>
            TryToArmorShape(kind, catalog, requireGemIdentity, out level, out sockets, out _, out error, allowImbue: false);

        /// <summary>
        /// Schema 5 armor shape plus, when <paramref name="allowImbue"/> (schema 6), the optional <c>imbue</c> block: the level is
        /// always present beside it, even at +0, and the socket fields keep their both-or-neither form.
        /// </summary>
        public bool TryToArmorShape(GemSocketPieceKind kind, LootDefinitionCatalog catalog, bool requireGemIdentity,
            out int level, out GemSocketSet sockets, out EquipmentImbue imbueValue, out string error, bool allowImbue,
            bool allowTraceability = false)
        {
            level = 0;
            sockets = default;
            imbueValue = default;
            error = "Invalid armor modifiers.";
            if (!upgradeLevel.HasValue || upgradeLevel < 0 || upgradeLevel > EquipmentInstance.MaxArmorUpgradeLevel ||
                primary != null || secondary != null) return false;
            if (!TryReadImbue(allowImbue, out imbueValue, out error)) return false;
            // Either socket field alone, or an explicit 0 count, is never read as a plain armor: it is rejected below.
            if (!HasSocketCountField && !HasGemsField)
            {
                level = upgradeLevel.Value;
                error = null;
                return true;
            }
            if (!TryToSockets(kind, GemSocketRules.MaxSockets(kind), catalog, requireGemIdentity, out sockets, out error, allowTraceability))
            {
                imbueValue = default;
                return false;
            }
            level = upgradeLevel.Value;
            return true;
        }

        /// <summary>
        /// Necklace shape without an imbuing (inventory schema 5): <c>gemSocketCount</c> 1 and its <c>gems</c>, with no scaling and no armor
        /// level. An <c>imbue</c> block is rejected explicitly, never dropped.
        /// </summary>
        public bool TryToNecklaceSockets(LootDefinitionCatalog catalog, bool requireGemIdentity, out GemSocketSet sockets, out string error) =>
            TryToNecklaceSockets(catalog, requireGemIdentity, out sockets, out _, out error, allowImbue: false);

        /// <summary>
        /// Necklace shape (US-95): <c>gemSocketCount</c> 1 and its <c>gems</c>, with no scaling and no armor level, plus, when
        /// <paramref name="allowImbue"/> (schema 6, TASK-369), the optional <c>imbue</c> block. A necklace with no socket and an imbuing is
        /// <c>{ imbue }</c> alone; without an imbuing the socket fields stay mandatory. Anything else, including an empty socket block, is
        /// rejected rather than read or repaired.
        /// </summary>
        public bool TryToNecklaceSockets(LootDefinitionCatalog catalog, bool requireGemIdentity, out GemSocketSet sockets,
            out EquipmentImbue imbueValue, out string error, bool allowImbue, bool allowTraceability = false)
        {
            sockets = default;
            imbueValue = default;
            error = "Invalid necklace modifiers.";
            if (upgradeLevel.HasValue || primary != null || secondary != null) return false;
            if (!TryReadImbue(allowImbue, out imbueValue, out error)) return false;
            if (imbue != null && !HasSocketCountField && !HasGemsField)
            {
                error = null;
                return true;
            }
            if (TryToSockets(GemSocketPieceKind.Necklace, GemSocketRules.MaxSockets(GemSocketPieceKind.Necklace), catalog, requireGemIdentity,
                out sockets, out error, allowTraceability)) return true;
            imbueValue = default;
            return false;
        }

        /// <summary>Schema 5 shield shape: <c>gemSocketCount</c> 1..max and its <c>gems</c>, with no scaling and no level.</summary>
        public bool TryToShieldSockets(LootDefinitionCatalog catalog, bool requireGemIdentity, out GemSocketSet sockets, out string error) =>
            TryToShieldSockets(catalog, requireGemIdentity, out sockets, out _, out error, allowImbue: false);

        /// <summary>
        /// Schema 5 shield shape plus, when <paramref name="allowImbue"/> (schema 6), the optional <c>imbue</c> block. A shield with
        /// no sockets and an imbuing is <c>{ imbue }</c> alone; without an imbuing the socket fields stay mandatory.
        /// </summary>
        public bool TryToShieldSockets(LootDefinitionCatalog catalog, bool requireGemIdentity, out GemSocketSet sockets,
            out EquipmentImbue imbueValue, out string error, bool allowImbue, bool allowTraceability = false)
        {
            sockets = default;
            imbueValue = default;
            error = "Invalid shield modifiers.";
            if (upgradeLevel.HasValue || primary != null || secondary != null) return false;
            if (!TryReadImbue(allowImbue, out imbueValue, out error)) return false;
            if (imbue != null && !HasSocketCountField && !HasGemsField)
            {
                error = null;
                return true;
            }
            if (TryToSockets(GemSocketPieceKind.Shield, GemSocketRules.MaxSockets(GemSocketPieceKind.Shield), catalog, requireGemIdentity,
                out sockets, out error, allowTraceability)) return true;
            imbueValue = default;
            return false;
        }

        /// <summary>
        /// <c>{ upgradeLevel }</c> of a plain armor (null at +0, the canonical plain form); an imbued armor always writes its level, even at +0.
        /// </summary>
        public static WeaponInstanceModifiersData FromArmorLevel(int level, EquipmentImbue imbue = default) =>
            imbue.IsPresent ? new WeaponInstanceModifiersData { upgradeLevel = level, imbue = EquipmentImbueData.FromImbue(imbue) }
            : level > 0 ? new WeaponInstanceModifiersData { upgradeLevel = level } : null;

        /// <summary>A shield or a necklace without sockets that holds an imbuing: <c>{ imbue }</c> alone, never a level.</summary>
        public static WeaponInstanceModifiersData FromShieldImbue(EquipmentImbue imbue) =>
            !imbue.IsPresent ? null : new WeaponInstanceModifiersData { imbue = EquipmentImbueData.FromImbue(imbue), _socketFieldsOnly = true };

        /// <summary>
        /// Sockets of a shield or armor piece: armor keeps its level (even +0) beside the sockets, a shield writes the socket
        /// fields alone. An empty set is the schema 4 shape.
        /// </summary>
        public static WeaponInstanceModifiersData FromPieceSockets(GemSocketSet sockets, int armorLevel, bool includeGemIdentity = false,
            EquipmentImbue imbue = default)
        {
            if (sockets.Count == 0) return FromArmorLevel(armorLevel, imbue);
            var gems = new WeaponGemData[sockets.Count];
            for (int i = 0; i < gems.Length; i++)
                if (sockets.TryGetSocket(i, out var socket)) gems[i] = WeaponGemData.FromSocket(socket, includeGemIdentity);
            // A shield and a necklace write the socket fields alone: neither has an armor level.
            bool socketFieldsOnly = sockets.Kind == GemSocketPieceKind.Shield || sockets.Kind == GemSocketPieceKind.Necklace;
            return new WeaponInstanceModifiersData
            {
                gemSocketCount = sockets.Count, gems = gems, _socketFieldsOnly = socketFieldsOnly,
                upgradeLevel = socketFieldsOnly ? null : armorLevel, imbue = EquipmentImbueData.FromImbue(imbue)
            };
        }

        /// <param name="catalog">When present, every installed gem must be a socketable catalog gem with a legal secondary effect.</param>
        /// <param name="requireGemIdentity">Schema v4: every installed gem must carry its id and Origin.</param>
        /// <param name="extendedSockets">Schema v5: up to the weapon maximum (four) sockets; false keeps the two of schema 4.</param>
        /// <param name="allowImbue">Schema v6: the optional elemental <c>imbue</c> block; false rejects it explicitly.</param>
        public bool TryToModifiers(CharacterAttribute naturalAttribute, out WeaponInstanceModifiers value, out string error,
            LootDefinitionCatalog catalog = null, bool requireGemIdentity = false, bool extendedSockets = false, bool allowImbue = false,
            bool allowTraceability = false)
        {
            value = default;
            error = "Invalid weapon modifier sockets.";
            if (IsArmorShape) return false;
            WeaponScalingModifier first = default, second = default;
            if (primary != null && !primary.TryToModifier(out first, out error) ||
                secondary != null && !secondary.TryToModifier(out second, out error)) return false;
            int cap = extendedSockets ? WeaponInstanceModifiers.PersistedMaxGemSocketCount : WeaponInstanceModifiers.MaxGemSocketCount;
            if (!TryToSockets(GemSocketPieceKind.Weapon, cap, catalog, requireGemIdentity, out GemSocketSet sockets, out error, allowTraceability)) return false;
            if (!TryReadImbue(allowImbue, out EquipmentImbue weaponImbue, out error)) return false;
            return WeaponInstanceModifiers.TryCreate(first, second, naturalAttribute, sockets, weaponImbue, out value, out error);
        }

        /// <summary>
        /// Transport shape only; admission must subsequently validate against the template/catalog. The default is the Raid
        /// contract: at most <see cref="WeaponInstanceModifiers.MaxGemSocketCount"/> sockets, rejected explicitly beyond.
        /// <paramref name="extendedSockets"/> and <paramref name="allowImbue"/> are for persisted caches (schemas 5 and 6), never for Raid admission.
        /// </summary>
        public bool TryToTransportModifiers(out WeaponInstanceModifiers value, out string error, bool extendedSockets = false, bool allowImbue = false,
            bool allowTraceability = false)
        {
            value = default;
            CharacterAttribute natural = CharacterAttribute.Strength;
            if (primary != null)
            {
                if (!primary.TryToModifier(out var scaling, out error)) return false;
                natural = scaling.Attribute;
            }
            return TryToModifiers(natural, out value, out error, null, false, extendedSockets, allowImbue, allowTraceability);
        }

        /// <param name="includeGemIdentity">Town transport and caches keep installed gem ids and Origin; the default id-free form
        /// is the Raid boundary contract (sockets carry the gem LootId only).</param>
        public static WeaponInstanceModifiersData FromModifiers(WeaponInstanceModifiers value, bool includeGemIdentity = false)
        {
            var gems = new WeaponGemData[value.GemSocketCount];
            for (int i = 0; i < gems.Length; i++)
                if (value.TryGetGemSocket(i, out var socket)) gems[i] = WeaponGemData.FromSocket(socket, includeGemIdentity);
            return new WeaponInstanceModifiersData
            { primary = WeaponScalingModifierData.FromModifier(value.Primary), secondary = WeaponScalingModifierData.FromModifier(value.Secondary),
                gemSocketCount = value.GemSocketCount, gems = gems, imbue = EquipmentImbueData.FromImbue(value.Imbue) };
        }

        /// <summary>
        /// The <c>gemSocketCount</c> and <c>gems</c> fields as one validated set. The count must be 1..<paramref name="cap"/>
        /// (0 is only a legal weapon count) and the <c>gems</c> entries must match it.
        /// </summary>
        private bool TryToSockets(GemSocketPieceKind kind, int cap, LootDefinitionCatalog catalog, bool requireGemIdentity,
            out GemSocketSet sockets, out string error, bool allowTraceability = false)
        {
            sockets = default;
            error = $"Invalid {kind} gem sockets.";
            if (gems == null || gems.Length != gemSocketCount) return false;
            // Armor and shield sockets are omitted at 0: an explicit empty list is a second spelling of the same data.
            if (gemSocketCount < (kind == GemSocketPieceKind.Weapon ? 0 : 1)) return false;
            if (gemSocketCount > cap)
            {
                error = kind == GemSocketPieceKind.Weapon && cap == WeaponInstanceModifiers.MaxGemSocketCount
                    ? $"The Raid and inventory schema 4 carry at most {cap} weapon gem sockets, not {gemSocketCount}."
                    : $"A {kind} holds at most {cap} gem sockets, not {gemSocketCount}.";
                return false;
            }
            var parsed = new WeaponGemSocket[gemSocketCount];
            for (int i = 0; i < parsed.Length; i++)
                if (gems[i] != null && !gems[i].TryToSocket(catalog, requireGemIdentity, out parsed[i], out error, allowTraceability)) return false;
            return GemSocketSet.TryCreate(kind, parsed, out sockets, out error);
        }
    }
}
