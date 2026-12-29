#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.PlayMode
{
    /// <summary>
    /// Damage source registered in the runner's <see cref="EntityRegistry"/> that is not a PvE creature, so
    /// <see cref="DamageResolver"/> lets it hurt enemies. Records the applied damage credited to it.
    /// </summary>
    public sealed class RecordingAttacker : MonoBehaviour, IDamageable, IResolvedDamageFeedbackSink
    {
        private static int _nextId = 1_900_000_000;

        public readonly List<DamageResolvedEvent> Events = new List<DamageResolvedEvent>();

        public EntityId Id { get; private set; }
        public bool CanReceiveDamage => false;

        /// <summary>Lives under the runner object, so it is destroyed with it.</summary>
        public static RecordingAttacker Create(NetworkRunner runner, Vector3 position)
        {
            var owner = new GameObject(nameof(RecordingAttacker));
            owner.transform.SetParent(runner.transform);
            owner.transform.position = position;
            var attacker = owner.AddComponent<RecordingAttacker>();
            attacker.Id = new EntityId(_nextId++);
            Collider2D collider = owner.AddComponent<CircleCollider2D>();
            Assert.That(runner.GetComponent<EntityRegistry>().TryRegister(attacker.Id, attacker, new[] { collider }), Is.True);
            return attacker;
        }

        public DamageResult ApplyDamage(in DamageRequest request) =>
            new DamageResult(Id, false, 0f, 0f, false, DamageFailureReason.InvalidTarget);

        public void RecordResolvedDamage(in DamageResolvedEvent resolvedDamage)
        {
            if (resolvedDamage.Result.IsApplied) Events.Add(resolvedDamage);
        }
    }
}
#endif
