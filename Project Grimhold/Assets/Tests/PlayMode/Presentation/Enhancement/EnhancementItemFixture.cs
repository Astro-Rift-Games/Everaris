#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>
    /// Real loot definitions, gem catalog and unit records for the slot-badge tests: the records come from the
    /// <see cref="EquipmentUnitNetworkData"/> factories the Raid replicates, never from hand-written words.
    /// </summary>
    public sealed class EnhancementItemFixture : IDisposable
    {
        private readonly List<Object> _created = new();
        private readonly List<LootDefinition> _definitions = new();

        public LootDefinitionCatalog Catalog { get; }
        public LootDefinition Sword { get; }
        public LootDefinition Shield { get; }
        public LootDefinition Helmet { get; }
        public LootDefinition Chest { get; }
        public LootDefinition Coin { get; }
        public Sprite Icon { get; }

        public EnhancementItemFixture()
        {
            Texture2D texture = Own(new Texture2D(8, 8));
            Icon = Own(Sprite.Create(texture, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f)));
            Sword = Piece("ENH_SWORD", LootCategory.Weapon, withWeapon: true);
            Shield = Piece("ENH_SHIELD", LootCategory.Shield);
            Helmet = Piece("ENH_HELMET", LootCategory.Helmet);
            Chest = Piece("ENH_CHEST", LootCategory.Armor);
            Coin = Piece("ENH_COIN", LootCategory.Resource);
            foreach (GemCatalogEntry entry in GemCatalogRules.Entries)
            {
                if (!GemCatalogRules.IsSocketable(entry.Type)) continue;
                GemDefinition gem = Own(ScriptableObject.CreateInstance<GemDefinition>());
                SetField(gem, "_type", entry.Type);
                SetField(gem, "_size", entry.Size);
                LootDefinition loot = Own(ScriptableObject.CreateInstance<LootDefinition>());
                SetField(loot, "_id", entry.Id);
                SetField(loot, "_displayName", entry.DisplayName);
                SetField(loot, "_category", LootCategory.Resource);
                SetField(loot, "_gemDefinition", gem);
                _definitions.Add(loot);
            }

            Catalog = Own(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            SetField(Catalog, "_definitions", _definitions);
        }

        public static WeaponGemSocket Gem(GemType type)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, type is GemType.Stability or GemType.Healing or GemType.Recovery ? GemSize.Gem : GemSize.Fragment,
                out GemCatalogEntry entry), Is.True, type.ToString());
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out WeaponGemSocket socket, out string error), Is.True, error);
            return socket;
        }

        public WeaponInstanceModifiers Modifiers(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            WeaponScalingModifier primary = default;
            if (grade != WeaponScalingGrade.None)
                Assert.That(WeaponScalingModifier.TryCreate(CharacterAttribute.Strength, grade, out primary, out string scalingError), Is.True, scalingError);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Weapon, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(WeaponInstanceModifiers.TryCreate(primary, default, CharacterAttribute.Strength, set, new EquipmentImbue(imbue),
                out WeaponInstanceModifiers modifiers, out error), Is.True, error);
            return modifiers;
        }

        public EquipmentUnitNetworkData WeaponRecord(WeaponScalingGrade grade, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            WeaponInstanceModifiers modifiers = Modifiers(grade, imbue, sockets);
            Assert.That(EquipmentUnitNetworkData.TryCreateWeapon(modifiers, CharacterAttribute.Strength, Catalog,
                out EquipmentUnitNetworkData record, out string error), Is.True, error);
            return record;
        }

        public EquipmentUnitNetworkData PieceRecord(GemSocketPieceKind kind, int level, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            Assert.That(EquipmentUnitNetworkData.TryCreate(kind, set, level, new EquipmentImbue(imbue), Catalog,
                out EquipmentUnitNetworkData record, out error), Is.True, error);
            return record;
        }

        /// <summary>The Town instance of an armor piece, equivalent to <see cref="PieceRecord"/> with the same arguments.</summary>
        public EquipmentInstance TownPiece(string id, GemSocketPieceKind kind, int level, ImbueElement imbue, params WeaponGemSocket[] sockets)
        {
            Assert.That(GemSocketSet.TryCreate(kind, sockets, out GemSocketSet set, out string error), Is.True, error);
            return new EquipmentInstance(id, null, level, set, new EquipmentImbue(imbue));
        }

        public T Own<T>(T value) where T : Object
        {
            _created.Add(value);
            return value;
        }

        public void Dispose()
        {
            for (int index = _created.Count - 1; index >= 0; index--)
                if (_created[index] != null) Object.DestroyImmediate(_created[index]);
            _created.Clear();
            _definitions.Clear();
        }

        private LootDefinition Piece(string id, LootCategory category, bool withWeapon = false)
        {
            LootDefinition loot = Own(ScriptableObject.CreateInstance<LootDefinition>());
            SetField(loot, "_id", id);
            SetField(loot, "_displayName", id);
            SetField(loot, "_category", category);
            SetField(loot, "_icon", Icon);
            if (withWeapon)
            {
                WeaponDefinition weapon = Own(ScriptableObject.CreateInstance<WeaponDefinition>());
                SetField(loot, "_weaponDefinition", weapon);
            }

            _definitions.Add(loot);
            return loot;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name}");
            field.SetValue(target, value);
        }
    }
}

namespace Tests.PlayMode.Presentation.Enhancement
{
    /// <summary>Builds an enhancement state without a record, for tests that only read values.</summary>
    public static class EnhancementStates
    {
        public static EquipmentEnhancementState Create(ImbueElement imbue, WeaponScalingGrade grade, int level, params GemType[] gems)
        {
            GemType At(int index) => index < gems.Length ? gems[index] : GemType.None;
            return new EquipmentEnhancementState(imbue, grade, level, gems.Length, At(0), At(1), At(2), At(3), At(4));
        }
    }
}
#endif
