#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Abilities
{
    /// <summary>Avatar-owned deadline and real trap targeting on one authoritative runner, not migration proof.</summary>
    public sealed class PlayerImmobilizationPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string TrapGuid = "f350a40a118648c4e8e6edf70efaa3b5";
        private const string GreenSlimePrefabGuid = "5deca87613df0fa409d98702aec643d4";
        private const float Interval = 0.25f;
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private CharacterAttributeState _attributes;
        private int _intervalTicks;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner == null) yield break;
            var shutdown = _runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
            Object.Destroy(_runner.gameObject);
        }

        [UnityTest]
        public IEnumerator Deadline_RefreshesWithoutStacking_ExpiresAndRefusesOutsideSimulation()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var effect = player.GetComponent<PlayerImmobilizationNetworkEffect>();
            Assert.That(effect.IsActive, Is.False);
            Assert.That(effect.TryApply(3f), Is.False);
            yield return InSimulation(() => Assert.That(effect.TryApply(3f), Is.True));
            TickTimer original = ReadDeadline(effect);
            yield return WaitTicks(3);
            yield return InSimulation(() => Assert.That(effect.TryApply(0.25f), Is.True));
            Assert.That(ReadDeadline(effect).TargetTick, Is.LessThan(original.TargetTick));
            Assert.That(effect.IsActive, Is.True);
            yield return WaitFor(() => !effect.IsActive);
        }

        [UnityTest]
        public IEnumerator Purification_RemovesActiveState_RejectsReapplicationDuringProtection()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var effect = player.GetComponent<PlayerImmobilizationNetworkEffect>();
            var purification = player.GetComponent<PurificationNetworkEffect>();
            yield return InSimulation(() =>
            {
                Assert.That(effect.TryApply(3f), Is.True);
                Assert.That(purification.HasPurifiableState, Is.True);
                Assert.That(purification.TryApply(0.25f), Is.True);
                Assert.That(effect.IsActive, Is.False);
                Assert.That(purification.HasPurifiableState, Is.False);
                Assert.That(effect.TryApply(3f), Is.False);
            });
            yield return WaitFor(() => !purification.IsProtectedFromPurifiableStates);
            yield return InSimulation(() => Assert.That(effect.TryApply(3f), Is.True));
            Assert.That(effect.IsActive, Is.True);
        }

        [UnityTest]
        public IEnumerator StateCopyAndSpawnedReplay_KeepDeadline_DeathClearsRestriction()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var target = SpawnAvatar(2, Vector3.right * 20f);
            var effect = player.GetComponent<PlayerImmobilizationNetworkEffect>();
            var copied = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            yield return InSimulation(() => Assert.That(effect.TryApply(3f), Is.True));
            TickTimer deadline = ReadDeadline(effect);
            yield return InSimulation(() =>
            {
                copied.CopyStateFrom(effect);
                copied.Spawned();
                copied.Spawned();
                Assert.That(ReadDeadline(copied), Is.EqualTo(deadline));
                Assert.That(copied.IsActive, Is.True);
                typeof(CharacterBase).GetProperty("Health", Members).SetValue(target, 0f);
                Assert.That(copied.IsActive, Is.False);
            });
            yield return WaitTicks(2);
            Assert.That(ReadDeadline(copied).IsRunning, Is.False);
        }

        [UnityTest]
        public IEnumerator Downed_ClearsDeadlineAndRefusesReapplication()
        {
            yield return Begin();
            var player = SpawnAvatar(1, Vector3.zero);
            var effect = player.GetComponent<PlayerImmobilizationNetworkEffect>();
            yield return InSimulation(() =>
            {
                Assert.That(effect.TryApply(3f), Is.True);
                Assert.That(player.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True);
                Assert.That(effect.IsActive, Is.False);
                Assert.That(effect.TryApply(3f), Is.False);
            });
            yield return WaitTicks(2);
            Assert.That(ReadDeadline(effect).IsRunning, Is.False);
        }

        [UnityTest]
        public IEnumerator Trap_AlliesUnknownAndProtectedRivalDoNotConsume_EligibleRivalTriggersAndTakesPeriodicDamageWhileImmobilized()
        {
            yield return Begin();
            Vector3 center = new Vector3(60f, 0f, 0f);
            var caster = SpawnAvatar(1, Vector3.zero);
            var teammate = SpawnAvatar(3, center); // Initial teammate.
            var unknown = SpawnAvatar(4, center); // Not present in the frozen roster.
            var rival = SpawnAvatar(2, center);
            var effect = rival.GetComponent<PlayerImmobilizationNetworkEffect>();
            var purification = rival.GetComponent<PurificationNetworkEffect>();
            // Long enough to outlive the three spawns and a frame hitch that simulates many ticks at once.
            yield return InSimulation(() => Assert.That(purification.TryApply(3f), Is.True));
            var trapObject = _runner.Spawn(Load(TrapGuid), center, Quaternion.identity,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkTrap>().InitializeNetworkState(
                    caster.Id, 10f, 1.5f, LayerMask.GetMask("Character"), 3f, 2f, 0.1f,
                    DamageType.Physical, true, 0.5f));
            NetworkId trapId = trapObject.Id;
            int triggers = 0;
            trapObject.GetComponent<NetworkTrap>().Triggered += id =>
            {
                Assert.That(id, Is.EqualTo(rival.Id));
                triggers++;
            };
            float health = rival.Health;
            float teammateHealth = teammate.Health;
            float unknownHealth = unknown.Health;
            yield return WaitTicks(3);
            Assert.That(purification.IsProtectedFromPurifiableStates, Is.True, "Precondition: the rival is still protected.");
            Assert.That(_runner.TryFindObject(trapId, out _), Is.True);
            Assert.That(triggers, Is.Zero);
            yield return WaitFor(() => effect.IsActive);
            Assert.That(triggers, Is.EqualTo(1));
            Assert.That(_runner.TryFindObject(trapId, out _), Is.False);
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(caster.Id), "The caster is credited with the damage.");
            yield return WaitFor(() => rival.Health < health);
            yield return WaitFor(() => !effect.IsActive);
            yield return WaitTicks(3);
            float afterExpiry = rival.Health;
            yield return WaitTicks(_intervalTicks * 3);
            Assert.That(afterExpiry, Is.LessThan(health), "The eligible rival takes the trap's periodic damage.");
            Assert.That(rival.Health, Is.EqualTo(afterExpiry), "No damage once the immobilization is over.");
            Assert.That(teammate.Health, Is.EqualTo(teammateHealth), "A teammate never triggers or suffers the trap.");
            Assert.That(unknown.Health, Is.EqualTo(unknownHealth), "An unresolved affiliation never triggers or suffers the trap.");
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(default(EntityId)));
        }

        [UnityTest]
        public IEnumerator Trap_AcceptedImmobilizationOnRival_RecordsCrowdControlContributionByTheCaster()
        {
            yield return Begin();
            Vector3 center = new Vector3(60f, 0f, 0f);
            var caster = SpawnAvatar(1, Vector3.zero);
            var rival = SpawnAvatar(2, center);
            var effect = rival.GetComponent<PlayerImmobilizationNetworkEffect>();
            var tracker = rival.GetComponent<CombatContributionTracker>();
            Assert.That(RaidParticipantId.TryCreate(1, out var casterParticipant), Is.True);
            var trapObject = _runner.Spawn(Load(TrapGuid), center, Quaternion.identity,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkTrap>().InitializeNetworkState(
                    caster.Id, 10f, 1.5f, LayerMask.GetMask("Character"), 3f, 2f, 0.1f,
                    DamageType.Physical, true, 0.5f));
            bool recordedAtTrigger = false;
            int triggerTick = 0;
            int contributionTick = 0;
            var contributionKind = CombatContributionKind.None;
            trapObject.GetComponent<NetworkTrap>().Triggered += _ =>
            {
                triggerTick = _runner.Tick.Raw;
                recordedAtTrigger = tracker.TryGetLatestContribution(casterParticipant, out contributionTick, out contributionKind);
            };
            yield return WaitFor(() => effect.IsActive);
            Assert.That(recordedAtTrigger, Is.True, "The accepted trap immobilization records the caster's contribution on the trigger tick.");
            Assert.That(contributionTick, Is.EqualTo(triggerTick));
            Assert.That(contributionKind, Is.EqualTo(CombatContributionKind.CrowdControl));
        }

        [UnityTest]
        public IEnumerator Trap_CasterAvatarGone_StillTriggersOnRivalAndRecordsTheCrowdControlContribution()
        {
            yield return Begin();
            Vector3 center = new Vector3(60f, 0f, 0f);
            var caster = SpawnAvatar(1, Vector3.zero);
            EntityId casterId = caster.Id;
            Assert.That(RaidParticipantId.TryCreate(1, out var casterParticipant), Is.True);
            var trapObject = SpawnTrap(casterId, center, 0.1f);
            int triggers = 0;
            bool recordedAtTrigger = false;
            int triggerTick = 0;
            int contributionTick = 0;
            var contributionKind = CombatContributionKind.None;
            PlayerCharacter rival = null;
            trapObject.GetComponent<NetworkTrap>().Triggered += id =>
            {
                triggers++;
                triggerTick = _runner.Tick.Raw;
                var tracker = rival.GetComponent<CombatContributionTracker>();
                recordedAtTrigger = tracker.TryGetLatestContribution(casterParticipant, out contributionTick, out contributionKind);
            };
            yield return DespawnAvatar(caster);
            yield return WaitTicks(3);
            Assert.That(_runner.TryFindObject(trapObject.Id, out _), Is.True, "The trap outlives its caster's avatar.");

            rival = SpawnAvatar(2, center);
            var effect = rival.GetComponent<PlayerImmobilizationNetworkEffect>();
            yield return WaitFor(() => effect.IsActive);

            Assert.That(triggers, Is.EqualTo(1), "A trap keeps catching rivals after its caster's avatar is gone.");
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(casterId), "The damage keeps its source.");
            Assert.That(recordedAtTrigger, Is.True,
                "The accepted immobilization still records the original caster's crowd control contribution.");
            Assert.That(contributionTick, Is.EqualTo(triggerTick));
            Assert.That(contributionKind, Is.EqualTo(CombatContributionKind.CrowdControl));
        }

        [UnityTest]
        public IEnumerator Trap_CasterAvatarGone_AllyAndUnknownAffiliationStillNeverTrigger()
        {
            yield return Begin();
            Vector3 center = new Vector3(60f, 0f, 0f);
            var caster = SpawnAvatar(1, Vector3.zero);
            var trapObject = SpawnTrap(caster.Id, center, 0.1f);
            int triggers = 0;
            trapObject.GetComponent<NetworkTrap>().Triggered += _ => triggers++;
            yield return DespawnAvatar(caster);
            var teammate = SpawnAvatar(3, center);
            var unknown = SpawnAvatar(4, center);
            float teammateHealth = teammate.Health;
            float unknownHealth = unknown.Health;

            yield return WaitTicks(_intervalTicks * 4);

            Assert.That(triggers, Is.Zero, "Neither an initial teammate nor an unresolved affiliation ever triggers it.");
            Assert.That(_runner.TryFindObject(trapObject.Id, out _), Is.True);
            Assert.That(teammate.Health, Is.EqualTo(teammateHealth));
            Assert.That(unknown.Health, Is.EqualTo(unknownHealth));
        }

        [UnityTest]
        public IEnumerator Trap_CasterAvatarGoneAfterTheTrigger_PeriodicDamageStillRecordsTheDamageContribution()
        {
            yield return Begin();
            Vector3 center = new Vector3(60f, 0f, 0f);
            var caster = SpawnAvatar(1, Vector3.zero);
            EntityId casterId = caster.Id;
            var rival = SpawnAvatar(2, center);
            Assert.That(RaidParticipantId.TryCreate(1, out var casterParticipant), Is.True);
            var effect = rival.GetComponent<PlayerImmobilizationNetworkEffect>();
            var tracker = rival.GetComponent<CombatContributionTracker>();
            float health = rival.Health;
            // A long interval leaves time to remove the caster's avatar between the trigger and the first tick.
            SpawnTrap(casterId, center, 1.5f, playerImmobilizeSeconds: 4f);
            yield return WaitFor(() => effect.IsActive);
            yield return DespawnAvatar(caster);
            Assert.That(rival.Health, Is.EqualTo(health), "No damage tick has happened yet.");

            yield return WaitFor(() => rival.Health < health);

            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(casterId));
            Assert.That(tracker.TryGetLatestContribution(casterParticipant, out int tick, out var kind), Is.True);
            Assert.That(kind, Is.EqualTo(CombatContributionKind.Damage),
                "The tick of a caster whose avatar is gone still contributes, attributed to the original participant.");
            Assert.That(tick, Is.EqualTo(_runner.Tick.Raw).Within(_intervalTicks));
        }

        [UnityTest]
        public IEnumerator Trap_CommitsTheCasterParticipantAtPlacement_AndStateCopyAndSpawnedReplayKeepIt()
        {
            yield return Begin();
            var caster = SpawnAvatar(1, Vector3.zero);
            Assert.That(RaidParticipantId.TryCreate(1, out var casterParticipant), Is.True);
            var far = new Vector3(0f, 90f, 0f);
            var placed = SpawnTrap(caster.Id, far, 0.1f).GetComponent<NetworkTrap>();
            var unresolved = SpawnTrap(new EntityId(900001), far + Vector3.right * 20f, 0.1f).GetComponent<NetworkTrap>();
            var copy = SpawnTrap(new EntityId(900002), far + Vector3.right * 40f, 0.1f).GetComponent<NetworkTrap>();

            Assert.That(placed.CasterParticipant, Is.EqualTo(casterParticipant));
            Assert.That(unresolved.CasterParticipant.IsValid, Is.False, "A caster that is not a resolvable player commits nothing.");
            yield return InSimulation(() =>
            {
                copy.CopyStateFrom(placed);
                copy.Spawned();
                copy.Spawned();
            });

            Assert.That(copy.CasterParticipant, Is.EqualTo(casterParticipant), "A restored trap keeps its committed caster.");
        }

        [UnityTest]
        public IEnumerator PeriodicDamage_CommittedParticipant_IsCopiedWithTheState_AndClearedWithTheEffect()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var first = SpawnAvatar(2, Vector3.zero);
            var second = SpawnAvatar(3, Vector3.right * 20f);
            Assert.That(RaidParticipantId.TryCreate(1, out var committed), Is.True);
            var effect = first.GetComponent<PlayerImmobilizationNetworkEffect>();
            var copied = second.GetComponent<PlayerImmobilizationNetworkEffect>();

            yield return InSimulation(() => Assert.That(
                effect.TryApply(source.Id, 30f, 2f, 10f, DamageType.Physical, committed), Is.True));
            Assert.That(effect.PeriodicDamageSourceParticipant, Is.EqualTo(committed));
            yield return InSimulation(() =>
            {
                copied.CopyStateFrom(effect);
                copied.Spawned();
                copied.Spawned();
            });
            Assert.That(copied.PeriodicDamageSourceParticipant, Is.EqualTo(committed));

            yield return InSimulation(() => Assert.That(effect.TryApply(30f), Is.True));
            Assert.That(effect.PeriodicDamageSourceParticipant.IsValid, Is.False,
                "A duration-only application replaces the periodic damage and its committed source.");
        }

        [UnityTest]
        public IEnumerator PeriodicDamage_GoneSourceWithACommittedRival_RecordsOnlyConfirmedRivals()
        {
            yield return Begin();
            // The registered creature stands for a source whose avatar is gone: it is no registered player.
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var teammateTarget = SpawnAvatar(3, Vector3.right * 40f);
            Assert.That(RaidParticipantId.TryCreate(1, out var rival), Is.True);
            var rivalTracker = target.GetComponent<CombatContributionTracker>();
            var allyTracker = teammateTarget.GetComponent<CombatContributionTracker>();
            var allyEffect = teammateTarget.GetComponent<PlayerImmobilizationNetworkEffect>();
            float health = target.Health;
            float allyHealth = teammateTarget.Health;

            yield return InSimulation(() =>
            {
                Assert.That(target.GetComponent<PlayerImmobilizationNetworkEffect>()
                    .TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical, rival), Is.True);
                // Participants 1 and 3 are initial teammates: never recorded.
                Assert.That(allyEffect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical, rival), Is.True);
            });
            yield return WaitFor(() => target.Health < health && teammateTarget.Health < allyHealth);

            Assert.That(rivalTracker.TryGetLatestContribution(rival, out _, out var kind), Is.True);
            Assert.That(kind, Is.EqualTo(CombatContributionKind.Damage), "A committed confirmed rival contributes.");
            Assert.That(allyTracker.TryGetLatestContribution(rival, out _, out _), Is.False,
                "A committed teammate of the target never contributes to it.");

            // Participant 4 is not in the frozen roster: its affiliation is unresolved.
            var unknownTarget = SpawnAvatar(4, Vector3.right * 60f);
            var unknownEffect = unknownTarget.GetComponent<PlayerImmobilizationNetworkEffect>();
            float unknownHealth = unknownTarget.Health;
            yield return InSimulation(() => Assert.That(
                unknownEffect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical, rival), Is.True));
            yield return WaitFor(() => unknownTarget.Health < unknownHealth);
            Assert.That(unknownTarget.GetComponent<CombatContributionTracker>()
                .TryGetLatestContribution(rival, out _, out _), Is.False,
                "An unresolved affiliation fails closed: no contribution is recorded.");
        }

        [UnityTest]
        public IEnumerator PeriodicDamage_TicksAtTheInterval_OnlyWhileImmobilized_AndCreditsTheSource()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();
            float health = target.Health;
            int appliedAt = 0;
            bool applied = false;

            yield return InSimulation(() =>
            {
                appliedAt = _runner.Tick.Raw;
                applied = effect.TryApply(source.Id, 1f, 2f, Interval, DamageType.Magical);
            });
            Assert.That(applied, Is.True);
            Assert.That(effect.IsActive, Is.True);
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(source.Id));
            yield return WaitFor(() => !effect.IsActive);
            yield return WaitTicks(_intervalTicks * 2);

            Assert.That(recorder.Events.Count, Is.EqualTo(4), "One tick per interval, including the one on the last instant.");
            foreach (var resolved in recorder.Events)
            {
                Assert.That(resolved.Request.AttackerId, Is.EqualTo(source.Id));
                Assert.That(resolved.Request.TargetId, Is.EqualTo(target.Id));
                Assert.That(resolved.Request.Amount, Is.EqualTo(2f));
                Assert.That(resolved.Request.DamageType, Is.EqualTo(DamageType.Magical));
                Assert.That(resolved.Result.IsApplied, Is.True);
            }
            for (int i = 1; i < recorder.Events.Count; i++)
                Assert.That(recorder.Events[i].Request.SimulationTick - recorder.Events[i - 1].Request.SimulationTick,
                    Is.EqualTo(_intervalTicks), "Ticks are evenly spaced, without drift.");
            Assert.That(recorder.Events[0].Request.SimulationTick - appliedAt, Is.EqualTo(_intervalTicks).Within(1),
                "The first tick comes one interval after the application.");
            Assert.That(target.Health, Is.LessThan(health));
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(default(EntityId)), "Expiry clears the damage state.");
        }

        [UnityTest]
        public IEnumerator DurationOnlyApplication_NeverDealsDamage_AndReplacesAPreviousPeriodicDamage()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();

            yield return InSimulation(() => Assert.That(effect.TryApply(1f), Is.True));
            yield return WaitFor(() => !effect.IsActive);
            yield return WaitTicks(_intervalTicks);
            Assert.That(recorder.Events, Is.Empty, "The duration-only overload never inflicts periodic damage.");

            yield return InSimulation(() =>
            {
                Assert.That(effect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical), Is.True);
                Assert.That(effect.TryApply(30f), Is.True);
            });
            yield return WaitTicks(_intervalTicks * 3);
            Assert.That(effect.IsActive, Is.True);
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(default(EntityId)));
            Assert.That(recorder.Events, Is.Empty, "A later duration-only application replaces the periodic damage.");
        }

        [UnityTest]
        public IEnumerator Reapply_RefreshesWithoutStackingPeriodicDamage()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();

            yield return InSimulation(() =>
            {
                Assert.That(effect.TryApply(source.Id, 1f, 2f, Interval, DamageType.Physical), Is.True);
                Assert.That(effect.TryApply(source.Id, 1f, 2f, Interval, DamageType.Physical), Is.True);
            });
            yield return WaitFor(() => !effect.IsActive);
            yield return WaitTicks(_intervalTicks * 2);

            Assert.That(recorder.Events.Count, Is.EqualTo(4), "One effect, never a doubled tick.");
        }

        [UnityTest]
        public IEnumerator Purification_EndsThePeriodicDamage_WithoutRevertingDamageDealt()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var purification = target.GetComponent<PurificationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();

            yield return InSimulation(() => Assert.That(effect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical), Is.True));
            yield return WaitFor(() => recorder.Events.Count >= 2);
            int ticksAtPurify = 0;
            float healthAtPurify = 0f;
            yield return InSimulation(() =>
            {
                Assert.That(purification.TryApply(0.25f), Is.True);
                ticksAtPurify = recorder.Events.Count;
                healthAtPurify = target.Health;
            });
            yield return WaitTicks(_intervalTicks * 3);

            Assert.That(effect.IsActive, Is.False);
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(default(EntityId)));
            Assert.That(recorder.Events.Count, Is.EqualTo(ticksAtPurify), "No tick after purification.");
            Assert.That(target.Health, Is.EqualTo(healthAtPurify));
            Assert.That(healthAtPurify, Is.LessThan(target.MaxHealth));
        }

        [UnityTest]
        public IEnumerator Downed_EndsThePeriodicDamage()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();

            yield return InSimulation(() => Assert.That(effect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical), Is.True));
            yield return WaitFor(() => recorder.Events.Count >= 1);
            int ticksAtDowned = 0;
            yield return InSimulation(() =>
            {
                Assert.That(target.GetComponent<PlayerDownedStateNetworkController>().TryEnterDowned(), Is.True);
                ticksAtDowned = recorder.Events.Count;
            });
            yield return WaitTicks(_intervalTicks * 3);

            Assert.That(effect.IsActive, Is.False);
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(default(EntityId)));
            Assert.That(recorder.Events.Count, Is.EqualTo(ticksAtDowned), "A Downed player no longer suffers the periodic damage.");
        }

        [UnityTest]
        public IEnumerator Apply_WithInvalidSourceOrConfiguration_IsRejectedWithoutAnyState()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            LogAssert.Expect(UnityEngine.LogType.Error, new Regex("requires a valid source entity"));
            LogAssert.Expect(UnityEngine.LogType.Error, new Regex("rejected its configuration"));
            LogAssert.Expect(UnityEngine.LogType.Error, new Regex("rejected its configuration"));

            yield return InSimulation(() =>
            {
                Assert.That(effect.TryApply(default, 3f, 2f, Interval, DamageType.Physical), Is.False);
                Assert.That(effect.TryApply(source.Id, 0f, 2f, Interval, DamageType.Physical), Is.False);
                Assert.That(effect.TryApply(source.Id, 3f, 2f, 0f, DamageType.Physical), Is.False);
            });

            Assert.That(effect.IsActive, Is.False);
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(default(EntityId)));
        }

        [UnityTest]
        public IEnumerator RestoredSource_IsRemapped_AndOnlyTheRemappedSourceIsCreditedAfterwards()
        {
            yield return Begin();
            var stale = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var remapped = SpawnEnemy(new Vector3(0f, 80f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var staleRecorder = stale.GetComponent<DamageRecorder>();
            var remappedRecorder = remapped.GetComponent<DamageRecorder>();

            yield return InSimulation(() => Assert.That(effect.TryApply(stale.Id, 30f, 2f, Interval, DamageType.Physical), Is.True));
            int oldSource = 0;
            bool restored = false;
            yield return InSimulation(() =>
            {
                restored = effect.HasRestoredPeriodicDamage;
                oldSource = effect.GetRestoredSourceEntityIdValue();
                effect.SetRestoredSourceEntityId(remapped.Id);
            });
            yield return WaitFor(() => remappedRecorder.Events.Count >= 2);

            Assert.That(restored, Is.True);
            Assert.That(oldSource, Is.EqualTo(stale.Id.Value));
            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(remapped.Id));
            Assert.That(staleRecorder.Events, Is.Empty);
            Assert.That(effect.IsActive, Is.True, "Remapping keeps the running effect and its timers.");
        }

        [UnityTest]
        public IEnumerator CancelRestoredPeriodicDamage_EndsImmobilizationAndDamage_WhenTheSourceCannotBeRemapped()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();

            yield return InSimulation(() => Assert.That(effect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical), Is.True));
            yield return WaitFor(() => recorder.Events.Count >= 1);
            yield return InSimulation(() => effect.CancelRestoredPeriodicDamage());
            int afterCancel = recorder.Events.Count;
            yield return WaitTicks(_intervalTicks * 3);

            Assert.That(effect.IsActive, Is.False);
            Assert.That(effect.HasRestoredPeriodicDamage, Is.False);
            Assert.That(recorder.Events.Count, Is.EqualTo(afterCancel));
        }

        [UnityTest]
        public IEnumerator Restorer_RemapsTheTrapDamageSource_AndOnlyTheRemappedSourceIsCreditedAfterwards()
        {
            yield return Begin();
            var stale = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var remapped = SpawnEnemy(new Vector3(0f, 80f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var staleRecorder = stale.GetComponent<DamageRecorder>();
            var remappedRecorder = remapped.GetComponent<DamageRecorder>();
            Assert.That(stale.Id.Value, Is.EqualTo((int)stale.Object.Id.Raw),
                "The restorer keys the old source by its NetworkId, which must equal the EntityId.");
            yield return InSimulation(() => Assert.That(effect.TryApply(stale.Id, 30f, 2f, Interval, DamageType.Physical), Is.True));

            // The snapshot knows the old source (by its previous id) as the replacement object.
            yield return ApplyRestorerFixups(target, new NetworkId { Raw = (uint)stale.Id.Value }, remapped.Object);

            Assert.That(effect.PeriodicDamageSourceId, Is.EqualTo(remapped.Id));
            Assert.That(effect.IsActive, Is.True, "Remapping keeps the running immobilization and its timers.");
            yield return WaitFor(() => remappedRecorder.Events.Count >= 2);
            Assert.That(staleRecorder.Events, Is.Empty, "A stale id must never be credited after the remap.");
        }

        [UnityTest]
        public IEnumerator Restorer_CancelsImmobilizationAndDamage_WhenTheTrapDamageSourceIsNotInTheSnapshot()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var recorder = source.GetComponent<DamageRecorder>();
            yield return InSimulation(() => Assert.That(effect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical), Is.True));
            yield return WaitFor(() => recorder.Events.Count >= 1);

            // No dynamic object of the snapshot stands for the old source (for example a caster who left).
            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex(
                @"Cancelled a restored player trap immobilization: its damage source " + source.Id.Value));
            yield return ApplyRestorerFixups(target, default, null);
            int afterCancel = recorder.Events.Count;
            yield return WaitTicks(_intervalTicks * 3);

            Assert.That(effect.IsActive, Is.False, "The immobilization ends together with its damage.");
            Assert.That(effect.HasRestoredPeriodicDamage, Is.False);
            Assert.That(recorder.Events.Count, Is.EqualTo(afterCancel), "No damage is credited after the cancel.");
        }

        [UnityTest]
        public IEnumerator Restorer_KeepsTheTrapDamage_WhenTheSourceAvatarIsGoneButItsParticipantIsCommitted()
        {
            yield return Begin();
            var source = SpawnEnemy(new Vector3(0f, 60f, 0f));
            var target = SpawnAvatar(2, Vector3.zero);
            Assert.That(RaidParticipantId.TryCreate(1, out var committed), Is.True);
            var effect = target.GetComponent<PlayerImmobilizationNetworkEffect>();
            var tracker = target.GetComponent<CombatContributionTracker>();
            var recorder = source.GetComponent<DamageRecorder>();
            float health = target.Health;
            // The creature stands for a source avatar that is not part of the snapshot.
            yield return InSimulation(() => Assert.That(
                effect.TryApply(source.Id, 30f, 2f, Interval, DamageType.Physical, committed), Is.True));

            yield return ApplyRestorerFixups(target, default, null);

            Assert.That(effect.IsActive, Is.True, "The restored immobilization keeps running.");
            Assert.That(effect.PeriodicDamageSourceId, Is.Not.EqualTo(source.Id), "The stale id is detached, never credited.");
            Assert.That(effect.PeriodicDamageSourceId.Value, Is.Not.Zero);
            Assert.That(effect.PeriodicDamageSourceParticipant, Is.EqualTo(committed));
            yield return WaitFor(() => target.Health < health);
            Assert.That(recorder.Events, Is.Empty, "A stale id is never credited after the restore.");
            Assert.That(tracker.TryGetLatestContribution(committed, out _, out var kind), Is.True);
            Assert.That(kind, Is.EqualTo(CombatContributionKind.Damage), "The committed participant keeps contributing.");
        }

        [UnityTest]
        public IEnumerator Restorer_KeepsAWorkingTrap_WhenTheCasterAvatarIsGoneButItsParticipantIsCommitted()
        {
            yield return Begin();
            var caster = SpawnAvatar(1, Vector3.zero);
            var identity = SpawnAvatar(3, Vector3.right * 20f);
            Vector3 center = new Vector3(60f, 0f, 0f);
            var trapObject = SpawnTrap(caster.Id, center, 0.1f);
            NetworkId trapId = trapObject.Id;
            int triggers = 0;
            trapObject.GetComponent<NetworkTrap>().Triggered += _ => triggers++;
            yield return DespawnAvatar(caster);

            yield return ApplyRestorerFixups(identity, default, null, trapObject);
            yield return WaitTicks(5);

            Assert.That(_runner.TryFindObject(trapId, out _), Is.True, "The restored trap is not expired.");
            var rival = SpawnAvatar(2, center);
            var effect = rival.GetComponent<PlayerImmobilizationNetworkEffect>();
            yield return WaitFor(() => effect.IsActive);
            Assert.That(triggers, Is.EqualTo(1), "The restored trap still triggers on a rival.");
        }

        [UnityTest]
        public IEnumerator Restorer_ExpiresALegacyTrapWithoutACommittedCaster_WhenTheCasterIsNotInTheSnapshot()
        {
            yield return Begin();
            var identity = SpawnAvatar(3, Vector3.right * 20f);
            var trapObject = SpawnTrap(new EntityId(900001), new Vector3(60f, 0f, 0f), 0.1f);
            NetworkId trapId = trapObject.Id;
            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex("Expiring a restored NetworkTrap"));

            yield return ApplyRestorerFixups(identity, default, null, trapObject);

            yield return WaitFor(() => !_runner.TryFindObject(trapId, out _));
        }

        /// <summary>
        /// Drives the production Host Migration fixup pass (<c>ApplyEntityIdFixups</c>) over a restored set made of
        /// the target avatar, its participant and, optionally, the replacement of the old trap-damage source. The
        /// private dictionary is filled directly (as the Orbs migration fixture does for the restorer guard) because
        /// a full restore needs a Raid MatchController and a real migration.
        /// </summary>
        private IEnumerator ApplyRestorerFixups(PlayerCharacter avatar, NetworkId oldSourceId, NetworkObject replacement,
            params NetworkObject[] otherRestored)
        {
            var restorer = _runner.gameObject.AddComponent<HostMigrationSnapshotRestorer>();
            var restored = (Dictionary<NetworkId, NetworkObject>)typeof(HostMigrationSnapshotRestorer)
                .GetField("_restoredDynamicObjects", Members).GetValue(restorer);
            Assert.That(avatar.GetComponent<RaidAvatarParticipantLink>().TryResolveParticipant(out var participant), Is.True);
            // Identity entries keep the avatar and participant links resolvable; they are not under test.
            restored.Add(avatar.Object.Id, avatar.Object);
            restored.Add(participant.Object.Id, participant.Object);
            if (replacement != null) restored.Add(oldSourceId, replacement);
            foreach (var other in otherRestored) restored.Add(other.Id, other);

            Exception failure = null;
            yield return InSimulation(() =>
            {
                try
                {
                    typeof(HostMigrationSnapshotRestorer).GetMethod("ApplyEntityIdFixups", Members).Invoke(restorer, null);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            });
            Assert.That(failure, Is.Null, failure?.ToString());
        }

        private IEnumerator Begin()
        {
            var owner = new GameObject("PlayerImmobilizationTestRunner");
            _runner = owner.AddComponent<NetworkRunner>();
            PlayModeRunnerComposition.AddLocalInputContext(_runner);
            owner.AddComponent<EntityRegistry>();
            _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();
            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out var firstTeam), Is.True);
            Assert.That(RaidTeamId.TryCreate(2, out var secondTeam), Is.True);
            var host = new ProfileId("trap-player-1");
            var roster = new[]
            {
                new RaidLaunchParticipant(host, firstTeam),
                new RaidLaunchParticipant(new ProfileId("trap-player-2"), secondTeam),
                new RaidLaunchParticipant(new ProfileId("trap-player-3"), firstTeam)
            };
            Assert.That(RaidLaunchContext.TryCreate(code, host, roster, host, 1, out var launch), Is.True);
            Assert.That(owner.AddComponent<NetworkSpawnManager>().InitializeForRunner(_runner, default, default,
                Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);
            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"player-immobilization-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out _attributes), Is.True);
            _intervalTicks = TickTimer.CreateFromSeconds(_runner, Interval).RemainingTicks(_runner) ?? 0;
            Assert.That(_intervalTicks, Is.GreaterThan(1));
        }

        /// <summary>An inert creature carrying a recording damage sink: the credited source of the periodic damage.</summary>
        private EnemyCharacter SpawnEnemy(Vector3 position)
        {
            var enemy = _runner.Spawn(Load(GreenSlimePrefabGuid), position, Quaternion.identity);
            foreach (var behaviour in enemy.GetComponents<NetworkBehaviour>())
            {
                if (behaviour is EnemyFSM || behaviour is EnemyMovementAIController || behaviour is EnemyCombatAIController)
                    behaviour.enabled = false;
            }
            enemy.gameObject.AddComponent<DamageRecorder>();
            Physics2D.SyncTransforms();
            return enemy.GetComponent<EnemyCharacter>();
        }

        private PlayerCharacter SpawnAvatar(int sequence, Vector3 position)
        {
            Assert.That(RaidParticipantId.TryCreate(sequence, out var id), Is.True);
            var participant = _runner.Spawn(Load(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize($"trap-player-{sequence}", id,
                    _attributes, ExperienceCurve.InitialLevel, 0, "trap-test"))
                .GetComponent<NetworkRaidParticipant>();
            var avatar = _runner.Spawn(Load(PlayerGuid), position, Quaternion.identity,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            Assert.That(avatar.GetComponent<PlayerImmobilizationNetworkEffect>(), Is.Not.Null,
                "NetworkPlayer must compose the player immobilization effect and its serialized owner/protection.");
            return avatar.GetComponent<PlayerCharacter>();
        }

        private NetworkObject SpawnTrap(EntityId casterId, Vector3 position, float tickIntervalSeconds,
            float playerImmobilizeSeconds = 3f) =>
            _runner.Spawn(Load(TrapGuid), position, Quaternion.identity,
                onBeforeSpawned: (_, instance) => instance.GetComponent<NetworkTrap>().InitializeNetworkState(
                    casterId, 30f, 1.5f, LayerMask.GetMask("Character"), 3f, 2f, tickIntervalSeconds,
                    DamageType.Physical, true, playerImmobilizeSeconds));

        /// <summary>Removes the avatar (extraction, disconnect, cleanup) and waits until its entity is gone.</summary>
        private IEnumerator DespawnAvatar(PlayerCharacter avatar)
        {
            EntityId id = avatar.Id;
            NetworkObject avatarObject = avatar.Object;
            yield return InSimulation(() => _runner.Despawn(avatarObject));
            var registry = _runner.GetComponent<EntityRegistry>();
            yield return WaitFor(() => !registry.TryGetDamageable(id, out _));
        }

        private NetworkObject Load(string guid) =>
            _runner.Config.PrefabTable.Load(_runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid)), true);

        private IEnumerator InSimulation(Action action)
        {
            int before = _driver.CompletionSequence;
            _driver.RequestOperation(action);
            yield return WaitFor(() => _driver.CompletionSequence != before);
        }

        private IEnumerator WaitTicks(int count)
        {
            int until = _runner.Tick.Raw + count;
            yield return WaitFor(() => _runner.Tick.Raw >= until);
        }

        private static IEnumerator WaitFor(Func<bool> predicate)
        {
            float deadline = Time.realtimeSinceStartup + 8f;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "Expected authoritative immobilization state was not reached.");
        }

        private static TickTimer ReadDeadline(PlayerImmobilizationNetworkEffect effect) =>
            (TickTimer)typeof(PlayerImmobilizationNetworkEffect).GetProperty("ExpiryTimer", Members).GetValue(effect);

        private sealed class DamageRecorder : MonoBehaviour, IResolvedDamageFeedbackSink
        {
            public readonly List<DamageResolvedEvent> Events = new List<DamageResolvedEvent>();

            public void RecordResolvedDamage(in DamageResolvedEvent resolvedDamage)
            {
                if (resolvedDamage.Result.IsApplied) Events.Add(resolvedDamage);
            }
        }
    }
}
#endif
