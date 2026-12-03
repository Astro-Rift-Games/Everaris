#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.EditMode.Presentation
{
    public sealed class GemEffectTableCacheTests
    {
        private GemEffectConfig _config;

        [TearDown]
        public void TearDown()
        {
            if (_config != null) Object.DestroyImmediate(_config);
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
