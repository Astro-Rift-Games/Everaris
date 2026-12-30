using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    public sealed class DailyContractRepeatAndAbandonTests
    {
        private readonly List<UnityEngine.Object> _createdObjects = new();

        private sealed class FakeMissionClock : IMissionClock
        {
            public DateTimeOffset UtcNow { get; set; }

            public FakeMissionClock(DateTimeOffset initialUtc)
            {
                UtcNow = initialUtc;
            }
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
                }
            }
            _createdObjects.Clear();
        }

        [Test]
        public void DailyContract_WhenClaimed_IsBlockedInCurrentRotation_AndAvailableAgainNextRotation()
        {
            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var catalog = CreateCatalog(
                CreateMission("CON_E_001", MissionType.Normal, MissionRank.E),
                CreateMission("CON_E_002", MissionType.Normal, MissionRank.E));
            var store = CreateStore("test-claim-repeat", catalog, clock);

            Assert.That(catalog.TryGet("CON_E_001", out var m1), Is.True);
            var view = CreatePresenterWithView(store, catalog, out var presenter);

            // Day 1: accept, complete and claim CON_E_001
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(m1), Is.EqualTo(StashOperationResult.Success));

            // Same rotation: must not appear in Available and cannot be accepted again
            view.SetTab(GuildViewTab.Available);
            presenter.Refresh();
            Assert.That(view.DisplayedMissionCount, Is.EqualTo(1), "Claimed daily contract must stay hidden during current rotation.");
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.BlockedInCurrentRotation),
                "Claimed daily contract must not be accepted again in the same rotation.");

            // Next rotation: offered again, visible in Available and acceptable cleanly
            clock.UtcNow = new DateTimeOffset(2026, 12, 8, 0, 5, 0, TimeSpan.Zero);
            presenter.Refresh();
            Assert.That(view.DisplayedMissionCount, Is.EqualTo(2), "Claimed daily contract must return to Available in the next rotation.");
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success),
                "Claimed daily contract must be acceptable again in a subsequent rotation.");

            var instance = store.GetActiveMissions().FirstOrDefault(m => m.MissionId == m1.MissionId);
            Assert.That(instance, Is.Not.Null);
            Assert.That(instance.State, Is.EqualTo(MissionState.Activa));
            Assert.That(instance.ObjectiveProgress.Count, Is.EqualTo(0), "Reaccepted daily contract must start fresh with 0 progress.");
        }

        [Test]
        public void DailyContract_WhenAbandoned_CannotBeReacceptedInSameRotation_AndReturnsNextRotation()
        {
            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero));
            var catalog = CreateCatalog(
                CreateMission("CON_E_001", MissionType.Normal, MissionRank.E, requiredAmount: 5),
                CreateMission("CON_E_002", MissionType.Normal, MissionRank.E, requiredAmount: 3));
            var store = CreateStore("test-abandon-lock", catalog, clock);

            Assert.That(catalog.TryGet("CON_E_001", out var m1), Is.True);
            Assert.That(catalog.TryGet("CON_E_002", out var m2), Is.True);
            var view = CreatePresenterWithView(store, catalog, out var presenter);

            // Accept m1 and make partial progress (2/5)
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 2, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));

            // Accept m2 (active contract whose progress must remain untouched: 1/3; m1 becomes 3/5, still Activa)
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));

            // Abandon m1 -> progress cleared, blocked for remainder of current rotation
            Assert.That(store.TryAbandonMission(m1.MissionId), Is.EqualTo(StashOperationResult.Success));
            var abandonedState = store.GetActiveMissions().First(m => m.MissionId == m1.MissionId);
            Assert.That(abandonedState.State, Is.EqualTo(MissionState.Abandonada));
            Assert.That(abandonedState.ObjectiveProgress.Count, Is.EqualTo(0), "Abandoning must clear all objective progress.");

            view.SetTab(GuildViewTab.Available);
            presenter.Refresh();
            Assert.That(view.DisplayedMissionCount, Is.EqualTo(0), "Abandoned daily contract must not be offered in Available during same rotation.");
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.BlockedInCurrentRotation),
                "Doc 12 §9.1/§16: abandoned daily contract cannot be reaccepted in the same rotation.");

            // m2 active contract keeps its progress untouched
            var activeM2 = store.GetActiveMissions().First(m => m.MissionId == m2.MissionId);
            Assert.That(activeM2.State, Is.EqualTo(MissionState.Activa));
            Assert.That(activeM2.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));

            // Next rotation: m1 can reappear and be accepted from 0
            clock.UtcNow = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
            presenter.Refresh();
            Assert.That(view.DisplayedMissionCount, Is.EqualTo(1), "Abandoned daily contract must become available again in the next rotation.");
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
        }

        [Test]
        public void UniqueMission_PreservesOwnRules_ClaimedStaysBlocked_AbandonedReacceptableSameRotation()
        {
            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
            var uniqueClaimed = CreateMission("UNI_001", MissionType.Unica, MissionRank.E);
            var uniqueAbandoned = CreateMission("UNI_002", MissionType.Unica, MissionRank.E);
            var catalog = CreateCatalog(uniqueClaimed, uniqueAbandoned);
            var store = CreateStore("test-unique-rules", catalog, clock);

            // Unique claimed stays blocked even in next rotation
            Assert.That(store.TryAcceptMission(uniqueClaimed), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(uniqueClaimed), Is.EqualTo(StashOperationResult.Success));

            // Unique abandoned CAN be reaccepted in the same rotation (Doc 12 §9.1, §12.2)
            Assert.That(store.TryAcceptMission(uniqueAbandoned), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAbandonMission(uniqueAbandoned.MissionId), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(uniqueAbandoned), Is.EqualTo(StashOperationResult.Success),
                "Doc 12 §9.1: an abandoned unique mission can be reaccepted immediately.");

            clock.UtcNow = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
            Assert.That(store.TryAcceptMission(uniqueClaimed), Is.EqualTo(StashOperationResult.AlreadyApplied),
                "Doc 12 §12.2: a claimed unique mission can never be repeated.");
        }

        [TestCase(MissionState.Reclamada)]
        [TestCase(MissionState.Abandonada)]
        public void LegacyClosedDaily_WithoutWindow_StaysBlockedInLoadedRotation_AndFreesUpNextRotation(MissionState closedState)
        {
            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var catalog = CreateCatalog(
                CreateMission("CON_E_001", MissionType.Normal, MissionRank.E),
                CreateMission("CON_E_002", MissionType.Normal, MissionRank.E));
            Assert.That(catalog.TryGet("CON_E_001", out var legacy), Is.True);
            var store = CreateStoreWithSnapshot(
                "test-legacy-daily",
                catalog,
                clock,
                snapshot => snapshot.ActiveMissions.Add(new MissionInstanceState(legacy.MissionId, closedState)));
            var view = CreatePresenterWithView(store, catalog, out var presenter);

            // Loaded in rotation 12-07: a daily closed before the window existed must not be re-acceptable now.
            view.SetTab(GuildViewTab.Available);
            presenter.Refresh();
            Assert.That(view.DisplayedMissionCount, Is.EqualTo(1), "Only CON_E_002 is offered; the legacy closed daily stays hidden.");
            Assert.That(store.TryAcceptMission(legacy), Is.EqualTo(StashOperationResult.BlockedInCurrentRotation));
            Assert.That(store.GetActiveMissions().First(m => m.MissionId == legacy.MissionId).ClosedRotationWindowId,
                Is.EqualTo(store.GetCurrentDailyRotationWindow().WindowId),
                "The store stamps the rotation in which the legacy save was loaded.");

            // Next rotation: it becomes available again.
            clock.UtcNow = new DateTimeOffset(2026, 12, 8, 0, 5, 0, TimeSpan.Zero);
            presenter.Refresh();
            Assert.That(view.DisplayedMissionCount, Is.EqualTo(2));
            Assert.That(store.TryAcceptMission(legacy), Is.EqualTo(StashOperationResult.Success));
        }

        [Test]
        public void WeeklyContract_WhenClaimed_CannotBeReaccepted_EvenInLaterRotations()
        {
            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var weekly = CreateMission("WEEK_001", MissionType.Semanal, MissionRank.E);
            var catalog = CreateCatalog(weekly);
            var store = CreateStore("test-weekly-claimed", catalog, clock);

            Assert.That(store.EnsureWeeklyMissionsCurrent(catalog), Is.True);
            Assert.That(store.TryAcceptMission(weekly), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(weekly), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.TryAcceptMission(weekly), Is.EqualTo(StashOperationResult.InvalidInventory));

            clock.UtcNow = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
            store.EnsureWeeklyMissionsCurrent(catalog);
            Assert.That(store.TryAcceptMission(weekly), Is.EqualTo(StashOperationResult.InvalidInventory));

            var claimedInstance = store.GetActiveMissions().Single(m => m.MissionId == weekly.MissionId);
            Assert.That(claimedInstance.State, Is.EqualTo(MissionState.Reclamada));
            Assert.That(
                MissionLifecycleRules.IsBlockedInCurrentRotation(
                    MissionType.Semanal,
                    claimedInstance,
                    store.GetCurrentDailyRotationWindow().WindowId),
                Is.True,
                "A weekly stays closed beyond the daily window: there is no daily re-open rule for claimed weeklies.");
        }

        [Test]
        public void Presenter_OnAcceptRequested_ForBlockedContract_ShowsSpecificRotationMessage()
        {
            var clock = new FakeMissionClock(new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero));
            var catalog = CreateCatalog(CreateMission("CON_E_001", MissionType.Normal, MissionRank.E));
            var store = CreateStore("test-blocked-message", catalog, clock);
            Assert.That(catalog.TryGet("CON_E_001", out var mission), Is.True);
            var view = CreatePresenterWithView(store, catalog, out var presenter);

            Assert.That(store.TryAcceptMission(mission), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAbandonMission(mission.MissionId), Is.EqualTo(StashOperationResult.Success));

            presenter.OnAcceptRequested(mission);

            Assert.That(view.FeedbackText, Does.Contain("próxima rotación"),
                "The guild UI is in Spanish; the rotation block must read like the other guild messages.");
            Assert.That(view.FeedbackText, Does.Not.Contain(nameof(StashOperationResult.InvalidInventory)));
            Assert.That(view.FeedbackText, Does.Not.Contain(nameof(StashOperationResult.BlockedInCurrentRotation)),
                "The player must see a readable sentence, not the enum name.");
        }

        [Test]
        public void SaveCodec_RoundTripsClosedRotationWindowId_AndHandlesLegacyWithoutField()
        {
            var profileId = new ProfileId("test-closed-window-codec");
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            var snapshot = new LocalProfileSnapshot { ProfileId = profileId };
            var instance = new MissionInstanceState(new MissionId("CON_E_001"), MissionState.Reclamada, "2026-12-07T00:00Z");
            snapshot.ActiveMissions.Add(instance);

            string encoded = LocalProfileSaveCodec.Encode(snapshot);
            Assert.That(encoded, Does.Contain("2026-12-07T00:00Z"));
            Assert.That(LocalProfileSaveCodec.TryDecode(encoded, profileId, lootCatalog, out var decoded, out _, out string err), Is.True, err);
            Assert.That(decoded.ActiveMissions[0].ClosedRotationWindowId, Is.EqualTo("2026-12-07T00:00Z"));

            // Legacy JSON without closedRotationWindowId decodes cleanly and is not blocked in current rotation
            var jObj = Newtonsoft.Json.Linq.JObject.Parse(encoded);
            ((Newtonsoft.Json.Linq.JObject)jObj["activeMissions"][0]).Remove("closedRotationWindowId");
            Assert.That(LocalProfileSaveCodec.TryDecode(jObj.ToString(), profileId, lootCatalog, out var legacyDecoded, out _, out string legacyErr), Is.True, legacyErr);
            Assert.That(legacyDecoded.ActiveMissions[0].ClosedRotationWindowId, Is.Empty);
            Assert.That(MissionLifecycleRules.IsBlockedInCurrentRotation(
                MissionType.Normal, legacyDecoded.ActiveMissions[0], "2026-12-07T00:00Z"), Is.True,
                "A closed daily without a window is blocked until the store stamps it with the rotation in which the save was loaded.");
        }

        private TownMissionGuildView CreatePresenterWithView(
            LocalProfileStore store,
            MissionDefinitionCatalog catalog,
            out TownMissionGuildPresenter presenter)
        {
            var presenterGo = Track(new GameObject("TestPresenter"));
            presenter = presenterGo.AddComponent<TownMissionGuildPresenter>();
            typeof(TownMissionGuildPresenter)
                .GetField("_missionCatalog", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(presenter, catalog);
            presenter.BindProfile(store);

            var viewGo = Track(new GameObject("TestView"));
            var view = viewGo.AddComponent<TownMissionGuildView>();
            var entryContainerGo = new GameObject("EntryContainer");
            entryContainerGo.transform.SetParent(viewGo.transform, false);
            typeof(TownMissionGuildView)
                .GetField("_entryContainer", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(view, entryContainerGo.transform);

            var feedback = new GameObject("Feedback").AddComponent<TMPro.TextMeshProUGUI>();
            feedback.transform.SetParent(viewGo.transform, false);
            typeof(TownMissionGuildView)
                .GetField("_feedbackText", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(view, feedback);

            presenter.SetView(view);
            return view;
        }

        private LocalProfileStore CreateStore(string profileKey, MissionDefinitionCatalog catalog, IMissionClock clock)
        {
            return CreateStoreWithSnapshot(profileKey, catalog, clock, null);
        }

        private LocalProfileStore CreateStoreWithSnapshot(
            string profileKey,
            MissionDefinitionCatalog catalog,
            IMissionClock clock,
            Action<LocalProfileSnapshot> configureSnapshot)
        {
            var profileId = new ProfileId(profileKey);
            var repository = new InMemoryLocalProfileRepository();
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            repository.Initialize(profileId, lootCatalog);
            var initialSnapshot = new LocalProfileSnapshot { ProfileId = profileId };
            configureSnapshot?.Invoke(initialSnapshot);
            repository.TrySave(initialSnapshot, out _);

            return new LocalProfileStore(
                repository,
                profileId,
                lootCatalog: lootCatalog,
                missionCatalog: catalog,
                missionClock: clock);
        }

        private MissionDefinitionCatalog CreateCatalog(params MissionDefinition[] definitions)
        {
            var catalog = Track(ScriptableObject.CreateInstance<MissionDefinitionCatalog>());
            typeof(MissionDefinitionCatalog)
                .GetField("_definitions", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(catalog, definitions.ToList());
            return catalog;
        }

        private MissionDefinition CreateMission(string id, MissionType type, MissionRank rank, int requiredAmount = 1)
        {
            var def = Track(ScriptableObject.CreateInstance<MissionDefinition>());
            typeof(MissionDefinition)
                .GetField("_id", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(def, id);
            def.Title = $"Mission {id}";
            def.Type = type;
            def.RankRequired = rank;
            def.Phases = new List<PhaseDefinition>
            {
                new PhaseDefinition
                {
                    Objectives = new List<ObjectiveDefinition>
                    {
                        new ObjectiveDefinition
                        {
                            Family = ObjectiveFamily.EliminacionPvE,
                            Condition = new ObjectiveCondition { RequiredAmount = requiredAmount }
                        }
                    }
                }
            };
            def.Rewards = new List<RewardDefinition>
            {
                new RewardDefinition { Type = RewardDefinition.RewardType.GuildReputation, Amount = 5 }
            };
            return def;
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _createdObjects.Add(obj);
            return obj;
        }
    }
}
