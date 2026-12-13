#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// US-98 / TASK-374 (GD-3): Melee weapon attacks preserve configured MaximumTargets
    /// for valid impacts, while invalid targets (such as allies blocked by Friendly Fire)
    /// must not consume a MaximumTargets slot.
    /// </summary>
    public sealed class AreaTargetCapAndMeleeSlotTests
    {
        private GameObject _holder;
        private MeleeAttack _meleeAttack;
        private FakeTargetQuery _query;
        private SelectiveFriendlyFireResolver _resolver;

        [SetUp]
        public void SetUp()
        {
            _holder = new GameObject(nameof(AreaTargetCapAndMeleeSlotTests));
            _meleeAttack = _holder.AddComponent<MeleeAttack>();
            _query = new FakeTargetQuery();
            _resolver = new SelectiveFriendlyFireResolver();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_holder);
        }

        [Test]
        public void MeleeAttack_CloserAllyBlockedByFriendlyFire_DoesNotConsumeMaximumTargetSlot()
        {
            var config = CreateConfig(maxTargets: 1);
            var allyId = new EntityId(2);
            var enemyId = new EntityId(3);
            _resolver.BlockedTargets.Add(allyId);

            // Simulate query returning closest targets: ally first, valid enemy second.
            _query.AllCandidates.Add(new AttackTarget(allyId, new Vector2(0.5f, 0f)));
            _query.AllCandidates.Add(new AttackTarget(enemyId, new Vector2(1.0f, 0f)));

            _meleeAttack.Initialize(
                config,
                new AttackExecutionParameters(10f, DamageType.Physical, 0.5f, 2f, 5f),
                _query,
                _resolver);

            AttackResult result = _meleeAttack.Execute(
                new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10));

            Assert.That(result.WasExecuted, Is.True);
            Assert.That(_resolver.AppliedTargets, Is.EqualTo(new[] { enemyId }),
                "Friendly-fire-blocked ally must not consume the MaximumTargets=1 slot before the valid enemy.");
            Object.DestroyImmediate(config);
        }

        [Test]
        public void MeleeAttack_SingleAndMultiValidTargets_StillRespectConfiguredMaximumTargets()
        {
            var config = CreateConfig(maxTargets: 1);
            var firstEnemy = new EntityId(2);
            var secondEnemy = new EntityId(3);

            _query.AllCandidates.Add(new AttackTarget(firstEnemy, new Vector2(0.5f, 0f)));
            _query.AllCandidates.Add(new AttackTarget(secondEnemy, new Vector2(1.0f, 0f)));

            _meleeAttack.Initialize(
                config,
                new AttackExecutionParameters(10f, DamageType.Physical, 0.5f, 2f, 5f),
                _query,
                _resolver);

            AttackResult result = _meleeAttack.Execute(
                new AttackRequest(new EntityId(1), Vector2.zero, Vector2.right, 10));

            Assert.That(result.WasExecuted, Is.True);
            Assert.That(_resolver.AppliedTargets, Is.EqualTo(new[] { firstEnemy }));
            Object.DestroyImmediate(config);
        }

        private static MeleeAttackConfig CreateConfig(int maxTargets)
        {
            var config = ScriptableObject.CreateInstance<MeleeAttackConfig>();
            var type = typeof(MeleeAttackConfig);
            typeof(AttackConfig).GetField("_inputMode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(config, AttackInputMode.Press);
            type.GetField("_radius", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(config, 1.0f);
            type.GetField("_maximumTargets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(config, maxTargets);
            type.GetField("_targetLayerMask", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(config, new LayerMask { value = -1 });
            return config;
        }

        private sealed class FakeTargetQuery : IAttackTargetQuery
        {
            public List<AttackTarget> AllCandidates { get; } = new();
            private readonly List<AttackTarget> _returned = new();

            public IReadOnlyList<AttackTarget> FindTargets(in AttackTargetQuery query)
            {
                _returned.Clear();
                int take = Mathf.Min(AllCandidates.Count, query.MaximumTargets);
                for (int i = 0; i < take; i++)
                {
                    _returned.Add(AllCandidates[i]);
                }
                return _returned;
            }
        }

        private sealed class SelectiveFriendlyFireResolver : IDamageResolver
        {
            public HashSet<EntityId> BlockedTargets { get; } = new();
            public List<EntityId> AppliedTargets { get; } = new();

            public DamageResult Resolve(in DamageRequest request)
            {
                if (BlockedTargets.Contains(request.TargetId))
                {
                    return new DamageResult(request.TargetId, false, 0f, 100f, false, DamageFailureReason.FriendlyFireBlocked);
                }

                AppliedTargets.Add(request.TargetId);
                return new DamageResult(request.TargetId, true, request.Amount, 90f, false, DamageFailureReason.None);
            }
        }
    }
}
#endif
