#if UNITY_INCLUDE_TESTS
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Equipment
{
    /// <summary>
    /// TASK-346 S6 (Doc 25 sections 2 and 5): special gems exist only as size Gem and never as a Perfect; a Perfect
    /// conventional gem may carry a special secondary effect, but a special gem is never the primary of a Perfect.
    /// Fusion (TASK-347) does not exist yet, so the rule is pinned where it lives today: catalog, definition and instance.
    /// </summary>
    public sealed class GemSpecialSizeRulesTests
    {
        private const string InstanceId = "2123456789abcdef01234567";

        private static readonly GemType[] Special = { GemType.Stability, GemType.Healing, GemType.Recovery };
        private static readonly GemSize[] NonGemSizes = { GemSize.Fragment, GemSize.Shard, GemSize.Perfect };

        private GemDefinition _definition;

        [TearDown]
        public void TearDown()
        {
            if (_definition != null) Object.DestroyImmediate(_definition);
            _definition = null;
        }

        // --- Catalog validity -----------------------------------------------------------------------------------

        [TestCase(GemType.Stability, GemSize.Fragment)]
        [TestCase(GemType.Stability, GemSize.Shard)]
        [TestCase(GemType.Stability, GemSize.Perfect)]
        [TestCase(GemType.Healing, GemSize.Fragment)]
        [TestCase(GemType.Healing, GemSize.Shard)]
        [TestCase(GemType.Healing, GemSize.Perfect)]
        [TestCase(GemType.Recovery, GemSize.Fragment)]
        [TestCase(GemType.Recovery, GemSize.Shard)]
        [TestCase(GemType.Recovery, GemSize.Perfect)]
        public void Catalog_SpecialGem_IsInvalidAsFragmentShardOrPerfect(GemType type, GemSize size)
        {
            Assert.That(GemCatalogRules.IsValidCombination(type, size), Is.False);
            Assert.That(GemCatalogRules.TryGetEntry(type, size, out _), Is.False);
        }

        [TestCase(GemType.Stability)]
        [TestCase(GemType.Healing)]
        [TestCase(GemType.Recovery)]
        public void Catalog_SpecialGem_IsValidAsGem_AndHasNoOtherSizeEntry(GemType type)
        {
            Assert.That(GemCatalogRules.IsValidCombination(type, GemSize.Gem), Is.True);
            Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Gem, out GemCatalogEntry entry), Is.True);
            Assert.That(GemCatalogRules.Entries.Count(candidate => candidate.Type == type), Is.EqualTo(1));
            Assert.That(entry.Size, Is.EqualTo(GemSize.Gem));
        }

        [TestCase("GEM_STABILITY_FRAGMENT")]
        [TestCase("GEM_STABILITY_SHARD")]
        [TestCase("GEM_STABILITY_PERFECT")]
        [TestCase("GEM_HEALING_FRAGMENT")]
        [TestCase("GEM_HEALING_SHARD")]
        [TestCase("GEM_HEALING_PERFECT")]
        [TestCase("GEM_RECOVERY_FRAGMENT")]
        [TestCase("GEM_RECOVERY_SHARD")]
        [TestCase("GEM_RECOVERY_PERFECT")]
        public void Catalog_HasNoIdForASpecialGemOfAnotherSize(string id)
        {
            Assert.That(GemCatalogRules.TryGetEntry(id, out _), Is.False);
        }

        // --- GemDefinition ----------------------------------------------------------------------------------------

        [TestCase(GemType.Stability, GemSize.Fragment)]
        [TestCase(GemType.Stability, GemSize.Shard)]
        [TestCase(GemType.Stability, GemSize.Perfect)]
        [TestCase(GemType.Healing, GemSize.Fragment)]
        [TestCase(GemType.Healing, GemSize.Shard)]
        [TestCase(GemType.Healing, GemSize.Perfect)]
        [TestCase(GemType.Recovery, GemSize.Fragment)]
        [TestCase(GemType.Recovery, GemSize.Shard)]
        [TestCase(GemType.Recovery, GemSize.Perfect)]
        public void Definition_SpecialGem_IsInvalidAsFragmentShardOrPerfect(GemType type, GemSize size)
        {
            _definition = GemTestFactory.CreateDefinition(type, size);

            Assert.That(_definition.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain(type.ToString()));
            Assert.That(error, Does.Contain(size.ToString()));
        }

        [TestCase(GemType.Stability)]
        [TestCase(GemType.Healing)]
        [TestCase(GemType.Recovery)]
        public void Definition_SpecialGem_IsValidAsGem(GemType type)
        {
            _definition = GemTestFactory.CreateDefinition(type, GemSize.Gem);

            Assert.That(_definition.TryValidate(out string error), Is.True, error);
            Assert.That(_definition.Family, Is.EqualTo(GemFamily.Special));
            Assert.That(_definition.IsSocketable, Is.True);
        }

        // --- GemInstance ------------------------------------------------------------------------------------------

        [TestCase(GemType.Stability)]
        [TestCase(GemType.Healing)]
        [TestCase(GemType.Recovery)]
        public void Instance_PerfectConventionalGem_MayCarryASpecialSecondary(GemType secondary)
        {
            _definition = GemTestFactory.CreateDefinition(GemType.Swiftness, GemSize.Perfect);

            Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Town, secondary, out GemInstance instance, out string createError),
                Is.True, createError);
            Assert.That(instance.HasSecondaryEffect, Is.True);
            Assert.That(instance.SecondaryEffect, Is.EqualTo(secondary));
            Assert.That(_definition.TryValidate(out string definitionError), Is.True, definitionError);
            Assert.That(instance.TryValidateFor(_definition, out string error), Is.True, error);
            Assert.That(error, Is.Null);
        }

        [TestCase(GemType.Stability, GemSize.Fragment)]
        [TestCase(GemType.Stability, GemSize.Shard)]
        [TestCase(GemType.Stability, GemSize.Gem)]
        [TestCase(GemType.Healing, GemSize.Fragment)]
        [TestCase(GemType.Healing, GemSize.Shard)]
        [TestCase(GemType.Healing, GemSize.Gem)]
        [TestCase(GemType.Recovery, GemSize.Fragment)]
        [TestCase(GemType.Recovery, GemSize.Shard)]
        [TestCase(GemType.Recovery, GemSize.Gem)]
        public void Instance_NonPerfectConventionalGem_RejectsASpecialSecondary(GemType secondary, GemSize size)
        {
            _definition = GemTestFactory.CreateDefinition(GemType.Fortitude, size);

            Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Dungeon, secondary, out GemInstance instance, out string createError),
                Is.True, createError);
            Assert.That(instance.TryValidateFor(_definition, out string error), Is.False);
            Assert.That(error, Is.EqualTo("Only Perfect gems can carry a secondary effect."));
        }

        [TestCase(GemType.Stability)]
        [TestCase(GemType.Healing)]
        [TestCase(GemType.Recovery)]
        public void Instance_SpecialGemAsGem_RejectsAnySecondary(GemType primary)
        {
            _definition = GemTestFactory.CreateDefinition(primary, GemSize.Gem);
            Assert.That(_definition.TryValidate(out string definitionError), Is.True, definitionError);

            foreach (GemType secondary in new[] { GemType.Mana }.Concat(Special.Where(type => type != primary)))
            {
                Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Town, secondary, out GemInstance instance, out string createError),
                    Is.True, createError);
                Assert.That(instance.TryValidateFor(_definition, out string error), Is.False, secondary.ToString());
                Assert.That(error, Is.EqualTo("Only Perfect gems can carry a secondary effect."), secondary.ToString());
            }
        }

        [Test]
        public void Instance_PerfectGemSecondary_MustDifferFromThePrimaryType()
        {
            _definition = GemTestFactory.CreateDefinition(GemType.Swiftness, GemSize.Perfect);
            Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Town, GemType.Swiftness, out GemInstance instance, out _), Is.True);

            Assert.That(instance.TryValidateFor(_definition, out string error), Is.False);
            Assert.That(error, Is.EqualTo("A secondary effect must differ from the primary gem type."));
        }

        [Test]
        public void Instance_ElementalGemIsNeverASecondary_ButSpecialIs()
        {
            Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Town, GemType.Fire, out GemInstance elemental, out string error), Is.False);
            Assert.That(error, Is.EqualTo("A gem secondary effect must be a conventional or special type."));
            Assert.That(elemental.IsPresent, Is.False);

            foreach (GemType type in Special)
                Assert.That(GemInstance.TryCreate(InstanceId, GemOrigin.Town, type, out _, out string specialError), Is.True, specialError);
        }

        // --- A special gem is never the primary of a Perfect ---------------------------------------------------------

        [Test]
        public void NoSpecialGem_ExistsAsPerfect_InCatalogDefinitionOrAnyEntry()
        {
            foreach (GemType type in Special)
            {
                Assert.That(GemCatalogRules.TryGetEntry(type, GemSize.Perfect, out _), Is.False, type.ToString());
                _definition = GemTestFactory.CreateDefinition(type, GemSize.Perfect);
                Assert.That(_definition.TryValidate(out _), Is.False, type.ToString());
                Object.DestroyImmediate(_definition);
                _definition = null;
            }

            Assert.That(GemCatalogRules.Entries.Any(entry => entry.Size == GemSize.Perfect && Special.Contains(entry.Type)), Is.False);
            Assert.That(GemCatalogRules.Entries.Where(entry => entry.Size == GemSize.Perfect).Select(entry => GemCatalogRules.GetFamily(entry.Type)),
                Is.All.Not.EqualTo(GemFamily.Special));
        }

        [TestCase(GemType.Stability)]
        [TestCase(GemType.Healing)]
        [TestCase(GemType.Recovery)]
        public void SpecialGemNeverFusesIntoAPerfect_NoPerfectEntryExistsForItsType(GemType type)
        {
            Assert.That(GemCatalogRules.Entries.Where(entry => entry.Type == type).Select(entry => entry.Size), Is.EqualTo(new[] { GemSize.Gem }));
            foreach (GemSize size in NonGemSizes)
                Assert.That(GemCatalogRules.IsValidCombination(type, size), Is.False, $"{type} {size}");
        }
    }
}
#endif
