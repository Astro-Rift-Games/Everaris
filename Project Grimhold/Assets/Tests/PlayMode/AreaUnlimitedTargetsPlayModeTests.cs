#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

namespace Tests.PlayMode.Combat
{
    /// <summary>
    /// US-98 / TASK-374 (Doc 18 §4.2, GD-3):
    /// Verifies that area effects hit every valid target within range without an arbitrary
    /// collider-buffer cap (64/16) and that invalid targets (Friendly Fire off, occluded by solid
    /// walls, dead) never receive impacts or displace valid targets.
    /// </summary>
    public sealed class AreaUnlimitedTargetsPlayModeTests
    {
        private const string PlayerGuid = "fea3a7b256f965a4eb9b965832939741";
        private const string ParticipantGuid = "c39d451563bae6e43934008a0dadc6d6";
        private const string SlimeGuid = "5deca87613df0fa409d98702aec643d4";
        private const string SpecterGuid = "35da693761f9d7244bac33c1559a3918";
        private const string BombGuid = "56d18b8e310b7684ba426e653d32a627";

        private NetworkRunner _runner;
        private PlayerAbilityRuntimeSimulationDriver _driver;
        private AreaInputDriver _input;
        private readonly List<GameObject> _scenery = new();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var go in _scenery)
            {
                if (go != null) Object.Destroy(go);
            }
            _scenery.Clear();

            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }

            if (_runner != null) Object.Destroy(_runner.gameObject);
            _runner = null;
        }

        [UnityTest]
        public IEnumerator SeismicStrike_MoreThan64ValidEnemies_HitsEveryValidEnemyOnce()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var casterRuntime = SpawnAvatar(1, Vector3.zero,
                new PreparedAbilityLoadout(new AbilityId("seismic_strike"), default));
            yield return WaitUntil(() => casterRuntime.IsInitialized);

            var seismic = casterRuntime.GetComponent<SeismicStrikeAbilityBehaviour>();
            SetField(seismic, "_radius", 6f);
            SetField(seismic, "_preparationSeconds", 1.5f); // Observable even when a frame hitch simulates many ticks at once.
            SetField(seismic, "_damage", 5f);
            SetField(seismic, "_knockbackForce", 0f);

            const int enemyCount = 70;
            var enemies = new List<EnemyCharacter>(enemyCount);
            var initialHp = new List<float>(enemyCount);
            for (int i = 0; i < enemyCount; i++)
            {
                float angle = (i / (float)enemyCount) * Mathf.PI * 2f;
                float dist = 1.5f + (i % 4) * 0.8f;
                var pos = new Vector3(Mathf.Cos(angle) * dist, Mathf.Sin(angle) * dist, 0f);
                var enemy = SpawnSlime(pos);
                enemies.Add(enemy);
                initialHp.Add(enemy.Health);
            }
            Physics2D.SyncTransforms();

            yield return PressSlot1();
            Assert.That(casterRuntime.HasActiveExecution, Is.True);
            yield return WaitUntil(() => !casterRuntime.HasActiveExecution);

            int hitCount = 0;
            for (int i = 0; i < enemyCount; i++)
            {
                float delta = initialHp[i] - enemies[i].Health;
                if (delta > 0f)
                {
                    hitCount++;
                    Assert.That(delta, Is.EqualTo(5f).Within(0.01f),
                        $"Enemy {i} should receive exactly one impact per event.");
                }
            }

            Assert.That(hitCount, Is.EqualTo(enemyCount),
                "All 70 valid enemies in area must be hit without 64-collider buffer truncation.");
        }

        [UnityTest]
        public IEnumerator SeismicStrike_InvalidTargetsMixedWithValid_ExcludedAndNeverDisplaceValidTargets()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var casterRuntime = SpawnAvatar(1, Vector3.zero,
                new PreparedAbilityLoadout(new AbilityId("seismic_strike"), default));
            yield return WaitUntil(() => casterRuntime.IsInitialized);

            var seismic = casterRuntime.GetComponent<SeismicStrikeAbilityBehaviour>();
            SetField(seismic, "_radius", 8f);
            SetField(seismic, "_preparationSeconds", 1.5f); // Observable even when a frame hitch simulates many ticks at once.
            SetField(seismic, "_damage", 5f);
            SetField(seismic, "_knockbackForce", 0f);

            // Solid wall on the left blocks 35 enemies closer to caster.
            AddWall(new Vector2(-1.2f, 0f), new Vector2(0.4f, 8f));
            var occludedEnemies = new List<EnemyCharacter>();
            for (int i = 0; i < 35; i++)
            {
                float y = -2.5f + (i % 10) * 0.5f;
                float x = -2.0f - (i / 10) * 0.4f;
                occludedEnemies.Add(SpawnSlime(new Vector3(x, y, 0f)));
            }

            // 32 dead enemies closer on top/bottom (Character/Enemies layer colliders still present unless dead-filtered).
            var deadEnemies = new List<EnemyCharacter>();
            for (int i = 0; i < 32; i++)
            {
                var dead = SpawnSlime(new Vector3(0.5f + (i % 4) * 0.3f, 2.0f + (i / 4) * 0.2f, 0f));
                deadEnemies.Add(dead);
            }
            yield return InSimulation(() =>
            {
                foreach (var dead in deadEnemies)
                {
                    SetNetworked(dead, "Health", 0f, typeof(CharacterBase));
                }
            });

            // 2 teammates (same team 1) closer to caster -> excluded by Targeting predicate.
            var allyA = SpawnAvatar(2, new Vector3(1.0f, 0.2f, 0f), default).GetComponent<PlayerCharacter>();
            var allyB = SpawnAvatar(3, new Vector3(1.0f, -0.2f, 0f), default).GetComponent<PlayerCharacter>();
            float allyAHp = allyA.Health;
            float allyBHp = allyB.Health;

            // 5 valid enemies slightly farther on the right (total colliders > 70, exceeding 64 buffer).
            var validEnemies = new List<EnemyCharacter>();
            var validHp = new List<float>();
            for (int i = 0; i < 5; i++)
            {
                var valid = SpawnSlime(new Vector3(4.5f, -1.0f + i * 0.5f, 0f));
                validEnemies.Add(valid);
                validHp.Add(valid.Health);
            }
            Physics2D.SyncTransforms();

            yield return PressSlot1();
            Assert.That(casterRuntime.HasActiveExecution, Is.True);
            yield return WaitUntil(() => !casterRuntime.HasActiveExecution);

            foreach (var occluded in occludedEnemies)
            {
                Assert.That(occluded.Health, Is.GreaterThan(0f));
            }
            Assert.That(allyA.Health, Is.EqualTo(allyAHp));
            Assert.That(allyB.Health, Is.EqualTo(allyBHp));

            for (int i = 0; i < validEnemies.Count; i++)
            {
                Assert.That(validHp[i] - validEnemies[i].Health, Is.EqualTo(5f).Within(0.01f),
                    $"Valid enemy {i} must not be displaced by closer invalid colliders.");
            }
        }

        [UnityTest]
        public IEnumerator SpecterDetonation_MoreThan16PlayersInRadius_HitsAllValidPlayersWithoutTruncating()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var specterObj = _runner.Spawn(LoadPrefab(SpecterGuid), Vector3.zero, Quaternion.identity);
            var specterAi = specterObj.GetComponent<SpecterAIController>();
            Assert.That(specterAi, Is.Not.Null);

            // Spawn 18 real PlayerCharacter instances within SpecterRules.DetonationRadius (1.5f) so a 16-slot buffer truncates.
            const int playerCount = 18;
            var players = new List<PlayerCharacter>(playerCount);
            var initialHp = new List<float>(playerCount);
            for (int i = 0; i < playerCount; i++)
            {
                float angle = (i / (float)playerCount) * Mathf.PI * 2f;
                float dist = 0.6f + (i % 2) * 0.4f;
                Vector3 pos = new Vector3(Mathf.Cos(angle) * dist, Mathf.Sin(angle) * dist, 0f);
                var avatar = _runner.Spawn(LoadPrefab(PlayerGuid), pos, Quaternion.identity);
                var player = avatar.GetComponent<PlayerCharacter>();
                players.Add(player);
                initialHp.Add(player.Health);
            }
            Physics2D.SyncTransforms();

            yield return InSimulation(() =>
            {
                SetNetworked(specterAi, "AttackTargetPosition", Vector2.zero);
                MethodInfo exec = typeof(SpecterAIController).GetMethod(
                    "ExecuteDetonation", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(exec, Is.Not.Null);
                exec.Invoke(specterAi, null);
            });

            int damaged = 0;
            for (int i = 0; i < playerCount; i++)
            {
                if (players[i].Health < initialHp[i]) damaged++;
            }

            Assert.That(damaged, Is.EqualTo(playerCount),
                "Specter detonation must hit all 18 players without truncating at the 16-hit buffer.");
        }

        [UnityTest]
        public IEnumerator ExplosiveBomb_HitsAllValidEnemiesWithoutCap_AndRespectsWallsAndFriendlyFire()
        {
            yield return StartRunner(friendlyFireEnabled: false);
            var caster = SpawnAvatar(1, new Vector3(-4f, 0f, 0f), default).GetComponent<PlayerCharacter>();
            var ally = SpawnAvatar(2, new Vector3(0.5f, 0f, 0f), default).GetComponent<PlayerCharacter>();
            float allyHp = ally.Health;

            AddWall(new Vector2(2.0f, 0f), new Vector2(0.4f, 6f));
            var occludedEnemy = SpawnSlime(new Vector3(3.0f, 0f, 0f));
            float occludedHp = occludedEnemy.Health;

            const int validCount = 20;
            var enemies = new List<EnemyCharacter>(validCount);
            var initialHp = new List<float>(validCount);
            for (int i = 0; i < validCount; i++)
            {
                float angle = (i / (float)validCount) * Mathf.PI * 2f;
                var pos = new Vector3(Mathf.Cos(angle) * 1.2f, Mathf.Sin(angle) * 1.2f, 0f);
                var enemy = SpawnSlime(pos);
                enemies.Add(enemy);
                initialHp.Add(enemy.Health);
            }
            Physics2D.SyncTransforms();

            NetworkExplosiveBomb bomb = null;
            yield return InSimulation(() =>
            {
                var resolver = caster.GetComponent<IDamageResolver>();
                var bombObj = _runner.Spawn(LoadPrefab(BombGuid), new Vector3(-4f, 0f, 0f), Quaternion.identity, null,
                    (_, instance) =>
                    {
                        var b = instance.GetComponent<NetworkExplosiveBomb>();
                        b.Radius = 4f;
                        b.FuseSeconds = 0.2f;
                        b.Damage = 5f;
                        b.InitializeNetworkState(caster.Id, new Vector2(-4f, 0f), Vector2.zero, resolver);
                    });
                bomb = bombObj.GetComponent<NetworkExplosiveBomb>();
            });

            yield return WaitUntil(() => bomb.IsDetonated);

            Assert.That(ally.Health, Is.EqualTo(allyHp), "Friendly Fire off must block ally bomb damage.");
            Assert.That(occludedEnemy.Health, Is.EqualTo(occludedHp), "Solid wall must block bomb blast.");
            for (int i = 0; i < validCount; i++)
            {
                Assert.That(initialHp[i] - enemies[i].Health, Is.EqualTo(5f).Within(0.01f),
                    $"Valid enemy {i} must take exactly one bomb impact.");
            }
        }

        // ---- Helpers ----

        private IEnumerator StartRunner(bool friendlyFireEnabled)
        {
            var owner = new GameObject(nameof(AreaUnlimitedTargetsPlayModeTests));
            _runner = owner.AddComponent<NetworkRunner>();
            _input = owner.AddComponent<AreaInputDriver>();
            owner.AddComponent<EntityRegistry>();
            _driver = owner.AddComponent<PlayerAbilityRuntimeSimulationDriver>();

            Assert.That(RaidCode.TryParse("123456", out var code), Is.True);
            Assert.That(RaidTeamId.TryCreate(1, out var team1), Is.True);
            var participants = new List<RaidLaunchParticipant>();
            for (int i = 1; i <= 3; i++)
            {
                participants.Add(new RaidLaunchParticipant(new ProfileId($"area-p-{i}"), team1));
            }
            var host = participants[0].ProfileId;
            Assert.That(RaidLaunchContext.TryCreate(code, host, participants, host, 1, out var launch, friendlyFireEnabled: friendlyFireEnabled), Is.True);
            var spawnManager = owner.AddComponent<NetworkSpawnManager>();
            Assert.That(spawnManager.InitializeForRunner(
                _runner, default, default, Array.Empty<NetworkPrefabRef>(), SessionStartupContext.FreshSession, launch), Is.True);

            var start = _runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = $"us98-area-{Guid.NewGuid():N}",
                SceneManager = owner.AddComponent<NetworkSceneManagerDefault>(),
                ObjectProvider = owner.AddComponent<NetworkObjectProviderDefault>()
            });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ShutdownReason.ToString());
        }

        private PlayerAbilityRuntimeNetworkController SpawnAvatar(int sequence, Vector3 position, PreparedAbilityLoadout prepared)
        {
            Assert.That(CharacterAttributeState.TryCreate(20, 20, 20, 20, 20, 20, 0, out var attrs), Is.True);
            Assert.That(RaidParticipantId.TryCreate(sequence, out var pid), Is.True);
            var participant = _runner.Spawn(LoadPrefab(ParticipantGuid), onBeforeSpawned: (_, instance) =>
                instance.GetComponent<NetworkRaidParticipant>().Initialize(
                    $"area-p-{sequence}", pid, attrs, ExperienceCurve.InitialLevel, 0, "area-test",
                    preparedAbilities: prepared)).GetComponent<NetworkRaidParticipant>();

            var avatar = _runner.Spawn(LoadPrefab(PlayerGuid), position, Quaternion.identity,
                sequence == 1 ? _runner.LocalPlayer : PlayerRef.None,
                onBeforeSpawned: (_, instance) =>
                    instance.GetComponent<RaidAvatarParticipantLink>().Initialize(participant.Object));
            Assert.That(participant.TrySetCurrentAvatar(avatar), Is.True);
            ExtractionProgressTestAssertions.AssertRegistered(_runner, avatar);
            return avatar.GetComponent<PlayerAbilityRuntimeNetworkController>();
        }

        private EnemyCharacter SpawnSlime(Vector3 position)
        {
            var obj = _runner.Spawn(LoadPrefab(SlimeGuid), position, Quaternion.identity);
            var enemy = obj.GetComponent<EnemyCharacter>();
            Assert.That(enemy, Is.Not.Null);
            // Inert targets: contact damage and attacks (US-105) would hurt the players whose health is under test.
            foreach (var behaviour in obj.GetComponents<NetworkBehaviour>())
            {
                if (behaviour is EnemyFSM || behaviour is EnemyMovementAIController || behaviour is EnemyCombatAIController)
                    behaviour.enabled = false;
            }
            return enemy;
        }

        private void AddWall(Vector2 position, Vector2 size)
        {
            var wall = new GameObject("AreaTestWall");
            wall.layer = LayerMask.NameToLayer("WorldCollision");
            wall.transform.position = position;
            var box = wall.AddComponent<BoxCollider2D>();
            box.size = size;
            _scenery.Add(wall);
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
            Assert.That(predicate(), Is.True, "Expected area PlayMode state was not reached before timeout.");
        }

        private static void SetField(object target, string name, object value, Type declaringType = null) =>
            (declaringType ?? target.GetType()).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(target, value);

        private static void SetNetworked(object target, string name, object value, Type declaringType = null) =>
            (declaringType ?? target.GetType())
                .GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .SetValue(target, value);

        private sealed class AreaInputDriver : NetworkRunnerCallbacksAdapter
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
