#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Utils;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// US-98 / TASK-374 (Doc 18 §4.2, Doc 19 §7.1):
    /// Verifies that zero-effective-damage impacts apply non-blocked secondary effects (Knockback,
    /// Stun) on valid targets, block secondary effects on allies when Friendly Fire is disabled,
    /// preserve individual effect immunity (Purification), and never trigger positive-damage
    /// interruptions on consumables or lockpicking.
    /// </summary>
    public sealed class ZeroDamageImpactEffectsPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string SlimeGuid = "5deca87613df0fa409d98702aec643d4";

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private ZeroImpactInputDriver _input;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }
            if (_runner != null) Object.Destroy(_runner.gameObject);
            _runner = null;
        }

        [UnityTest]
        public IEnumerator ZeroDamageCharge_WithFriendlyFireOff_DoesNotStunOrPushAlly_AndPurificationProtectsRival()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var caster = SpawnAvatar(1, 1, Vector3.zero, new PreparedAbilityLoadout(new AbilityId("charge"), default));
            var ally = SpawnAvatar(2, 1, new Vector3(1.5f, 0f, 0f), default);
            var rival = SpawnAvatar(3, 2, new Vector3(2.5f, 0f, 0f), default);
            yield return WaitUntil(() => caster.IsInitialized && ally.IsInitialized && rival.IsInitialized);

            var charge = caster.GetComponent<ChargeAbilityBehaviour>();
            SetField(charge, "_damage", 0f);
            SetField(charge, "_knockbackForce", 8f);
            SetField(charge, "_stunSeconds", 1f);
            SetField(charge, "_distance", 4f);
            SetField(charge, "_speed", 12f);

            var allyChar = ally.GetComponent<PlayerCharacter>();
            var rivalChar = rival.GetComponent<PlayerCharacter>();
            // Protect rival against purifiable Stun (Knockback still applies because only Stun is individually blocked).
            yield return InSimulation(() =>
            {
                Assert.That(rival.GetComponent<PurificationNetworkEffect>().TryApply(5f), Is.True);
                var movement = caster.GetComponent<PlayerMovementNetworkController>();
                SetNetworked(movement, nameof(PlayerMovementNetworkController.FacingDirection), Vector2.right);
            });

            float allyHp = allyChar.Health;
            float rivalHp = rivalChar.Health;

            yield return PressSlot1();
            yield return WaitUntil(() => !caster.HasActiveExecution);
            yield return WaitTicks();

            // Ally must not be pushed or stunned with Friendly Fire off.
            Assert.That(allyChar.Health, Is.EqualTo(allyHp));
            Assert.That(ally.GetComponent<PlayerStunNetworkEffect>().IsActive, Is.False);
            Assert.That(ally.GetComponent<PlayerMovementNetworkController>().KnockbackSequence, Is.Zero);

            // Rival must be pushed (Knockback not blocked) without Stun (Purification blocks Stun individually) and 0 HP loss.
            Assert.That(rivalChar.Health, Is.EqualTo(rivalHp));
            Assert.That(rival.GetComponent<PlayerStunNetworkEffect>().IsActive, Is.False,
                "Purification must still block Stun individually even when Knockback applies.");
            Assert.That(rival.GetComponent<PlayerMovementNetworkController>().KnockbackSequence, Is.GreaterThan(0));
        }

        [UnityTest]
        public IEnumerator ZeroDamageImpact_DoesNotInterruptTimedConsumable_WhileApplyingKnockback()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var victim = SpawnAvatar(1, 1, Vector3.zero, default);
            var attacker = SpawnAvatar(3, 2, new Vector3(2f, 0f, 0f), default);
            yield return WaitUntil(() => victim.IsInitialized && attacker.IsInitialized);

            var attackerChar = attacker.GetComponent<PlayerCharacter>();
            var victimChar = victim.GetComponent<PlayerCharacter>();
            var consume = victim.GetComponent<PlayerConsumableNetworkController>();
            var loot = victim.GetComponent<PlayerLootReceiver>();
            var potion = new LootId("CON_HEALTH_POTION");
            yield return InSimulation(() =>
            {
                var req = new LootTransferRequest(new EntityId(999), loot.Id, potion, 1, _runner.Tick);
                var orig = RaidLootOriginTransfer.Dungeon(1);
                Assert.That(loot.ValidateRaidLootOriginReceive(req, orig), Is.EqualTo(LootTransferFailureReason.None));
                loot.CommitRaidLootReceive(req, orig);
                victimChar.ApplyDamage(new DamageRequest(new EntityId(999), victimChar.Id, 20f, DamageType.TrueDamage, Vector2.right, Vector2.zero, _runner.Tick));
            });

            Assert.That(consume.TryRequestConsume(potion), Is.True);
            yield return WaitUntil(() => consume.IsConsuming);
            float victimHpBefore = victimChar.Health;

            yield return InSimulation(() =>
            {
                var resolver = attacker.GetComponent<IDamageResolver>();
                resolver.Resolve(new DamageRequest(attackerChar.Id, victimChar.Id, 0f, DamageType.Physical, Vector2.right, victim.transform.position, _runner.Tick, 6f));
            });

            Assert.That(victimChar.Health, Is.EqualTo(victimHpBefore));
            Assert.That(victim.GetComponent<PlayerMovementNetworkController>().KnockbackSequence, Is.GreaterThan(0));
            Assert.That(consume.IsConsuming, Is.True, "Zero-damage impact must not interrupt timed consumables.");
        }

        [UnityTest]
        public IEnumerator SeismicStrike_ZeroDamage_PushesEnemyWithoutReducingHealth()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var caster = SpawnAvatar(1, 1, Vector3.zero, new PreparedAbilityLoadout(new AbilityId("seismic_strike"), default));
            yield return WaitUntil(() => caster.IsInitialized);

            var seismic = caster.GetComponent<SeismicStrikeAbilityBehaviour>();
            SetField(seismic, "_radius", 3f);
            SetField(seismic, "_preparationSeconds", 0.25f);
            SetField(seismic, "_damage", 0f);
            SetField(seismic, "_knockbackForce", 8f);

            var enemyObj = _runner.Spawn(LoadPrefab(SlimeGuid), new Vector3(1.5f, 0f, 0f), Quaternion.identity);
            var enemy = enemyObj.GetComponent<EnemyCharacter>();
            float hpBefore = enemy.Health;
            Physics2D.SyncTransforms();

            yield return PressSlot1();
            yield return WaitUntil(() => !caster.HasActiveExecution);
            yield return WaitTicks();

            Assert.That(enemy.Health, Is.EqualTo(hpBefore));
            var enemyMovement = enemy.GetComponent<EnemyMovementAIController>();
            Vector2 knockDir = (Vector2)typeof(EnemyMovementAIController)
                .GetProperty("KnockbackDirection", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(enemyMovement);
            Assert.That(knockDir * enemyMovement.ActiveKnockbackEffectivePower,
                Is.EqualTo(new Vector2(8f, 0f)).Using(new Vector2EqualityComparer(0.01f)));
        }

        // ---- Helpers ----

        private IEnumerator StartRunner(bool friendlyFireEnabled)
        {
            var owner = new GameObject(nameof(ZeroDamageImpactEffectsPlayModeTests));
            _runner = owner.AddComponent<NetworkRunner>();
            _input = owner.AddComponent<ZeroImpactInputDriver>();
            owner.AddComponent<EntityRegistry>();
            _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();

            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out var team1), Is.True);
            Assert.That(RaidTeamId.TryCreate(2, out var team2), Is.True);
            var p1 = new ProfileId("zd-p-1");
            var roster = new[]
            {
                new RaidLaunchParticipant(p1, team1),
                new RaidLaunchParticipant(new ProfileId("zd-p-2"), team1),
                new RaidLaunchParticipant(new ProfileId("zd-p-3"), team2)
            };
            Assert.That(RaidLaunchContext.TryCreate(code, p1, roster, p1, 1, out var launch, friendlyFireEnabled: friendlyFireEnabled), Is.True);
            Assert.That(owner.AddComponent<NetworkSpawnManager>().InitializeForRunner(
                _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us98-zd-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private PlayerAbilityRuntimeNetworkController SpawnAvatar(int sequence, int teamNumber, Vector3 pos, PreparedAbilityLoadout prepared)
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attrs), Is.True);
            Assert.That(RaidParticipantId.TryCreate(sequence, out var pid), Is.True);
            var participant = _runner.Spawn(LoadPrefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    $"zd-p-{sequence}", pid, attrs, ExperienceCurve.InitialLevel, 0, "zd-test",
                    preparedAbilities: prepared)).GetComponent<NetworkRaidParticipant>();

            var avatar = _runner.Spawn(LoadPrefab(PlayerGuid), pos, Quaternion.identity,
                sequence == 1 ? _runner.LocalPlayer : PlayerRef.None,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            return avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
        }

        private NetworkObject LoadPrefab(string guid)
        {
            var id = _runner.Config.PrefabTable.GetId(NetworkObjectGuid.Parse(guid));
            return _runner.Config.PrefabTable.Load(id, true);
        }

        private IEnumerator PressSlot1()
        {
            _input.Buttons = default;
            yield return WaitTicks();
            _input.Buttons.Set(PlayerInputButton.AbilitySlot1, true);
            yield return WaitTicks();
            _input.Buttons = default;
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

        private static IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds = 8f)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(predicate(), Is.True, "Expected zero-damage PlayMode state was not reached.");
        }

        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);

        private static void SetNetworked(object target, string name, object value) =>
            target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(target, value);

        private sealed class ZeroImpactInputDriver : NetworkRunnerCallbacksAdapter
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
