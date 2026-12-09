using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Missions
{
    public sealed class NarrativeChainRulesAndStoreTests
    {
        private readonly List<UnityEngine.Object> _createdObjects = new();

        private sealed class FakeMissionClock : IMissionClock
        {
            public DateTimeOffset UtcNow { get; set; } = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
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
        public void NarrativeChainRules_EvaluatesAllFiveStatesAndDialoguesAccurately()
        {
            BuildChainSetup(out var m1, out var m2, out _, out _, out var chain,
                out var d1Offer, out var d1Prog, out var d1Ready,
                out var d2Offer, out _, out _, out var dCompleted);

            var progress = new NarrativeChainProgressState(chain.ChainId);
            var active = new List<MissionInstanceState>();

            // 1. SinIniciar
            NarrativeChainStatus s0 = NarrativeChainRules.Evaluate(chain, MissionRank.E, progress, active);
            Assert.That(s0.State, Is.EqualTo(NarrativeChainState.SinIniciar));
            Assert.That(s0.CurrentStepIndex, Is.EqualTo(0));
            Assert.That(s0.CurrentMission, Is.SameAs(m1));
            Assert.That(s0.DialogueToPlay, Is.SameAs(d1Offer));

            // 2. MisionActiva
            active.Add(new MissionInstanceState(m1.MissionId, MissionState.Activa));
            NarrativeChainStatus s1 = NarrativeChainRules.Evaluate(chain, MissionRank.E, progress, active);
            Assert.That(s1.State, Is.EqualTo(NarrativeChainState.MisionActiva));
            Assert.That(s1.DialogueToPlay, Is.SameAs(d1Prog));

            // 3. ListaParaReclamar
            active[0].State = MissionState.PendienteDeReclamar;
            NarrativeChainStatus s2 = NarrativeChainRules.Evaluate(chain, MissionRank.E, progress, active);
            Assert.That(s2.State, Is.EqualTo(NarrativeChainState.ListaParaReclamar));
            Assert.That(s2.DialogueToPlay, Is.SameAs(d1Ready));

            // 4. SiguientePasoDisponible
            active[0].State = MissionState.Reclamada;
            progress.RecordClaim(m1.MissionId);
            NarrativeChainStatus s3 = NarrativeChainRules.Evaluate(chain, MissionRank.E, progress, active);
            Assert.That(s3.State, Is.EqualTo(NarrativeChainState.SiguientePasoDisponible));
            Assert.That(s3.CurrentStepIndex, Is.EqualTo(1));
            Assert.That(s3.CurrentMission, Is.SameAs(m2));
            Assert.That(s3.DialogueToPlay, Is.SameAs(d2Offer));

            // 5. Completada
            progress.RecordClaim(m2.MissionId);
            progress.RecordClaim(new MissionId("NAR_T_003"));
            NarrativeChainStatus s4 = NarrativeChainRules.Evaluate(chain, MissionRank.E, progress, active);
            Assert.That(s4.State, Is.EqualTo(NarrativeChainState.Completada));
            Assert.That(s4.CurrentMission, Is.Null);
            Assert.That(s4.DialogueToPlay, Is.SameAs(dCompleted));
        }

        [Test]
        public void Store_EnforcesSequentialUnlock_RankRequirement_SingleActiveAndContractSlotLimit()
        {
            BuildChainSetup(out var m1, out var m2, out var m3, out var missionCatalog, out var chain,
                out _, out _, out _, out _, out _, out _, out _, m2Rank: MissionRank.D);
            var chainCatalog = Track(ScriptableObject.CreateInstance<NarrativeChainCatalog>());
            chainCatalog.ConfigureForTest(new[] { chain });
            var store = CreateStore("chain-rules-store", missionCatalog, chainCatalog);

            // Out-of-order acceptance blocked
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.InvalidInventory));
            Assert.That(store.TryAcceptMission(m3), Is.EqualTo(StashOperationResult.InvalidInventory));

            // Accept & claim Step 1
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(m1), Is.EqualTo(StashOperationResult.Success));

            // Step 2 requires Rank D while player is still Rank E -> blocked
            Assert.That(store.GuildRank, Is.EqualTo(MissionRank.E));
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.InvalidInventory));

            // Grant reputation via standalone unique contract so Rank reaches D
            var extraCatalog = CreateMission("EXTRA_REP", MissionType.Unica, MissionRank.E, repReward: 100);
            var uA = CreateMission("U_SLOT_A", MissionType.Unica, MissionRank.E);
            var uB = CreateMission("U_SLOT_B", MissionType.Unica, MissionRank.E);
            var uC = CreateMission("U_SLOT_C", MissionType.Unica, MissionRank.E);
            typeof(MissionDefinitionCatalog)
                .GetField("_definitions", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(missionCatalog, new List<MissionDefinition> { m1, m2, m3, extraCatalog, uA, uB, uC });
            typeof(MissionDefinitionCatalog)
                .GetField("_isCacheDirty", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(missionCatalog, true);

            Assert.That(store.TryAcceptMission(extraCatalog), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(extraCatalog), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.GuildRank, Is.GreaterThanOrEqualTo(MissionRank.D));

            // Fill 3 normal/unique contract slots -> Step 2 is blocked by MaxNormalMissions (3) until a slot frees up
            Assert.That(store.TryAcceptMission(uA), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(uB), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(uC), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.PersistenceFailed));
            Assert.That(store.TryAbandonMission(uC.MissionId), Is.EqualTo(StashOperationResult.Success));

            // Now Step 2 accepts cleanly; Step 3 still blocked because Step 2 isn't claimed AND Step 2 is active in the chain
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAcceptMission(m3), Is.Not.EqualTo(StashOperationResult.Success));
        }

        [Test]
        public void Store_AbandoningChainMission_ResetsOnlyCurrentStep_AndPreservesClaimedSteps()
        {
            BuildChainSetup(out var m1, out var m2, out _, out var missionCatalog, out var chain,
                out _, out _, out _, out _, out _, out _, out _);
            var chainCatalog = Track(ScriptableObject.CreateInstance<NarrativeChainCatalog>());
            chainCatalog.ConfigureForTest(new[] { chain });
            var store = CreateStore("chain-abandon-store", missionCatalog, chainCatalog);

            // Claim Step 1
            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(m1), Is.EqualTo(StashOperationResult.Success));

            // Accept Step 2, make partial progress, then abandon
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryAbandonMission(m2.MissionId), Is.EqualTo(StashOperationResult.Success));

            // Step 1 stays claimed (chain evaluates SiguientePasoDisponible on Step 2, NOT Step 1)
            NarrativeChainStatus afterAbandon = store.EvaluateNarrativeChain(chain);
            Assert.That(afterAbandon.State, Is.EqualTo(NarrativeChainState.SiguientePasoDisponible));
            Assert.That(afterAbandon.CurrentStepIndex, Is.EqualTo(1));
            Assert.That(afterAbandon.CurrentMission, Is.SameAs(m2));

            // Step 2 can be accepted again cleanly
            Assert.That(store.TryAcceptMission(m2), Is.EqualTo(StashOperationResult.Success));
            var step2Instance = store.GetActiveMissions().FirstOrDefault(m => m.MissionId == m2.MissionId);
            Assert.That(step2Instance, Is.Not.Null);
            Assert.That(step2Instance.State, Is.EqualTo(MissionState.Activa));
            Assert.That(step2Instance.ObjectiveProgress.Count, Is.EqualTo(0));
        }

        [Test]
        public void SaveCodec_RoundTripsNarrativeChains_AndDecodesLegacySavesWithoutField()
        {
            BuildChainSetup(out var m1, out _, out _, out var missionCatalog, out var chain,
                out _, out _, out _, out _, out _, out _, out _);
            var chainCatalog = Track(ScriptableObject.CreateInstance<NarrativeChainCatalog>());
            chainCatalog.ConfigureForTest(new[] { chain });

            var repository = new InMemoryLocalProfileRepository();
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            var profileId = new ProfileId("chain-codec");
            repository.Initialize(profileId, lootCatalog);
            repository.TrySave(new LocalProfileSnapshot { ProfileId = profileId }, out _);

            var store = new LocalProfileStore(
                repository,
                profileId,
                lootCatalog: lootCatalog,
                missionCatalog: missionCatalog,
                narrativeChainCatalog: chainCatalog);

            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, profileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.TryClaimMission(m1), Is.EqualTo(StashOperationResult.Success));

            string json = LocalProfileSaveCodec.Encode(repository.Snapshot);
            Assert.That(LocalProfileSaveCodec.TryDecode(json, profileId, lootCatalog, out var decoded, out _, out string decodeErr),
                Is.True, decodeErr);
            Assert.That(decoded.NarrativeChains.Count, Is.EqualTo(1));
            Assert.That(decoded.NarrativeChains[0].ChainId, Is.EqualTo(chain.ChainId));
            Assert.That(decoded.NarrativeChains[0].ClaimedMissionIds, Contains.Item(m1.Id));

            // Backward compatibility: older save JSON without "narrativeChains" decodes cleanly with empty list
            string legacyJson = Regex.Replace(
                LocalProfileSaveCodec.Encode(new LocalProfileSnapshot { ProfileId = profileId }),
                @",\s*""narrativeChains""\s*:\s*\[[^\]]*\]",
                string.Empty);
            Assert.That(LocalProfileSaveCodec.TryDecode(legacyJson, profileId, lootCatalog, out var legacyDecoded, out _, out string legacyErr),
                Is.True, legacyErr);
            Assert.That(legacyDecoded.NarrativeChains, Is.Not.Null);
            Assert.That(legacyDecoded.NarrativeChains.Count, Is.EqualTo(0));

            // Non-chain Unica mission continues to work without chain restrictions
            MissionDefinition standaloneUnique = CreateMission("UNIQUE_STANDALONE", MissionType.Unica, MissionRank.E);
            Assert.That(store.TryAcceptMission(standaloneUnique), Is.EqualTo(StashOperationResult.Success));
        }

        [Test]
        public void ApplyRemoteNarrativeChains_UpdatesProgressWithoutModifyingRevision()
        {
            BuildChainSetup(out var m1, out var m2, out _, out var missionCatalog, out var chain,
                out _, out _, out _, out _, out _, out _, out _);
            var chainCatalog = Track(ScriptableObject.CreateInstance<NarrativeChainCatalog>());
            chainCatalog.ConfigureForTest(new[] { chain });
            var store = CreateStore("chain-remote-sync", missionCatalog, chainCatalog, initialRevision: 7);

            Assert.That(store.TryAcceptMission(m1), Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.ApplyRemoteNarrativeChains(new[]
            {
                new NarrativeChainProgressState(chain.ChainId, new[] { m1.Id })
            }), Is.EqualTo(StashOperationResult.Success));

            Assert.That(store.RemoteRevision, Is.EqualTo(7), "Chain sync must never alter inventory revision.");
            NarrativeChainStatus status = store.EvaluateNarrativeChain(chain);
            Assert.That(status.State, Is.EqualTo(NarrativeChainState.SiguientePasoDisponible));
            Assert.That(status.CurrentMission, Is.SameAs(m2));
        }

        [Test]
        public void PlaceholderProjectAssets_ValidateCleanlyAndWireIntoPersistenceConfig()
        {
            var chainCatalog = AssetDatabase.LoadAssetAtPath<NarrativeChainCatalog>(
                "Assets/Scriptable Objects/Missions/Narrative/NarrativeChainCatalog.asset");
            Assert.That(chainCatalog, Is.Not.Null);
            Assert.That(chainCatalog.TryValidate(out string catalogError), Is.True, catalogError);

            var chain = AssetDatabase.LoadAssetAtPath<NarrativeChainDefinition>(
                "Assets/Scriptable Objects/Missions/Narrative/NarrativeChain_Placeholder_01.asset");
            Assert.That(chain, Is.Not.Null);
            Assert.That(chain.IsPlaceholder, Is.True);
            Assert.That(chain.Steps.Count, Is.EqualTo(3));
            Assert.That(chain.TryValidate(out string chainError), Is.True, chainError);

            var config = AssetDatabase.LoadAssetAtPath<LocalProfilePersistenceConfiguration>(
                "Assets/Resources/LocalProfilePersistenceConfiguration.asset");
            Assert.That(config, Is.Not.Null);
            Assert.That(config.NarrativeChainCatalog, Is.SameAs(chainCatalog));
            Assert.That(config.MissionCatalog, Is.Not.Null);
            Assert.That(config.MissionCatalog.TryValidate(out string missionCatErr), Is.True, missionCatErr);
        }

        private void BuildChainSetup(
            out MissionDefinition m1,
            out MissionDefinition m2,
            out MissionDefinition m3,
            out MissionDefinitionCatalog missionCatalog,
            out NarrativeChainDefinition chain,
            out DialogueSequence d1Offer,
            out DialogueSequence d1Prog,
            out DialogueSequence d1Ready,
            out DialogueSequence d2Offer,
            out DialogueSequence d2Prog,
            out DialogueSequence d2Ready,
            out DialogueSequence dCompleted,
            MissionRank m2Rank = MissionRank.E)
        {
            m1 = CreateMission("NAR_T_001", MissionType.Unica, MissionRank.E);
            m2 = CreateMission("NAR_T_002", MissionType.Unica, m2Rank);
            m3 = CreateMission("NAR_T_003", MissionType.Unica, MissionRank.E);

            missionCatalog = Track(ScriptableObject.CreateInstance<MissionDefinitionCatalog>());
            typeof(MissionDefinitionCatalog)
                .GetField("_definitions", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(missionCatalog, new List<MissionDefinition> { m1, m2, m3 });

            d1Offer = CreateDialogue("Offer 1");
            d1Prog = CreateDialogue("Progress 1");
            d1Ready = CreateDialogue("Ready 1");
            d2Offer = CreateDialogue("Offer 2");
            d2Prog = CreateDialogue("Progress 2");
            d2Ready = CreateDialogue("Ready 2");
            var d3Offer = CreateDialogue("Offer 3");
            var d3Prog = CreateDialogue("Progress 3");
            var d3Ready = CreateDialogue("Ready 3");
            dCompleted = CreateDialogue("Completed");

            chain = Track(ScriptableObject.CreateInstance<NarrativeChainDefinition>());
            chain.ConfigureForTest(
                chainId: "CHAIN_TEST_01",
                displayName: "Cadena Test",
                npcId: "npc_test",
                isPlaceholder: true,
                steps: new[]
                {
                    new NarrativeChainStepDefinition(m1, d1Offer, d1Prog, d1Ready),
                    new NarrativeChainStepDefinition(m2, d2Offer, d2Prog, d2Ready),
                    new NarrativeChainStepDefinition(m3, d3Offer, d3Prog, d3Ready)
                },
                completedDialogue: dCompleted);
        }

        private LocalProfileStore CreateStore(
            string key,
            MissionDefinitionCatalog missionCatalog,
            NarrativeChainCatalog chainCatalog,
            int initialRevision = 0)
        {
            var profileId = new ProfileId(key);
            var repo = new InMemoryLocalProfileRepository();
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            repo.Initialize(profileId, lootCatalog);
            repo.TrySave(new LocalProfileSnapshot
            {
                ProfileId = profileId,
                RemoteRevision = initialRevision
            }, out _);

            return new LocalProfileStore(
                repo,
                profileId,
                lootCatalog: lootCatalog,
                missionCatalog: missionCatalog,
                missionClock: new FakeMissionClock(),
                narrativeChainCatalog: chainCatalog);
        }

        private MissionDefinition CreateMission(
            string id,
            MissionType type,
            MissionRank rank,
            int requiredAmount = 1,
            int repReward = 10)
        {
            var def = Track(ScriptableObject.CreateInstance<MissionDefinition>());
            typeof(MissionDefinition)
                .GetField("_id", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(def, id);
            def.Title = $"Title {id}";
            def.Description = $"Desc {id}";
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
                new RewardDefinition { Type = RewardDefinition.RewardType.Gold, Amount = 50 },
                new RewardDefinition { Type = RewardDefinition.RewardType.GuildReputation, Amount = repReward }
            };
            return def;
        }

        private DialogueSequence CreateDialogue(string text)
        {
            var seq = Track(ScriptableObject.CreateInstance<DialogueSequence>());
            seq.Lines = new[]
            {
                new DialogueLine { SpeakerName = "NPC", Text = text }
            };
            return seq;
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _createdObjects.Add(obj);
            return obj;
        }
    }
}
