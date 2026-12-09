#if UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-348 S1, S2, S5, S6: the pure Doc 25 section 10 imbuing rules (economy tables, element mapping, eligible pieces and the
    /// Blacksmith preview), the single source that transport, combat and UI reuse.
    /// </summary>
    public sealed class GemImbuingRulesTests
    {
        private static EquipmentImbue Imbue(ImbueElement element, int level) => new EquipmentImbue(element, level);

        // ---- constants (the backend parity test parses these literally) --------------------------------------------------

        [Test]
        public void Constants_AreTheFrozenContractValues()
        {
            Assert.That(GemImbuingRules.FragmentImbueGoldCost, Is.EqualTo(50));
            Assert.That(GemImbuingRules.ShardImbueGoldCost, Is.EqualTo(150));
            Assert.That(GemImbuingRules.GemImbueGoldCost, Is.EqualTo(350));
            Assert.That(GemImbuingRules.PerfectImbueGoldCost, Is.EqualTo(700));
            Assert.That(GemImbuingRules.FragmentImbuePercent, Is.EqualTo(0.05f));
            Assert.That(GemImbuingRules.ShardImbuePercent, Is.EqualTo(0.09f));
            Assert.That(GemImbuingRules.GemImbuePercent, Is.EqualTo(0.12f));
            Assert.That(GemImbuingRules.PerfectImbuePercent, Is.EqualTo(0.14f));
            Assert.That(GemImbuingRules.FragmentImbueObjectValue, Is.EqualTo(20));
            Assert.That(GemImbuingRules.ShardImbueObjectValue, Is.EqualTo(60));
            Assert.That(GemImbuingRules.GemImbueObjectValue, Is.EqualTo(180));
            Assert.That(GemImbuingRules.PerfectImbueObjectValue, Is.EqualTo(540));
            Assert.That(GemImbuingRules.ElementalResistanceCap, Is.EqualTo(0.75f));
            Assert.That(GemImbuingRules.VulnerableAffinityMultiplier, Is.EqualTo(2f));
            Assert.That(GemImbuingRules.NormalAffinityMultiplier, Is.EqualTo(1f));
            Assert.That(GemImbuingRules.ResistantAffinityMultiplier, Is.EqualTo(0.5f));
            Assert.That(GemImbuingRules.ImmuneAffinityMultiplier, Is.EqualTo(0f));
            Assert.That(GemImbuingRules.ImbueSchemaVersion, Is.EqualTo(6));
        }

        // ---- lookups by gem size and by level ----------------------------------------------------------------------------

        [TestCase(GemSize.Fragment, 1, 0.05f, 50, 20)]
        [TestCase(GemSize.Shard, 2, 0.09f, 150, 60)]
        [TestCase(GemSize.Gem, 3, 0.12f, 350, 180)]
        [TestCase(GemSize.Perfect, 4, 0.14f, 700, 540)]
        public void EachConsumedSize_MapsToItsLevelAndTableRow(GemSize size, int level, float percent, int gold, int objectValue)
        {
            Assert.That(GemImbuingRules.GetLevel(size), Is.EqualTo(level));
            Assert.That(GemImbuingRules.GetPercent(size), Is.EqualTo(percent));
            Assert.That(GemImbuingRules.GetGoldCost(size), Is.EqualTo(gold));
            Assert.That(GemImbuingRules.GetObjectValue(size), Is.EqualTo(objectValue));
            Assert.That(GemImbuingRules.GetPercentForLevel(level), Is.EqualTo(percent));
            Assert.That(GemImbuingRules.GetGoldCostForLevel(level), Is.EqualTo(gold));
            Assert.That(GemImbuingRules.GetObjectValueForLevel(level), Is.EqualTo(objectValue));
            Assert.That(GemImbuingRules.TryGetSize(level, out GemSize back), Is.True);
            Assert.That(back, Is.EqualTo(size));
        }

        // TASK-362: elementals only exist as Gem size, so every consumed elemental resolves to the Gem-size row.
        // The size-keyed ladder redesign belongs to TASK-363.
        [TestCase(GemType.Fire)]
        [TestCase(GemType.Ice)]
        [TestCase(GemType.Lightning)]
        [TestCase(GemType.Toxic)]
        public void TheImbuingObjectValue_EqualsTheValueOfTheConsumedElementalGem(GemType type)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Gem, out GemCatalogEntry entry), Is.True);

            Assert.That(GemImbuingRules.GetObjectValue(entry.Size), Is.EqualTo(entry.ObjectValue));
        }

        [Test]
        public void ThePercentageGrowsWithTheLevel_AndTheCostWithIt()
        {
            for (int level = 2; level <= 4; level++)
            {
                Assert.That(GemImbuingRules.GetPercentForLevel(level), Is.GreaterThan(GemImbuingRules.GetPercentForLevel(level - 1)));
                Assert.That(GemImbuingRules.GetGoldCostForLevel(level), Is.GreaterThan(GemImbuingRules.GetGoldCostForLevel(level - 1)));
            }
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(5)]
        public void AnUndefinedLevel_HasNoPercentCostOrValue(int level)
        {
            Assert.That(GemImbuingRules.GetPercentForLevel(level), Is.EqualTo(0f));
            Assert.That(GemImbuingRules.GetGoldCostForLevel(level), Is.EqualTo(0));
            Assert.That(GemImbuingRules.GetObjectValueForLevel(level), Is.EqualTo(0));
            Assert.That(GemImbuingRules.TryGetSize(level, out GemSize size), Is.False);
            Assert.That(size, Is.EqualTo(GemSize.None));
        }

        [Test]
        public void AnUndefinedSize_HasNoLevelPercentCostOrValue()
        {
            Assert.That(GemImbuingRules.GetLevel(GemSize.None), Is.EqualTo(0));
            Assert.That(GemImbuingRules.GetPercent(GemSize.None), Is.EqualTo(0f));
            Assert.That(GemImbuingRules.GetGoldCost(GemSize.None), Is.EqualTo(0));
            Assert.That(GemImbuingRules.GetObjectValue(GemSize.None), Is.EqualTo(0));
        }

        // ---- elements ----------------------------------------------------------------------------------------------------

        [TestCase(ImbueElement.Fire, GemType.Fire, "FIRE")]
        [TestCase(ImbueElement.Ice, GemType.Ice, "ICE")]
        [TestCase(ImbueElement.Lightning, GemType.Lightning, "LIGHTNING")]
        [TestCase(ImbueElement.Toxic, GemType.Toxic, "TOXIC")]
        public void EachElement_ReusesTheElementalGemTypeValueAndToken(ImbueElement element, GemType type, string token)
        {
            Assert.That((int)element, Is.EqualTo((int)type), "The stable value is the elemental gem type value.");
            Assert.That(GemImbuingRules.ToGemType(element), Is.EqualTo(type));
            Assert.That(GemImbuingRules.TryGetElement(type, out ImbueElement mapped), Is.True);
            Assert.That(mapped, Is.EqualTo(element));
            Assert.That(GemImbuingRules.GetElementToken(element), Is.EqualTo(token));
            Assert.That(GemCatalogRules.GetTypeToken(type), Is.EqualTo(token));
            Assert.That(GemImbuingRules.TryParseElementToken(token, out ImbueElement parsed), Is.True);
            Assert.That(parsed, Is.EqualTo(element));
        }

        [Test]
        public void TheElementValues_AreStableAndNoneIsZero()
        {
            Assert.That((int)ImbueElement.None, Is.EqualTo(0));
            Assert.That((int)ImbueElement.Fire, Is.EqualTo(20));
            Assert.That((int)ImbueElement.Ice, Is.EqualTo(21));
            Assert.That((int)ImbueElement.Lightning, Is.EqualTo(22));
            Assert.That((int)ImbueElement.Toxic, Is.EqualTo(23));
        }

        [TestCase(GemType.Swiftness)]
        [TestCase(GemType.Focus)]
        [TestCase(GemType.Stability)]
        [TestCase(GemType.Recovery)]
        [TestCase(GemType.None)]
        public void OnlyTheFourElementalGemTypes_MapToAnElement(GemType type)
        {
            Assert.That(GemImbuingRules.TryGetElement(type, out ImbueElement element), Is.False);
            Assert.That(element, Is.EqualTo(ImbueElement.None));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("fire")]
        [TestCase("Fire")]
        [TestCase("SWIFTNESS")]
        [TestCase("20")]
        [TestCase("FIRE ")]
        public void AnythingButTheExactElementalToken_IsNotAnElement(string token)
        {
            Assert.That(GemImbuingRules.TryParseElementToken(token, out ImbueElement element), Is.False);
            Assert.That(element, Is.EqualTo(ImbueElement.None));
        }

        [Test]
        public void NoneAndUndefinedElements_HaveNoTokenAndNoGemType()
        {
            Assert.That(GemImbuingRules.GetElementToken(ImbueElement.None), Is.Null);
            Assert.That(GemImbuingRules.GetElementToken((ImbueElement)99), Is.Null);
            Assert.That(GemImbuingRules.ToGemType(ImbueElement.None), Is.EqualTo(GemType.None));
        }

        // ---- the imbuing value --------------------------------------------------------------------------------------------

        [Test]
        public void ADefaultImbuing_IsAbsentAndValid()
        {
            EquipmentImbue none = default;

            Assert.That(none.IsPresent, Is.False);
            Assert.That(none.TryValidate(out string error), Is.True, error);
            Assert.That(none.Element, Is.EqualTo(ImbueElement.None));
            Assert.That(none.Level, Is.EqualTo(0));
            Assert.That(none, Is.EqualTo(EquipmentImbue.None));
        }

        [TestCase(ImbueElement.Fire, 1)]
        [TestCase(ImbueElement.Ice, 2)]
        [TestCase(ImbueElement.Lightning, 3)]
        [TestCase(ImbueElement.Toxic, 4)]
        public void AValidImbuing_IsCreatedWithItsElementAndLevel(ImbueElement element, int level)
        {
            Assert.That(EquipmentImbue.TryCreate(element, level, out EquipmentImbue imbue, out string error), Is.True, error);

            Assert.That(imbue.IsPresent, Is.True);
            Assert.That(imbue.Element, Is.EqualTo(element));
            Assert.That(imbue.Level, Is.EqualTo(level));
            Assert.That(imbue.Percent, Is.EqualTo(GemImbuingRules.GetPercentForLevel(level)));
            Assert.That(imbue.ObjectValue, Is.EqualTo(GemImbuingRules.GetObjectValueForLevel(level)));
        }

        [TestCase(ImbueElement.Fire, 0)]
        [TestCase(ImbueElement.Fire, 5)]
        [TestCase(ImbueElement.Fire, -1)]
        [TestCase(ImbueElement.None, 2)]
        [TestCase((ImbueElement)99, 1)]
        public void AnInvalidImbuing_IsRejectedWithAReason(ImbueElement element, int level)
        {
            Assert.That(EquipmentImbue.TryCreate(element, level, out EquipmentImbue imbue, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(imbue.IsPresent, Is.False);
            Assert.That(Imbue(element, level).TryValidate(out string uncheckedError), Is.False);
            Assert.That(uncheckedError, Is.Not.Empty);
        }

        [Test]
        public void Equality_ComparesElementAndLevel()
        {
            Assert.That(Imbue(ImbueElement.Fire, 2), Is.EqualTo(Imbue(ImbueElement.Fire, 2)));
            Assert.That(Imbue(ImbueElement.Fire, 2) == Imbue(ImbueElement.Fire, 2), Is.True);
            Assert.That(Imbue(ImbueElement.Fire, 2).GetHashCode(), Is.EqualTo(Imbue(ImbueElement.Fire, 2).GetHashCode()));
            Assert.That(Imbue(ImbueElement.Fire, 2) != Imbue(ImbueElement.Ice, 2), Is.True);
            Assert.That(Imbue(ImbueElement.Fire, 2) != Imbue(ImbueElement.Fire, 3), Is.True);
            Assert.That(Imbue(ImbueElement.Fire, 2).Equals((object)Imbue(ImbueElement.Fire, 2)), Is.True);
            Assert.That(Imbue(ImbueElement.Fire, 2).Equals("FIRE"), Is.False);
            Assert.That(Imbue(ImbueElement.Fire, 1), Is.Not.EqualTo(default(EquipmentImbue)));
        }

        // ---- eligible pieces ---------------------------------------------------------------------------------------------

        [TestCase(GemSocketPieceKind.Weapon, false, true)]
        [TestCase(GemSocketPieceKind.Weapon, true, false)]
        [TestCase(GemSocketPieceKind.Shield, false, true)]
        [TestCase(GemSocketPieceKind.Chest, false, true)]
        [TestCase(GemSocketPieceKind.Gloves, false, true)]
        [TestCase(GemSocketPieceKind.Helmet, false, true)]
        [TestCase(GemSocketPieceKind.Boots, false, true)]
        public void PhysicalWeaponsShieldsAndArmorPiecesAreEligible_MagicWeaponsAreNot(GemSocketPieceKind kind, bool magic, bool eligible)
        {
            Assert.That(GemImbuingRules.IsEligiblePiece(kind, magic), Is.EqualTo(eligible));
        }

        [Test]
        public void ATrainingWeapon_IsNotEligible_ButATrainingFlagOnOtherPiecesIsIgnored()
        {
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Weapon, false, isTrainingWeapon: true), Is.False);
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Weapon, false, isTrainingWeapon: false), Is.True);
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Shield, false, isTrainingWeapon: true), Is.True);
        }

        [TestCase("training_short_sword", false)]
        [TestCase("training_dagger", false)]
        [TestCase("training_wand", false)]
        [TestCase("magic_wand", false)]
        [TestCase("magic_staff", false)]
        [TestCase("spell_book", false)]
        [TestCase("rapier", true)]
        [TestCase("arming_sword", true)]
        [TestCase("zweihander", true)]
        [TestCase("shield", true)]
        [TestCase("placeholder_armor", true)]
        [TestCase("placeholder_helmet", true)]
        [TestCase("placeholder_gloves", true)]
        [TestCase("placeholder_boots", true)]
        [TestCase("RES_ETHER_DUST", false)]
        public void TheCatalogDefinition_DecidesEligibility_LikeTheBackendIsImbuablePiece(string lootId, bool eligible)
        {
            var catalog = UnityEditor.AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(catalog.TryGet(lootId, out LootDefinition definition), Is.True, lootId);

            Assert.That(GemImbuingRules.IsEligible(definition), Is.EqualTo(eligible));
        }

        [Test]
        public void ANullDefinition_IsNotEligible()
        {
            Assert.That(GemImbuingRules.IsEligible(null), Is.False);
        }

        [Test]
        public void ATrainingWeapon_IsRejectedAsNotEligibleInThePreview()
        {
            GemImbuingRules.Preview preview = GemImbuingRules.Evaluate(GemSocketPieceKind.Weapon, false, "GEM_FIRE_GEM", 1000, 6, default, isTrainingWeapon: true);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.PieceNotEligible));
            Assert.That(preview.GoldCost, Is.EqualTo(350), "The cost is still reported.");
        }

        [Test]
        public void AnUndefinedPieceKind_IsNotEligible()
        {
            Assert.That(GemImbuingRules.IsEligiblePiece((GemSocketPieceKind)99, false), Is.False);
        }

        // ---- preview -----------------------------------------------------------------------------------------------------

        private static GemImbuingRules.Preview Evaluate(string gem, GemSocketPieceKind kind = GemSocketPieceKind.Weapon, bool magic = false,
            long gold = 1000, int schema = 6, EquipmentImbue current = default) =>
            GemImbuingRules.Evaluate(kind, magic, gem, gold, schema, current);

        [TestCase("GEM_FIRE_GEM", ImbueElement.Fire, 3, 350)]
        [TestCase("GEM_ICE_GEM", ImbueElement.Ice, 3, 350)]
        [TestCase("GEM_LIGHTNING_GEM", ImbueElement.Lightning, 3, 350)]
        [TestCase("GEM_TOXIC_GEM", ImbueElement.Toxic, 3, 350)]
        public void AnElementalGemOnAnEligiblePiece_CanImbueWithItsElementLevelAndCost(string gem, ImbueElement element, int level, int gold)
        {
            GemImbuingRules.Preview preview = Evaluate(gem);

            Assert.That(preview.CanImbue, Is.True);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.None));
            Assert.That(preview.Element, Is.EqualTo(element));
            Assert.That(preview.Level, Is.EqualTo(level));
            Assert.That(preview.GoldCost, Is.EqualTo(gold));
            Assert.That(preview.Percent, Is.EqualTo(GemImbuingRules.GetPercentForLevel(level)));
            Assert.That(preview.ObjectValue, Is.EqualTo(GemImbuingRules.GetObjectValueForLevel(level)));
            Assert.That(preview.Result, Is.EqualTo(Imbue(element, level)));
            Assert.That(preview.ReplacesExisting, Is.False);
            Assert.That(preview.Replaced.IsPresent, Is.False);
        }

        [TestCase(GemSocketPieceKind.Weapon)]
        [TestCase(GemSocketPieceKind.Shield)]
        [TestCase(GemSocketPieceKind.Chest)]
        [TestCase(GemSocketPieceKind.Gloves)]
        [TestCase(GemSocketPieceKind.Helmet)]
        [TestCase(GemSocketPieceKind.Boots)]
        public void EveryEligiblePieceKind_CanBeImbued(GemSocketPieceKind kind)
        {
            Assert.That(Evaluate("GEM_FIRE_GEM", kind).CanImbue, Is.True);
        }

        [Test]
        public void ReplacingAnImbuing_IsAlwaysAllowed_ReportsTheLostOne_AndCostsThePlainPrice()
        {
            GemImbuingRules.Preview preview = Evaluate("GEM_ICE_GEM", current: Imbue(ImbueElement.Fire, 4));

            Assert.That(preview.CanImbue, Is.True);
            Assert.That(preview.ReplacesExisting, Is.True);
            Assert.That(preview.Replaced, Is.EqualTo(Imbue(ImbueElement.Fire, 4)));
            Assert.That(preview.Result, Is.EqualTo(Imbue(ImbueElement.Ice, 3)));
            Assert.That(preview.GoldCost, Is.EqualTo(350), "There is no refund and no discount for the replaced imbuing.");
        }

        [Test]
        public void ReplacingWithALowerLevel_IsStillAllowed()
        {
            Assert.That(Evaluate("GEM_FIRE_GEM", current: Imbue(ImbueElement.Fire, 4)).CanImbue, Is.True);
        }

        [TestCase("GEM_FIRE_FRAGMENT")]
        [TestCase("GEM_ICE_SHARD")]
        [TestCase("GEM_TOXIC_PERFECT")]
        [TestCase("GEM_FORTITUDE_GEM")]
        [TestCase("GEM_STABILITY_GEM")]
        [TestCase("RES_ETHER_DUST")]
        [TestCase("not_a_catalog_id")]
        [TestCase("")]
        [TestCase(null)]
        public void AGemOutsideTheElementalFamily_IsRejected(string gem)
        {
            GemImbuingRules.Preview preview = Evaluate(gem);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.NotElementalGem));
            Assert.That(preview.Result.IsPresent, Is.False);
            Assert.That(preview.GoldCost, Is.EqualTo(0));
        }

        [Test]
        public void AMagicWeapon_IsRejectedAsNotEligible()
        {
            GemImbuingRules.Preview preview = Evaluate("GEM_FIRE_GEM", GemSocketPieceKind.Weapon, magic: true);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.PieceNotEligible));
        }

        [TestCase(0)]
        [TestCase(349)]
        public void WithoutEnoughGold_TheImbuingIsRejected_ButTheCostIsStillReported(long gold)
        {
            GemImbuingRules.Preview preview = Evaluate("GEM_FIRE_GEM", gold: gold);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.InsufficientGold));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.Result, Is.EqualTo(Imbue(ImbueElement.Fire, 3)));
        }

        [Test]
        public void ExactlyTheCostInGold_IsEnough()
        {
            Assert.That(Evaluate("GEM_FIRE_GEM", gold: 350).CanImbue, Is.True);
        }

        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(0)]
        public void BeforeSchema6_TheImbuingNeedsTheInventoryMigration(int schema)
        {
            GemImbuingRules.Preview preview = Evaluate("GEM_FIRE_GEM", schema: schema);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.MigrationRequired));
        }

        [Test]
        public void Schema6AndNewer_AreAccepted()
        {
            Assert.That(Evaluate("GEM_FIRE_GEM", schema: 6).CanImbue, Is.True);
            Assert.That(Evaluate("GEM_FIRE_GEM", schema: 7).CanImbue, Is.True);
        }

        [Test]
        public void RejectionPrecedence_IsMigrationThenGemThenPieceThenGold()
        {
            Assert.That(Evaluate("GEM_FORTITUDE_GEM", GemSocketPieceKind.Weapon, true, 0, 5).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.MigrationRequired));
            Assert.That(Evaluate("GEM_FORTITUDE_GEM", GemSocketPieceKind.Weapon, true, 0, 6).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.NotElementalGem));
            Assert.That(Evaluate("GEM_FIRE_GEM", GemSocketPieceKind.Weapon, true, 0, 6).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.PieceNotEligible));
            Assert.That(Evaluate("GEM_FIRE_GEM", GemSocketPieceKind.Weapon, false, 0, 6).Rejection,
                Is.EqualTo(GemImbuingRules.Reason.InsufficientGold));
        }
    }
}
#endif
