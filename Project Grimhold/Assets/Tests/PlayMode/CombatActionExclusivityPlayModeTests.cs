#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// US-98 / TASK-373 (Doc 17 §7.1 & §7.3, Doc 11 §9, Doc 14 §11):
    /// Verifies mutual exclusion between abilities, consumables, and Raid loot/object interactions
    /// in both directions without canceling or queuing the active action, while preserving
    /// independent world effects, unrelated cooldowns, and Doc 13 revive rules.
    /// </summary>
    public sealed class CombatActionExclusivityPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string LockedChestGuid = "d3073f98b1bfb53448989241f9087814";
        private const string UnlockedChestGuid = "2c19a78647c64b84a765ff0280706b7d";

        private static readonly LootId Potion = new("CON_HEALTH_POTION");
        private static readonly LootId SmokeBomb = new("CON_SMOKE_BOMB");
        private static readonly LootId ExplosiveBomb = new("CON_EXPLOSIVE_BOMB");
        private static readonly LootId Lockpick = new("CON_LOCKPICK");
        private static readonly LootId ChestArmor = new("heavy_armor_breastplate");
        private static readonly LootId SacrificeArmor = new("light_armor_chain_mail_armor");
        private static readonly LootId Fragment = new(SocketAltarRules.FragmentLootId);
        private static readonly LootId AttunementGem = new(SocketAltarRules.AttunementGemLootId);

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private ExclusivityInputDriver _inputDriver;
        private readonly List<Object> _ownedAssets = new();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.DestroyImmediate(_runner.gameObject);
            foreach (Object asset in _ownedAssets)
            {
                if (asset != null) Object.DestroyImmediate(asset);
            }
            _ownedAssets.Clear();
            _runner = null;
        }

        // ---- RED Tests (new GD-1 / GD-2 / client pre-check requirements) ----

        [UnityTest]
        public IEnumerator Ability_DuringActiveLockpicking_IsRejectedWithoutCancelingLockpickingOrSpendingResource()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("arcane_projectile"), default), "arcane_projectile");
            var mana = setup.Avatar.GetComponent<PlayerManaNetworkController>();
            var interaction = setup.Avatar.GetComponent<PlayerInteractionNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            SetField(interaction, "_lockpickDurationSeconds", 0.5f);
            yield return WaitUntil(() => setup.Runtime.IsInitialized && mana.IsInitialized);

            var chestObj = _runner.Spawn(LoadPrefab(LockedChestGuid), Vector3.right, Quaternion.identity, null,
                (runner, instance) => Assert.That(
                    instance.GetComponent<NetworkLootContainer>().TrySetInitialContentOverride(runner, instance, Array.Empty<LootEntry>()),
                    Is.True));
            var chest = chestObj.GetComponent<NetworkLootContainer>();
            var chestInteractable = chestObj.GetComponent<NetworkLootContainerInteractable>();
            Physics2D.SyncTransforms();

            yield return InSimulation(() =>
            {
                AddItem(loot, Lockpick, 2);
                var result = chestInteractable.Interact(new InteractionRequest(setup.Character.Id, chestInteractable.Id, _runner.Tick));
                Assert.That(result.Success, Is.True);
                Assert.That(result.FailureReason, Is.EqualTo(InteractionFailureReason.LockpickingStarted));
            });

            Assert.That(interaction.IsLockpicking, Is.True);
            float manaBefore = mana.CurrentMana;

            yield return PressSlot1();

            Assert.That(interaction.IsLockpicking, Is.True, "Rejected ability must NOT cancel active lockpicking.");
            Assert.That(setup.Runtime.HasActiveExecution, Is.False);
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.False);
            Assert.That(mana.CurrentMana, Is.EqualTo(manaBefore));
            Assert.That(setup.Behaviour.Begins, Is.Zero);

            yield return WaitUntil(() => !interaction.IsLockpicking);
            Assert.That((bool)chest.IsLocked, Is.False, "Lockpicking should complete normally.");
            Assert.That(loot.GetLootAmount(Lockpick), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Consumable_DuringActiveLockpicking_IsRejectedWithoutCancelingLockpickingOrConsumingUnit()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(default);
            var interaction = setup.Avatar.GetComponent<PlayerInteractionNetworkController>();
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            SetField(interaction, "_lockpickDurationSeconds", 0.5f);
            yield return WaitUntil(() => setup.Runtime.IsInitialized);

            var chestObj = _runner.Spawn(LoadPrefab(LockedChestGuid), Vector3.right, Quaternion.identity, null,
                (runner, instance) => Assert.That(
                    instance.GetComponent<NetworkLootContainer>().TrySetInitialContentOverride(runner, instance, Array.Empty<LootEntry>()),
                    Is.True));
            var chest = chestObj.GetComponent<NetworkLootContainer>();
            var chestInteractable = chestObj.GetComponent<NetworkLootContainerInteractable>();
            Physics2D.SyncTransforms();

            yield return InSimulation(() =>
            {
                AddItem(loot, Lockpick, 2);
                AddItem(loot, Potion, 2);
                Damage(setup.Character, 20f);
                var result = chestInteractable.Interact(new InteractionRequest(setup.Character.Id, chestInteractable.Id, _runner.Tick));
                Assert.That(result.Success, Is.True);
            });

            Assert.That(interaction.IsLockpicking, Is.True);
            float hpBefore = setup.Character.Health;
            var rejections = new List<ConsumableFailureReason>();
            consume.ConsumeRejected += rejections.Add;

            bool sent = consume.TryRequestConsume(Potion);
            yield return WaitTicks();

            Assert.That(sent, Is.False, "Client request during active lockpicking should reject cleanly.");
            Assert.That(consume.HasRequestInFlight, Is.False);
            Assert.That(consume.IsConsuming, Is.False);
            Assert.That(interaction.IsLockpicking, Is.True, "Rejected consumable must NOT cancel active lockpicking.");
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(2));
            Assert.That(setup.Character.Health, Is.EqualTo(hpBefore));

            yield return WaitUntil(() => !interaction.IsLockpicking);
            Assert.That((bool)chest.IsLocked, Is.False);
            Assert.That(loot.GetLootAmount(Lockpick), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator AbilityAndConsumable_DuringActiveAltarRitual_AreRejectedWithoutCancelingRitual()
        {
            yield return StartRunner();
            var altarCatalog = BuildAltarCatalog(out LootDefinition targetChestDef);
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("arcane_projectile"), default), "arcane_projectile", altarCatalog);
            var mana = setup.Avatar.GetComponent<PlayerManaNetworkController>();
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized && mana.IsInitialized);

            yield return InSimulation(() =>
            {
                var loadout = new List<LootEntry>
                {
                    new(ChestArmor, 1, isEquipmentUnit: true),
                    new(SacrificeArmor, 1, isEquipmentUnit: true),
                    new(Fragment, 2),
                    new(AttunementGem, 1),
                    new(Potion, 2)
                };
                Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
                Assert.That(loot.TryInitializeRaidLoadout(loadout, pid, out string err), Is.True, err);
                Damage(setup.Character, 20f);
            });

            var altar = SpawnAltar(Vector3.right, 0.8f);
            yield return null;

            yield return InSimulation(() =>
            {
                Assert.That(SocketAltarRitualRequest.TryCreate(
                    false, 0, (int)SocketAltarPaymentKind.Materials, -1, out SocketAltarRitualRequest req, loot.Revision), Is.True);
                Assert.That(altar.TryRequestRitual(setup.Avatar, req), Is.True);
            });
            yield return WaitUntil(() => altar.IsReserved && loot.HasActiveAltarRitual);

            float manaBefore = mana.CurrentMana;
            yield return PressSlot1();

            Assert.That(altar.IsReserved, Is.True, "Rejected ability must NOT interrupt Altar ritual.");
            Assert.That(setup.Runtime.HasActiveExecution, Is.False);
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.False);
            Assert.That(mana.CurrentMana, Is.EqualTo(manaBefore));
            Assert.That(setup.Behaviour.Begins, Is.Zero);

            bool consumeSent = consume.TryRequestConsume(Potion);
            yield return WaitTicks();

            Assert.That(consumeSent, Is.False);
            Assert.That(consume.HasRequestInFlight, Is.False);
            Assert.That(consume.IsConsuming, Is.False);
            Assert.That(altar.IsReserved, Is.True, "Rejected consumable must NOT interrupt Altar ritual.");
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(2));

            yield return WaitUntil(() => altar.IsSpent);
            Assert.That(loot.HasActiveAltarRitual, Is.False);
        }

        [UnityTest]
        public IEnumerator AltarRitual_DuringActiveAbilityOrConsumable_IsRejectedWithoutCancelingRunningAction()
        {
            yield return StartRunner();
            var altarCatalog = BuildAltarCatalog(out _);
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("arcane_projectile"), default), "arcane_projectile", altarCatalog);
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized);

            yield return InSimulation(() =>
            {
                var loadout = new List<LootEntry>
                {
                    new(ChestArmor, 1, isEquipmentUnit: true),
                    new(SacrificeArmor, 1, isEquipmentUnit: true),
                    new(Fragment, 2),
                    new(AttunementGem, 1),
                    new(Potion, 2)
                };
                Assert.That(RaidParticipantId.TryCreate(1, out RaidParticipantId pid), Is.True);
                Assert.That(loot.TryInitializeRaidLoadout(loadout, pid, out string err), Is.True, err);
                Damage(setup.Character, 20f);
            });

            var altar = SpawnAltar(Vector3.right, 0.5f);
            var altarEvents = new List<SocketAltarOutcomeEvent>();
            altar.OutcomeObserved += altarEvents.Add;
            yield return null;

            // 1) Active ability -> Altar ritual rejected
            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);

            yield return InSimulation(() =>
            {
                Assert.That(SocketAltarRitualRequest.TryCreate(
                    false, 0, (int)SocketAltarPaymentKind.Materials, -1, out SocketAltarRitualRequest req, loot.Revision), Is.True);
                Assert.That(altar.TryRequestRitual(setup.Avatar, req), Is.True);
            });
            yield return WaitUntil(() => altarEvents.Count == 1);
            Assert.That(altarEvents[0].Kind, Is.EqualTo(SocketAltarOutcomeKind.Rejected));
            Assert.That(altar.IsReserved, Is.False);
            Assert.That(setup.Runtime.HasActiveExecution, Is.True, "Ability must continue uninterrupted.");

            setup.Behaviour.Complete = true;
            yield return WaitUntil(() => !setup.Runtime.HasActiveExecution);

            // 2) Active consumable -> Altar ritual rejected
            Assert.That(consume.TryRequestConsume(Potion), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);

            yield return InSimulation(() =>
            {
                Assert.That(SocketAltarRitualRequest.TryCreate(
                    false, 0, (int)SocketAltarPaymentKind.Materials, -1, out SocketAltarRitualRequest req, loot.Revision), Is.True);
                Assert.That(altar.TryRequestRitual(setup.Avatar, req), Is.True);
            });
            yield return WaitUntil(() => altarEvents.Count == 2);
            Assert.That(altarEvents[1].Kind, Is.EqualTo(SocketAltarOutcomeKind.Rejected));
            Assert.That(altar.IsReserved, Is.False);
            Assert.That(consume.IsConsuming, Is.True, "Consumable must continue uninterrupted.");
        }

        [UnityTest]
        public IEnumerator LootOperations_DuringActiveAbilityOrLockpicking_AreRejectedWithoutCancelingRunningAction()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("charge"), default), "charge");
            var transfer = setup.Avatar.GetComponent<PlayerLootTransferNetworkController>();
            var drop = setup.Avatar.GetComponent<PlayerLootDropNetworkController>();
            var split = setup.Avatar.GetComponent<PlayerLootSplitNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            var interaction = setup.Avatar.GetComponent<PlayerInteractionNetworkController>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized);

            var chestObj = SpawnUnlockedChest(new LootEntry(Fragment, 4));
            var chest = chestObj.GetComponent<NetworkLootContainer>();
            Physics2D.SyncTransforms();

            yield return InSimulation(() =>
            {
                AddItem(loot, Potion, 4);
                AddItem(loot, Lockpick, 2);
            });

            // 1) While ability is executing, transfer / drop / split must be rejected without stopping ability
            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);
            int revBefore = loot.Revision;

            Assert.That(transfer.TryRequestTransfer(chest.Id, loot.Id, Fragment, LootTransferQuantityMode.SingleUnit), Is.False);
            Assert.That(drop.TryRequestDrop(Potion, LootTransferQuantityMode.SingleUnit), Is.False);
            Assert.That(split.TryRequestSplit(0, 1, 5, revBefore), Is.False);
            yield return WaitTicks();

            Assert.That(setup.Runtime.HasActiveExecution, Is.True);
            Assert.That(setup.Behaviour.Stops, Is.Zero);
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(4));
            Assert.That(chest.GetLootAmount(Fragment), Is.EqualTo(4));

            setup.Behaviour.Complete = true;
            yield return WaitUntil(() => !setup.Runtime.HasActiveExecution);

            // 2) While lockpicking is active, transfer / drop / split must be rejected without stopping lockpicking
            SetField(interaction, "_lockpickDurationSeconds", 0.5f);
            var lockedObj = _runner.Spawn(LoadPrefab(LockedChestGuid), Vector3.left, Quaternion.identity, null,
                (runner, instance) => Assert.That(
                    instance.GetComponent<NetworkLootContainer>().TrySetInitialContentOverride(runner, instance, Array.Empty<LootEntry>()),
                    Is.True));
            var lockedInteractable = lockedObj.GetComponent<NetworkLootContainerInteractable>();
            Physics2D.SyncTransforms();

            yield return InSimulation(() =>
            {
                var r = lockedInteractable.Interact(new InteractionRequest(setup.Character.Id, lockedInteractable.Id, _runner.Tick));
                Assert.That(r.Success, Is.True);
            });
            Assert.That(interaction.IsLockpicking, Is.True);

            Assert.That(transfer.TryRequestTransfer(chest.Id, loot.Id, Fragment, LootTransferQuantityMode.SingleUnit), Is.False);
            Assert.That(drop.TryRequestDrop(Potion, LootTransferQuantityMode.SingleUnit), Is.False);
            Assert.That(split.TryRequestSplit(0, 1, 5, loot.Revision), Is.False);
            yield return WaitTicks();

            Assert.That(interaction.IsLockpicking, Is.True);
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(4));
            Assert.That(chest.GetLootAmount(Fragment), Is.EqualTo(4));
        }

        [UnityTest]
        public IEnumerator ConsumableClientRequest_DuringActiveAbility_RejectsWithoutLeavingRequestInFlight()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("charge"), default), "charge");
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized);

            yield return InSimulation(() =>
            {
                AddItem(loot, Potion, 2);
                Damage(setup.Character, 20f);
            });

            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);

            var rejections = new List<ConsumableFailureReason>();
            consume.ConsumeRejected += rejections.Add;

            bool accepted = consume.TryRequestConsume(Potion);
            Assert.That(accepted, Is.False, "Client should reject immediately while ability executes.");
            Assert.That(consume.HasRequestInFlight, Is.False, "Rejected request must not occupy HasRequestInFlight.");

            yield return null;
            Assert.That(rejections, Is.EqualTo(new[] { ConsumableFailureReason.AbilityInProgress }));
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(2));
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);
        }

        // ---- Baseline Regression Tests (S1, S2, S3, S4, S5, S7) ----

        [UnityTest]
        public IEnumerator Consumable_DuringActiveAbility_RejectsThrowableAndPotion_AndRecoversAfterEnd()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("charge"), default), "charge");
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized);

            yield return InSimulation(() =>
            {
                AddItem(loot, Potion, 2);
                AddItem(loot, ExplosiveBomb, 2);
                Damage(setup.Character, 20f);
            });

            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);
            float hpBefore = setup.Character.Health;

            Assert.That(consume.TryRequestConsume(Potion), Is.False);
            Assert.That(consume.TryRequestConsume(ExplosiveBomb, Vector2.right * 2f), Is.False);
            yield return WaitTicks();

            Assert.That(consume.IsConsuming, Is.False);
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(2));
            Assert.That(loot.GetLootAmount(ExplosiveBomb), Is.EqualTo(2));
            Assert.That(setup.Character.Health, Is.EqualTo(hpBefore));
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);

            // End ability and confirm immediate acceptance without special retry or queued stale input
            setup.Behaviour.Complete = true;
            yield return WaitUntil(() => !setup.Runtime.HasActiveExecution);
            yield return WaitTicks();
            Assert.That(consume.IsConsuming, Is.False, "Rejected consumable must never auto-queue.");

            Assert.That(consume.TryRequestConsume(Potion), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);
            yield return WaitUntil(() => !consume.IsConsuming);
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(1));
            Assert.That(setup.Character.Health, Is.GreaterThan(hpBefore));
        }

        [UnityTest]
        public IEnumerator Ability_DuringActiveConsumable_IsRejectedWithoutCostOrCooldown_AndRecoversAfterEnd()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("arcane_projectile"), default), "arcane_projectile");
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            var mana = setup.Avatar.GetComponent<PlayerManaNetworkController>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized && mana.IsInitialized);

            yield return InSimulation(() =>
            {
                AddItem(loot, Potion, 2);
                AddItem(loot, SmokeBomb, 2);
                Damage(setup.Character, 20f);
            });

            // 1) Timed potion channel
            Assert.That(consume.TryRequestConsume(Potion), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);
            float manaBefore = mana.CurrentMana;

            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.False);
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.False);
            Assert.That(mana.CurrentMana, Is.EqualTo(manaBefore));
            Assert.That(setup.Behaviour.Begins, Is.Zero);
            Assert.That(consume.IsConsuming, Is.True, "Consumable must continue without interruption.");

            yield return WaitUntil(() => !consume.IsConsuming);
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(1));

            // 2) Aimed throwable channel (SmokeBomb 0.5s channel)
            Assert.That(consume.TryRequestConsume(SmokeBomb, Vector2.right * 2f), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);

            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.False);
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.False);
            Assert.That(mana.CurrentMana, Is.EqualTo(manaBefore));

            yield return WaitUntil(() => !consume.IsConsuming);
            _inputDriver.Buttons = default;
            yield return WaitTicks();
            Assert.That(setup.Behaviour.Begins, Is.Zero, "Rejected ability press must not queue.");

            // 3) After consumable finishes, ability succeeds immediately (even while SmokeZone persists in world)
            yield return PressSlot1();
            Assert.That(setup.Behaviour.Begins, Is.EqualTo(1));
            Assert.That(mana.CurrentMana, Is.LessThan(manaBefore));
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.True);
        }

        [UnityTest]
        public IEnumerator IndependentEffectAndOtherSlotCooldown_DoNotBlockUnrelatedActions()
        {
            yield return StartRunner();
            _ownedAssets.Add(TestWalkableFloor.Create(Vector2.zero, Vector2.one * 60f));
            var setup = SpawnPlayer(
                new PreparedAbilityLoadout(new AbilityId("trap"), new AbilityId("protective_orbs")),
                null);
            // Replace test behaviour with real Trap + ProtectiveOrbs from prefab
            var behaviours = setup.Avatar.GetComponentsInChildren<AbilityExecutionBehaviour>(true);
            SetField(setup.Runtime, "_executionBehaviours", behaviours);
            var mana = setup.Avatar.GetComponent<PlayerManaNetworkController>();
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            yield return WaitUntil(() => setup.Runtime.IsInitialized && mana.IsInitialized);

            yield return InSimulation(() =>
            {
                AddItem(loot, Potion, 2);
                Damage(setup.Character, 20f);
            });

            // Cast Trap (Slot 1): spawns persistent NetworkTrap and puts Slot 1 on cooldown
            yield return PressSlot1();
            yield return WaitUntil(() => !setup.Runtime.HasActiveExecution);
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot1), Is.True);
            Assert.That(Object.FindObjectsByType<NetworkTrap>(FindObjectsSortMode.None).Length, Is.EqualTo(1));

            // Slot 1 cooldown + active independent Trap must NOT block Slot 2 (Protective Orbs)
            yield return PressSlot2();
            yield return WaitUntil(() => !setup.Runtime.HasActiveExecution);
            Assert.That(setup.Runtime.IsOnCooldown(UniversalAbilitySlot.Slot2), Is.True);
            var orbs = setup.Avatar.GetComponent<ProtectiveOrbsNetworkEffect>();
            Assert.That(orbs != null && orbs.IsActive, Is.True);

            // Active independent Trap + Protective Orbs + both slots on cooldown must NOT block consumable
            Assert.That(consume.TryRequestConsume(Potion), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);
            yield return WaitUntil(() => !consume.IsConsuming);
            Assert.That(loot.GetLootAmount(Potion), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator WorldInteraction_DuringActiveAbilityOrConsumable_IsRejected_WhileSelfReviveRemainsDoc13()
        {
            yield return StartRunner();
            var setup = SpawnPlayer(new PreparedAbilityLoadout(new AbilityId("charge"), default), "charge");
            var interaction = setup.Avatar.GetComponent<PlayerInteractionNetworkController>();
            var consume = setup.Avatar.GetComponent<PlayerConsumableNetworkController>();
            var loot = setup.Avatar.GetComponent<PlayerLootReceiver>();
            var recovery = setup.Avatar.GetComponent<PlayerDownedRecoveryNetworkController>();
            SetField(recovery, "_selfReviveDurationSeconds", 0.4f);
            yield return WaitUntil(() => setup.Runtime.IsInitialized);

            var chestObj = SpawnUnlockedChest(new LootEntry(Fragment, 2));
            Physics2D.SyncTransforms();

            var events = new List<InteractionPresentationEvent>();
            interaction.InteractionResolved += events.Add;

            yield return InSimulation(() =>
            {
                AddItem(loot, Potion, 2);
                AddItem(loot, PlayerDownedRecoveryNetworkController.SelfReviverLootId, 1);
                Damage(setup.Character, 20f);
            });

            // 1) World interaction during ability -> rejected
            yield return PressSlot1();
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);
            yield return PressInteract();
            yield return WaitUntil(() => events.Count == 1);
            Assert.That(events[0].Success, Is.False);
            Assert.That(events[0].FailureReason, Is.EqualTo(InteractionFailureReason.InteractorUnavailable));
            Assert.That(setup.Runtime.HasActiveExecution, Is.True);

            setup.Behaviour.Complete = true;
            yield return WaitUntil(() => !setup.Runtime.HasActiveExecution);

            // 2) World interaction during consumable -> rejected
            Assert.That(consume.TryRequestConsume(Potion), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);
            yield return PressInteract();
            yield return WaitUntil(() => events.Count == 2);
            Assert.That(events[1].Success, Is.False);
            Assert.That(events[1].FailureReason, Is.EqualTo(InteractionFailureReason.InteractorUnavailable));
            Assert.That(consume.IsConsuming, Is.True);
            yield return WaitUntil(() => !consume.IsConsuming);

            // 3) Downed Self-Revive via F preserves Doc 13
            yield return InSimulation(() => Assert.That(
                setup.Avatar.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True));
            Assert.That(setup.Character.IsDowned, Is.True);
            yield return PressInteract();
            Assert.That(recovery.IsSelfReviveChanneling, Is.True);
            yield return WaitUntil(() => !setup.Character.IsDowned);
            Assert.That(loot.GetLootAmount(PlayerDownedRecoveryNetworkController.SelfReviverLootId), Is.Zero);
        }

        // ---- Helpers ----

        private IEnumerator StartRunner()
        {
            var owner = new GameObject(nameof(CombatActionExclusivityPlayModeTests));
            _runner = owner.AddComponent<NetworkRunner>();
            _inputDriver = owner.AddComponent<ExclusivityInputDriver>();
            owner.AddComponent<EntityRegistry>();
            _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();

            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out var team1), Is.True);
            var host = new ProfileId("excl-player-1");
            Assert.That(RaidLaunchContext.TryCreate(code, host, new[] { new RaidLaunchParticipant(host, team1) }, host, 1, out var launch), Is.True);
            Assert.That(owner.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us98-excl-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private (NetworkObject Avatar, PlayerCharacter Character, PlayerAbilityRuntimeNetworkController Runtime, TestAbilityExecutionBehaviour Behaviour)
            SpawnPlayer(PreparedAbilityLoadout prepared, string overrideBehaviourId = null, LootDefinitionCatalog overrideCatalog = null)
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attributes), Is.True);
            Assert.That(RaidParticipantId.TryCreate(1, out var pid), Is.True);
            var participant = _runner.Spawn(LoadPrefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    "excl-player-1", pid, attributes, ExperienceCurve.InitialLevel, 0, "excl-test",
                    preparedAbilities: prepared)).GetComponent<NetworkRaidParticipant>();

            TestAbilityExecutionBehaviour testBehaviour = null;
            var avatar = _runner.Spawn(LoadPrefab(PlayerGuid), Vector3.zero, Quaternion.identity, _runner.LocalPlayer,
                onBeforeSpawned: (_, instance) =>
                {
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object);
                    var runtime = instance.GetComponent<PlayerAbilityRuntimeNetworkController>();
                    SetField(instance.GetComponent<PlayerStaminaNetworkController>(), "_regenerationPerSecond", 0f);

                    if (overrideCatalog != null)
                    {
                        SetField(instance.GetComponent<PlayerLootReceiver>(), "_lootCatalog", overrideCatalog);
                        SetField(instance.GetComponent<PlayerConsumableNetworkController>(), "_lootCatalog", overrideCatalog);
                        SetField(instance.GetComponent<PlayerLootTransferNetworkController>(), "_lootCatalog", overrideCatalog);
                        SetField(instance.GetComponent<PlayerLootDropNetworkController>(), "_lootCatalog", overrideCatalog);
                    }

                    if (!string.IsNullOrEmpty(overrideBehaviourId))
                    {
                        var catalog = (AbilityDefinitionCatalog)typeof(PlayerAbilityRuntimeNetworkController)
                            .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runtime);
                        Assert.That(catalog.TryGet(new AbilityId(overrideBehaviourId), out var def), Is.True);
                        testBehaviour = instance.gameObject.AddComponent<TestAbilityExecutionBehaviour>();
                        SetField(testBehaviour, "_definition", def, typeof(AbilityExecutionBehaviour));
                        SetField(runtime, "_executionBehaviours", new AbilityExecutionBehaviour[] { testBehaviour });
                    }
                });
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            return (avatar, avatar.GetComponent<PlayerCharacter>(), avatar.GetComponent<PlayerAbilityRuntimeNetworkController>(), testBehaviour);
        }

        private NetworkObject SpawnUnlockedChest(params LootEntry[] entries)
        {
            return _runner.Spawn(LoadPrefab(UnlockedChestGuid), Vector3.right, Quaternion.identity, null,
                (runner, instance) => Assert.That(
                    instance.GetComponent<NetworkLootContainer>().TrySetInitialContentOverride(runner, instance, entries),
                    Is.True));
        }

        private NetworkSocketAltar SpawnAltar(Vector3 position, float durationSeconds)
        {
            string[] guids = AssetDatabase.FindAssets("t:Prefab");
            NetworkObject altarPrefab = null;
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null && go.GetComponent<NetworkSocketAltar>() != null)
                {
                    altarPrefab = go.GetComponent<NetworkObject>();
                    break;
                }
            }
            Assert.That(altarPrefab, Is.Not.Null, "SocketAltar prefab must exist in Assets.");
            var spawned = _runner.Spawn(altarPrefab, position, Quaternion.identity, null, (_, instance) =>
                SetField(instance.GetComponent<NetworkSocketAltar>(), "_ritualDurationSeconds", durationSeconds));
            return spawned.GetComponent<NetworkSocketAltar>();
        }

        private LootDefinitionCatalog BuildAltarCatalog(out LootDefinition chestDef)
        {
            var playerPrefab = LoadPrefab(PlayerGuid);
            var source = playerPrefab.GetComponent<PlayerLootReceiver>().LootCatalog;
            LootDefinition Clone(LootId id)
            {
                Assert.That(source.TryGet(id.Value, out var orig), Is.True, $"Missing {id.Value}");
                var copy = Object.Instantiate(orig);
                _ownedAssets.Add(copy);
                return copy;
            }

            chestDef = Clone(ChestArmor);
            var sacrifice = Clone(SacrificeArmor);
            SetField(sacrifice, "_objectValue", 400);
            var catalog = ScriptableObject.CreateInstance<LootDefinitionCatalog>();
            _ownedAssets.Add(catalog);
            SetField(catalog, "_definitions", new List<LootDefinition>
            {
                chestDef, sacrifice, Clone(Fragment), Clone(AttunementGem), Clone(Potion)
            });
            Assert.That(catalog.TryValidate(out string err), Is.True, err);
            return catalog;
        }

        private void AddItem(PlayerLootReceiver loot, LootId item, int count)
        {
            var req = new LootTransferRequest(new EntityId(999), loot.Id, item, count, _runner.Tick);
            var origin = RaidLootOriginTransfer.Dungeon(count);
            Assert.That(loot.ValidateRaidLootOriginReceive(req, origin), Is.EqualTo(LootTransferFailureReason.None));
            loot.CommitRaidLootReceive(req, origin);
        }

        private void Damage(PlayerCharacter character, float amount) =>
            character.ApplyDamage(new DamageRequest(new EntityId(999), character.Id, amount,
                DamageType.TrueDamage, Vector2.right, Vector2.zero, _runner.Tick));

        private NetworkObject LoadPrefab(string guid)
        {
            var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private IEnumerator InSimulation(Action action)
        {
            int prev = _driver.CompletionSequence;
            _driver.RequestOperation(action);
            yield return WaitUntil(() => _driver.CompletionSequence != prev);
        }

        private IEnumerator WaitTicks(int count = 3)
        {
            int until = _runner.Tick.Raw + count;
            yield return WaitUntil(() => _runner.Tick.Raw >= until);
        }

        private IEnumerator PressSlot1()
        {
            _inputDriver.Buttons = default;
            yield return WaitTicks();
            _inputDriver.Buttons.Set(PlayerInputButton.AbilitySlot1, true);
            yield return WaitTicks();
        }

        private IEnumerator PressSlot2()
        {
            _inputDriver.Buttons = default;
            yield return WaitTicks();
            _inputDriver.Buttons.Set(PlayerInputButton.AbilitySlot2, true);
            yield return WaitTicks();
        }

        private IEnumerator PressInteract()
        {
            _inputDriver.Buttons = default;
            yield return WaitTicks();
            _inputDriver.Buttons.Set(PlayerInputButton.Interact, true);
            yield return WaitTicks();
            _inputDriver.Buttons = default;
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds = 8f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "Expected PlayMode state was not reached before timeout.");
        }

        private static void SetField(object target, string name, object value, Type declaringType = null) =>
            (declaringType ?? target.GetType()).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(target, value);

        private sealed class ExclusivityInputDriver : NetworkRunnerCallbacksAdapter
        {
            public NetworkButtons Buttons;

            public override void OnInput(NetworkRunner runner, NetworkInput input)
            {
                input.Set(new PlayerNetworkInput { Buttons = Buttons });
            }
        }
    }
}
#endif
