#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation
{
    /// <summary>TASK-303 T4 (S1, S4, S5, S6, S9): Town NPC upgrade intention, single confirmation and reconciliation.</summary>
    public sealed class TownUpgradeSessionTests
    {
        private const string ArmorId = "123456789012345678901234";
        private const string RapierId = "223456789012345678901234";
        private const string WandId = "323456789012345678901234";
        private readonly LootId _armor = new("heavy_armor_breastplate");
        private readonly LootId _rapier = new("rapier");
        private readonly LootId _wand = new("magic_wand");
        private readonly LootId _iron = new("RES_BLACK_IRON");
        private readonly LootId _rune = new("RES_RUNE_FRAGMENT");
        private LootDefinitionCatalog _catalog;
        private InMemoryLocalProfileRepository _repository;
        private LocalProfileStore _store;
        private GameObject _services;
        private FakeRemote _remote;
        private StashTransferCoordinator _coordinator;
        private TownUpgradeSession _session;
        private EquipmentInstance _armorInstance;
        private int _commits;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>("Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
            var profile = new ProfileId("49494949494949494949494949494949");
            _repository = new InMemoryLocalProfileRepository();
            Assert.That(_repository.Initialize(profile, _catalog), Is.True);
            _armorInstance = new EquipmentInstance(ArmorId);
            var next = _repository.Snapshot.Clone();
            next.InventorySchemaVersion = 3;
            next.RemoteRevision = 7;
            next.Currency = 100;
            next.Loadout.Add(new StashItem(_rapier, 1, 4, new EquipmentInstance(RapierId)));
            next.Loadout.Add(new StashItem(_wand, 1, 5, new EquipmentInstance(WandId)));
            next.Loadout.Add(new StashItem(_iron, 2, 6));
            next.Loadout.Add(new StashItem(_rune, 1, 7));
            next.Stash.Add(new StashItem(_rune, 5, 19));
            next.PreparedEquipment = default(PreparedEquipmentLoadout).With(EquipmentSlot.Armor, _armor, _armorInstance);
            Assert.That(_repository.TrySave(next, out _), Is.True);
            _store = new LocalProfileStore(_repository, profile, _catalog);
            _services = new GameObject("Upgrade session test services");
            var stash = _services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(_store);
            var loadout = _services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(_store);
            _remote = new FakeRemote();
            // A working backend reread, as in Town; tests needing a failing or counted reread build their own.
            _coordinator = new StashTransferCoordinator(profile, stash, loadout, _remote, new FakeReconcile());
            _session = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Blacksmith);
            _store.ProfileCommitted += _ => _commits++;
            _commits = 0;
        }

        [TearDown] public void TearDown() { _session?.Dispose(); UnityEngine.Object.DestroyImmediate(_services); }

        private TownUpgradeTarget Target(LootId lootId) => _session.Targets().Single(t => t.LootId == lootId);

        [Test]
        public void Targets_BlacksmithListsEquippedArmorAndEveryInventoryWeapon_ArcanistOnlyTheMagicalOnes()
        {
            var targets = _session.Targets();
            Assert.That(targets.Select(t => t.LootId.Value), Is.EquivalentTo(new[] { "heavy_armor_breastplate", "rapier", "magic_wand" }),
                "the Blacksmith lists the magic weapon for the socket unlock (TASK-385)");
            var armor = Target(_armor);
            Assert.That(armor.IsEquipped, Is.True);
            Assert.That(armor.EquipmentSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(Target(_rapier).IsEquipped, Is.False);
            Assert.That(Target(_rapier).LoadoutSlot, Is.EqualTo(4));

            using var arcanist = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Arcanist);
            Assert.That(arcanist.Targets().Select(t => t.LootId.Value), Is.EqualTo(new[] { "magic_wand" }));
        }

        [Test]
        public void Preview_CountsInventoryOnly_FlagsStashAndNeverMutates()
        {
            var preview = _session.Preview(Target(_rapier), NpcUpgradeOperation.PrimaryScaling);
            Assert.That(preview.GoldAvailable, Is.EqualTo(100));
            Assert.That(preview.Materials[0].InInventory, Is.EqualTo(1));
            Assert.That(preview.Materials[0].InStash, Is.EqualTo(5));
            Assert.That(preview.BlockReason, Is.EqualTo(NpcUpgradeBlockReason.MissingMaterials));
            Assert.That(_session.Select(Target(_rapier), NpcUpgradeOperation.PrimaryScaling), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Faltan materiales en el Inventario; los del Stash no se usan para mejorar."));
            Assert.That(_session.IsConfirming, Is.False);
            AssertUnchanged();
        }

        [Test]
        public void Select_EquippedArmor_BuildsExactBackendIntent()
        {
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            Assert.That(_session.IsConfirming, Is.True);
            var request = _session.Request;
            Assert.That(request.merchant, Is.EqualTo("blacksmith"));
            Assert.That(request.operation, Is.EqualTo("armor_level"));
            Assert.That(request.instanceId, Is.EqualTo(ArmorId));
            Assert.That(request.location, Is.EqualTo("equipment"));
            Assert.That(request.equipmentSlot, Is.EqualTo(EquipmentSlot.Armor));
            Assert.That(request.expectedRevision, Is.EqualTo(7));
            Assert.That(Regex.IsMatch(request.transactionId, "^[0-9]+_[0-9a-f]{32}$"), Is.True, request.transactionId);
            var json = Newtonsoft.Json.Linq.JObject.Parse(InventoryRequestJson.Encode(request));
            Assert.That(json["location"].ToString(), Is.EqualTo("equipment"));
            Assert.That(json["slot"].ToString(), Is.EqualTo("armor"));
            AssertUnchanged();
        }

        [Test]
        public void LoadoutRequest_SendsNumericSlot()
        {
            _store.ReconcileRemoteState(InventoryWith(currency: 999, runes: 2), null, _catalog, null);
            Assert.That(_session.Select(Target(_rapier), NpcUpgradeOperation.PrimaryScaling), Is.True);
            var json = Newtonsoft.Json.Linq.JObject.Parse(InventoryRequestJson.Encode(_session.Request));
            Assert.That(json["location"].ToString(), Is.EqualTo("loadout"));
            Assert.That(json["slot"].Type, Is.EqualTo(Newtonsoft.Json.Linq.JTokenType.Integer));
            Assert.That((int)json["slot"], Is.EqualTo(4));
        }

        [Test]
        public void V4Profile_IsNotRefusedAsNeedingMigration_AndBuildsTheSameIntent()
        {
            var v4 = InventoryWith(currency: 999, runes: 2);
            v4.inventorySchemaVersion = 4;
            _store.ReconcileRemoteState(v4, null, _catalog, null);
            Assert.That(_store.InventorySchemaVersion, Is.EqualTo(4));
            Assert.That(_session.Select(Target(_rapier), NpcUpgradeOperation.PrimaryScaling), Is.True);
            Assert.That(_session.Message, Is.Not.EqualTo(TownUpgradeSession.FailureMessage("INVENTORY_MIGRATION_REQUIRED")));
            Assert.That(_session.IsConfirming, Is.True);
            Assert.That(_session.Request.instanceId, Is.EqualTo(RapierId));
        }

        [Test]
        public async Task Confirm_AppliesAuthoritativeResult_KeepsArmorEquippedWithNewLevel_AndCallsOnce()
        {
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Result = SuccessResult();
            var pending = _session.ConfirmAsync();
            await _session.ConfirmAsync(); // a second confirmation while pending never sends again
            Assert.That(_session.IsPending, Is.True);
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            var equipped = _store.GetPreparedEquipment();
            Assert.That(equipped.Get(EquipmentSlot.Armor), Is.EqualTo(_armor));
            Assert.That(equipped.GetInstance(EquipmentSlot.Armor).InstanceId, Is.EqualTo(ArmorId));
            Assert.That(equipped.GetInstance(EquipmentSlot.Armor).ArmorUpgradeLevel, Is.EqualTo(1));
            Assert.That(_store.GetCurrency(), Is.EqualTo(60));
            Assert.That(_store.RemoteRevision, Is.EqualTo(8));
            Assert.That(_store.GetLoadout().Any(i => i.LootId == _iron), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Mejora aplicada"));
            Assert.That(_session.IsPending || _session.IsConfirming, Is.False);
        }

        [Test]
        public void ConfirmedRejection_IsNotRaisedByTheChecksThatRunBeforeSending()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;

            Assert.That(_session.Select(Target(_rapier), NpcUpgradeOperation.PrimaryScaling), Is.False, "missing materials");
            Assert.That(_session.Message, Is.EqualTo("Faltan materiales en el Inventario; los del Stash no se usan para mejorar."));
            bool canMutate = false;
            using var locked = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Blacksmith, () => canMutate);
            locked.ConfirmedRejection += raised.Add;
            Assert.That(locked.Select(locked.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.False, "Ready lock");
            Assert.That(locked.Message, Is.EqualTo(TownUpgradeSession.BuildLockedMessage));

            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            var applied = _store.ApplyConfirmedUpgrade(SuccessResult(), 7);
            Assert.That(applied, Is.EqualTo(StashOperationResult.Success));
            Assert.That(_session.Message, Is.EqualTo(TownUpgradeSession.FailureMessage("REVISION_CONFLICT")), "stale preview, rejected inline");

            Assert.That(raised, Is.Empty, "nothing was sent in any of these");
            Assert.That(_remote.Calls, Is.Zero);
        }

        [Test]
        public async Task ConfirmedRejection_ABackendRejectionRaisesOneNoticeNamingTheOperation()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Error = new BackendError { error = "INSUFFICIENT_FUNDS" };

            var pending = _session.ConfirmAsync();
            Assert.That(raised, Is.Empty, "nothing is rejected while the request is in flight");
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(raised, Has.Count.EqualTo(1));
            Assert.That(raised[0].Title, Is.EqualTo("No se pudo mejorar la armadura"));
            Assert.That(raised[0].Body, Is.EqualTo("Oro insuficiente para esta mejora"));
            Assert.That(raised[0].Body, Is.EqualTo(_session.Message), "the popup repeats the persistent inline line");
        }

        [Test]
        public async Task ConfirmedRejection_ASuccessRaisesNothing()
        {
            var raised = new List<MerchantRejectionNotice>();
            _session.ConfirmedRejection += raised.Add;
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Result = SuccessResult();
            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_session.Message, Is.EqualTo("Mejora aplicada"));
            Assert.That(raised, Is.Empty);
        }

        [Test]
        public void Select_WhileTheEquipmentIsStillLoading_SaysToWait_NotThatTheInventoryIsOld()
        {
            var next = _repository.Snapshot.Clone(); next.RequiresEquipmentHydration = true;
            Assert.That(_repository.TrySave(next, out _), Is.True);

            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.False);
            Assert.That(_session.Message, Is.EqualTo("Tu inventario aún se está cargando. Espera un momento y vuelve a intentarlo."));
            Assert.That(_remote.Calls, Is.Zero);
        }

        [TestCase("INSUFFICIENT_FUNDS", "Oro insuficiente para esta mejora")]
        [TestCase("INSUFFICIENT_MATERIALS", "Faltan materiales en el Inventario; los del Stash no se usan para mejorar.")]
        [TestCase("UPGRADE_LIMIT_REACHED", NpcUpgradeMessages.NpcLimit)]
        [TestCase("REVISION_CONFLICT", "El inventario cambió. Prepara la mejora de nuevo.")]
        [TestCase("TRANSACTION_RETENTION_EXCEEDED", "La solicitud caducó. Prepara la mejora de nuevo.")]
        [TestCase("RESERVATION_PENDING", "Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid.")]
        [TestCase("SOMETHING_UNKNOWN", "No se pudo completar la operación. Vuelve a iniciar sesión o contacta con soporte.")]
        public async Task Rejection_LeavesLocalStateUnchanged_WithExplicitMessage(string code, string message)
        {
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Error = new BackendError { error = code };
            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(_session.Message, Is.EqualTo(message));
            AssertUnchanged();
        }

        [Test]
        public async Task StaleRevision_IsRejectedLocally_WithoutCallingTheBackend()
        {
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            var request = _session.Request;
            var outcome = await _coordinator.UpgradeItemAsync(new UpgradeItemRequest
            {
                transactionId = request.transactionId, expectedRevision = 6, merchant = request.merchant, operation = request.operation,
                instanceId = request.instanceId, location = request.location, equipmentSlot = request.equipmentSlot
            }, _store);
            Assert.That(outcome.RemoteErrorCode, Is.EqualTo("REVISION_CONFLICT"));
            Assert.That(_remote.Calls, Is.Zero);
            AssertUnchanged();
        }

        [TestCase("TIMEOUT")]
        [TestCase("NETWORK_ERROR")]
        [TestCase("INVALID_INVENTORY")]
        [TestCase("REVISION_CONFLICT")]
        public async Task UnconfirmedOrConflictingResult_ReconcilesOnce_NeverResends(string code)
        {
            var reconcile = new FakeReconcile();
            var coordinator = new StashTransferCoordinator(_store.ProfileId, _services.GetComponent<InMemoryPlayerStashService>(),
                _services.GetComponent<InMemoryPlayerLoadoutService>(), _remote, reconcile);
            using var session = new TownUpgradeSession(_store, coordinator, _catalog, TownMerchantType.Blacksmith);
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Error = new BackendError { error = code };
            var pending = session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(reconcile.Calls, Is.EqualTo(1));
            Assert.That(session.Message, Is.EqualTo(code switch
            {
                "REVISION_CONFLICT" => "El inventario cambió. Prepara la mejora de nuevo.",
                "INVALID_INVENTORY" => "El servidor no aceptó el estado de tu inventario. Prepara la mejora de nuevo; si se repite, vuelve a iniciar sesión.",
                _ => "No se pudo confirmar la mejora; el inventario se sincronizó"
            }));
        }

        [Test]
        public async Task TerminalRejection_DoesNotReconcile()
        {
            var reconcile = new FakeReconcile();
            var coordinator = new StashTransferCoordinator(_store.ProfileId, _services.GetComponent<InMemoryPlayerStashService>(),
                _services.GetComponent<InMemoryPlayerLoadoutService>(), _remote, reconcile);
            using var session = new TownUpgradeSession(_store, coordinator, _catalog, TownMerchantType.Blacksmith);
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Error = new BackendError { error = "INSUFFICIENT_FUNDS" };
            var pending = session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;
            Assert.That(reconcile.Calls, Is.Zero);
            AssertUnchanged();
        }

        [Test]
        public void ReplayedResult_AppliesOnce_SecondApplyIsRejectedWithoutCommit()
        {
            var replay = SuccessResult();
            replay.alreadySecured = true;
            Assert.That(_store.ApplyConfirmedUpgrade(replay, 7), Is.EqualTo(StashOperationResult.Success));
            int commits = _commits;
            Assert.That(_store.ApplyConfirmedUpgrade(replay, 7), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(_commits, Is.EqualTo(commits));
            Assert.That(_store.GetPreparedEquipment().GetInstance(EquipmentSlot.Armor).ArmorUpgradeLevel, Is.EqualTo(1));
        }

        [TestCase("TIMEOUT")]
        [TestCase("NETWORK_ERROR")]
        public async Task UnconfirmedResult_ReconcileFails_DoesNotClaimSync(string code)
        {
            var reconcile = new FakeReconcile { Succeeds = false };
            var coordinator = new StashTransferCoordinator(_store.ProfileId, _services.GetComponent<InMemoryPlayerStashService>(),
                _services.GetComponent<InMemoryPlayerLoadoutService>(), _remote, reconcile);
            using var session = new TownUpgradeSession(_store, coordinator, _catalog, TownMerchantType.Blacksmith);
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Error = new BackendError { error = code };
            var pending = session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(reconcile.Calls, Is.EqualTo(1));
            Assert.That(session.Message, Is.EqualTo(TownUpgradeSession.UnsyncedMessage));
            Assert.That(session.Message, Does.Not.Contain("se sincronizó"));
            AssertUnchanged();
        }

        [Test]
        public void FailureMessage_BackendInternalServerError_IsUnconfirmed() =>
            Assert.That(TownUpgradeSession.FailureMessage("INTERNAL_SERVER_ERROR"), Is.EqualTo(TownUpgradeSession.UnconfirmedMessage));

        [Test]
        public void OutcomeMessage_UsesStatusBeforeCode()
        {
            Assert.That(TownUpgradeSession.OutcomeMessage(StashTransferOutcome.Success()), Is.EqualTo("Mejora aplicada"));
            Assert.That(TownUpgradeSession.OutcomeMessage(StashTransferOutcome.Diverged(StashOperationResult.InvalidInventory)),
                Is.EqualTo("La mejora se confirmó; el inventario se sincronizó con el servidor"));
            Assert.That(TownUpgradeSession.OutcomeMessage(StashTransferOutcome.Unavailable()),
                Is.EqualTo("El servicio de mejoras no está disponible"));
            Assert.That(TownUpgradeSession.OutcomeMessage(
                    StashTransferOutcome.RecoveryFailed(StashOperationResult.Success, null, null)),
                Is.EqualTo(TownUpgradeSession.UnsyncedMessage));
            Assert.That(TownUpgradeSession.OutcomeMessage(StashTransferOutcome.RemoteFailed(null, "INSUFFICIENT_FUNDS")),
                Is.EqualTo("Oro insuficiente para esta mejora"));
        }

        [TestCase("INTERNAL_SERVER_ERROR")]
        [TestCase("REMOTE_RESULT_UNKNOWN")]
        [TestCase("TRANSACTION_ID_REUSED")]
        [TestCase(null)]
        public void FailureMessage_PossiblyCommitted_IsUnconfirmed(string code) =>
            Assert.That(TownUpgradeSession.FailureMessage(code), Is.EqualTo(TownUpgradeSession.UnconfirmedMessage));

        [Test]
        public void OutcomeMessage_RecoveryFailed_IgnoresCode() =>
            Assert.That(TownUpgradeSession.OutcomeMessage(
                    StashTransferOutcome.RecoveryFailed(StashOperationResult.Success, null, "INTERNAL_SERVER_ERROR")),
                Does.Not.Contain("se sincronizó"));

        [Test]
        public async Task Success_LocalApplyFails_ReconcilesOnce_ReportsConfirmed()
        {
            var reconcile = new FakeReconcile();
            var coordinator = new StashTransferCoordinator(_store.ProfileId, _services.GetComponent<InMemoryPlayerStashService>(),
                _services.GetComponent<InMemoryPlayerLoadoutService>(), _remote, reconcile);
            using var session = new TownUpgradeSession(_store, coordinator, _catalog, TownMerchantType.Blacksmith);
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            var stale = SuccessResult();
            stale.revision = 7; // does not advance, so the store refuses it
            _remote.Result = stale;
            var pending = session.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            Assert.That(reconcile.Calls, Is.EqualTo(1));
            Assert.That(session.Message, Is.EqualTo("La mejora se confirmó; el inventario se sincronizó con el servidor"));
        }

        [Test]
        public async Task ReadyLock_BlocksSelectAndConfirm_WithoutCallingTheBackend()
        {
            bool canMutate = true;
            using var session = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Blacksmith, () => canMutate);
            canMutate = false;
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.False);
            Assert.That(session.Message, Is.EqualTo(TownUpgradeSession.BuildLockedMessage));

            canMutate = true;
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            canMutate = false;
            await session.ConfirmAsync();
            Assert.That(_remote.Calls, Is.Zero);
            Assert.That(session.Message, Is.EqualTo(TownUpgradeSession.BuildLockedMessage));
            Assert.That(session.IsConfirming || session.IsPending, Is.False);
            AssertUnchanged();
        }

        [Test]
        public async Task TradeInFlight_BlocksSelectAndConfirm()
        {
            bool trading = false;
            using var session = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Blacksmith,
                isTradeInFlight: () => trading);
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            trading = true;
            await session.ConfirmAsync();
            Assert.That(_remote.Calls, Is.Zero);
            Assert.That(session.Message, Is.EqualTo(TownUpgradeSession.TradeInFlightMessage));
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.False);
            AssertUnchanged();
        }

        [Test]
        public void Presentation_ListsTargets_AndPreviewsSelectionWithoutMutating()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            var model = presentation.Current;
            Assert.That(model.Rows.Select(r => r.Title), Is.EqualTo(new[]
            {
                $"{Name(_armor)} (Equipado)", Name(_rapier), Name(_wand)
            }));
            Assert.That(model.HasSelection, Is.False);
            Assert.That(model.CanConfirm, Is.False);

            int changes = 0;
            presentation.Changed += _ => changes++;
            presentation.SelectTarget(0);
            model = presentation.Current;
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(model.Rows[0].IsSelected, Is.True);
            Assert.That(model.SelectedTitle, Is.EqualTo($"{Name(_armor)} (Equipado)"));
            Assert.That(model.Operations.Select(o => o.Label), Is.EqualTo(new[] { "Reforzar armadura", "Desbloquear ranura" }));
            Assert.That(model.SelectedOperation, Is.EqualTo(NpcUpgradeOperation.ArmorLevel));
            Assert.That(model.PreviewLines[0], Is.EqualTo("Nivel: +0 -> +1"));
            Assert.That(model.PreviewLines, Does.Contain("Oro: 40 (tienes 100)"));
            Assert.That(model.CanConfirm, Is.True);
            AssertUnchanged();
        }

        [Test]
        public async Task Presentation_ConfirmsOnce_ThenShowsResultAndUpgradedRow()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            presentation.SelectTarget(0);
            _remote.Result = SuccessResult();
            var pending = presentation.ConfirmAsync();
            Assert.That(presentation.Current.IsPending, Is.True);
            Assert.That(presentation.Current.CanConfirm, Is.False);
            await presentation.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;

            Assert.That(_remote.Calls, Is.EqualTo(1));
            var model = presentation.Current;
            Assert.That(model.Message, Is.EqualTo("Mejora aplicada"));
            Assert.That(model.Rows[0].Title, Is.EqualTo($"{Name(_armor)} +1 (Equipado)"));
            Assert.That(model.Rows[0].IsSelected, Is.True, "the upgraded item stays selected for the next step");
            Assert.That(model.PreviewLines[0], Is.EqualTo("Nivel: +1 -> +2"));
        }

        [Test]
        public async Task Presentation_BlockedOperation_IsDisabledWithReason_AndConfirmSendsNothing()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            presentation.SelectTarget(1);
            var model = presentation.Current;
            Assert.That(model.Operations.Select(o => o.Operation),
                Is.EqualTo(new[] { NpcUpgradeOperation.PrimaryScaling, NpcUpgradeOperation.UnlockSocket }));
            Assert.That(model.Operations[0].Enabled, Is.False);
            Assert.That(model.Operations[0].Reason, Is.EqualTo(NpcUpgradeMessages.MissingMaterialsStash));
            Assert.That(model.CanConfirm, Is.False);
            await presentation.ConfirmAsync();
            Assert.That(_remote.Calls, Is.Zero);

            presentation.SelectOperation(NpcUpgradeOperation.UnlockSocket);
            Assert.That(presentation.Current.SelectedOperation, Is.EqualTo(NpcUpgradeOperation.UnlockSocket));
            Assert.That(presentation.Current.PreviewLines[0], Is.EqualTo("Ranuras: 0 -> 1"));
            AssertUnchanged();
        }

        [Test]
        public async Task Presentation_SelectingAnotherTarget_ClearsThePreviousResultMessage()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            presentation.SelectTarget(0);
            _remote.Result = SuccessResult();
            var pending = presentation.ConfirmAsync();
            _remote.Gate.SetResult(true);
            await pending;
            Assert.That(presentation.Current.Message, Is.EqualTo("Mejora aplicada"));

            presentation.SelectTarget(1);
            Assert.That(presentation.Current.Message, Is.Empty);
        }

        [Test]
        public void MessageKind_RejectionIsError_AndCancelClearsIt()
        {
            bool canMutate = false;
            using var session = new TownUpgradeSession(_store, _coordinator, _catalog, TownMerchantType.Blacksmith, () => canMutate);
            Assert.That(session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.None));
            Assert.That(session.Select(session.Targets().Single(t => t.LootId == _armor), NpcUpgradeOperation.ArmorLevel), Is.False);
            Assert.That(session.Message, Is.EqualTo(TownUpgradeSession.BuildLockedMessage));
            Assert.That(session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
            session.Cancel();
            Assert.That(session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.None));
        }

        [Test]
        public async Task MessageKind_IsProgressWhilePending_ThenSuccess_AndClearMessageResetsIt()
        {
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.None));
            _remote.Result = SuccessResult();
            var pending = _session.ConfirmAsync();
            Assert.That(_session.Message, Is.EqualTo("Aplicando mejora…"));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Progress));
            _remote.Gate.SetResult(true);
            await pending;
            Assert.That(_session.Message, Is.EqualTo("Mejora aplicada"));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Success));
            _session.ClearMessage();
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.None));
        }

        [Test]
        public async Task MessageKind_BackendRejection_IsError()
        {
            Assert.That(_session.Select(Target(_armor), NpcUpgradeOperation.ArmorLevel), Is.True);
            _remote.Error = new BackendError { error = "INSUFFICIENT_FUNDS" };
            var pending = _session.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;
            Assert.That(_session.Message, Is.EqualTo("Oro insuficiente para esta mejora"));
            Assert.That(_session.MessageKind, Is.EqualTo(UpgradeFeedbackKind.Error));
        }

        [Test]
        public void OutcomeKind_ConfirmedUpgradesAreSuccess_EverythingElseIsError()
        {
            Assert.That(TownUpgradeSession.OutcomeKind(StashTransferOutcome.Success()), Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(TownUpgradeSession.OutcomeKind(StashTransferOutcome.Diverged(StashOperationResult.InvalidInventory)),
                Is.EqualTo(UpgradeFeedbackKind.Success), "the upgrade was confirmed; only the local copy was resynced");
            Assert.That(TownUpgradeSession.OutcomeKind(StashTransferOutcome.Unavailable()), Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(TownUpgradeSession.OutcomeKind(StashTransferOutcome.RecoveryFailed(StashOperationResult.Success, null, null)),
                Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(TownUpgradeSession.OutcomeKind(StashTransferOutcome.RemoteFailed(null, "INSUFFICIENT_FUNDS")),
                Is.EqualTo(UpgradeFeedbackKind.Error));
        }

        [Test]
        public void Presentation_Rows_ExposeNameSubtitleEquippedTagAndAvailability()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            var armor = presentation.Current.Rows[0];
            Assert.That(armor.Title, Is.EqualTo($"{Name(_armor)} (Equipado)"), "the plain-text title is unchanged");
            Assert.That(armor.Name, Is.EqualTo(Name(_armor)));
            Assert.That(armor.Subtitle, Is.EqualTo("Sin mejoras"));
            Assert.That(armor.IsEquipped, Is.True);
            Assert.That(armor.IsAvailable, Is.True, "40 gold and 2 iron are covered");
            Assert.That(armor.AvailabilityLabel, Is.EqualTo("Disponible"));

            var rapier = presentation.Current.Rows[1];
            Assert.That(rapier.Name, Is.EqualTo(Name(_rapier)));
            Assert.That(rapier.IsEquipped, Is.False);
        }

        [Test]
        public void Presentation_Rows_ExposeLootIdIconAndTooltipTextForTheSlot()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            var armor = presentation.Current.Rows[0];
            Assert.That(armor.LootId, Is.EqualTo("heavy_armor_breastplate"));
            Assert.That(_catalog.TryGet(armor.LootId, out var definition), Is.True);
            Assert.That(definition.Icon, Is.Not.Null, "the slot has icon art to draw");
            Assert.That(armor.Icon, Is.SameAs(definition.Icon));
            Assert.That(armor.TooltipTitle, Is.EqualTo(Name(_armor)));
            Assert.That(armor.TooltipBody, Is.EqualTo("Sin mejoras\nEquipado\nDisponible"));

            var rapier = presentation.Current.Rows[1];
            Assert.That(rapier.LootId, Is.EqualTo("rapier"));
            Assert.That(rapier.Icon, Is.Not.Null);
            Assert.That(rapier.TooltipBody, Does.StartWith("Sin mejoras\n"));
            Assert.That(rapier.TooltipBody, Does.Not.Contain("Equipado"));
            Assert.That(rapier.TooltipBody, Does.EndWith(rapier.AvailabilityLabel));
        }

        [Test]
        public void Presentation_RowWithNoPossibleOperation_IsBlocked()
        {
            _store.ReconcileRemoteState(InventoryWith(currency: 0, runes: 1), null, _catalog, null);
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            Assert.That(presentation.Current.Rows.Select(r => r.IsAvailable), Is.EqualTo(new[] { false, false, false }));
            // A blocked row says why, in the words of the block reasons of its operations, one per line under "Bloqueado".
            foreach (var row in presentation.Current.Rows)
            {
                Assert.That(row.AvailabilityLabel, Does.StartWith("Bloqueado\n"));
                Assert.That(row.AvailabilityLabel, Does.Contain("Oro insuficiente"));
                Assert.That(row.TooltipBody, Does.EndWith(row.AvailabilityLabel));
            }
        }

        [Test]
        public void Presentation_Detail_SeparatesChangesCostsAndConfirmLabelForTheSelectedOperation()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            Assert.That(presentation.Current.Detail.Name, Is.Empty);
            presentation.SelectTarget(0);
            var detail = presentation.Current.Detail;
            Assert.That(detail.Name, Is.EqualTo(Name(_armor)));
            Assert.That(detail.Subtitle, Is.EqualTo("Sin mejoras"));
            Assert.That(detail.IsEquipped, Is.True);
            Assert.That(detail.Changes[0].Label, Is.EqualTo("Nivel"));
            Assert.That(detail.Changes[0].Current, Is.EqualTo("+0"));
            Assert.That(detail.Changes[0].Projected, Is.EqualTo("+1"));
            Assert.That(detail.Changes[0].Changed, Is.True);
            Assert.That(detail.Costs[0].Label, Is.EqualTo("Oro"));
            Assert.That(detail.Costs[0].Required, Is.EqualTo(40));
            Assert.That(detail.Costs[0].Owned, Is.EqualTo(100));
            Assert.That(detail.Costs[0].Affordable, Is.True);
            Assert.That(detail.Costs[1].Label, Is.EqualTo(Name(_iron)));
            Assert.That(detail.Costs[1].Required, Is.EqualTo(2));
            Assert.That(detail.Costs[1].Affordable, Is.True);
            Assert.That(detail.HasBlockReason, Is.False);
            Assert.That(detail.ConfirmLabel, Is.EqualTo("Reforzar armadura · 40 Oro + materiales"));
        }

        [Test]
        public void Presentation_Detail_BlockReasonIsSeparateFromPreviewLines_AndStashMaterialsAreFlagged()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            presentation.SelectTarget(1);
            var model = presentation.Current;
            Assert.That(model.CanConfirm, Is.False);
            Assert.That(model.Detail.BlockReason, Is.EqualTo(NpcUpgradeMessages.MissingMaterialsStash));
            Assert.That(model.PreviewLines[model.PreviewLines.Count - 1], Is.EqualTo(NpcUpgradeMessages.MissingMaterialsStash),
                "the plain-text preview keeps the reason as its last line");
            Assert.That(model.Detail.Changes.Select(c => c.Label), Does.Not.Contain(NpcUpgradeMessages.MissingMaterialsStash));
            Assert.That(model.Detail.Costs[0].Affordable, Is.True);
            Assert.That(model.Detail.Costs[1].Required, Is.EqualTo(2));
            Assert.That(model.Detail.Costs[1].Owned, Is.EqualTo(1));
            Assert.That(model.Detail.Costs[1].Affordable, Is.False);
            Assert.That(model.Detail.Costs[1].Note, Is.EqualTo("5 en Stash, no se usan"));
            Assert.That(model.Detail.ConfirmLabel, Is.EqualTo("Mejorar escalado · 60 Oro + materiales"));
        }

        [Test]
        public async Task Presentation_Feedback_ProgressWhilePending_ThenSuccess_AndRowsShowTheNewValues()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            presentation.SelectTarget(0);
            Assert.That(presentation.Current.Feedback, Is.EqualTo(UpgradeFeedbackKind.None));
            _remote.Result = SuccessResult();
            var pending = presentation.ConfirmAsync();
            Assert.That(presentation.Current.Feedback, Is.EqualTo(UpgradeFeedbackKind.Progress));
            Assert.That(presentation.Current.Message, Is.EqualTo("Aplicando mejora…"));
            Assert.That(presentation.Current.Detail.ConfirmLabel, Is.EqualTo("Aplicando mejora…"));
            _remote.Gate.SetResult(true);
            await pending;

            var model = presentation.Current;
            Assert.That(model.Feedback, Is.EqualTo(UpgradeFeedbackKind.Success));
            Assert.That(model.Message, Is.EqualTo("Mejora aplicada"));
            Assert.That(model.Rows[0].Subtitle, Is.EqualTo("Nivel +1"));
            Assert.That(model.Detail.Changes[0].Current, Is.EqualTo("+1"));
            Assert.That(model.Detail.Changes[0].Projected, Is.EqualTo("+2"));

            presentation.SelectTarget(1);
            Assert.That(presentation.Current.Feedback, Is.EqualTo(UpgradeFeedbackKind.None));
            Assert.That(presentation.Current.Message, Is.Empty);
        }

        [Test]
        public async Task Presentation_Feedback_BackendRejection_IsErrorWithTheExistingText()
        {
            using var presentation = new TownUpgradePresentation(_session, _catalog);
            presentation.SelectTarget(0);
            _remote.Error = new BackendError { error = "INSUFFICIENT_FUNDS" };
            var pending = presentation.ConfirmAsync();
            _remote.Gate.SetResult(false);
            await pending;
            Assert.That(presentation.Current.Feedback, Is.EqualTo(UpgradeFeedbackKind.Error));
            Assert.That(presentation.Current.Message, Is.EqualTo("Oro insuficiente para esta mejora"));
            AssertUnchanged();
        }

        [Test]
        public void BuildLockedMessage_NamesTheReadyButton() =>
            Assert.That(TownUpgradeSession.BuildLockedMessage, Is.EqualTo("Cancela Listo para mejorar equipamiento."));

        private string Name(LootId id) => _catalog.TryGet(id.Value, out var d) ? d.DisplayName : id.Value;

        private sealed class FakeReconcile : IProfileReconciliation
        {
            public int Calls;
            public bool Succeeds = true;
            public Task<bool> ReconcileAsync() { Calls++; return Task.FromResult(Succeeds); }
        }

        private InventoryData InventoryWith(long currency, int runes) => new InventoryData
        {
            inventorySchemaVersion = 3, revision = 7, currency = currency,
            loadout = new[]
            {
                Item(4, _rapier, 1, RapierId), Item(5, _wand, 1, WandId), Item(6, _iron, 2, null), Item(7, _rune, runes, null)
            },
            stash = new[] { Item(19, _rune, 5, null) },
            preparedEquipment = PreparedEquipmentData.FromLoadout(_store.GetPreparedEquipment())
        };

        private UpgradeItemResult SuccessResult() => new UpgradeItemResult
        {
            revision = 8, currency = 60, alreadySecured = false,
            loadout = new[] { Item(4, _rapier, 1, RapierId), Item(5, _wand, 1, WandId), Item(7, _rune, 1, null) },
            stash = new[] { Item(19, _rune, 5, null) },
            preparedEquipment = PreparedEquipmentData.FromLoadout(
                default(PreparedEquipmentLoadout).With(EquipmentSlot.Armor, _armor, new EquipmentInstance(ArmorId, null, 1)))
        };

        private static InventoryItemData Item(int slot, LootId id, int amount, string instanceId) => new InventoryItemData
        {
            slot = slot, lootId = id.Value, amount = amount,
            instance = instanceId == null ? null : new EquipmentInstanceData { instanceId = instanceId }
        };

        private void AssertUnchanged()
        {
            Assert.That(_store.RemoteRevision, Is.EqualTo(7));
            Assert.That(_store.GetCurrency(), Is.EqualTo(100));
            Assert.That(_store.GetPreparedEquipment().GetInstance(EquipmentSlot.Armor), Is.EqualTo(_armorInstance));
            Assert.That(_store.GetLoadout().Count, Is.EqualTo(4));
            Assert.That(_store.GetStash(), Is.EqualTo(new[] { new StashItem(_rune, 5, 19) }));
            Assert.That(_commits, Is.Zero);
        }

        private sealed class FakeRemote : IRemoteInventoryService, IRemoteUpgradeService
        {
            public int Calls;
            public UpgradeItemResult Result;
            public BackendError Error;
            public readonly TaskCompletionSource<bool> Gate = new();
            public async Task<(bool success, UpgradeItemResult data, BackendError error)> UpgradeItemAsync(UpgradeItemRequest request)
            { Calls++; return (await Gate.Task, Result, Error); }
            public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> ids) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToStashAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
        }
    }
}
#endif
