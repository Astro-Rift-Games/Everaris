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
        private static EquipmentImbue Imbue(ImbueElement element) => new EquipmentImbue(element);

        // ---- constants (the backend parity test parses these literally) --------------------------------------------------

        [Test]
        public void Constants_AreTheFrozenContractValues()
        {
            Assert.That(GemImbuingRules.ImbueGoldCost, Is.EqualTo(350));
            Assert.That(GemImbuingRules.ImbueObjectValue, Is.EqualTo(180));
            Assert.That(GemImbuingRules.DefensiveImbueResistance, Is.EqualTo(0.15f));
            Assert.That(typeof(GemImbuingRules).GetField("WeaponImbueDamagePercent"), Is.Null,
                "TASK-367: a weapon imbuing assigns its element to the whole hit and adds no damage fraction.");
            Assert.That(GemImbuingRules.ElementalResistanceCap, Is.EqualTo(0.75f));
            Assert.That(GemImbuingRules.VulnerableAffinityMultiplier, Is.EqualTo(2f));
            Assert.That(GemImbuingRules.NormalAffinityMultiplier, Is.EqualTo(1f));
            Assert.That(GemImbuingRules.ResistantAffinityMultiplier, Is.EqualTo(0.5f));
            Assert.That(GemImbuingRules.ImmuneAffinityMultiplier, Is.EqualTo(0f));
            Assert.That(GemImbuingRules.ImbueSchemaVersion, Is.EqualTo(6), "The schema number is unchanged: the level-less shape needs no new inventory schema.");
        }

        // TASK-362: elementals only exist as Gem size. The imbuing ObjectValue is the one of the consumed elemental gem (provisional, FIX-165).
        [TestCase(GemType.Fire)]
        [TestCase(GemType.Ice)]
        [TestCase(GemType.Lightning)]
        [TestCase(GemType.Toxic)]
        public void TheImbuingObjectValue_EqualsTheValueOfTheConsumedElementalGem(GemType type)
        {
            Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Gem, out GemCatalogEntry entry), Is.True);

            Assert.That(GemImbuingRules.ImbueObjectValue, Is.EqualTo(entry.ObjectValue));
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
            Assert.That(none.ObjectValue, Is.Zero, "No imbuing adds no value.");
            Assert.That(none, Is.EqualTo(EquipmentImbue.None));
        }

        [TestCase(ImbueElement.Fire)]
        [TestCase(ImbueElement.Ice)]
        [TestCase(ImbueElement.Lightning)]
        [TestCase(ImbueElement.Toxic)]
        public void AValidImbuing_IsCreatedWithItsElementOnly_AndAddsTheSameFixedObjectValue(ImbueElement element)
        {
            Assert.That(EquipmentImbue.TryCreate(element, out EquipmentImbue imbue, out string error), Is.True, error);

            Assert.That(imbue.IsPresent, Is.True);
            Assert.That(imbue.Element, Is.EqualTo(element));
            Assert.That(imbue.ObjectValue, Is.EqualTo(180), "S3: 180 for the four elements.");
        }

        [TestCase(ImbueElement.None)]
        [TestCase((ImbueElement)99)]
        public void AnInvalidImbuing_IsRejectedWithAReason(ImbueElement element)
        {
            Assert.That(EquipmentImbue.TryCreate(element, out EquipmentImbue imbue, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(imbue.IsPresent, Is.False);
        }

        [Test]
        public void AnUndefinedElement_IsPresentButInvalid_AndAddsNoValue()
        {
            EquipmentImbue invalid = Imbue((ImbueElement)99);

            Assert.That(invalid.IsPresent, Is.True);
            Assert.That(invalid.TryValidate(out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(invalid.ObjectValue, Is.Zero);
        }

        [Test]
        public void Equality_ComparesTheElement()
        {
            Assert.That(Imbue(ImbueElement.Fire), Is.EqualTo(Imbue(ImbueElement.Fire)));
            Assert.That(Imbue(ImbueElement.Fire) == Imbue(ImbueElement.Fire), Is.True);
            Assert.That(Imbue(ImbueElement.Fire).GetHashCode(), Is.EqualTo(Imbue(ImbueElement.Fire).GetHashCode()));
            Assert.That(Imbue(ImbueElement.Fire) != Imbue(ImbueElement.Ice), Is.True);
            Assert.That(Imbue(ImbueElement.Fire).Equals((object)Imbue(ImbueElement.Fire)), Is.True);
            Assert.That(Imbue(ImbueElement.Fire).Equals("FIRE"), Is.False);
            Assert.That(Imbue(ImbueElement.Fire), Is.Not.EqualTo(default(EquipmentImbue)));
        }

        // ---- eligible pieces ---------------------------------------------------------------------------------------------

        [TestCase(GemSocketPieceKind.Weapon)]
        [TestCase(GemSocketPieceKind.Shield)]
        [TestCase(GemSocketPieceKind.Chest)]
        [TestCase(GemSocketPieceKind.Gloves)]
        [TestCase(GemSocketPieceKind.Helmet)]
        [TestCase(GemSocketPieceKind.Boots)]
        [TestCase(GemSocketPieceKind.Necklace)]
        public void EveryWeaponShieldArmorPieceAndNecklaceIsEligible(GemSocketPieceKind kind)
        {
            Assert.That(GemImbuingRules.IsEligiblePiece(kind), Is.True);
        }

        [Test]
        public void ATrainingWeapon_IsNotEligible_ButATrainingFlagOnOtherPiecesIsIgnored()
        {
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Weapon, isTrainingWeapon: true), Is.False);
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Weapon, isTrainingWeapon: false), Is.True);
            Assert.That(GemImbuingRules.IsEligiblePiece(GemSocketPieceKind.Shield, isTrainingWeapon: true), Is.True);
        }

        [TestCase("training_short_sword", false)]
        [TestCase("training_dagger", false)]
        [TestCase("training_wand", false)]
        [TestCase("magic_wand", true)]
        [TestCase("magic_staff", true)]
        [TestCase("spell_book", true)]
        [TestCase("rapier", true)]
        [TestCase("arming_sword", true)]
        [TestCase("zweihander", true)]
        [TestCase("shield", true)]
        [TestCase("placeholder_armor", true)]
        [TestCase("placeholder_helmet", true)]
        [TestCase("placeholder_gloves", true)]
        [TestCase("placeholder_boots", true)]
        [TestCase("vitality_necklace", true)]
        [TestCase("endurance_necklace", true)]
        [TestCase("arcane_necklace", true)]
        [TestCase("protection_necklace", true)]
        [TestCase("mystic_necklace", true)]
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
            GemImbuingRules.Preview preview = GemImbuingRules.Evaluate(GemSocketPieceKind.Weapon, "GEM_FIRE_GEM", 1000, 6, default, isTrainingWeapon: true);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.PieceNotEligible));
            Assert.That(preview.GoldCost, Is.EqualTo(350), "The cost is still reported.");
        }

        [Test]
        public void AnUndefinedPieceKind_IsNotEligible()
        {
            Assert.That(GemImbuingRules.IsEligiblePiece((GemSocketPieceKind)99), Is.False);
        }

        // ---- preview -----------------------------------------------------------------------------------------------------

        private static GemImbuingRules.Preview Evaluate(string gem, GemSocketPieceKind kind = GemSocketPieceKind.Weapon, bool training = false,
            long gold = 1000, int schema = 6, EquipmentImbue current = default) =>
            GemImbuingRules.Evaluate(kind, gem, gold, schema, current, training);

        [TestCase("GEM_FIRE_GEM", ImbueElement.Fire)]
        [TestCase("GEM_ICE_GEM", ImbueElement.Ice)]
        [TestCase("GEM_LIGHTNING_GEM", ImbueElement.Lightning)]
        [TestCase("GEM_TOXIC_GEM", ImbueElement.Toxic)]
        public void AnElementalGemOnAnEligiblePiece_CanImbueWithItsElementAndTheFixedCost(string gem, ImbueElement element)
        {
            GemImbuingRules.Preview preview = Evaluate(gem);

            Assert.That(preview.CanImbue, Is.True);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.None));
            Assert.That(preview.Element, Is.EqualTo(element));
            Assert.That(preview.GoldCost, Is.EqualTo(350), "S1: 350 Gold.");
            Assert.That(preview.ObjectValue, Is.EqualTo(180), "S3: 180 ObjectValue.");
            Assert.That(preview.Result, Is.EqualTo(Imbue(element)));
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

        [TestCase(ImbueElement.Fire, "GEM_ICE_GEM", ImbueElement.Ice)]
        [TestCase(ImbueElement.Toxic, "GEM_LIGHTNING_GEM", ImbueElement.Lightning)]
        [TestCase(ImbueElement.Fire, "GEM_FIRE_GEM", ImbueElement.Fire)]
        public void ReplacingAnImbuing_IsAlwaysAllowed_KeepsOnlyTheNewElement_AndCostsThePlainPrice_S1(ImbueElement old, string gem, ImbueElement replacement)
        {
            GemImbuingRules.Preview preview = Evaluate(gem, current: Imbue(old));

            Assert.That(preview.CanImbue, Is.True);
            Assert.That(preview.ReplacesExisting, Is.True);
            Assert.That(preview.Replaced, Is.EqualTo(Imbue(old)));
            Assert.That(preview.Result, Is.EqualTo(Imbue(replacement)));
            Assert.That(preview.GoldCost, Is.EqualTo(350), "There is no refund and no discount for the replaced imbuing.");
            Assert.That(preview.ObjectValue, Is.EqualTo(180), "Replacing never accumulates the value.");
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
        public void AMagicWeapon_CanBeImbued_S6()
        {
            // The Blacksmith evaluates the piece kind; a magic weapon is a Weapon like any other.
            GemImbuingRules.Preview preview = Evaluate("GEM_FIRE_GEM", GemSocketPieceKind.Weapon);

            Assert.That(preview.CanImbue, Is.True);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.None));
        }

        [TestCase(0)]
        [TestCase(349)]
        public void WithoutEnoughGold_TheImbuingIsRejected_ButTheCostIsStillReported(long gold)
        {
            GemImbuingRules.Preview preview = Evaluate("GEM_FIRE_GEM", gold: gold);

            Assert.That(preview.CanImbue, Is.False);
            Assert.That(preview.Rejection, Is.EqualTo(GemImbuingRules.Reason.InsufficientGold));
            Assert.That(preview.GoldCost, Is.EqualTo(350));
            Assert.That(preview.Result, Is.EqualTo(Imbue(ImbueElement.Fire)));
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
