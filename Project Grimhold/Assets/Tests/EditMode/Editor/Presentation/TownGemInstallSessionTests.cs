#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    public sealed class TownGemInstallSessionTests
    {
        private LocalProfileStore _store;
        private InMemoryLocalProfileRepository _repository;
        private LootDefinitionCatalog _catalog;
        private TownGemInstallSession _session;
        private GameObject _services;
        private readonly LootId _sword = new("rapier");
        private LootId _gem;
        private EquipmentInstance _instance;
        private int _commits;
        private FakeRemote _remote;
        private StashTransferCoordinator _coordinator;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            _gem = Enumerable.Range(0, _catalog.DefinitionCount).Select(i => _catalog.TryGetByIndex(i, out var d) ? d : null)
                .First(d => d != null && d.GemDefinition != null).LootId;
            var profile = new ProfileId("49494949494949494949494949494949");
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(profile, _catalog), Is.True);
            _catalog.TryGet(_sword.Value, out var weapon);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, weapon.WeaponDefinition.NaturalScalingAttribute,
                1, default, default, out var modifiers, out _), Is.True);
            _instance = new EquipmentInstance("123456789012345678901234", modifiers);
            var next = _repository.Snapshot.Clone();
            next.InventorySchemaVersion = 3;
            next.RemoteRevision = 7;
            next.Stash.Add(new StashItem(_gem, 2, 19));
            next.Loadout.Add(new StashItem(_sword, 1, 4, _instance));
            Assert.That(_repository.TrySave(next, out _), Is.True);
            _store = new LocalProfileStore(_repository, profile, _catalog);
            _services = new GameObject("Gem session test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
            _remote = new FakeRemote();
            _coordinator = new StashTransferCoordinator(profile, stash, loadout, _remote, null);
            _session = new TownGemInstallSession(_store, _coordinator, _catalog);
            _store.ProfileCommitted += _ => _commits++;
            _commits = 0;
        }
        [TearDown] public void TearDown() { _session?.Dispose(); UnityEngine.Object.DestroyImmediate(_services); }

        [Test]
        public void ContextSelection_HighlightsOnlyStoredWeapons_ChoosesExactAddressesAndCancelsWithoutMutation()
        {
            Assert.That(_session.Begin(InventoryList.Stash, 19), Is.True);
            Assert.That(_session.IsSelecting, Is.True);
            Assert.That(_session.Message, Is.EqualTo("Selecciona una pieza de equipo para engarzar la gema. Pulsa Esc para cancelar."));
            Assert.That(_session.CanTarget(InventoryList.Loadout, 4), Is.True);
            Assert.That(_session.CanTarget(InventoryList.Stash, 19), Is.False);
            Assert.That(_session.CanTarget((InventoryList)2, 4), Is.False, "Equipment is never addressable.");
            Assert.That(_session.Choose(InventoryList.Loadout, 4), Is.True);
            Assert.That(_session.IsConfirming, Is.True);
            var request = _session.Request;
            Assert.That(request.weaponList, Is.EqualTo(InventoryList.Loadout));
            Assert.That(request.weaponSlot, Is.EqualTo(4));
            Assert.That(request.instanceId, Is.EqualTo(_instance.InstanceId));
            Assert.That(request.gemList, Is.EqualTo(InventoryList.Stash));
            Assert.That(request.gemSlot, Is.EqualTo(19));
            Assert.That(request.gemLootId, Is.EqualTo(_gem.Value));
            Assert.That(request.expectedRevision, Is.EqualTo(7));
            Assert.That(request.transactionId, Is.Not.Null.And.Not.Empty);
            _catalog.TryGet(_gem.Value, out var gem); _catalog.TryGet(_sword.Value, out var weapon);
            Assert.That(_session.Confirmation, Is.EqualTo($"¿Engarzar {gem.DisplayName} en {weapon.DisplayName}? Es permanente."));
            _session.Cancel();
            Assert.That(_session.IsConfirming || _session.IsSelecting || _session.LocksMutations, Is.False);
            AssertUnchanged();
        }

        [TestCase("RES_ATTUNEMENT_GEM")] [TestCase("RES_RUNE_FRAGMENT")]
        public void NonGemStack_CannotBeginSelectionAndLeavesEverythingUnchanged(string id)
        {
            AddStashItem(id, 20);

            Assert.That(_session.Begin(InventoryList.Stash, 20), Is.False);

            Assert.That(_session.IsSelecting || _session.IsConfirming || _session.LocksMutations, Is.False);
            Assert.That(_session.Message, Is.EqualTo("La gema ya no está disponible"));
            Assert.That(_store.GetLoadout(), Is.EqualTo(new[] { new StashItem(_sword, 1, 4, _instance) }));
            Assert.That(_store.RemoteRevision, Is.EqualTo(7)); Assert.That(_commits, Is.Zero);
        }

        [TestCase("GEM_FIRE_GEM")] [TestCase("GEM_ICE_GEM")] [TestCase("GEM_LIGHTNING_GEM")] [TestCase("GEM_TOXIC_GEM")]
        public void ElementalStack_CannotBeginSelection_AndSaysTheBlacksmithImbuesWithIt(string id)
        {
            AddStashItem(id, 20);

            Assert.That(_session.Begin(InventoryList.Stash, 20), Is.False);

            Assert.That(_session.IsSelecting || _session.IsConfirming || _session.LocksMutations, Is.False);
            Assert.That(_session.Message, Is.EqualTo("Las gemas elementales no se engarzan: el Herrero las usa para imbuir equipamiento."));
            Assert.That(_store.GetLoadout(), Is.EqualTo(new[] { new StashItem(_sword, 1, 4, _instance) }));
            Assert.That(_store.RemoteRevision, Is.EqualTo(7)); Assert.That(_commits, Is.Zero);
        }

        [TestCase("GEM_ICE_GEM")] [TestCase("GEM_FIRE_GEM")]
        public void DroppingAnElementalGemOnAWeapon_IsConsumedAndSaysTheBlacksmithImbuesWithIt(string id)
        {
            AddStashItem(id, 20);
            int changes = 0;
            _session.Changed += () => changes++;

            Assert.That(_session.Drop(InventoryList.Stash, 20, InventoryList.Loadout, 4), Is.True, "the gesture is not left silent");

            Assert.That(_session.Message, Is.EqualTo("Las gemas elementales no se engarzan: el Herrero las usa para imbuir equipamiento."));
            Assert.That(changes, Is.EqualTo(1), "the screen is told, so it shows the message");
            Assert.That(_session.IsSelecting || _session.IsConfirming || _session.LocksMutations, Is.False);
            Assert.That(_store.GetLoadout(), Is.EqualTo(new[] { new StashItem(_sword, 1, 4, _instance) }));
            Assert.That(_store.RemoteRevision, Is.EqualTo(7)); Assert.That(_commits, Is.Zero);
        }

        [TestCase("RES_ATTUNEMENT_GEM")] [TestCase("RES_RUNE_FRAGMENT")]
        public void DroppingNonSocketableStackOnAWeapon_FallsThroughWithoutInstallIntent(string id)
        {
            AddStashItem(id, 20);

            Assert.That(_session.Drop(InventoryList.Stash, 20, InventoryList.Loadout, 4), Is.False);

            Assert.That(_session.IsSelecting || _session.IsConfirming, Is.False);
            Assert.That(_session.Message, Is.Null);
            Assert.That(_commits, Is.Zero);
        }

        [TestCase("GEM_SWIFTNESS_FRAGMENT", true)] [TestCase("GEM_STABILITY_GEM", true)]
        [TestCase("GEM_FIRE_GEM", false)] [TestCase("GEM_TOXIC_GEM", false)]
        [TestCase("RES_ATTUNEMENT_GEM", false)] [TestCase("RES_RUNE_FRAGMENT", false)]
        public void ContextAction_IsOfferedAndExecutedOnlyForSocketableGems(string id, bool socketable)
        {
            AddStashItem(id, 20);
            _catalog.TryGet(id, out var definition);
            var provider = new TownLootGemInstallContextActionProvider();
            provider.Bind(_session, InventoryList.Stash, 20);
            var context = new LootContextActionContext(new LootEntry(definition.LootId, 1), definition);
            var actions = new List<LootContextActionDescriptor>();

            provider.CollectActions(context, actions);

            Assert.That(actions.Count, Is.EqualTo(socketable ? 1 : 0));
            if (!socketable)
            {
                Assert.That(provider.TryExecute(new LootContextActionId("town.gem.install"), context), Is.False);
                Assert.That(_session.IsSelecting, Is.False);
                return;
            }

            Assert.That(actions[0].Label, Is.EqualTo("Engarzar"));
            Assert.That(actions[0].IsEnabled, Is.True);
            Assert.That(provider.TryExecute(actions[0].Id, context), Is.True);
            Assert.That(_session.IsSelecting, Is.True);
        }

        [TestCase(false)] [TestCase(true)]
        public void Drop_NoSocketsOrFull_HandlesWithoutConfirmationAndShowsExactNotice(bool full)
        {
            var next = _repository.Snapshot.Clone();
            _catalog.TryGet(_gem.Value, out var gem);
            var modifiers = full ? _instance.Modifiers.Value : default;
            if (full) Assert.That(modifiers.TryInstallGem(gem, out modifiers, out _), Is.True);
            next.Loadout[0] = new StashItem(_sword, 1, 4, new EquipmentInstance(_instance.InstanceId, modifiers));
            Assert.That(_repository.TrySave(next, out _), Is.True);
            Assert.That(_session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);
            Assert.That(_session.IsConfirming || _session.IsSelecting, Is.False);
            Assert.That(_session.Message, Is.EqualTo(full
                ? "Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra."
                : "Esta pieza no tiene ranuras desbloqueadas. El Herrero desbloquea las dos primeras; el Altar de la Dungeon, las demás."));
            Assert.That(_store.GetStash().Single().Amount, Is.EqualTo(2));
            Assert.That(_store.GetLoadout(), Is.EqualTo(next.Loadout));
            Assert.That(_store.RemoteRevision, Is.EqualTo(7)); Assert.That(_commits, Is.Zero);
        }

        [Test]
        public void Drop_NonWeaponFallsThrough_ValidWeaponConfirms_StaleSnapshotCancels()
        {
            Assert.That(_session.Drop(InventoryList.Stash, 19, InventoryList.Stash, 0), Is.False);
            Assert.That(_session.Drop(InventoryList.Loadout, 4, InventoryList.Stash, 19), Is.False);
            Assert.That(_session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);
            Assert.That(_session.IsConfirming, Is.True);
            Assert.That(_commits, Is.Zero);
            _store.SetRemoteRevision(8);
            Assert.That(_session.IsConfirming || _session.IsSelecting, Is.False);
            Assert.That(_session.Message, Is.EqualTo(TownGemInstallSession.FailureMessage("REVISION_CONFLICT")));
        }

        [Test]
        public void HydrationGuard_DisallowsSelectionAndLeavesEverythingUnchanged()
        {
            var next = _repository.Snapshot.Clone(); next.RequiresEquipmentHydration = true;
            Assert.That(_repository.TrySave(next, out _), Is.True);
            Assert.That(_session.Begin(InventoryList.Stash, 19), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Tu inventario aún se está cargando. Espera un momento y vuelve a intentarlo."),
                "a load still in progress is not an old inventory version");
            AssertUnchanged();
        }

        [TestCase("INSTANCE_MISMATCH", "El arma ya no está disponible")]
        [TestCase("GEM_NOT_AVAILABLE", "La gema ya no está disponible")]
        [TestCase("GEM_NO_SOCKETS", "Esta pieza no tiene ranuras desbloqueadas. Se desbloquean en el Herrero o en el Altar de la Dungeon.")]
        [TestCase("GEM_NO_EMPTY_SOCKET", "Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra.")]
        [TestCase("GEM_NOT_SOCKETABLE", "Esta gema no se puede engarzar.")]
        [TestCase("REVISION_CONFLICT", "El inventario cambió. Prepara la operación de nuevo.")]
        [TestCase("RESERVATION_PENDING", "Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid.")]
        [TestCase("INVENTORY_MIGRATION_REQUIRED", "Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo.")]
        [TestCase("SOMETHING_ELSE", "No se pudo engarzar la gema. Vuelve a intentarlo; si se repite, cierra y abre el inventario.")]
        public void RejectionFeedback_IsSpanish(string code, string message) =>
            Assert.That(TownGemInstallSession.FailureMessage(code), Is.EqualTo(message));

        [Test]
        public async Task Confirm_PendingLocksInputs_AppliesAuthoritativeSnapshotOnce_UpdatesTooltip()
        {
            var aggregate = _repository.Snapshot.Clone();
            aggregate.Currency = 143;
            aggregate.CurrentExperience = 17;
            aggregate.ShopIdempotencyWatermark = 123;
            aggregate.AppliedExtractionReceipts.Add(new ExtractionReceipt("gem-test-raid", _store.ProfileId, 2));
            Assert.That(_repository.TrySave(aggregate, out _), Is.True);
            Assert.That(_session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);
            var captured = _session.Request;
            _catalog.TryGet(_gem.Value, out var gem);
            Assert.That(_instance.Modifiers.Value.TryInstallGem(gem, out var installed, out _), Is.True);
            _remote.Result = new MoveItemResult {
                revision = 8,
                stash = new[] { new InventoryItemData { slot = 19, lootId = _gem.Value, amount = 1 } },
                loadout = new[] { new InventoryItemData { slot = 4, lootId = _sword.Value, amount = 1,
                    instance = EquipmentInstanceData.FromInstance(new EquipmentInstance(_instance.InstanceId, installed)) } }
            };
            var pending = _session.ConfirmAsync();
            Assert.That(_session.IsPending && _session.LocksMutations, Is.True);
            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_remote.Request, Is.EqualTo(captured));
            _session.Cancel();
            Assert.That(_session.IsPending, Is.True);
            Assert.That(_session.Begin(InventoryList.Stash, 19), Is.False);
            await _session.ConfirmAsync();
            Assert.That(_remote.Calls, Is.EqualTo(1));
            AssertUnchanged();
            _remote.Gate.SetResult(true);
            await pending;
            Assert.That(_session.IsPending || _session.LocksMutations, Is.False);
            Assert.That(_store.GetStash().Single().Amount, Is.EqualTo(1));
            Assert.That(_store.GetLoadout().Single().Instance.Modifiers, Is.EqualTo(installed));
            Assert.That(_store.RemoteRevision, Is.EqualTo(8)); Assert.That(_commits, Is.EqualTo(1));
            Assert.That(_repository.Snapshot.Currency, Is.EqualTo(143));
            Assert.That(_repository.Snapshot.CurrentExperience, Is.EqualTo(17));
            Assert.That(_repository.Snapshot.ShopIdempotencyWatermark, Is.EqualTo(123));
            Assert.That(_repository.Snapshot.AppliedExtractionReceipts, Is.EqualTo(aggregate.AppliedExtractionReceipts));
            Assert.That(_repository.Snapshot.PreparedEquipment, Is.EqualTo(aggregate.PreparedEquipment));
            Assert.That(_repository.Snapshot.PreparedAbilities, Is.EqualTo(aggregate.PreparedAbilities));
            Assert.That(_repository.Snapshot.QuickSlots, Is.EqualTo(aggregate.QuickSlots));
            _catalog.TryGet(_sword.Value, out var definition);
            var tooltip = EquipmentTooltipPresentationBuilder.Build(definition, _store.GetLoadout().Single().Instance,
                ProgressionBalanceDefaults.InitialCharacterAttributeState, _catalog);
            Assert.That(tooltip, Is.Not.EqualTo(EquipmentTooltipPresentationBuilder.Build(definition, _instance,
                ProgressionBalanceDefaults.InitialCharacterAttributeState, _catalog)));
        }

        [TestCase("INSTANCE_MISMATCH")] [TestCase("GEM_NOT_AVAILABLE")]
        [TestCase("GEM_NO_SOCKETS")] [TestCase("GEM_NO_EMPTY_SOCKET")] [TestCase("GEM_NOT_SOCKETABLE")]
        [TestCase("REVISION_CONFLICT")] [TestCase("RESERVATION_PENDING")]
        [TestCase("INVENTORY_MIGRATION_REQUIRED")]
        public async Task Confirm_RejectionHasNoLocalEffectAndReleasesPending(string code)
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _remote.Error = new BackendError { error = code };
            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;
            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_session.LocksMutations, Is.False);
            Assert.That(_session.Message, Is.EqualTo(TownGemInstallSession.FailureMessage(code, true,
                new GemInstallFailureContext(GemSocketPieceKind.Weapon, false, 1, null))), "the rapier has one unlocked socket");
            AssertUnchanged();
        }

        [Test]
        public async Task PendingInstall_LocksSiblingAndReopenedScreen_RejectsDuplicateIntent()
        {
            using var sibling = new TownGemInstallSession(_store, _coordinator, _catalog);
            int notifications = 0;
            sibling.Changed += () => notifications++;
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _remote.Error = new BackendError { error = "REVISION_CONFLICT" };
            var pending = _session.ConfirmAsync();
            using var reopened = new TownGemInstallSession(_store, _coordinator, _catalog);
            Assert.That(sibling.IsPending && sibling.LocksMutations && reopened.LocksMutations, Is.True);
            Assert.That(sibling.Begin(InventoryList.Stash, 19), Is.False);
            Assert.That(notifications, Is.EqualTo(1));
            _remote.Gate.SetResult(false);
            await pending;
            Assert.That(sibling.LocksMutations || reopened.LocksMutations, Is.False);
            Assert.That(notifications, Is.EqualTo(2));
            Assert.That(_remote.Calls, Is.EqualTo(1));
            AssertUnchanged();
        }

        // ---- modal view model: preview, pending, result ------------------------------------------------------------------

        [Test]
        public void ViewModel_AfterChoosing_PreviewsTheGemThePieceAndTheSocketChange()
        {
            Assert.That(_session.ViewModel.IsVisible, Is.False);
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _catalog.TryGet(_gem.Value, out var gem); _catalog.TryGet(_sword.Value, out var weapon);
            GemSocketCompatibilityRules.TryGetEffectCategory(gem.GemDefinition.Type, out var category);

            var model = _session.ViewModel;

            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Preview));
            Assert.That(model.Preview.GemName, Is.EqualTo(gem.DisplayName));
            Assert.That(model.Preview.PieceName, Is.EqualTo(weapon.DisplayName));
            Assert.That(model.Preview.CategoryLabel, Is.EqualTo(GemInstallPreview.Create("x", category, "y", 0, 0, 0).CategoryLabel));
            Assert.That(model.Preview.CategoryLabel, Is.Not.Empty);
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/1 → 1/1"));
            Assert.That(model.ShowConfirm && model.ConfirmInteractable, Is.True);
        }

        [Test]
        public void ViewModel_WhenCancelledBeforeConfirming_HidesAndChangesNothing()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);

            _session.Cancel();

            Assert.That(_session.ViewModel.IsVisible, Is.False);
            Assert.That(_session.HasResult, Is.False);
            AssertUnchanged();
        }

        [Test]
        public async Task ViewModel_WhilePending_KeepsTheModalWithDisabledButtonsAndTheProgressLabel()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _remote.Error = new BackendError { error = "REVISION_CONFLICT" };

            var pending = _session.ConfirmAsync();

            var model = _session.ViewModel;
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Pending));
            Assert.That(model.ConfirmText, Is.EqualTo("Engarzando gema…"));
            Assert.That(model.ConfirmInteractable || model.CancelInteractable, Is.False);
            Assert.That(model.Preview.GemName, Is.Not.Empty);
            _remote.Gate.SetResult(false);
            await pending;
        }

        [Test]
        public async Task ViewModel_AfterSuccess_StaysOpenWithTheSuccessPlateUntilDismissed()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _catalog.TryGet(_gem.Value, out var gem);
            Assert.That(_instance.Modifiers.Value.TryInstallGem(gem, out var installed, out _), Is.True);
            _remote.Result = new MoveItemResult {
                revision = 8,
                stash = new[] { new InventoryItemData { slot = 19, lootId = _gem.Value, amount = 1 } },
                loadout = new[] { new InventoryItemData { slot = 4, lootId = _sword.Value, amount = 1,
                    instance = EquipmentInstanceData.FromInstance(new EquipmentInstance(_instance.InstanceId, installed)) } }
            };
            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;

            var model = _session.ViewModel;
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(model.FeedbackMessage, Is.EqualTo("Gema engarzada."));
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/1 → 1/1"));
            Assert.That(model.ShowClose, Is.True);
            Assert.That(_session.HasResult, Is.True);
            Assert.That(_session.LocksMutations, Is.False, "the result is modal-only state, not a mutation lock");

            _session.DismissResult();

            Assert.That(_session.ViewModel.IsVisible, Is.False);
            Assert.That(_session.HasResult, Is.False);
            Assert.That(_session.Message, Is.Null);
        }

        [TestCase("GEM_NO_EMPTY_SOCKET")] [TestCase("REVISION_CONFLICT")] [TestCase("INSTANCE_MISMATCH")]
        public async Task ViewModel_AfterBackendRejection_StaysOpenWithTheErrorPlateAndUnchangedSockets(string code)
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _remote.Error = new BackendError { error = code };
            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            var model = _session.ViewModel;
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(model.FeedbackMessage, Is.EqualTo(TownGemInstallSession.FailureMessage(code)));
            Assert.That(model.Preview.SocketsPlainText, Is.EqualTo("Ranuras: 0/1"));
            AssertUnchanged();
        }

        [Test]
        public void ViewModel_WhenTheInventoryChangesWhileTheModalIsOpen_ShowsTheErrorInsteadOfVanishing()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);

            _store.SetRemoteRevision(8);

            var model = _session.ViewModel;
            Assert.That(model.Stage, Is.EqualTo(GemInstallStage.Result));
            Assert.That(model.FeedbackKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(model.FeedbackMessage, Is.EqualTo(TownGemInstallSession.FailureMessage("REVISION_CONFLICT")));
            Assert.That(_session.LocksMutations, Is.False);
        }

        [Test]
        public void ViewModel_ARejectionBeforeThePreviewStaysAToastAndNeverOpensTheModal()
        {
            var next = _repository.Snapshot.Clone();
            _catalog.TryGet(_gem.Value, out var gem);
            var modifiers = _instance.Modifiers.Value;
            Assert.That(modifiers.TryInstallGem(gem, out modifiers, out _), Is.True);
            next.Loadout[0] = new StashItem(_sword, 1, 4, new EquipmentInstance(_instance.InstanceId, modifiers));
            Assert.That(_repository.TrySave(next, out _), Is.True);

            Assert.That(_session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);

            Assert.That(_session.ViewModel.IsVisible, Is.False);
            Assert.That(_session.HasResult, Is.False);
            Assert.That(_session.Message, Is.EqualTo("Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra."));
        }

        [Test]
        public void ViewModel_ABeginAfterAResultClearsTheStalePlate()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _store.SetRemoteRevision(8);
            Assert.That(_session.HasResult, Is.True);

            Assert.That(_session.Begin(InventoryList.Stash, 19), Is.True);

            Assert.That(_session.HasResult, Is.False);
            Assert.That(_session.ViewModel.IsVisible, Is.False);
        }

        [Test]
        public void ViewModel_CancelClosesAnOpenResult()
        {
            _session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            _store.SetRemoteRevision(8);

            _session.Cancel();

            Assert.That(_session.HasResult, Is.False);
            Assert.That(_session.ViewModel.IsVisible, Is.False);
        }

        private sealed class FakeRemote : IRemoteInventoryService, IRemoteGemInstallService
        {
            public int Calls;
            public InstallGemRequest Request;
            public MoveItemResult Result;
            public BackendError Error;
            public readonly TaskCompletionSource<bool> Gate = new();
            public async Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(InstallGemRequest request)
            { Calls++; Request = request; return (await Gate.Task, Result, Error); }
            public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> ids) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToStashAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
        }

        private void AddStashItem(string id, int slot)
        {
            var next = _repository.Snapshot.Clone();
            next.Stash.Add(new StashItem(new LootId(id), 1, slot));
            Assert.That(_repository.TrySave(next, out _), Is.True);
            _commits = 0;
        }

        private void AssertUnchanged()
        {
            Assert.That(_store.GetStash(), Is.EqualTo(new[] { new StashItem(_gem, 2, 19) }));
            Assert.That(_store.GetLoadout(), Is.EqualTo(new[] { new StashItem(_sword, 1, 4, _instance) }));
            Assert.That(_store.RemoteRevision, Is.EqualTo(7)); Assert.That(_commits, Is.Zero);
        }
    }
}
#endif
