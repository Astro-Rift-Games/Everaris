#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Where the Ready weapon checklist comes from: the local profile's prepared equipment through the application stash
    /// context, judged only when the context and the loot catalog exist (Unknown otherwise, without reading the loadout).
    /// </summary>
    public sealed class TownRaidPreparationWeaponReadinessSourceTests
    {
        private static readonly ProfileId Profile = new("57575757575757575757575757575757");
        private static readonly ProfileId Other = new("58585858585858585858585858585858");
        private GameObject _root;
        private LocalProfileStore _store;
        private InMemoryPlayerLoadoutService _loadout;
        private LootDefinitionCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
                "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            Assert.That(_catalog, Is.Not.Null);
            _root = new GameObject(nameof(TownRaidPreparationWeaponReadinessSourceTests));
            _loadout = _root.AddComponent<InMemoryPlayerLoadoutService>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
        }

        private ApplicationStashContext Context(bool withCatalog)
        {
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, _catalog), Is.True);
            _store = new LocalProfileStore(repository, Profile, withCatalog ? _catalog : null);
            _loadout.Initialize(_store);
            var context = _root.AddComponent<ApplicationStashContext>();
            context.Initialize(_store, null, _loadout, null, null);
            return context;
        }

        private void EquipWeapon()
        {
            var id = new LootId("training_short_sword");
            Assert.That(_store.TryImportItems(new[] { new StashItem(id, 1) }), Is.EqualTo(StashOperationResult.Success));
            Assert.That(_store.TryAssignPreparedEquipment(EquipmentSlot.WeaponSetAMainHand, id),
                Is.EqualTo(StashOperationResult.Success));
        }

        [Test]
        public void WithoutAContext_ReadinessIsUnknown()
        {
            Assert.That(TownRaidPreparationWeaponReadinessSource.CanJudge(null, Profile), Is.False);
            Assert.That(TownRaidPreparationWeaponReadinessSource.Resolve(null, Profile),
                Is.EqualTo(TownRaidPreparationPresentation.WeaponReadiness.Unknown));
        }

        [Test]
        public void WithoutTheLootCatalog_ReadinessIsUnknownAndNothingIsJudged()
        {
            ApplicationStashContext context = Context(withCatalog: false);

            Assert.That(TownRaidPreparationWeaponReadinessSource.CanJudge(context, Profile), Is.False);
            Assert.That(TownRaidPreparationWeaponReadinessSource.Resolve(context, Profile),
                Is.EqualTo(TownRaidPreparationPresentation.WeaponReadiness.Unknown));
        }

        [Test]
        public void ForAnotherProfile_ReadinessIsUnknown()
        {
            ApplicationStashContext context = Context(withCatalog: true);

            Assert.That(TownRaidPreparationWeaponReadinessSource.CanJudge(context, Other), Is.False);
            Assert.That(TownRaidPreparationWeaponReadinessSource.Resolve(context, Other),
                Is.EqualTo(TownRaidPreparationPresentation.WeaponReadiness.Unknown));
        }

        [Test]
        public void WithTheCatalog_NoPreparedWeaponIsMissingAndAnEquippedOneIsReady()
        {
            ApplicationStashContext context = Context(withCatalog: true);

            Assert.That(TownRaidPreparationWeaponReadinessSource.CanJudge(context, Profile), Is.True);
            Assert.That(TownRaidPreparationWeaponReadinessSource.Resolve(context, Profile),
                Is.EqualTo(TownRaidPreparationPresentation.WeaponReadiness.Missing));

            EquipWeapon();

            Assert.That(TownRaidPreparationWeaponReadinessSource.Resolve(context, Profile),
                Is.EqualTo(TownRaidPreparationPresentation.WeaponReadiness.Ready));
        }
    }
}
#endif
