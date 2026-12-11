#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// US-95 / TASK-368 T3 + T4 (S1, S2, S6 of the tracker's K1-K4 and K6): the Necklace as the independent ninth Equipment slot.
    /// It is equipment but never armor. These tests cover the prepared loadout, the Town equip path through the real
    /// <see cref="LocalProfileStore"/> and the Town statistics projection with the five real catalog necklaces; the slot rules
    /// themselves are in <see cref="EquipmentSlotRulesTests"/> and the Raid state in the PlayMode fixtures.
    /// </summary>
    public sealed class NecklaceSlotTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";

        private static readonly LootId Vitality = new("vitality_necklace");
        private static readonly LootId Endurance = new("endurance_necklace");
        private static readonly LootId Arcane = new("arcane_necklace");
        private static readonly LootId Protection = new("protection_necklace");
        private static readonly LootId Mystic = new("mystic_necklace");
        private static readonly LootId Sword = new("rapier");
        private static readonly LootId Helmet = new("placeholder_helmet");

        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            Assert.That(_catalog, Is.Not.Null);
        }

        // ---- K2: the prepared loadout carries the necklace -----------------------------------------------------------------

        [Test]
        public void Loadout_NecklaceIdAndInstance_TravelThroughGetGetInstanceWithAndWithout()
        {
            var instance = new EquipmentInstance("aaaaaaaaaaaaaaaaaaaaaaaa", null);
            PreparedEquipmentLoadout loadout = default(PreparedEquipmentLoadout).With(EquipmentSlot.Necklace, Vitality, instance);

            Assert.That(loadout.Necklace, Is.EqualTo(Vitality));
            Assert.That(loadout.Get(EquipmentSlot.Necklace), Is.EqualTo(Vitality));
            Assert.That(loadout.GetInstance(EquipmentSlot.Necklace), Is.SameAs(instance));
            Assert.That(loadout.GetInstance(EquipmentSlot.Helmet), Is.Null, "The necklace instance never leaks into another slot.");
            Assert.That(loadout.Get(EquipmentSlot.Boots).IsValid, Is.False);

            PreparedEquipmentLoadout cleared = loadout.Without(EquipmentSlot.Necklace);
            Assert.That(cleared.Get(EquipmentSlot.Necklace).IsValid, Is.False);
            Assert.That(cleared.GetInstance(EquipmentSlot.Necklace), Is.Null);
        }

        [Test]
        public void Loadout_TrailingOptionalParameters_KeepEveryExistingConstructorCallValid_AndOtherSlotsSurviveWith()
        {
            var legacyShape = new PreparedEquipmentLoadout(Sword, default, Helmet);
            Assert.That(legacyShape.Necklace.IsValid, Is.False);

            PreparedEquipmentLoadout withNecklace = legacyShape.With(EquipmentSlot.Necklace, Protection);
            Assert.That(withNecklace.WeaponSetAMainHand, Is.EqualTo(Sword));
            Assert.That(withNecklace.Helmet, Is.EqualTo(Helmet));
            Assert.That(withNecklace.Necklace, Is.EqualTo(Protection));

            // Changing another slot afterwards must not drop the necklace (With rebuilds the whole struct).
            PreparedEquipmentLoadout changed = withNecklace.With(EquipmentSlot.Helmet, default);
            Assert.That(changed.Necklace, Is.EqualTo(Protection));

            var named = new PreparedEquipmentLoadout(Sword, default, necklace: Mystic);
            Assert.That(named.Necklace, Is.EqualTo(Mystic));
        }

        [Test]
        public void Loadout_AnOnlyNecklaceLoadout_HasEquipment_ButNoWeapon()
        {
            var loadout = new PreparedEquipmentLoadout(default, default, necklace: Vitality);

            Assert.That(loadout.HasAnyEquipment, Is.True);
            Assert.That(loadout.HasAnyWeapon, Is.False);
            Assert.That(default(PreparedEquipmentLoadout).HasAnyEquipment, Is.False);
        }

        [Test]
        public void Loadout_TryValidate_AcceptsANecklaceInItsSlot_AndRejectsEveryMismatch()
        {
            PreparedEquipmentLoadout ok = new PreparedEquipmentLoadout(Sword, default).With(EquipmentSlot.Necklace, Vitality);
            Assert.That(PreparedEquipmentLoadout.TryValidate(ok, _catalog, requireWeapon: true, out string error), Is.True, error);

            PreparedEquipmentLoadout necklaceInHelmet = new PreparedEquipmentLoadout(Sword, default).With(EquipmentSlot.Helmet, Vitality);
            Assert.That(PreparedEquipmentLoadout.TryValidate(necklaceInHelmet, _catalog, false, out _), Is.False,
                "A necklace cannot occupy an armor slot.");

            PreparedEquipmentLoadout helmetInNecklace = new PreparedEquipmentLoadout(Sword, default).With(EquipmentSlot.Necklace, Helmet);
            Assert.That(PreparedEquipmentLoadout.TryValidate(helmetInNecklace, _catalog, false, out _), Is.False);

            PreparedEquipmentLoadout swordInNecklace = new PreparedEquipmentLoadout(Sword, default).With(EquipmentSlot.Necklace, Sword);
            Assert.That(PreparedEquipmentLoadout.TryValidate(swordInNecklace, _catalog, false, out _), Is.False);

            Assert.That(PreparedEquipmentLoadout.IsUsableEquipmentDefinition(Vitality, EquipmentSlot.Necklace, _catalog), Is.True);
            Assert.That(PreparedEquipmentLoadout.IsUsableEquipmentDefinition(Vitality, EquipmentSlot.WeaponSetAMainHand, _catalog), Is.False);
        }

        [Test]
        public void Compatibility_ANecklaceTemplateWithoutAValidNecklaceDefinition_FitsNoSlot()
        {
            LootDefinition real = _catalog.TryGet("vitality_necklace", out LootDefinition found) ? found : null;
            Assert.That(real, Is.Not.Null);
            Assert.That(EquipmentSlotRules.IsCompatible(real, EquipmentSlot.Necklace), Is.True);

            var hollow = ScriptableObject.CreateInstance<LootDefinition>();
            try
            {
                var serialized = new SerializedObject(hollow);
                serialized.FindProperty("_id").stringValue = "hollow_necklace";
                serialized.FindProperty("_category").enumValueIndex = System.Array.IndexOf(
                    System.Enum.GetValues(typeof(LootCategory)), LootCategory.Necklace);
                serialized.ApplyModifiedPropertiesWithoutUndo();

                Assert.That(hollow.Category, Is.EqualTo(LootCategory.Necklace));
                Assert.That(EquipmentSlotRules.IsCompatible(hollow, EquipmentSlot.Necklace), Is.False,
                    "A necklace without its definition would break the statistics of every slot, so it never reaches one.");
            }
            finally
            {
                Object.DestroyImmediate(hollow);
            }
        }

        // ---- K3: Town equip through the real store ------------------------------------------------------------------------

        [Test]
        public void Store_EquipsANecklaceByMovingOneUnitOutOfTheInventory_AndUnequipReturnsIt()
        {
            LocalProfileStore store = CreateStore("50505050505050505050505050505050");
            Assert.That(store.TryImportItems(new[] { new StashItem(Vitality, 1) }), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Necklace, Vitality), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetPreparedEquipment().Necklace, Is.EqualTo(Vitality));
            Assert.That(store.GetPreparedEquipment().Get(EquipmentSlot.Helmet).IsValid, Is.False);
            Assert.That(store.GetLoadout(), Is.Empty);

            Assert.That(store.TryClearPreparedEquipment(EquipmentSlot.Necklace), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetPreparedEquipment().Necklace.IsValid, Is.False, "Unequipping removes the necklace.");
            Assert.That(store.GetLoadout(), Is.EqualTo(new[] { new StashItem(Vitality, 1, 0) }));
        }

        [Test]
        public void Store_EquippingASecondNecklace_ReplacesTheFirst_AndTheFirstReturnsToTheInventory()
        {
            LocalProfileStore store = CreateStore("51515151515151515151515151515151");
            Assert.That(store.TryImportItems(new[] { new StashItem(Vitality, 1), new StashItem(Protection, 1) }),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Necklace, Vitality), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Necklace, Protection), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.GetPreparedEquipment().Necklace, Is.EqualTo(Protection));
            var loadout = new System.Collections.Generic.List<StashItem>(store.GetLoadout());
            Assert.That(loadout, Has.Count.EqualTo(1));
            Assert.That(loadout[0].LootId, Is.EqualTo(Vitality), "Only one necklace is ever equipped; the replaced one is back in the inventory.");
        }

        [Test]
        public void Store_RefusesANecklaceInAnyOtherSlot_AndAnythingElseInTheNecklaceSlot_WithoutMovingAnything()
        {
            LocalProfileStore store = CreateStore("52525252525252525252525252525252");
            Assert.That(store.TryImportItems(new[] { new StashItem(Vitality, 1), new StashItem(Helmet, 1), new StashItem(Sword, 1) }),
                Is.EqualTo(StashOperationResult.Success));
            int before = store.GetLoadout().Count;

            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Helmet, Vitality), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.WeaponSetAMainHand, Vitality), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Necklace, Helmet), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Necklace, Sword), Is.EqualTo(StashOperationResult.InvalidInventory));

            Assert.That(store.GetPreparedEquipment().HasAnyEquipment, Is.False);
            Assert.That(store.GetLoadout(), Has.Count.EqualTo(before));
        }

        [Test]
        public void Store_EquipFromStash_PlacesTheNecklace_AndSecureLootAloneDoesNotEquipIt()
        {
            LocalProfileStore store = CreateStore("53535353535353535353535353535353");
            Assert.That(store.TrySecureLoot(new[] { new StashItem(Endurance, 1) }), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.TryAssignPreparedEquipment(EquipmentSlot.Necklace, Endurance), Is.EqualTo(StashOperationResult.InvalidInventory),
                "The unit only exists in the Stash.");
            Assert.That(store.TryEquipFromStash(EquipmentSlot.Necklace, Endurance), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetPreparedEquipment().Necklace, Is.EqualTo(Endurance));
            Assert.That(store.GetStash(), Is.Empty);
        }

        // ---- K4: statistics (Town) ------------------------------------------------------------------------------------------

        [TestCase("vitality_necklace", 15, 0, 0, 0, 0)]
        [TestCase("endurance_necklace", 0, 15, 0, 0, 0)]
        [TestCase("arcane_necklace", 0, 0, 15, 0, 0)]
        [TestCase("protection_necklace", 0, 0, 0, 10, 0)]
        [TestCase("mystic_necklace", 0, 0, 0, 0, 10)]
        public void TownStatistics_EachNecklaceAppliesItsExactBonus_AndOnlyWhileEquipped(
            string necklaceId, int health, int stamina, int mana, int physicalDefense, int magicalDefense)
        {
            CharacterAttributeState attributes = ProgressionBalanceDefaults.InitialCharacterAttributeState;
            var weapon = new PreparedEquipmentLoadout(Sword, default);

            TownCharacterStatisticsPresentation baseline = Build(attributes, weapon);
            TownCharacterStatisticsPresentation equipped = Build(attributes, weapon.With(EquipmentSlot.Necklace, new LootId(necklaceId)));
            TownCharacterStatisticsPresentation removed = Build(attributes, weapon.With(EquipmentSlot.Necklace, new LootId(necklaceId)).Without(EquipmentSlot.Necklace));

            Assert.That(equipped.MaximumHealth.FromEquipment - baseline.MaximumHealth.FromEquipment, Is.EqualTo(health), "Max health");
            Assert.That(equipped.MaximumStamina.FromEquipment - baseline.MaximumStamina.FromEquipment, Is.EqualTo(stamina), "Max stamina");
            Assert.That(equipped.MaximumMana.FromEquipment - baseline.MaximumMana.FromEquipment, Is.EqualTo(mana), "Max mana");
            Assert.That(equipped.PhysicalDefense - baseline.PhysicalDefense, Is.EqualTo(physicalDefense), "Physical defense");
            Assert.That(equipped.MagicalDefense - baseline.MagicalDefense, Is.EqualTo(magicalDefense), "Magical defense");
            Assert.That(removed.MaximumHealth.Total, Is.EqualTo(baseline.MaximumHealth.Total), "Unequipping removes the bonus.");
            Assert.That(removed.PhysicalDefense, Is.EqualTo(baseline.PhysicalDefense));
            Assert.That(removed.MagicalDefense, Is.EqualTo(baseline.MagicalDefense));
        }

        [Test]
        public void TownStatistics_TheNecklaceBonusDoesNotDependOnTheStartingWeaponSet()
        {
            CharacterAttributeState attributes = ProgressionBalanceDefaults.InitialCharacterAttributeState;
            var setA = new PreparedEquipmentLoadout(Sword, default, necklace: Vitality);
            var setB = new PreparedEquipmentLoadout(default, Sword, necklace: Vitality);
            var noWeapon = new PreparedEquipmentLoadout(default, default, necklace: Vitality);
            int bonus = Build(attributes, new PreparedEquipmentLoadout(default, default)).MaximumHealth.Total;

            foreach (PreparedEquipmentLoadout loadout in new[] { setA, setB, noWeapon })
                Assert.That(Build(attributes, loadout).MaximumHealth.Total - bonus, Is.EqualTo(15), loadout.StartingWeaponSet.ToString());
        }

        [Test]
        public void TownSheetLines_BuildFromTheNineSlotPresentation_WithAndWithoutANecklace()
        {
            CharacterAttributeState attributes = ProgressionBalanceDefaults.InitialCharacterAttributeState;

            foreach (PreparedEquipmentLoadout loadout in new[]
                     {
                         new PreparedEquipmentLoadout(Sword, default),
                         new PreparedEquipmentLoadout(Sword, default, necklace: Vitality)
                     })
            {
                TownCharacterStatisticsPresentation presentation = Build(attributes, loadout);
                Assert.That(TownCharacterStatisticsLines.Build(presentation), Is.Not.Empty, loadout.Necklace.IsValid.ToString());
            }
        }

        [Test]
        public void TownStatistics_TheNecklaceIsListedLastInTheSlotSheet_WithoutShiftingTheOthers()
        {
            TownCharacterStatisticsPresentation result = Build(
                ProgressionBalanceDefaults.InitialCharacterAttributeState, new PreparedEquipmentLoadout(Sword, default, necklace: Protection));

            Assert.That(result.Slots.Count, Is.EqualTo(9));
            Assert.That(result.Slots[8].Slot, Is.EqualTo(EquipmentSlot.Necklace));
            Assert.That(result.Slots[8].LootId, Is.EqualTo(Protection));
            Assert.That(result.Slots[0].Slot, Is.EqualTo(EquipmentSlot.Helmet));
            Assert.That(result.Slots[7].Slot, Is.EqualTo(EquipmentSlot.WeaponSetBOffHand));
        }

        // ---- K6: a gem socketed in the necklace is always active ---------------------------------------------------------

        [TestCase(WeaponSetSlot.None)]
        [TestCase(WeaponSetSlot.SetA)]
        [TestCase(WeaponSetSlot.SetB)]
        public void GemEffectRules_TheNecklaceSlotIsActiveWhateverTheWeaponSet(WeaponSetSlot activeSet)
        {
            Assert.That(GemEffectRules.IsSlotActive(EquipmentSlot.Necklace, activeSet), Is.True);
        }

        [Test]
        public void TownStatistics_AGemInTheNecklaceCountsWithAnyStartingSet_AndIsGoneOnceTheNecklaceIsUnequipped()
        {
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId("GEM_FORTITUDE_PERFECT"), out WeaponGemSocket gem, out string error), Is.True, error);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Necklace, new[] { gem }, out GemSocketSet sockets, out error), Is.True, error);
            var socketed = new EquipmentInstance(null, null, 0, sockets);
            CharacterAttributeState attributes = ProgressionBalanceDefaults.InitialCharacterAttributeState;

            int plainNecklace = Build(attributes, new PreparedEquipmentLoadout(Sword, default, necklace: Vitality)).MaximumHealth.FromEquipment;
            foreach (PreparedEquipmentLoadout start in new[]
                     {
                         new PreparedEquipmentLoadout(Sword, default),
                         new PreparedEquipmentLoadout(default, Sword),
                         new PreparedEquipmentLoadout(default, default)
                     })
            {
                PreparedEquipmentLoadout withGem = start.With(EquipmentSlot.Necklace, Vitality, socketed);
                int gemmed = Build(attributes, withGem).MaximumHealth.FromEquipment;
                Assert.That(gemmed, Is.GreaterThan(plainNecklace), $"set {start.StartingWeaponSet}: the Fortitude gem must add health");
                Assert.That(Build(attributes, withGem.Without(EquipmentSlot.Necklace)).MaximumHealth.FromEquipment, Is.Zero,
                    "Unequipped, neither the necklace nor its gem applies.");
            }
        }

        // ---- helpers --------------------------------------------------------------------------------------------------------

        private TownCharacterStatisticsPresentation Build(CharacterAttributeState attributes, PreparedEquipmentLoadout loadout)
        {
            bool built = TownCharacterStatisticsBuilder.TryBuild(
                attributes, loadout, Resolve, ProgressionBalanceDefaults.InitialCharacterDerivedStatisticsConfiguration,
                GemEffectTable.Default, TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant,
                out TownCharacterStatisticsPresentation presentation, out string failure);
            Assert.That(built, Is.True, failure);
            return presentation;
        }

        private LootDefinition Resolve(LootId lootId) =>
            _catalog.TryGet(lootId.Value, out LootDefinition definition) ? definition : null;

        private LocalProfileStore CreateStore(string profileValue)
        {
            var profile = new ProfileId(profileValue);
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(profile, _catalog), Is.True);
            LocalProfileSnapshot snapshot = repository.Snapshot.Clone();
            snapshot.CharacterAttributes = ProgressionBalanceDefaults.InitialCharacterAttributeState;
            PhysicalSlotTestSeed.AssignUnplaced(snapshot);
            Assert.That(repository.TrySave(snapshot, out string error), Is.True, error);
            return new LocalProfileStore(repository, profile, _catalog);
        }
    }
}
#endif
