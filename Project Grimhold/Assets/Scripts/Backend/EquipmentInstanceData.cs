using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Wire <c>instance</c> block of one inventory entry. Equipment carries <c>modifiers</c>; a schema v4 gem carries
    /// <c>origin</c> and optionally <c>secondaryEffect</c> (TASK-343), never <c>modifiers</c>.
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

        /// <summary>Gem entries have no weapon modifiers; equipment keeps writing <c>modifiers</c> even when null.</summary>
        public bool ShouldSerializemodifiers() => modifiers != null || origin == null;

        /// <summary>The block of an inventory entry: the gem identity or the equipment instance, whichever it holds.</summary>
        public static EquipmentInstanceData FromItem(StashItem item) =>
            item.GemInstance.IsPresent ? FromGem(item.GemInstance) : FromInstance(item.Instance);

        public static EquipmentInstanceData FromGem(GemInstance gem) => !gem.IsPresent ? null : new()
        {
            instanceId = gem.InstanceId, origin = GemInstance.OriginToken(gem.Origin),
            secondaryEffect = gem.HasSecondaryEffect ? GemCatalogRules.GetTypeToken(gem.SecondaryEffect) : null
        };

        /// <summary>Gem identity of an inventory entry. A catalog definition also validates the secondary effect.</summary>
        public bool TryToGemInstance(LootDefinition definition, out GemInstance gem, out string error)
        {
            gem = default;
            if (modifiers != null) { error = "A gem instance cannot carry weapon modifiers."; return false; }
            if (!WeaponGemData.TryParseInstance(instanceId, origin, secondaryEffect, true, out gem, out error)) return false;
            if (definition != null && !gem.TryValidateFor(definition.GemDefinition, out error)) { gem = default; return false; }
            return true;
        }

        /// <inheritdoc cref="WeaponInstanceModifiersData.ScanLegacyTolerance"/>
        public void ScanLegacyTolerance(LootDefinitionCatalog catalog, ref bool hasLegacy, ref bool hasInvalid) =>
            modifiers?.ScanLegacyTolerance(catalog, ref hasLegacy, ref hasInvalid);

        public static EquipmentInstanceData FromInstance(EquipmentInstance instance) => instance == null ? null : new()
        {
            instanceId = instance.InstanceId,
            modifiers = instance.Modifiers.HasValue ? WeaponInstanceModifiersData.FromModifiers(instance.Modifiers.Value, includeGemIdentity: true)
                : WeaponInstanceModifiersData.FromArmorLevel(instance.ArmorUpgradeLevel)
        };

        public bool TryToInstance(LootDefinition definition, bool requireIdentity, out EquipmentInstance instance, out string error,
            LootDefinitionCatalog catalog = null, bool requireGemIdentity = false)
        {
            instance = null;
            error = "Invalid equipment instance.";
            if (!EquipmentInstance.IsEquipment(definition) ||
                (requireIdentity ? !EquipmentInstance.IsValidId(instanceId) : !string.IsNullOrEmpty(instanceId) && !EquipmentInstance.IsValidId(instanceId))) return false;
            WeaponInstanceModifiers? value = null;
            int armorLevel = 0;
            if (modifiers != null && EquipmentInstance.IsArmorPiece(definition))
            {
                if (!modifiers.TryToArmorLevel(out armorLevel, out error)) return false;
            }
            else if (modifiers != null)
            {
                if (modifiers.IsArmorShape ||
                    definition.Category != LootCategory.Weapon || definition.WeaponDefinition == null ||
                    !modifiers.TryToModifiers(definition.WeaponDefinition.NaturalScalingAttribute, out var parsed, out error, catalog, requireGemIdentity))
                    return false;
                value = parsed;
            }
            instance = new EquipmentInstance(instanceId, value, armorLevel);
            error = null;
            return true;
        }

        /// <summary>Transport shape only (no template): weapon modifiers or an armor level, never both.</summary>
        public static bool TryToTransportInstance(string instanceId, WeaponInstanceModifiersData modifiers,
            out EquipmentInstance instance, out string error)
        {
            instance = null;
            error = null;
            WeaponInstanceModifiers? weapon = null;
            int armorLevel = 0;
            if (modifiers != null && modifiers.IsArmorShape)
            {
                if (!modifiers.TryToArmorLevel(out armorLevel, out error)) return false;
            }
            else if (modifiers != null)
            {
                if (!modifiers.TryToTransportModifiers(out var parsed, out error)) return false;
                weapon = parsed;
            }
            instance = new EquipmentInstance(instanceId, weapon, armorLevel);
            return true;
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
    /// Wire <c>modifiers</c> of one equipment instance: the weapon shape, or <c>{ upgradeLevel }</c> alone for armor
    /// pieces (ItemInstanceArchitecture §4.4). <c>upgradeLevel</c> is omitted for weapons so their JSON is unchanged.
    /// </summary>
    [Serializable]
    public sealed class WeaponInstanceModifiersData
    {
        public WeaponScalingModifierData primary;
        public WeaponScalingModifierData secondary;
        public int gemSocketCount;
        public WeaponGemData[] gems;

        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? upgradeLevel;

        [Newtonsoft.Json.JsonIgnore]
        public bool IsArmorShape => upgradeLevel.HasValue;

        public bool ShouldSerializeprimary() => !IsArmorShape;
        public bool ShouldSerializesecondary() => !IsArmorShape;
        public bool ShouldSerializegemSocketCount() => !IsArmorShape;
        public bool ShouldSerializegems() => !IsArmorShape;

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

        /// <summary>Armor shape: exactly <c>{ upgradeLevel: 0..3 }</c>, no weapon key.</summary>
        public bool TryToArmorLevel(out int level, out string error)
        {
            level = 0;
            error = "Invalid armor upgrade modifiers.";
            if (!upgradeLevel.HasValue || upgradeLevel < 0 || upgradeLevel > EquipmentInstance.MaxArmorUpgradeLevel ||
                primary != null || secondary != null || gemSocketCount != 0 || gems != null) return false;
            level = upgradeLevel.Value;
            error = null;
            return true;
        }

        public static WeaponInstanceModifiersData FromArmorLevel(int level) => level > 0 ? new() { upgradeLevel = level } : null;

        /// <param name="catalog">When present, every installed gem must be a socketable catalog gem with a legal secondary effect.</param>
        /// <param name="requireGemIdentity">Schema v4: every installed gem must carry its id and Origin.</param>
        public bool TryToModifiers(CharacterAttribute naturalAttribute, out WeaponInstanceModifiers value, out string error,
            LootDefinitionCatalog catalog = null, bool requireGemIdentity = false)
        {
            value = default;
            error = "Invalid weapon modifier sockets.";
            if (IsArmorShape) return false;
            WeaponScalingModifier first = default, second = default;
            if (primary != null && !primary.TryToModifier(out first, out error) ||
                secondary != null && !secondary.TryToModifier(out second, out error)) return false;
            if (gemSocketCount < 0 || gemSocketCount > 2 || gems == null || gems.Length != gemSocketCount) return false;
            WeaponGemSocket socket0 = default, socket1 = default;
            if (gemSocketCount > 0 && gems[0] != null && !gems[0].TryToSocket(catalog, requireGemIdentity, out socket0, out error)) return false;
            if (gemSocketCount > 1 && gems[1] != null && !gems[1].TryToSocket(catalog, requireGemIdentity, out socket1, out error)) return false;
            return WeaponInstanceModifiers.TryCreate(first, second, naturalAttribute, gemSocketCount, socket0, socket1, out value, out error);
        }

        /// <summary>Transport shape only; admission must subsequently validate against the template/catalog.</summary>
        public bool TryToTransportModifiers(out WeaponInstanceModifiers value, out string error)
        {
            value = default;
            CharacterAttribute natural = CharacterAttribute.Strength;
            if (primary != null)
            {
                if (!primary.TryToModifier(out var scaling, out error)) return false;
                natural = scaling.Attribute;
            }
            return TryToModifiers(natural, out value, out error);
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
                gemSocketCount = value.GemSocketCount, gems = gems };
        }
    }
}
