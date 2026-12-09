using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    public sealed class WeeklyMissionLifecycleTests
    {
        private readonly List<UnityEngine.Object> _created = new();

        private sealed class FakeMissionClock : IMissionClock
        {
            public DateTimeOffset UtcNow { get; set; }
            public FakeMissionClock(DateTimeOffset initial) => UtcNow = initial;
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null) UnityEngine.Object.DestroyImmediate(_created[i]);
            }
            _created.Clear();
        }

        private MissionDefinition CreateMission(
            string id,
            MissionType type,
            ObjectiveFamily family,
            string targetId,
            int requiredAmount,
            int gold = 100,
            string gemSpec = null)
        {
            var def = ScriptableObject.CreateInstance<MissionDefinition>();
            typeof(MissionDefinition)
                .GetField("_id", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(def, id);
            def.Title = $"Title {id}";
            def.Type = type;
            def.RankRequired = MissionRank.E;
            def.Phases.Add(new PhaseDefinition
            {
                Objectives = new List<ObjectiveDefinition>
                {
                    new ObjectiveDefinition
                    {
                        Family = family,
                        Condition = new ObjectiveCondition
                        {
                            TargetId = targetId,
                            ZoneId = string.Empty,
                            RequiredAmount = requiredAmount
                        }
                    }
                }
            });
            def.Rewards.Add(new RewardDefinition { Type = RewardDefinition.RewardType.Gold, Amount = gold });
            if (!string.IsNullOrEmpty(gemSpec))
            {
                def.Rewards.Add(new RewardDefinition
                {
                    Type = RewardDefinition.RewardType.RandomGem,
                    Amount = 1,
                    ReferenceId = gemSpec
                });
            }
            _created.Add(def);
            return def;
        }

        private (LocalProfileStore store, InMemoryLocalProfileRepository repo, FakeMissionClock clock, MissionDefinitionCatalog catalog, List<MissionDefinition> normals) CreateRig(
            DateTimeOffset initialTime,
            int stashCapacity = 60)
        {
            var definitions = new List<MissionDefinition>
            {
                CreateMission("SEM_001", MissionType.Semanal, ObjectiveFamily.EliminacionPvE, "", 15, 120),
                CreateMission("SEM_002", MissionType.Semanal, ObjectiveFamily.Extraccion, "", 3, 150, "conventional:SHARD"),
                CreateMission("SEM_003", MissionType.Semanal, ObjectiveFamily.Exploracion, "", 5, 100),
                CreateMission("SEM_004", MissionType.Semanal, ObjectiveFamily.Interaccion, "", 6, 110, "conventional:FRAGMENT"),
                CreateMission("SEM_005", MissionType.Semanal, ObjectiveFamily.EliminacionPvE, "", 5, 200, "elemental:SHARD"),
                CreateMission("SEM_006", MissionType.Semanal, ObjectiveFamily.ActividadPueblo, TownMissionActivityTargets.Trade, 2, 90),
                CreateMission("SEM_007", MissionType.Semanal, ObjectiveFamily.ActividadPueblo, TownMissionActivityTargets.Upgrade, 2, 130, "conventional:FRAGMENT"),
                CreateMission("SEM_008", MissionType.Semanal, ObjectiveFamily.ActividadPueblo, TownMissionActivityTargets.GemOperation, 2, 140, "conventional:SHARD"),
                CreateMission("SEM_009", MissionType.Semanal, ObjectiveFamily.ActividadPueblo, TownMissionActivityTargets.GemFusion, 1, 160, "elemental:FRAGMENT")
            };

            var normals = new List<MissionDefinition>();
            for (int i = 1; i <= 4; i++)
            {
                var n = CreateMission($"CON_N_{i:D2}", MissionType.Normal, ObjectiveFamily.EliminacionPvE, "", 3, 25);
                definitions.Add(n);
                normals.Add(n);
            }

            var catalog = ScriptableObject.CreateInstance<MissionDefinitionCatalog>();
            typeof(MissionDefinitionCatalog)
                .GetField("_definitions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(catalog, definitions);
            _created.Add(catalog);

            var lootCatalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(lootCatalog);

            var repo = new InMemoryLocalProfileRepository();
            var profileId = new ProfileId("weekly-lifecycle-test");
            Assert.That(repo.Initialize(profileId, lootCatalog), Is.True);
            Assert.That(repo.TrySave(new LocalProfileSnapshot { ProfileId = profileId }, out _), Is.True);

            var clock = new FakeMissionClock(initialTime);
            var store = new LocalProfileStore(
                repo,
                profileId,
                lootCatalog: lootCatalog,
                missionCatalog: catalog,
                stashCapacity: stashCapacity,
                missionClock: clock);

            return (store, repo, clock, catalog, normals);
        }

        [Test]
        public void AutoActivation_ActivatesSevenWeeklies_NeverConsumesThreeNormalContractSlots()
        {
            var (store, _, _, _, normals) = CreateRig(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

            Assert.That(store.EnsureWeeklyMissionsCurrent(), Is.True);
            IReadOnlyList<MissionDefinition> weeklyDefs = store.GetWeeklyMissions();
            Assert.That(weeklyDefs.Count, Is.EqualTo(7));
            Assert.That(store.GetActiveMissions().Count(m => m.State == MissionState.Activa), Is.EqualTo(7));
            Assert.That(store.CountOccupiedContractSlots(), Is.EqualTo(0));

            // Player with 7 active weeklies can still accept 3 normal contracts; 4th is blocked
            Assert.That(store.TryAcceptMission(normals[0]), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(normals[1]), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(normals[2]), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.CountOccupiedContractSlots(), Is.EqualTo(3));
            Assert.That(store.TryAcceptMission(normals[3]), Is.EqualTo(StashOperationResult.PersistenceFailed));

            // Weeklies cannot be manually accepted or abandoned
            Assert.That(store.TryAcceptMission(weeklyDefs[0]), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(store.TryAbandonMission(weeklyDefs[0].MissionId), Is.EqualTo(StashOperationResult.InvalidInventory));
        }

        [Test]
        public void Progress_AppliesSimultaneouslyAcrossDungeonAndTown_Deduplicates_AndClamps()
        {
            var (store, _, _, _, normals) = CreateRig(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
            store.EnsureWeeklyMissionsCurrent();
            store.TryAcceptMission(normals[0]); // EliminacionPvE (req 3) alongside SEM_005 (EliminacionPvE req 5)

            // Dungeon event advances normal + weekly EliminacionPvE simultaneously
            store.TryApplyMissionProgress(new MissionContributionEvent(
                ObjectiveFamily.EliminacionPvE, 10, store.ProfileId, "", "Catacombs", false, "dungeon-kill-1"));

            // Duplicate EventId must be ignored idempotently
            store.TryApplyMissionProgress(new MissionContributionEvent(
                ObjectiveFamily.EliminacionPvE, 10, store.ProfileId, "", "Catacombs", false, "dungeon-kill-1"));

            var sem5 = store.GetActiveMissions().First(m => m.MissionId.Value == "SEM_005");
            var con1 = store.GetActiveMissions().First(m => m.MissionId.Value == normals[0].Id);
            Assert.That(sem5.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(5), "Weekly must clamp to RequiredAmount without overflow.");
            Assert.That(sem5.State, Is.EqualTo(MissionState.PendienteDeReclamar));
            Assert.That(con1.State, Is.EqualTo(MissionState.PendienteDeReclamar));

            // Town activities advance weekly Town missions (SEM_006 Trade, SEM_007 Upgrade, SEM_008 GemOp, SEM_009 GemFusion)
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.Trade, "trade-1");
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.Upgrade, "upg-1");
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.GemOperation, "gemop-1");
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.GemFusion, "gemfuse-1");

            var sem6 = store.GetActiveMissions().First(m => m.MissionId.Value == "SEM_006");
            var sem7 = store.GetActiveMissions().First(m => m.MissionId.Value == "SEM_007");
            var sem8 = store.GetActiveMissions().First(m => m.MissionId.Value == "SEM_008");
            var sem9 = store.GetActiveMissions().First(m => m.MissionId.Value == "SEM_009");

            Assert.That(sem6.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));
            Assert.That(sem7.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));
            Assert.That(sem8.ObjectiveProgress[0].CurrentAmount, Is.EqualTo(1));
            Assert.That(sem9.State, Is.EqualTo(MissionState.PendienteDeReclamar));
        }

        [Test]
        public void Expiration_BlocksLateClaimAndProgress_LosesProgressAndRewardOnRollover()
        {
            var (store, _, clock, catalog, _) = CreateRig(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
            store.EnsureWeeklyMissionsCurrent();

            // Leave SEM_006 incomplete (1/2) and SEM_009 completed-unclaimed (PendienteDeReclamar)
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.Trade, "trade-c1");
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.GemFusion, "fuse-c1");
            Assert.That(catalog.TryGet("SEM_009", out var sem9Def), Is.True);

            // Advance clock to exact global Monday reset boundary
            clock.UtcNow = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

            // Attempt to claim completed-but-unclaimed SEM_009 after expiry fails
            Assert.That(store.CanClaimMission(sem9Def, out string failReason), Is.False);
            Assert.That(failReason, Does.Contain("expiró"));
            Assert.That(store.TryClaimMission(sem9Def), Is.EqualTo(StashOperationResult.InvalidInventory));

            // Applying new event rolls cycle first cleanly so expired progress & unclaimed rewards are lost
            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.Trade, "trade-c2");

            WeeklyMissionRotationState rotation = store.GetWeeklyRotationState();
            Assert.That(rotation.RotationWindowId, Is.EqualTo("2026-12-14T00:00Z"));
            Assert.That(rotation.ExpiredHistory.Any(e => e.MissionId.Value == "SEM_006" && e.PreviousState == MissionState.Activa), Is.True);
            Assert.That(rotation.ExpiredHistory.Any(e => e.MissionId.Value == "SEM_009" && e.PreviousState == MissionState.PendienteDeReclamar), Is.True);
        }

        [Test]
        public void RandomGemClaim_ValidatesLoadoutCapacity_GrantsGem_AndPersistsCodecRoundTrip()
        {
            var (store, repo, _, catalog, _) = CreateRig(
                new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
                stashCapacity: 2);
            store.EnsureWeeklyMissionsCurrent();
            Assert.That(catalog.TryGet("SEM_009", out var sem9Def), Is.True);

            TownMissionProgressReporter.TryReportTownActivity(store, TownMissionActivityTargets.GemFusion, "fuse-1");

            // Fill Loadout capacity (30) while leaving Stash empty -> CanClaimMission & TryClaimMissionWithAuthority reject cleanly
            var fullLoadout = repo.Snapshot.Clone();
            fullLoadout.Stash.Clear();
            for (int slot = 0; slot < LocalProfileSnapshot.MaxLoadoutSlots; slot++)
            {
                fullLoadout.Loadout.Add(new StashItem(new LootId($"FILLER_{slot:D2}"), 1, slot));
            }
            Assert.That(repo.TrySave(fullLoadout, out _), Is.True);

            Assert.That(store.CanClaimMission(sem9Def, out string reason), Is.False);
            Assert.That(reason, Does.Contain("Inventario"));
            Assert.That(store.TryClaimMissionWithAuthority(sem9Def, 160, 1), Is.EqualTo(StashOperationResult.InventoryFull));
            Assert.That(store.GetCurrency(), Is.EqualTo(0));
            Assert.That(store.GetActiveMissions().First(m => m.MissionId.Value == "SEM_009").State, Is.EqualTo(MissionState.PendienteDeReclamar));

            // Free 1 slot in Loadout (29 items) and fill Stash completely -> Claim with authoritative granted gem succeeds into Loadout
            var loadoutWithSpaceAndFullStash = repo.Snapshot.Clone();
            loadoutWithSpaceAndFullStash.Loadout.RemoveAt(LocalProfileSnapshot.MaxLoadoutSlots - 1);
            loadoutWithSpaceAndFullStash.Stash.Add(new StashItem(new LootId("STASH_A"), 1, 0));
            loadoutWithSpaceAndFullStash.Stash.Add(new StashItem(new LootId("STASH_B"), 1, 1));
            Assert.That(repo.TrySave(loadoutWithSpaceAndFullStash, out _), Is.True);

            Assert.That(store.CanClaimMission(sem9Def, out string readyReason), Is.True, readyReason);

            Assert.That(
                GemInstance.TryCreate("507f1f77bcf86cd799439011", GemOrigin.Town, GemType.None, out GemInstance gemInst, out string gemErr),
                Is.True,
                gemErr);
            var grantedGem = new StashItem(
                new LootId("GEM_FIRE_FRAGMENT"),
                1,
                slot: 29,
                gemInstance: gemInst);

            StashOperationResult claimResult = store.TryClaimMissionWithAuthority(
                sem9Def,
                authoritativeCurrency: 160,
                authoritativeRevision: 1,
                authoritativeGrantedItems: new[] { grantedGem });

            Assert.That(claimResult, Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GetCurrency(), Is.EqualTo(160));
            Assert.That(store.GetLoadout().Any(l => l.LootId.Value == "GEM_FIRE_FRAGMENT"), Is.True);
            Assert.That(store.GetStash().Any(s => s.LootId.Value == "GEM_FIRE_FRAGMENT"), Is.False);

            // LocalProfileSaveCodec round-trip preserves WeeklyRotation and CycleWindowId
            string json = LocalProfileSaveCodec.Encode(repo.Snapshot);
            var lootCatalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _created.Add(lootCatalog);
            bool decoded = LocalProfileSaveCodec.TryDecode(
                json, store.ProfileId, lootCatalog, out LocalProfileSnapshot restored, out var status, out string error);

            Assert.That(decoded, Is.True, error);
            Assert.That(status, Is.EqualTo(LocalProfilePersistenceStatus.Ready));
            Assert.That(restored.WeeklyRotation.RotationWindowId, Is.EqualTo("2026-12-07T00:00Z"));
            Assert.That(restored.WeeklyRotation.ActiveWeeklyMissionIds.Count, Is.EqualTo(7));
            Assert.That(restored.ActiveMissions.Any(m => m.MissionId.Value == "SEM_009" && m.State == MissionState.Reclamada && m.CycleWindowId == "2026-12-07T00:00Z"), Is.True);
            Assert.That(restored.Loadout.Any(l => l.LootId.Value == "GEM_FIRE_FRAGMENT"), Is.True);
        }
    }
}
