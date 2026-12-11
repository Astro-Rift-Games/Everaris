#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S3, TASK-367: the elemental component rides on <see cref="DamageRequest"/> as an element (imbuings have no level) and nothing
    /// else: the hit amount is the damage, the target adjusts it, and the <see cref="DamageResolver"/> copy keeps both. A request without
    /// an element is exactly the request of before. <see cref="DamageRequest.WithAmount"/> is the copy the target resolves its
    /// mitigations on, so it must carry every other field.
    /// </summary>
    public sealed class ElementalDamageRequestTests
    {
        private static DamageRequest Request(float amount = 100f, ImbueElement element = ImbueElement.None) =>
            new(new EntityId(11), new EntityId(22), amount, DamageType.Physical, Vector2.right, new Vector2(2f, 3f), 7, 4f,
                elementalElement: element);

        // ---- DamageRequest ---------------------------------------------------------------------------------------------------

        [Test]
        public void ARequestBuiltWithoutAnImbuing_HasNoElementalComponent()
        {
            DamageRequest request = Request();

            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.None));
        }

        [TestCase(ImbueElement.Fire)]
        [TestCase(ImbueElement.Ice)]
        [TestCase(ImbueElement.Lightning)]
        [TestCase(ImbueElement.Toxic)]
        public void ARequestWithAnImbuing_CarriesItsElement_AndItsAmountIsTheWholeHit(ImbueElement element)
        {
            DamageRequest request = Request(100f, element);

            Assert.That(request.HasElementalComponent, Is.True);
            Assert.That(request.ElementalElement, Is.EqualTo(element));
            Assert.That(request.Amount, Is.EqualTo(100f), "The imbuing adds no damage: S1.");
        }

        [TestCase(ImbueElement.None)]
        [TestCase((ImbueElement)99)]
        public void AnElementThatIsNotDefined_IsNoElementalComponentAtAll(ImbueElement element)
        {
            DamageRequest request = Request(100f, element);

            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.None), "Never half an imbuing.");
        }

        [Test]
        public void TheOtherFieldsOfTheRequest_AreUnchanged()
        {
            DamageRequest request = Request(100f, ImbueElement.Ice);

            Assert.That(request.Amount, Is.EqualTo(100f));
            Assert.That(request.DamageType, Is.EqualTo(DamageType.Physical));
            Assert.That(request.KnockbackForce, Is.EqualTo(4f));
            Assert.That(request.HitPoint, Is.EqualTo(new Vector2(2f, 3f)));
            Assert.That(request.SimulationTick, Is.EqualTo(7));
            Assert.That(request.AttackerId, Is.EqualTo(new EntityId(11)));
            Assert.That(request.TargetId, Is.EqualTo(new EntityId(22)));
        }

        // ---- WithAmount: the copy the target mitigates -----------------------------------------------------------------------------

        [Test]
        public void WithAmount_ChangesTheAmountAndNothingElse_ForEveryPropertyOfTheRequest()
        {
            RaidParticipantId.TryCreate(3, out RaidParticipantId empowerSource);
            var weaponTag = new WeaponAttackTag(EquipmentSlot.WeaponSetAMainHand, 5, 3, AttackType.Melee);
            var original = new DamageRequest(new EntityId(11), new EntityId(22), 100f, DamageType.Magical, new Vector2(3f, 4f),
                new Vector2(2f, 3f), 7, 4f, true, empowerSource, new EntityId(55), weaponTag, true, ImbueElement.Lightning);

            DamageRequest copy = original.WithAmount(34.5f);

            Assert.That(copy.Amount, Is.EqualTo(34.5f));
            PropertyInfo[] properties = typeof(DamageRequest).GetProperties(BindingFlags.Instance | BindingFlags.Public);
            Assert.That(properties.Length, Is.GreaterThanOrEqualTo(13), "A new property of the request must be copied by WithAmount and listed here.");
            foreach (PropertyInfo property in properties.Where(property => property.Name != nameof(DamageRequest.Amount)))
            {
                Assert.That(property.GetValue(copy), Is.EqualTo(property.GetValue(original)), property.Name);
            }

            // The non-trivial ones, written out so a wrong copy cannot hide behind a default on both sides.
            Assert.That(copy.IsAllyDirectDamage, Is.True);
            Assert.That(copy.BypassFriendlyFire, Is.True);
            Assert.That(copy.EmpowerSourceId, Is.EqualTo(empowerSource));
            Assert.That(copy.EnvironmentalHazardId, Is.EqualTo(new EntityId(55)));
            Assert.That(copy.WeaponTag, Is.EqualTo(weaponTag));
            Assert.That(copy.DamageType, Is.EqualTo(DamageType.Magical));
            Assert.That(copy.Direction.x, Is.EqualTo(0.6f).Within(0.0001f));
            Assert.That(copy.KnockbackForce, Is.EqualTo(4f), "The knockback is not scaled with the amount.");
            Assert.That(copy.ElementalElement, Is.EqualTo(ImbueElement.Lightning));
            Assert.That(original.Amount, Is.EqualTo(100f), "The request is immutable.");
        }

        // ---- DamageResolver copy ---------------------------------------------------------------------------------------------

        [Test]
        public void TheResolver_ForwardsTheElementalComponent_ToTheTarget()
        {
            var root = new GameObject("Resolver");
            try
            {
                var registry = root.AddComponent<EntityRegistry>();
                var resolver = root.AddComponent<DamageResolver>();
                SetRegistry(resolver, registry);
                var target = new Target();
                registry.TryRegisterEntity(target.Id, target, Array.Empty<Collider2D>());

                DamageResult result = resolver.Resolve(Request(100f, ImbueElement.Toxic));

                Assert.That(result.IsApplied, Is.True);
                Assert.That(target.LastRequest.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
                Assert.That(target.LastRequest.Amount, Is.EqualTo(100f), "The resolver forwards the whole hit; the target adjusts it.");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void TheResolver_ForwardsAPlainRequest_WithoutAnElementalComponent()
        {
            var root = new GameObject("Resolver");
            try
            {
                var registry = root.AddComponent<EntityRegistry>();
                var resolver = root.AddComponent<DamageResolver>();
                SetRegistry(resolver, registry);
                var target = new Target();
                registry.TryRegisterEntity(target.Id, target, Array.Empty<Collider2D>());

                resolver.Resolve(Request(100f));

                Assert.That(target.LastRequest.HasElementalComponent, Is.False);
                Assert.That(target.LastRequest.Amount, Is.EqualTo(100f));
                Assert.That(target.LastRequest.KnockbackForce, Is.EqualTo(4f));
                Assert.That(target.LastRequest.DamageType, Is.EqualTo(DamageType.Physical));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void TheAllyMultiplier_ScalesTheWholeHit_AndTheElementRidesAlong()
        {
            var root = new GameObject("Resolver");
            var attackerObject = new GameObject("Attacker");
            try
            {
                var registry = root.AddComponent<EntityRegistry>();
                var resolver = root.AddComponent<DamageResolver>();
                SetRegistry(resolver, registry);
                typeof(DamageResolver).GetField("_allyDamageMultiplier", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(resolver, 0.5f);
                var attacker = attackerObject.AddComponent<PlayerCharacter>();
                resolver.AsPlayer = _ => attacker;
                var entities = (Dictionary<EntityId, IDamageable>)typeof(EntityRegistry)
                    .GetField("_entities", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(registry);
                entities.Add(new EntityId(11), attacker);
                var target = new Target();
                registry.TryRegisterEntity(target.Id, target, Array.Empty<Collider2D>());
                resolver.TryAreInitialTeammates = (PlayerCharacter _, PlayerCharacter _, out bool allies) =>
                {
                    allies = true;
                    return true;
                };
                resolver.FriendlyFireEnabled = () => true;

                resolver.Resolve(Request(100f, ImbueElement.Fire));

                Assert.That(target.LastRequest.IsAllyDirectDamage, Is.True);
                Assert.That(target.LastRequest.Amount, Is.EqualTo(50f));
                Assert.That(target.LastRequest.ElementalElement, Is.EqualTo(ImbueElement.Fire));
                Assert.That(target.LastRequest.DamageType, Is.EqualTo(DamageType.Physical));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(attackerObject);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void TheResolver_ReportsTheTargetsResult_AndTheImbuedRequest_ToTheFeedbackSink()
        {
            var root = new GameObject("Resolver");
            var attackerObject = new GameObject("Attacker");
            try
            {
                var registry = root.AddComponent<EntityRegistry>();
                var resolver = root.AddComponent<DamageResolver>();
                SetRegistry(resolver, registry);
                var sink = attackerObject.AddComponent<Sink>();
                sink.Id = new EntityId(11);
                registry.TryRegisterEntity(sink.Id, sink, Array.Empty<Collider2D>());
                var target = new Target { Result = new DamageResult(new EntityId(22), true, 17f, 83f, false, DamageFailureReason.None) };
                registry.TryRegisterEntity(target.Id, target, Array.Empty<Collider2D>());

                DamageResult result = resolver.Resolve(Request(100f, ImbueElement.Ice));

                Assert.That(result.AppliedDamage, Is.EqualTo(17f));
                Assert.That(result.RemainingHealth, Is.EqualTo(83f), "The resolver returns the target's result untouched.");
                Assert.That(sink.LastEvent.Result.AppliedDamage, Is.EqualTo(17f), "Feedback reads the damage the target applied.");
                Assert.That(sink.LastEvent.Request.ElementalElement, Is.EqualTo(ImbueElement.Ice));
                Assert.That(sink.LastEvent.Request.Amount, Is.EqualTo(100f), "The request of the hit is the unadjusted one.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(attackerObject);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void SetRegistry(DamageResolver resolver, EntityRegistry registry) =>
            typeof(DamageResolver).GetField("_registry", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(resolver, registry);

        private sealed class Target : IDamageable
        {
            public EntityId Id => new EntityId(22);
            public bool CanReceiveDamage => true;
            public DamageRequest LastRequest { get; private set; }
            public DamageResult? Result { get; set; }

            public DamageResult ApplyDamage(in DamageRequest request)
            {
                LastRequest = request;
                return Result ?? new DamageResult(Id, true, request.Amount, 10f, false, DamageFailureReason.None);
            }
        }

        private sealed class Sink : MonoBehaviour, IDamageable, IResolvedDamageFeedbackSink
        {
            public EntityId Id { get; set; }
            public bool CanReceiveDamage => true;
            public DamageResolvedEvent LastEvent { get; private set; }
            public DamageResult ApplyDamage(in DamageRequest request) => default;
            public void RecordResolvedDamage(in DamageResolvedEvent resolvedDamage) => LastEvent = resolvedDamage;
        }
    }
}
#endif
