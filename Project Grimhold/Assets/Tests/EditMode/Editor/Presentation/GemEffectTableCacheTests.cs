#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.EditMode.Presentation
{
    public sealed class GemEffectTableCacheTests
    {
        private GemEffectConfig _config;
        private readonly System.Collections.Generic.List<Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            if (_config != null) Object.DestroyImmediate(_config);
            for (int index = _created.Count - 1; index >= 0; index--) Object.DestroyImmediate(_created[index]);
            _created.Clear();
        }

        [Test]
        public void Resolve_ValidConfig_ReturnsItsTableAndKeepsReturningIt()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            var cache = new GemEffectTableCache();

            GemEffectTable first = cache.Resolve(_config, null);
            GemEffectTable second = cache.Resolve(_config, null);

            Assert.That(first, Is.Not.Null);
            Assert.That(first.GetValue(GemType.Fortitude, GemSize.Gem), Is.EqualTo(25f));
            Assert.That(second, Is.SameAs(first));
        }

        [Test]
        public void Resolve_MissingConfig_ReportsOneClearErrorAndYieldsNoTable()
        {
            var cache = new GemEffectTableCache();

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                "tooltips will not show gem effects: GemEffectConfig is not assigned"));
            Assert.That(cache.Resolve(null, null), Is.Null);
            Assert.That(cache.Resolve(null, null), Is.Null, "the second call stays silent");
        }

        [Test]
        public void ResolveFor_InstanceWithoutInstalledGems_NeedsNoConfiguration()
        {
            var cache = new GemEffectTableCache();
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, 3, out GemSocketSet emptySockets, out string error), Is.True, error);

            Assert.That(cache.ResolveFor(null, null, null), Is.Null);
            Assert.That(cache.ResolveFor(new EquipmentInstance(null), null, null), Is.Null);
            Assert.That(cache.ResolveFor(new EquipmentInstance(null, null, 0, emptySockets), null, null), Is.Null);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ResolveFor_InstanceWithAnInstalledGem_ResolvesTheConfiguredTable()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            var cache = new GemEffectTableCache();
            EquipmentInstance withGem = PieceWithGem();

            GemEffectTable table = cache.ResolveFor(withGem, _config, null);

            Assert.That(table, Is.Not.Null);
            Assert.That(table.GetValue(GemType.Mana, GemSize.Perfect), Is.EqualTo(60f));
        }

        [Test]
        public void ResolveFor_InstanceWithAnInstalledGemAndNoConfig_ReportsTheMissingConfig()
        {
            var cache = new GemEffectTableCache();

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                "tooltips will not show gem effects: GemEffectConfig is not assigned"));
            Assert.That(cache.ResolveFor(PieceWithGem(), null, null), Is.Null);
        }

        // Gem audit P1 (S4 wiring): a loose gem has no equipment instance, so its definition decides whether the table is needed.
        [TestCase(GemType.Fortitude, GemSize.Fragment)]
        [TestCase(GemType.Mana, GemSize.Perfect)]
        [TestCase(GemType.Healing, GemSize.Gem)]
        public void ResolveFor_LooseSocketableGem_ResolvesTheConfiguredTable(GemType type, GemSize size)
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            LootDefinition gem = CreateGemLoot(type, size);
            var cache = new GemEffectTableCache();

            GemEffectTable table = cache.ResolveFor(gem, null, _config, null);

            Assert.That(table, Is.Not.Null);
            Assert.That(table.GetValue(GemType.Mana, GemSize.Perfect), Is.EqualTo(60f));
        }

        [Test]
        public void ResolveFor_LooseSocketableGemAndNoConfig_ReportsTheMissingConfig_NeverTheBaseline()
        {
            LootDefinition gem = CreateGemLoot(GemType.Fortitude, GemSize.Gem);
            var cache = new GemEffectTableCache();

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                "tooltips will not show gem effects: GemEffectConfig is not assigned"));
            Assert.That(cache.ResolveFor(gem, null, null, null), Is.Null);
        }

        [Test]
        public void ResolveFor_ElementalGemOrPlainItem_NeedsNoConfiguration()
        {
            LootDefinition elemental = CreateGemLoot(GemType.Fire, GemSize.Gem);
            LootDefinition plain = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(plain);
            var cache = new GemEffectTableCache();

            Assert.That(cache.ResolveFor(elemental, null, null, null), Is.Null);
            Assert.That(cache.ResolveFor(plain, null, null, null), Is.Null);
            Assert.That(cache.ResolveFor((LootDefinition)null, null, null, null), Is.Null);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ResolveFor_PieceWithAnInstalledGem_StillResolvesThroughTheDefinitionOverload()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            LootDefinition plain = ScriptableObject.CreateInstance<LootDefinition>();
            _created.Add(plain);
            var cache = new GemEffectTableCache();

            Assert.That(cache.ResolveFor(plain, PieceWithGem(), _config, null), Is.Not.Null);
        }

        private LootDefinition CreateGemLoot(GemType type, GemSize size)
        {
            LootDefinition loot = Tests.EditMode.Equipment.GemTestFactory.CreateLoot(type, size, out GemDefinition gem);
            _created.Add(gem);
            _created.Add(loot);
            return loot;
        }

        private static EquipmentInstance PieceWithGem()
        {
            Assert.That(GemCatalogRules.TryGetEntry(GemType.Mana, GemSize.Perfect, out GemCatalogEntry entry), Is.True);
            Assert.That(WeaponGemSocket.TryCreateOccupied(new LootId(entry.Id), out WeaponGemSocket socket, out string socketError), Is.True, socketError);
            Assert.That(GemSocketSet.TryCreate(GemSocketPieceKind.Chest, new[] { socket, default }, out GemSocketSet sockets, out string error), Is.True, error);
            return new EquipmentInstance(null, null, 0, sockets);
        }

        [Test]
        public void Resolve_InvalidConfig_ReportsItsErrorAndYieldsNoTable()
        {
            _config = ScriptableObject.CreateInstance<GemEffectConfig>();
            typeof(GemEffectConfig).GetField("_values", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(_config, new GemEffectValue[0]);
            var cache = new GemEffectTableCache();

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("tooltips will not show gem effects: GemEffectConfig .* is invalid"));
            Assert.That(cache.Resolve(_config, null), Is.Null);
        }
    }
}
#endif
