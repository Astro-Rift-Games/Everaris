using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grimhold.Backend;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    /// <summary>
    /// FIX-104 N1/N4/N5/N6/N7 (third round): a mission claim whose outcome is unknown is a durable pending claim in the local save. It is
    /// resumed with the same transaction id and delivery without checking local possession, from the real entry points (the guild
    /// presenter, a restart, a reconcile), and nothing reopens the contract meanwhile. Every scenario here drives the presenter and uses a
    /// reconcile that really hydrates the backend loadout, which no longer holds the delivered units once the backend has the claim.
    /// </summary>
    public sealed class PendingMissionClaimTests
    {
        private const string IronLootId = "RES_BLACK_IRON";
        private static readonly ProfileId Profile = new("5c5c5c5c5c5c5c5c5c5c5c5c5c5c5c5c");

        private readonly List<UnityEngine.Object> _created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
                if (_created[i] != null) UnityEngine.Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        private static LootDefinitionCatalog LootCatalog => AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");

        private static MissionDefinitionCatalog MissionCatalog => AssetDatabase.LoadAssetAtPath<MissionDefinitionCatalog>(
            "Assets/Scriptable Objects/Missions/MissionDefinitionCatalog.asset");

        /// <summary>The backend as the claim endpoint behaves: it consumes the delivery once per transaction and replays alreadySecured.</summary>
        private sealed class FakeBackend
        {
            public readonly HashSet<string> Held = new();
            public readonly List<(string tx, string delivered)> Calls = new();
            public bool DropNext;       // the request never reaches the backend
            public bool Unreachable;    // every request times out
            public bool LoseNext;       // the backend applies it, the response is lost
            public string RejectNext;   // a definitive rejection
            public InventoryItemData[] Stash = Array.Empty<InventoryItemData>();
            public InventoryItemData[] LoadoutOverride;

            public bool HoldsClaim => Held.Count > 0;
            public bool Reserved;       // the backend holds a raid reservation: the reserved units left its loadout
            public bool WithEquipment;  // the documents carry a prepared weapon (needed to create a reservation)

            public InventoryItemData[] Loadout => LoadoutOverride ?? (Reserved ? Array.Empty<InventoryItemData>() : HoldsClaim
                ? new[] { new InventoryItemData { slot = 2, lootId = IronLootId, amount = 1, origin = "town", expeditionId = "" } }
                : new[]
                {
                    new InventoryItemData { slot = 0, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000001" },
                    new InventoryItemData { slot = 1, lootId = IronLootId, amount = 1, origin = "dungeon", expeditionId = "raid-000002" },
                    new InventoryItemData { slot = 2, lootId = IronLootId, amount = 1, origin = "town", expeditionId = "" }
                });

            private static PreparedEquipmentData SwordEquipment() => Newtonsoft.Json.JsonConvert.DeserializeObject<PreparedEquipmentData>(
                "{\"weaponSlot1\":{\"lootId\":\"arming_sword\",\"instance\":{\"instanceId\":\"0123456789abcdef01234567\",\"modifiers\":{\"gemSocketCount\":0,\"gems\":[]}}}}");

            public InventoryData Document() => new()
            {
                inventorySchemaVersion = 7, revision = HoldsClaim ? 9 : 4, currency = HoldsClaim ? 130 : 100,
                stash = Stash, loadout = Loadout,
                preparedEquipment = WithEquipment ? SwordEquipment() : default
            };

            private Task<(bool, ClaimMissionResult, BackendError)> Ok(string tx, bool replay) =>
                Task.FromResult((true, new ClaimMissionResult
                {
                    alreadySecured = replay, transactionId = tx, currency = 130, revision = 9, stash = Stash, loadout = Loadout
                }, default(BackendError)));

            public Task<(bool, ClaimMissionResult, BackendError)> Call(string tx, string missionId, string claimKey, int revision,
                IReadOnlyList<MissionDeliveryLine> delivered)
            {
                Calls.Add((tx, string.Join(";", delivered)));
                if (Unreachable) throw new TimeoutException("backend unreachable");
                // The real backend answers a replay of a committed claim BEFORE the revision and reservation guards (MissionClaimService.js).
                if (Held.Contains(tx)) return Ok(tx, replay: true);
                if (RejectNext != null)
                {
                    string code = RejectNext;
                    RejectNext = null;
                    return Task.FromResult((false, default(ClaimMissionResult), new BackendError { error = code, message = code }));
                }

                if (DropNext) { DropNext = false; throw new TimeoutException("never reached the backend"); }
                Held.Add(tx);
                if (LoseNext) { LoseNext = false; throw new TimeoutException("response lost"); }
                return Ok(tx, replay: false);
            }
        }

        private sealed class Harness
        {
            public InMemoryLocalProfileRepository Repository;
            public LocalProfileStore Store;
            public RemoteMissionClaimService Service;
            public TownMissionGuildPresenter Presenter;
            public TownMissionGuildView View;
            public MissionDefinition Mission;
        }

        private Harness Build(FakeBackend backend, LocalProfileSnapshot snapshot = null, MissionDefinitionCatalog catalog = null,
            string missionId = "CON_E_005", int stashCapacity = 30, bool initializeService = true, Action<Harness> beforeService = null,
            double backoffSeconds = RemoteMissionClaimService.DefaultAutoResumeBackoffSeconds)
        {
            catalog ??= MissionCatalog;
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(Profile, LootCatalog), Is.True);
            if (snapshot == null)
            {
                snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7, Currency = 100, RemoteRevision = 4 };
                snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 0, null, "raid-000001", "Dungeon"));
                snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 1, null, "raid-000002", "Dungeon"));
                snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 2, null, "", "Town"));
            }

            Assert.That(repository.TrySave(snapshot, out _), Is.True);
            var h = new Harness { Repository = repository };
            h.Store = new LocalProfileStore(repository, Profile, lootCatalog: LootCatalog, missionCatalog: catalog, stashCapacity: stashCapacity);
            Assert.That(catalog.TryGet(missionId, out h.Mission), Is.True);
            if (h.Store.GetActiveMissions().All(m => m.MissionId != h.Mission.MissionId))
                Assert.That(h.Store.TryAcceptMission(h.Mission), Is.EqualTo(StashOperationResult.Success));

            var serviceGo = new GameObject("TestRemoteMissionClaimService");
            _created.Add(serviceGo);
            h.Service = serviceGo.AddComponent<RemoteMissionClaimService>();
            beforeService?.Invoke(h);
            if (initializeService)
            {
                h.Service.Initialize(h.Store, backend.Call,
                    () => Task.FromResult(h.Store.ReconcileRemoteState(backend.Document(), null, LootCatalog, null) == StashOperationResult.Success),
                    backoffSeconds);
            }

            var presenterGo = new GameObject("TestGuildPresenter");
            _created.Add(presenterGo);
            h.Presenter = presenterGo.AddComponent<TownMissionGuildPresenter>();
            h.Presenter.BindProfile(h.Store);
            h.Presenter.SetRemoteClaimService(h.Service);
            var viewGo = new GameObject("TestGuildView");
            _created.Add(viewGo);
            h.View = viewGo.AddComponent<TownMissionGuildView>();
            var feedback = new GameObject("Feedback").AddComponent<TMPro.TextMeshProUGUI>();
            feedback.transform.SetParent(viewGo.transform, false);
            typeof(TownMissionGuildView).GetField("_feedbackText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(h.View, feedback);
            h.Presenter.SetView(h.View);
            return h;
        }

        /// <summary>A restart: a new store, service and presenter built from the encoded save of the previous one.</summary>
        private Harness Restart(Harness previous, FakeBackend backend, bool initializeService = true, Action<Harness> beforeService = null,
            double backoffSeconds = RemoteMissionClaimService.DefaultAutoResumeBackoffSeconds)
        {
            string json = LocalProfileSaveCodec.Encode(previous.Repository.Snapshot);
            Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, LootCatalog, out LocalProfileSnapshot decoded, out _, out string error),
                Is.True, error);
            return Build(backend, decoded, initializeService: initializeService, beforeService: beforeService, backoffSeconds: backoffSeconds);
        }

        private static MissionInstanceState Instance(Harness h) => h.Store.GetActiveMissions().Single(m => m.MissionId == h.Mission.MissionId);

        private static string Delivery => $"{IronLootId}:1:Dungeon:raid-000001;{IronLootId}:1:Dungeon:raid-000002";

        // ------------------------------------------------------------------ the six scenarios, through the presenter

        [Test]
        public void A_LostResponse_Reconcile_PressClaim_ClosesTheContract_AndConsumesTheDeliveryOnce()
        {
            var backend = new FakeBackend { LoseNext = true };
            var h = Build(backend);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(backend.HoldsClaim, Is.True);
            Assert.That(h.Store.GetLoadout().Sum(i => i.Amount), Is.EqualTo(1), "The reconcile hydrated the backend loadout without the delivered iron.");
            Assert.That(Instance(h).State, Is.EqualTo(MissionState.PendienteDeReclamar), "A reconcile never reopens a contract with a pending claim.");
            Assert.That(h.Store.GetPendingClaim(h.Mission.MissionId), Is.Not.Null);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(backend.Calls.Count, Is.EqualTo(2));
            Assert.That(backend.Calls[1], Is.EqualTo(backend.Calls[0]), "Same transaction id and same stored delivery.");
            Assert.That(backend.Calls[0].delivered, Is.EqualTo(Delivery));
            var instance = Instance(h);
            Assert.That(instance.State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(instance.PendingClaim, Is.Null);
            Assert.That(instance.ClosedRotationWindowId, Is.Not.Empty);
            Assert.That(h.Store.GetLoadout().Select(i => (i.Amount, i.Origin)), Is.EqualTo(new[] { (1, "Town") }), "The delivery is consumed once.");
            Assert.That(h.Store.GetCurrency(), Is.EqualTo(130));
        }

        [Test]
        public void B_LostResponse_Restart_AutoResumes_AndClosesTheContract()
        {
            var backend = new FakeBackend { LoseNext = true };
            var first = Build(backend);
            first.Presenter.OnClaimRequested(first.Mission);
            Assert.That(Instance(first).PendingClaim, Is.Not.Null);

            MissionState afterRestartReconcile = default;
            var restarted = Restart(first, backend, beforeService: h =>
            {
                // Before anything resumes, a reconcile on the restarted profile must not reopen the contract.
                h.Store.ReconcileRemoteState(backend.Document(), null, LootCatalog, null);
                afterRestartReconcile = Instance(h).State;
            });

            Assert.That(afterRestartReconcile, Is.EqualTo(MissionState.PendienteDeReclamar), "The pending claim survives the restart and blocks the reopening.");
            Assert.That(backend.Calls.Count, Is.EqualTo(2), "The service resumed the claim on its own at startup.");
            Assert.That(backend.Calls[1], Is.EqualTo(backend.Calls[0]));
            var instance = Instance(restarted);
            Assert.That(instance.State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(instance.PendingClaim, Is.Null);
            Assert.That(restarted.Store.GetCurrency(), Is.EqualTo(130));
        }

        [Test]
        public void C_TheFirstRequestNeverReachedTheBackend_Resume_AppliesTheClaimOnce()
        {
            var backend = new FakeBackend { DropNext = true };
            var h = Build(backend);

            h.Presenter.OnClaimRequested(h.Mission);
            Assert.That(backend.HoldsClaim, Is.False);
            Assert.That(h.Store.GetPendingClaim(h.Mission.MissionId), Is.Not.Null, "An unknown outcome keeps the claim pending.");

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(backend.Calls.Select(c => c.tx).Distinct().Count(), Is.EqualTo(1));
            Assert.That(backend.Held.Count, Is.EqualTo(1), "The backend applied the claim once.");
            Assert.That(Instance(h).State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(h.Store.GetCurrency(), Is.EqualTo(130));
            Assert.That(h.Store.GetLoadout().Select(i => (i.Amount, i.Origin)), Is.EqualTo(new[] { (1, "Town") }));
        }

        [Test]
        public void D_AbandonWhileAClaimIsPending_IsBlocked()
        {
            var backend = new FakeBackend { LoseNext = true };
            var h = Build(backend);
            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(h.Store.TryAbandonMission(h.Mission.MissionId), Is.EqualTo(StashOperationResult.ClaimPending));
            h.Presenter.OnAbandonRequested(h.Mission);

            Assert.That(Instance(h).State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(h.View.FeedbackText, Does.Contain("pendiente"));
        }

        [Test]
        public void E_MissionAlreadyClaimed_ClosesTheContract_AndClearsThePendingClaim()
        {
            var backend = new FakeBackend { RejectNext = "MISSION_ALREADY_CLAIMED" };
            var h = Build(backend);

            h.Presenter.OnClaimRequested(h.Mission);

            var instance = Instance(h);
            Assert.That(instance.State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(instance.PendingClaim, Is.Null);
            Assert.That(instance.ClosedRotationWindowId, Is.Not.Empty);
            Assert.That(h.Store.GetCurrency(), Is.EqualTo(100), "No local rewards: the backend owns that claim.");
        }

        [TestCase("MISSION_DELIVERY_ITEMS_UNAVAILABLE")]
        [TestCase("VALIDATION_FAILED")]
        [TestCase("TRANSACTION_ID_REUSED")]
        public void F_ADefinitiveRejection_ClearsThePendingClaim_AndTheContractStaysClaimable(string code)
        {
            var backend = new FakeBackend { RejectNext = code };
            var h = Build(backend);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(Instance(h).PendingClaim, Is.Null);
            Assert.That(Instance(h).State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(h.Store.CanClaimMission(h.Mission, out string reason), Is.True, reason);

            // The cleared pending claim is durable: a restart does not resurrect it.
            var restarted = Restart(h, new FakeBackend());
            Assert.That(Instance(restarted).PendingClaim, Is.Null);
        }

        // ------------------------------------------------------------------ durability and resume triggers

        [Test]
        public void ThePendingClaim_IsPersistedInTheSave_AndLegacySavesLoadAsNoPendingClaim()
        {
            var backend = new FakeBackend { LoseNext = true };
            var h = Build(backend);
            h.Presenter.OnClaimRequested(h.Mission);
            var pending = Instance(h).PendingClaim;

            string json = LocalProfileSaveCodec.Encode(h.Repository.Snapshot);
            Assert.That(LocalProfileSaveCodec.TryDecode(json, Profile, LootCatalog, out LocalProfileSnapshot decoded, out _, out string error), Is.True, error);
            var restored = decoded.ActiveMissions.Single().PendingClaim;

            Assert.That(restored, Is.Not.Null);
            Assert.That((restored.TransactionId, restored.ClaimKey, restored.WindowId), Is.EqualTo((pending.TransactionId, pending.ClaimKey, pending.WindowId)));
            Assert.That(string.Join(";", restored.Delivery), Is.EqualTo(Delivery));

            var legacy = JObject.Parse(json);
            foreach (var mission in legacy["activeMissions"].Children<JObject>()) mission.Remove("pendingClaim");
            Assert.That(LocalProfileSaveCodec.TryDecode(legacy.ToString(), Profile, LootCatalog, out decoded, out _, out error), Is.True, error);
            Assert.That(decoded.ActiveMissions.Single().PendingClaim, Is.Null, "A save without the field has no pending claim.");
        }

        [Test]
        public void AResumeAfterAReconcile_HappensOnItsOwn_OnceTheBackoffHasPassed()
        {
            // The first request never reaches the backend, so the claim is pending in the save.
            var backend = new FakeBackend { DropNext = true };
            var first = Build(backend);
            first.Presenter.OnClaimRequested(first.Mission);
            Assert.That(backend.HoldsClaim, Is.False);

            // The restarted service tries at startup but the backend is unreachable: the claim stays pending and the resume backs off
            // (the backoff is injected, not a global).
            backend.Unreachable = true;
            var restarted = Restart(first, backend, backoffSeconds: 0);
            Assert.That(Instance(restarted).State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(Instance(restarted).PendingClaim, Is.Not.Null);

            backend.Unreachable = false;
            restarted.Store.ReconcileRemoteState(backend.Document(), null, LootCatalog, null);

            Assert.That(Instance(restarted).State, Is.EqualTo(MissionState.Reclamada), "A reconcile triggers the resume.");
            Assert.That(backend.Held.Count, Is.EqualTo(1));
        }

        [Test]
        public void ThePresenter_ShowsAPendingConfirmationState_InSpanish_AndNeverGatesTheClaimOnLocalPossession()
        {
            var backend = new FakeBackend { LoseNext = true };
            var h = Build(backend);
            h.Presenter.OnClaimRequested(h.Mission);
            Assert.That(h.Store.CanClaimMission(h.Mission, out _), Is.False, "The delivered units are gone locally, so the plain check fails.");

            h.Presenter.OnMissionSelected(h.Mission);

            Assert.That(h.View.FeedbackText, Does.Contain("pendiente de confirmación"));
        }

        // ------------------------------------------------------------------ N6, N7

        [Test]
        public void N6_ABackendConfirmedClaim_AlwaysCloses_EvenIfADeferredRewardCannotBeAdmitted()
        {
            var catalog = ItemRewardCatalog(out _);
            var backend = new FakeBackend { LoseNext = true };
            var h = Build(backend, catalog: catalog, missionId: "CON_ITEM_REWARD", stashCapacity: 1);
            h.Presenter.OnClaimRequested(h.Mission);
            // Meanwhile Loadout and Stash fill up: the deferred item reward cannot be admitted any more.
            backend.LoadoutOverride = Enumerable.Range(0, LocalProfileSnapshot.MaxLoadoutSlots)
                .Select(slot => new InventoryItemData { slot = slot, lootId = "CON_HEALTH_POTION", amount = 1, origin = "town", expeditionId = "" })
                .ToArray();
            backend.Stash = new[] { new InventoryItemData { slot = 0, lootId = "CON_HEALTH_POTION", amount = 1, origin = "town", expeditionId = "" } };
            h.Store.ReconcileRemoteState(backend.Document(), null, LootCatalog, null);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(Instance(h).State, Is.EqualTo(MissionState.Reclamada), "It never stays pending forever.");
            Assert.That(Instance(h).PendingClaim, Is.Null);
            Assert.That(h.View.FeedbackText, Does.Contain("Alijo"));
        }

        [Test]
        public void N7_ADeliveryClaimIsRejectedLocally_WhileAnExtractionCommitIsPending()
        {
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7, Currency = 100, RemoteRevision = 4 };
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 0, null, "raid-000001", "Dungeon"));
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 1, null, "raid-000002", "Dungeon"));
            Assert.That(MissionCatalog.TryGet("CON_E_005", out MissionDefinition mission), Is.True);
            snapshot.ActiveMissions.Add(new MissionInstanceState(mission.MissionId, MissionState.PendienteDeReclamar));
            snapshot.PendingExtractionCommit = new PendingExtractionCommit(
                new ExtractionReceipt("raid-000009", Profile, 1), Array.Empty<StashItem>(), new PreparedEquipmentLoadout(), 0, 1);
            var backend = new FakeBackend();
            var h = Build(backend, snapshot);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(backend.Calls, Is.Empty, "No request leaves while the extraction commit is unconfirmed.");
            Assert.That(h.Store.GetPendingClaim(h.Mission.MissionId), Is.Null);
            Assert.That(h.View.FeedbackText, Does.Contain("extracción"));
        }

        [Test]
        public void N7_TheClaimHydrationKeepsTheCurrentRequiresEquipmentHydration()
        {
            var snapshot = new LocalProfileSnapshot { ProfileId = Profile, InventorySchemaVersion = 7, Currency = 100, RemoteRevision = 4, RequiresEquipmentHydration = true };
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 0, null, "raid-000001", "Dungeon"));
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 1, null, "raid-000002", "Dungeon"));
            snapshot.Loadout.Add(new StashItem(new LootId(IronLootId), 1, 2, null, "", "Town"));
            var h = Build(new FakeBackend(), snapshot);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(Instance(h).State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(h.Store.RequiresEquipmentHydration, Is.True, "The claim never decides that the equipment is hydrated.");
        }

        // ------------------------------------------------------------------ I2, cheap part

        [Test]
        public void Fold_CountsAGemAggregateAsOneSlotPerUnit_LikeTheBackend()
        {
            var gem = new LootId("GEM_FORTITUDE_FRAGMENT");
            var items = new List<StashItem>();
            for (int i = 0; i < 26; i++) items.Add(new StashItem(new LootId($"item_{i}"), 1, -1, null, "raid-000700", "Dungeon"));
            items.Add(new StashItem(gem, 3, -1));
            items.Add(new StashItem(new LootId(IronLootId), 1, -1, null, "", "Town"));
            items.Add(new StashItem(new LootId(IronLootId), 2, -1, null, "raid-000700", "Dungeon"));

            Assert.That(ProfileInventoryRules.TryFoldProvenanceSplits(items, 30, out List<StashItem> folded, "raid-000700", id => id == gem), Is.True);

            var iron = folded.Where(i => i.LootId.Value == IronLootId).ToArray();
            Assert.That(iron.Select(i => (i.Amount, i.Origin)), Is.EqualTo(new[] { (3, "Town") }),
                "26 lootIds, 3 gem units and the Town iron fill the 30 slots: the raid iron folds into Town and Dungeon is 0.");
        }


        // ------------------------------------------------------------------ N8: a resume never wipes a pending raid reservation

        private static void ReserveRaid(Harness h, FakeBackend backend)
        {
            Assert.That(h.Store.TryCreateLoadoutReservation("res-1", out _), Is.EqualTo(StashOperationResult.Success));
            backend.Reserved = true; // the backend loadout no longer holds the reserved units either
            Assert.That(h.Store.PendingReservation, Is.Not.Null);
        }

        [Test]
        public void N8_WhileARaidReservationIsPending_NoResumeFires_AndTheReservationIsIntact_UntilItClears()
        {
            var backend = new FakeBackend { LoseNext = true, WithEquipment = true };
            var h = Build(backend, backoffSeconds: 0);
            h.Presenter.OnClaimRequested(h.Mission);          // lost response; the reconcile hydrated the backend loadout and sword
            Assert.That(Instance(h).PendingClaim, Is.Not.Null);
            ReserveRaid(h, backend);
            int calls = backend.Calls.Count;

            h.Store.SetRemoteRevision(20);
            h.Store.SetRemoteRevision(21);

            Assert.That(backend.Calls.Count, Is.EqualTo(calls), "No automatic resume while the reservation is pending.");
            Assert.That(h.Store.PendingReservation?.ReservationId, Is.EqualTo("res-1"), "The reservation is intact.");
            Assert.That(Instance(h).PendingClaim, Is.Not.Null);
            Assert.That(Instance(h).State, Is.EqualTo(MissionState.PendienteDeReclamar));

            backend.Reserved = false;
            Assert.That(h.Store.TryRollbackLoadoutReservation("res-1"), Is.EqualTo(StashOperationResult.Success));

            Assert.That(backend.Calls.Count, Is.EqualTo(calls + 1), "The first commit after the reservation clears resumes the claim.");
            Assert.That(Instance(h).State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(Instance(h).PendingClaim, Is.Null);
            Assert.That(h.Store.PendingReservation, Is.Null);
        }

        [Test]
        public void N8_RestartWithAPendingClaimAndAReservation_DoesNotResumeAtStartup_AndKeepsTheReservation()
        {
            var backend = new FakeBackend { LoseNext = true, WithEquipment = true };
            var h = Build(backend, backoffSeconds: 0);
            h.Presenter.OnClaimRequested(h.Mission);
            ReserveRaid(h, backend);
            int calls = backend.Calls.Count;

            var restarted = Restart(h, backend, backoffSeconds: 0);

            Assert.That(backend.Calls.Count, Is.EqualTo(calls), "No startup resume while a reservation is pending.");
            Assert.That(restarted.Store.PendingReservation?.ReservationId, Is.EqualTo("res-1"));
            Assert.That(Instance(restarted).PendingClaim, Is.Not.Null);
            Assert.That(Instance(restarted).State, Is.EqualTo(MissionState.PendienteDeReclamar));
        }

        [Test]
        public void N8_AManualResumeWithAReservation_ClosesTheContract_AndCarriesTheLocalReservationOver()
        {
            var backend = new FakeBackend { LoseNext = true, WithEquipment = true };
            var h = Build(backend);
            h.Presenter.OnClaimRequested(h.Mission);
            ReserveRaid(h, backend);

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(Instance(h).State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(h.Store.PendingReservation?.ReservationId, Is.EqualTo("res-1"), "The replay hydration never wipes the local reservation.");
            Assert.That(h.Store.GetLoadout(), Is.Empty, "The replay lists are coherent with the reservation: the reserved units are not in the loadout.");
        }

        [TestCase("REVISION_CONFLICT")]
        [TestCase("RESERVATION_PENDING")]
        public void N8_AReplayOfACommittedClaim_IsAnsweredBeforeTheRevisionAndReservationGuards(string guard)
        {
            var backend = new FakeBackend { LoseNext = true };
            var h = Build(backend);
            h.Presenter.OnClaimRequested(h.Mission);
            backend.RejectNext = guard;

            h.Presenter.OnClaimRequested(h.Mission);

            Assert.That(Instance(h).State, Is.EqualTo(MissionState.Reclamada), "The backend replays before its guards, so the claim still completes.");
            Assert.That(backend.Calls[1].tx, Is.EqualTo(backend.Calls[0].tx));
            Assert.That(backend.RejectNext, Is.EqualTo(guard), "The guard was never reached.");
        }

        private MissionDefinitionCatalog ItemRewardCatalog(out MissionDefinition mission)
        {
            mission = ScriptableObject.CreateInstance<MissionDefinition>();
            _created.Add(mission);
            typeof(MissionDefinition).GetField("_id", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(mission, "CON_ITEM_REWARD");
            mission.Title = "Contrato con recompensa";
            mission.RankRequired = MissionRank.E;
            mission.Phases = new List<PhaseDefinition>
            {
                new PhaseDefinition { Objectives = new List<ObjectiveDefinition>
                {
                    new ObjectiveDefinition { Family = ObjectiveFamily.Obtencion, Condition = new ObjectiveCondition { TargetId = IronLootId, RequiredAmount = 2 } }
                } }
            };
            mission.Rewards = new List<RewardDefinition>
            {
                new RewardDefinition { Type = RewardDefinition.RewardType.Gold, Amount = 10 },
                new RewardDefinition { Type = RewardDefinition.RewardType.Item, ReferenceId = "RES_WITHERED_BONE", Amount = 3 }
            };
            var catalog = ScriptableObject.CreateInstance<MissionDefinitionCatalog>();
            _created.Add(catalog);
            typeof(MissionDefinitionCatalog).GetField("_definitions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(catalog, new List<MissionDefinition> { mission });
            return catalog;
        }
    }
}
