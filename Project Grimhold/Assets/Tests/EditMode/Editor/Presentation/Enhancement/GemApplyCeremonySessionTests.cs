#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Presentation.Enhancement
{
    /// <summary>
    /// Equipment enhancement visuals (S1-S4): the socketing apply ceremony is announced only by the CONFIRMED result of a session
    /// (a Raid request State Authority resolved without failure, a Town install the backend accepted). A drop, a cancel, a rejection
    /// or a failure never announces it.
    /// </summary>
    public sealed class GemApplyCeremonySessionTests
    {
        private const string CatalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
        private LootDefinitionCatalog _catalog;
        private LootDefinition _gemDefinition;
        private readonly List<UnityEngine.Object> _created = new();

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(CatalogPath);
            _gemDefinition = Enumerable.Range(0, _catalog.DefinitionCount).Select(i => _catalog.TryGetByIndex(i, out LootDefinition d) ? d : null)
                .First(d => d != null && d.IsSocketableGem && GemSocketCompatibilityRules.CanSocket(d.GemDefinition.Type, GemSocketPieceKind.Weapon));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (UnityEngine.Object created in _created) UnityEngine.Object.DestroyImmediate(created);
            _created.Clear();
        }

        // ---- Raid ---------------------------------------------------------------------------------------------------

        private static void Resolve(PlayerLootReceiver receiver, RaidGemSocketFailure failure)
        {
            FieldInfo backing = typeof(PlayerLootReceiver).GetField("GemSocketResolved", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(backing, Is.Not.Null, "the resolved event of the receiver");
            ((Action<RaidGemSocketFailure>)backing.GetValue(receiver))?.Invoke(failure);
        }

        private (RaidGemSocketSession session, PlayerLootReceiver receiver) RaidSession(int targetSlot)
        {
            var holder = new GameObject("CeremonyReceiver");
            _created.Add(holder);
            var receiver = holder.AddComponent<PlayerLootReceiver>();
            var session = new RaidGemSocketSession(receiver, _catalog);
            Assert.That(_catalog.TryGetIndex(_gemDefinition.LootId, out int gemIndex), Is.True);
            typeof(RaidGemSocketSession).GetField("_request", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(session, new RaidGemSocketRequest(1, targetSlot, gemIndex, 0, default));
            return (session, receiver);
        }

        [Test]
        public void Raid_AConfirmedSuccess_AnnouncesTheTargetSlotAndTheGemType_Once()
        {
            var (session, receiver) = RaidSession(5);
            var announced = new List<(int slot, GemType type)>();
            session.Socketed += (slot, type) => announced.Add((slot, type));

            Resolve(receiver, RaidGemSocketFailure.None);

            Assert.That(announced, Has.Count.EqualTo(1));
            Assert.That(announced[0].slot, Is.EqualTo(5));
            Assert.That(announced[0].type, Is.EqualTo(_gemDefinition.GemDefinition.Type));
            session.Dispose();
        }

        [TestCase(RaidGemSocketFailure.Moving)]
        [TestCase(RaidGemSocketFailure.InCombat)]
        [TestCase(RaidGemSocketFailure.StaleRequest)]
        [TestCase(RaidGemSocketFailure.NotAGem)]
        [TestCase(RaidGemSocketFailure.Unavailable)]
        public void Raid_ARejectedRequest_NeverAnnouncesTheCeremony(RaidGemSocketFailure failure)
        {
            var (session, receiver) = RaidSession(5);
            int announced = 0, rejected = 0;
            session.Socketed += (_, _) => announced++;
            session.Rejected += _ => rejected++;

            Resolve(receiver, failure);

            Assert.That(announced, Is.Zero);
            Assert.That(rejected, Is.EqualTo(1), "the rejection is still reported");
            session.Dispose();
        }

        [Test]
        public void Raid_AResultAfterTheSessionIsDisposed_AnnouncesNothing()
        {
            var (session, receiver) = RaidSession(5);
            int announced = 0;
            session.Socketed += (_, _) => announced++;
            session.Dispose();

            Resolve(receiver, RaidGemSocketFailure.None);

            Assert.That(announced, Is.Zero);
        }

        // ---- Town ---------------------------------------------------------------------------------------------------

        private sealed class TownRig : IDisposable
        {
            public LocalProfileStore Store;
            public TownGemInstallSession Session;
            public FakeRemote Remote;
            public GameObject Services;
            public LootId Gem;
            public EquipmentInstance Instance;
            public LootDefinitionCatalog Catalog;
            public readonly LootId Sword = new("rapier");

            public void Dispose()
            {
                Session?.Dispose();
                UnityEngine.Object.DestroyImmediate(Services);
            }
        }

        private sealed class FixedClock : IMissionClock
        {
            public DateTimeOffset UtcNow { get; set; } = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        }

        // A normal contract asking for gem operations, so a Town install has a mission report to make.
        private const string GemMissionId = "CEREMONY_GEM_OP";

        private MissionDefinitionCatalog GemMissions()
        {
            var definition = ScriptableObject.CreateInstance<MissionDefinition>();
            _created.Add(definition);
            typeof(MissionDefinition).GetField("_id", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(definition, GemMissionId);
            definition.Title = "Ceremony gem operations";
            definition.Type = MissionType.Normal;
            definition.RankRequired = MissionRank.E;
            definition.Phases.Add(new PhaseDefinition
            {
                Objectives = new List<ObjectiveDefinition>
                {
                    new()
                    {
                        Family = ObjectiveFamily.ActividadPueblo,
                        Condition = new ObjectiveCondition { TargetId = TownMissionActivityTargets.GemOperation, ZoneId = string.Empty, RequiredAmount = 3 }
                    }
                }
            });
            definition.Rewards.Add(new RewardDefinition { Type = RewardDefinition.RewardType.Gold, Amount = 10 });
            var catalog = ScriptableObject.CreateInstance<MissionDefinitionCatalog>();
            _created.Add(catalog);
            typeof(MissionDefinitionCatalog).GetField("_definitions", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(catalog, new List<MissionDefinition> { definition });
            return catalog;
        }

        private static int GemMissionProgress(TownRig rig) =>
            rig.Store.GetActiveMissions().First(m => m.MissionId.Value == GemMissionId).ObjectiveProgress
                .TryGetValue(0, out ObjectiveProgressState progress) ? progress.CurrentAmount : 0;

        private TownRig NewTown(MissionDefinitionCatalog missions = null)
        {
            var rig = new TownRig { Catalog = _catalog, Gem = _gemDefinition.LootId };
            var profile = new ProfileId("49494949494949494949494949494949");
            var repository = new InMemoryLocalProfileRepository();
            Assert.That(repository.Initialize(profile, _catalog), Is.True);
            _catalog.TryGet(rig.Sword.Value, out LootDefinition weapon);
            Assert.That(WeaponInstanceModifiers.TryCreate(default, default, weapon.WeaponDefinition.NaturalScalingAttribute,
                1, default, default, out WeaponInstanceModifiers modifiers, out _), Is.True);
            rig.Instance = new EquipmentInstance("123456789012345678901234", modifiers);
            var next = repository.Snapshot.Clone();
            next.InventorySchemaVersion = 3;
            next.RemoteRevision = 7;
            next.Stash.Add(new StashItem(rig.Gem, 2, 19));
            next.Loadout.Add(new StashItem(rig.Sword, 1, 4, rig.Instance));
            Assert.That(repository.TrySave(next, out _), Is.True);
            rig.Store = new LocalProfileStore(repository, profile, _catalog, missionCatalog: missions,
                missionClock: missions != null ? new FixedClock() : null);
            if (missions != null)
            {
                missions.TryGet(GemMissionId, out MissionDefinition gemMission);
                Assert.That(rig.Store.TryAcceptMission(gemMission), Is.EqualTo(StashOperationResult.Success));
            }

            rig.Services = new GameObject("Ceremony Town services");
            var stash = rig.Services.AddComponent<InMemoryPlayerStashService>(); stash.Initialize(rig.Store);
            var loadout = rig.Services.AddComponent<InMemoryPlayerLoadoutService>(); loadout.Initialize(rig.Store);
            rig.Remote = new FakeRemote();
            var coordinator = new StashTransferCoordinator(profile, stash, loadout, rig.Remote, null);
            rig.Session = new TownGemInstallSession(rig.Store, coordinator, _catalog);
            return rig;
        }

        private static MoveItemResult Installed(TownRig rig)
        {
            _ = rig.Catalog.TryGet(rig.Gem.Value, out LootDefinition gem);
            Assert.That(rig.Instance.Modifiers.Value.TryInstallGem(gem, out WeaponInstanceModifiers installed, out _), Is.True);
            return new MoveItemResult
            {
                revision = 8,
                stash = new[] { new InventoryItemData { slot = 19, lootId = rig.Gem.Value, amount = 1 } },
                loadout = new[] { new InventoryItemData { slot = 4, lootId = rig.Sword.Value, amount = 1,
                    instance = EquipmentInstanceData.FromInstance(new EquipmentInstance(rig.Instance.InstanceId, installed)) } }
            };
        }

        [Test]
        public async Task Town_AnAcceptedInstall_AnnouncesTheTargetCellAndTheGemType_Once()
        {
            using TownRig rig = NewTown();
            var announced = new List<(InventoryList list, int slot, GemType type)>();
            rig.Session.Installed += (list, slot, type) => announced.Add((list, slot, type));
            Assert.That(rig.Session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);
            Assert.That(announced, Is.Empty, "the drop alone announces nothing");
            rig.Remote.Result = Installed(rig);

            Task pending = rig.Session.ConfirmAsync();
            Assert.That(announced, Is.Empty, "a pending request announces nothing");
            rig.Remote.Gate.SetResult(true);
            await pending;

            Assert.That(announced, Has.Count.EqualTo(1));
            Assert.That(announced[0].list, Is.EqualTo(InventoryList.Loadout));
            Assert.That(announced[0].slot, Is.EqualTo(4));
            Assert.That(announced[0].type, Is.EqualTo(_gemDefinition.GemDefinition.Type));
        }

        [TestCase("REVISION_CONFLICT")]
        [TestCase("RESERVATION_PENDING")]
        [TestCase("GEM_NO_EMPTY_SOCKET")]
        public async Task Town_ARejectedInstall_NeverAnnouncesTheCeremony(string code)
        {
            using TownRig rig = NewTown();
            int announced = 0;
            rig.Session.Installed += (_, _, _) => announced++;
            rig.Session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);
            rig.Remote.Error = new BackendError { error = code };

            Task pending = rig.Session.ConfirmAsync();
            rig.Remote.Gate.SetResult(false);
            await pending;

            Assert.That(announced, Is.Zero);
        }

        [Test]
        public void Town_ACancel_NeverAnnouncesTheCeremony()
        {
            using TownRig rig = NewTown();
            int announced = 0;
            rig.Session.Installed += (_, _, _) => announced++;
            rig.Session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4);

            rig.Session.Cancel();

            Assert.That(announced, Is.Zero);
        }

        // ---- the presentation event never comes before the authoritative / application work -----------------------

        [Test]
        public async Task Town_ThePresentationEvent_FiresAfterTheMissionReport()
        {
            using TownRig rig = NewTown(GemMissions());
            int progressWhenAnnounced = -1;
            rig.Session.Installed += (_, _, _) => progressWhenAnnounced = GemMissionProgress(rig);
            Assert.That(rig.Session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);
            rig.Remote.Result = Installed(rig);

            Task pending = rig.Session.ConfirmAsync();
            rig.Remote.Gate.SetResult(true);
            await pending;

            Assert.That(progressWhenAnnounced, Is.EqualTo(1), "the gem operation is already on the mission when the ceremony starts");
        }

        [Test]
        public async Task Town_AThrowingPresentationHandler_DoesNotSkipTheMissionReport_NorLeaveTheSessionPending()
        {
            using TownRig rig = NewTown(GemMissions());
            rig.Session.Installed += (_, _, _) => throw new InvalidOperationException("presentation failed");
            Assert.That(rig.Session.Drop(InventoryList.Stash, 19, InventoryList.Loadout, 4), Is.True);
            rig.Remote.Result = Installed(rig);

            Task pending = rig.Session.ConfirmAsync();
            rig.Remote.Gate.SetResult(true);
            Assert.ThrowsAsync<InvalidOperationException>(async () => await pending);

            Assert.That(GemMissionProgress(rig), Is.EqualTo(1), "the mission report does not depend on the presentation");
            Assert.That(rig.Session.IsPending, Is.False, "a failing handler does not leave the session stuck pending");
        }

        // ---- a disposed session keeps no subscriber ------------------------------------------------------------------

        // `Socketed` is a field-like event: the only way to see that Dispose cleared it (like `Changed` and `Rejected`) is its backing
        // field, because the `_disposed` guard of the resolution handler already hides it from the event's behavior.
        private static object BackingField(object session, string eventName) =>
            session.GetType().GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(session);

        [Test]
        public void Raid_Dispose_ClearsEverySubscriber_IncludingSocketed()
        {
            var (session, _) = RaidSession(5);
            session.Changed += () => { };
            session.Rejected += _ => { };
            session.Socketed += (_, _) => { };
            Assert.That(BackingField(session, nameof(RaidGemSocketSession.Socketed)), Is.Not.Null, "control: the subscription is held");

            session.Dispose();

            Assert.That(BackingField(session, nameof(RaidGemSocketSession.Changed)), Is.Null);
            Assert.That(BackingField(session, nameof(RaidGemSocketSession.Rejected)), Is.Null);
            Assert.That(BackingField(session, nameof(RaidGemSocketSession.Socketed)), Is.Null);
        }

        [Test]
        public void Town_Dispose_ClearsEverySubscriber_IncludingInstalled()
        {
            using TownRig rig = NewTown();
            rig.Session.Changed += () => { };
            rig.Session.Installed += (_, _, _) => { };
            Assert.That(BackingField(rig.Session, nameof(TownGemInstallSession.Installed)), Is.Not.Null, "control: the subscription is held");

            rig.Session.Dispose();

            Assert.That(BackingField(rig.Session, nameof(TownGemInstallSession.Changed)), Is.Null);
            Assert.That(BackingField(rig.Session, nameof(TownGemInstallSession.Installed)), Is.Null);
        }

        private sealed class FakeRemote : IRemoteInventoryService, IRemoteGemInstallService
        {
            public MoveItemResult Result;
            public BackendError Error;
            public readonly TaskCompletionSource<bool> Gate = new();
            public async Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(InstallGemRequest request) =>
                (await Gate.Task, Result, Error);
            public Task<(bool success, BackendError error)> OrderAsync(InventoryList list, IReadOnlyList<LootId> ids) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToLoadoutAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> MoveToStashAsync(LootId id, int amount) => throw new NotSupportedException();
            public Task<(bool success, BackendError error)> UpdatePreparedEquipmentAsync(PreparedEquipmentLoadout equipment) => throw new NotSupportedException();
        }
    }
}
#endif
