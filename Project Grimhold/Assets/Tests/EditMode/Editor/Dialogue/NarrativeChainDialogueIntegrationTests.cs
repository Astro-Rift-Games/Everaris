using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Dialogue
{
    public sealed class NarrativeChainDialogueIntegrationTests
    {
        private readonly List<UnityEngine.Object> _createdObjects = new();

        private sealed class FakeDialogueController : IDialogueController
        {
            public bool IsActive { get; private set; }
            public DialogueSequence LastStartedSequence { get; private set; }

            public event Action<DialogueLine, int, int> LineStarted;
            public event Action<string> CharacterTyped;
            public event Action DialogueEnded;
            public event Action DialogueCompletedNormally;

            public void StartDialogue(DialogueSequence sequence)
            {
                LastStartedSequence = sequence;
                IsActive = false;
            }

            public void Advance() { }
            public void ForceEnd() => IsActive = false;
        }

        private sealed class FakeDialogueView : IDialogueView
        {
            public void Show(string speakerName, Sprite portrait) { }
            public void UpdateTypedText(string partialText) { }
            public void CompleteText(string fullText) { }
            public void Hide() { }
        }

        private sealed class FakeRemoteClaimService : IRemoteMissionClaimService
        {
            private readonly LocalProfileStore _store;
            public StashOperationResult ResultToReturn { get; set; } = StashOperationResult.Success;
            public string FeedbackToReturn { get; set; } = "¡Recompensa reclamada!";
            public int ClaimCalls { get; private set; }

            public FakeRemoteClaimService(LocalProfileStore store)
            {
                _store = store;
            }

            public Task<(StashOperationResult result, string feedbackMessage)> ClaimMissionAsync(MissionDefinition mission)
            {
                ClaimCalls++;
                if (ResultToReturn == StashOperationResult.Success)
                {
                    var commit = _store.TryClaimMission(mission);
                    return Task.FromResult((commit, FeedbackToReturn));
                }

                return Task.FromResult((ResultToReturn, FeedbackToReturn));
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
        public void TownNarrativeChainNpc_DetectsServicePanelVsPureNpc()
        {
            var pureGo = Track(new GameObject("PureNarrativeNpc"));
            var pureChainNpc = pureGo.AddComponent<TownNarrativeChainNpc>();
            Assert.That(pureChainNpc.HasServicePanel(), Is.False);

            var merchantGo = Track(new GameObject("MerchantNarrativeNpc"));
            merchantGo.AddComponent<TownMerchantNpcInteractable>();
            var merchantChainNpc = merchantGo.AddComponent<TownNarrativeChainNpc>();
            Assert.That(merchantChainNpc.HasServicePanel(), Is.True);
            Assert.That(merchantChainNpc.ServiceOptionLabel, Is.EqualTo("Comerciar"));
        }

        [Test]
        public void Presenter_ChoiceMenu_RoutesToServiceOrMissionFlow()
        {
            CreateEnvironment(withServicePanel: true, out var store, out var claimService, out var presenter,
                out var dialoguePresenter, out var choiceView, out var missionView,
                out var npcNetObj, out var chainNpc, out var chain, out var m1, out _);

            EntityId completedServiceTarget = default;
            dialoguePresenter.DialogueCompletedNormally += id => completedServiceTarget = id;

            // Interacting with service NPC carrying narrative chain opens the Choice Menu
            var targetId = new EntityId(42);
            bool intercepted = presenter.TryInterceptInteraction(npcNetObj, targetId);
            Assert.That(intercepted, Is.True);
            Assert.That(choiceView.IsOpen, Is.True);
            Assert.That(missionView.IsOpen, Is.False);

            // Choosing Service closes Choice Menu and triggers DialogueCompletedNormally for the existing service presenter
            InvokePrivateEventButton(choiceView, "_serviceButton");
            Assert.That(choiceView.IsOpen, Is.False);
            Assert.That(completedServiceTarget, Is.EqualTo(targetId));

            // Re-interacting and choosing Mission opens the Mission Detail Panel (when DialogueController isn't running headless,
            // StartCustomDialogue gracefully invokes dialogue-completed handler -> opens Offer Panel cleanly)
            Assert.That(presenter.TryInterceptInteraction(npcNetObj, targetId), Is.True);
            Assert.That(choiceView.IsOpen, Is.True);
            InvokePrivateEventButton(choiceView, "_missionButton");
            Assert.That(choiceView.IsOpen, Is.False);
            Assert.That(missionView.IsOpen, Is.True);
            Assert.That(missionView.CurrentMission, Is.SameAs(m1));
            Assert.That(claimService.ClaimCalls, Is.EqualTo(0));
            Assert.That(store.EvaluateNarrativeChain(chain).State, Is.EqualTo(NarrativeChainState.SinIniciar));
        }

        [Test]
        public async Task Presenter_AutoClaimOnReady_AdvancesToNextStepOrHandlesFailureWithoutAdvancing()
        {
            CreateEnvironment(withServicePanel: false, out var store, out var claimService, out var presenter,
                out _, out var choiceView, out var missionView,
                out var npcNetObj, out var chainNpc, out var chain, out var m1, out var m2);

            // Pure NPC skips Choice Menu and opens Step 1 Offer directly
            var targetId = new EntityId(77);
            Assert.That(presenter.TryInterceptInteraction(npcNetObj, targetId), Is.True);
            Assert.That(choiceView.IsOpen, Is.False);
            Assert.That(missionView.IsOpen, Is.True);

            // Accept Step 1 & complete objective
            InvokePrivateEventButton(missionView, "_acceptButton");
            Assert.That(store.EvaluateNarrativeChain(chain).State, Is.EqualTo(NarrativeChainState.MisionActiva));

            Assert.That(store.TryApplyMissionProgress(new MissionContributionEvent(ObjectiveFamily.EliminacionPvE, 1, store.ProfileId)),
                Is.EqualTo(StashOperationResult.Success));
            Assert.That(store.EvaluateNarrativeChain(chain).State, Is.EqualTo(NarrativeChainState.ListaParaReclamar));

            // Simulate failed remote claim (e.g. InventoryFull) -> MUST NOT advance and MUST show error in MissionView
            claimService.ResultToReturn = StashOperationResult.InventoryFull;
            claimService.FeedbackToReturn = "Inventario lleno (simulated).";
            await presenter.HandleNarrativeDialogueCompletedAsync(npcNetObj, targetId, chainNpc);

            Assert.That(claimService.ClaimCalls, Is.EqualTo(1));
            Assert.That(store.EvaluateNarrativeChain(chain).State, Is.EqualTo(NarrativeChainState.ListaParaReclamar));
            Assert.That(missionView.IsOpen, Is.True);
            Assert.That(missionView.FeedbackText, Is.EqualTo("Inventario lleno (simulated)."));

            // Now remote claim succeeds -> auto-claim advances chain and opens Step 2 Offer automatically!
            claimService.ResultToReturn = StashOperationResult.Success;
            claimService.FeedbackToReturn = "¡Reclamado!";
            await presenter.HandleNarrativeDialogueCompletedAsync(npcNetObj, targetId, chainNpc);

            Assert.That(claimService.ClaimCalls, Is.EqualTo(2));
            Assert.That(store.EvaluateNarrativeChain(chain).State, Is.EqualTo(NarrativeChainState.SiguientePasoDisponible));
            Assert.That(missionView.IsOpen, Is.True);
            Assert.That(missionView.CurrentMission, Is.SameAs(m2));
        }

        private void CreateEnvironment(
            bool withServicePanel,
            out LocalProfileStore store,
            out FakeRemoteClaimService claimService,
            out TownNarrativeChainPresenter presenter,
            out DialoguePresenter dialoguePresenter,
            out TownNpcInteractionChoiceView choiceView,
            out TownNarrativeMissionView missionView,
            out NetworkObject npcNetObj,
            out TownNarrativeChainNpc chainNpc,
            out NarrativeChainDefinition chain,
            out MissionDefinition m1,
            out MissionDefinition m2)
        {
            m1 = CreateMission("NAR_DLG_01");
            m2 = CreateMission("NAR_DLG_02");
            var missionCatalog = Track(ScriptableObject.CreateInstance<MissionDefinitionCatalog>());
            typeof(MissionDefinitionCatalog)
                .GetField("_definitions", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(missionCatalog, new List<MissionDefinition> { m1, m2 });

            var seq1 = CreateSequence("Offer 1");
            var seq2 = CreateSequence("Offer 2");
            chain = Track(ScriptableObject.CreateInstance<NarrativeChainDefinition>());
            chain.ConfigureForTest(
                "CHAIN_DLG_TEST",
                "[PLACEHOLDER] Test Chain",
                "npc_dlg",
                isPlaceholder: true,
                new[]
                {
                    new NarrativeChainStepDefinition(m1, seq1),
                    new NarrativeChainStepDefinition(m2, seq2)
                });

            var chainCatalog = Track(ScriptableObject.CreateInstance<NarrativeChainCatalog>());
            chainCatalog.ConfigureForTest(new[] { chain });

            var repo = new InMemoryLocalProfileRepository();
            var lootCatalog = Track(ScriptableObject.CreateInstance<LootDefinitionCatalog>());
            var profileId = new ProfileId("dlg-test");
            repo.Initialize(profileId, lootCatalog);
            repo.TrySave(new LocalProfileSnapshot { ProfileId = profileId }, out _);

            store = new LocalProfileStore(
                repo,
                profileId,
                lootCatalog: lootCatalog,
                missionCatalog: missionCatalog,
                narrativeChainCatalog: chainCatalog);
            claimService = new FakeRemoteClaimService(store);

            var playerGo = Track(new GameObject("TestPlayer"));
            playerGo.AddComponent<PlayerInteractionNetworkController>();
            dialoguePresenter = playerGo.AddComponent<DialoguePresenter>();
            dialoguePresenter.Initialize(new FakeDialogueController(), new FakeDialogueView());
            presenter = playerGo.AddComponent<TownNarrativeChainPresenter>();
            choiceView = TownNpcInteractionChoiceView.Create(playerGo.transform);
            missionView = TownNarrativeMissionView.Create(playerGo.transform);

            presenter.SetViewsForTest(choiceView, missionView, dialoguePresenter);
            presenter.BindProfile(store, claimService);

            var npcGo = Track(new GameObject("TestNpc"));
            npcNetObj = npcGo.AddComponent<NetworkObject>();
            if (withServicePanel)
            {
                npcGo.AddComponent<TownTrainerNpcInteractable>();
            }
            chainNpc = npcGo.AddComponent<TownNarrativeChainNpc>();
            chainNpc.ConfigureForTest(chain, "Entrenador", "Entrenar", "Misión");
        }

        private MissionDefinition CreateMission(string id)
        {
            var def = Track(ScriptableObject.CreateInstance<MissionDefinition>());
            typeof(MissionDefinition)
                .GetField("_id", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(def, id);
            def.Title = id;
            def.Description = $"Description {id}";
            def.Type = MissionType.Unica;
            def.RankRequired = MissionRank.E;
            def.Phases = new List<PhaseDefinition>
            {
                new PhaseDefinition
                {
                    Objectives = new List<ObjectiveDefinition>
                    {
                        new ObjectiveDefinition
                        {
                            Family = ObjectiveFamily.EliminacionPvE,
                            Condition = new ObjectiveCondition { RequiredAmount = 1 }
                        }
                    }
                }
            };
            def.Rewards = new List<RewardDefinition>
            {
                new RewardDefinition { Type = RewardDefinition.RewardType.Gold, Amount = 50 }
            };
            return def;
        }

        private DialogueSequence CreateSequence(string lineText)
        {
            var seq = Track(ScriptableObject.CreateInstance<DialogueSequence>());
            seq.Lines = new[] { new DialogueLine { SpeakerName = "Entrenador", Text = lineText } };
            return seq;
        }

        private static void InvokePrivateEventButton(object view, string fieldName)
        {
            var field = view.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            var button = field?.GetValue(view) as UnityEngine.UI.Button;
            Assert.That(button, Is.Not.Null, $"Missing button field '{fieldName}'.");
            button.onClick.Invoke();
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _createdObjects.Add(obj);
            return obj;
        }
    }
}
