#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Tests.EditMode.Combat
{
    /// <summary>
    /// TASK-348 S3: the elemental component rides on <see cref="DamageRequest"/> as an element and a level, its base derives from the
    /// request's own amount, <see cref="DamageResult"/> reports the elemental part of the applied total, and the
    /// <see cref="DamageResolver"/> copy keeps it. A request without it is exactly the request of before.
    /// </summary>
    public sealed class ElementalDamageRequestTests
    {
        private static DamageRequest Request(float amount = 100f, ImbueElement element = ImbueElement.None, int level = 0) =>
            new(new EntityId(11), new EntityId(22), amount, DamageType.Physical, Vector2.right, new Vector2(2f, 3f), 7, 4f,
                elementalElement: element, elementalLevel: level);

        // ---- DamageRequest ---------------------------------------------------------------------------------------------------

        [Test]
        public void ARequestBuiltWithoutAnImbuing_HasNoElementalComponent()
        {
            DamageRequest request = Request();

            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.None));
            Assert.That(request.ElementalLevel, Is.Zero);
            Assert.That(request.ElementalBase, Is.Zero);
        }

        [TestCase(ImbueElement.Fire, 1, 5f)]
        [TestCase(ImbueElement.Ice, 2, 9f)]
        [TestCase(ImbueElement.Lightning, 3, 12f)]
        [TestCase(ImbueElement.Toxic, 4, 14f)]
        public void ARequestWithAnImbuing_CarriesItsElementAndLevel_AndTheBaseIsTheAmountTimesThePercentage(
            ImbueElement element, int level, float baseFor100)
        {
            DamageRequest request = Request(100f, element, level);

            Assert.That(request.HasElementalComponent, Is.True);
            Assert.That(request.ElementalElement, Is.EqualTo(element));
            Assert.That(request.ElementalLevel, Is.EqualTo(level));
            Assert.That(request.ElementalBase, Is.EqualTo(baseFor100).Within(0.0001f));
        }

        [Test]
        public void TheElementalBase_FollowsTheAmountOfTheRequest()
        {
            Assert.That(Request(40f, ImbueElement.Fire, 4).ElementalBase, Is.EqualTo(5.6f).Within(0.0001f));
            Assert.That(Request(10f, ImbueElement.Fire, 4).ElementalBase, Is.EqualTo(1.4f).Within(0.0001f));
        }

        [TestCase(ImbueElement.None, 3)]
        [TestCase(ImbueElement.Fire, 0)]
        [TestCase(ImbueElement.Fire, 5)]
        [TestCase(ImbueElement.Fire, -1)]
        [TestCase((ImbueElement)99, 2)]
        public void APairThatIsNotAValidElementAndLevel_IsNoElementalComponentAtAll(ImbueElement element, int level)
        {
            DamageRequest request = Request(100f, element, level);

            Assert.That(request.HasElementalComponent, Is.False);
            Assert.That(request.ElementalElement, Is.EqualTo(ImbueElement.None), "Never half an imbuing.");
            Assert.That(request.ElementalLevel, Is.Zero);
            Assert.That(request.ElementalBase, Is.Zero);
        }

        [Test]
        public void TheOtherFieldsOfTheRequest_AreUnchanged()
        {
            DamageRequest request = Request(100f, ImbueElement.Ice, 2);

            Assert.That(request.Amount, Is.EqualTo(100f));
            Assert.That(request.DamageType, Is.EqualTo(DamageType.Physical));
            Assert.That(request.KnockbackForce, Is.EqualTo(4f));
            Assert.That(request.HitPoint, Is.EqualTo(new Vector2(2f, 3f)));
            Assert.That(request.SimulationTick, Is.EqualTo(7));
            Assert.That(request.AttackerId, Is.EqualTo(new EntityId(11)));
            Assert.That(request.TargetId, Is.EqualTo(new EntityId(22)));
        }

        // ---- DamageResult ----------------------------------------------------------------------------------------------------

        [Test]
        public void AResultBuiltWithoutAnElementalPart_ReportsNone()
        {
            var result = new DamageResult(new EntityId(22), true, 10f, 90f, false, DamageFailureReason.None);

            Assert.That(result.ElementalDamage, Is.Zero);
            Assert.That(default(DamageResult).ElementalDamage, Is.Zero);
        }

        [Test]
        public void AResultKeepsItsElementalPart_AsPartOfTheAppliedTotal()
        {
            var result = new DamageResult(new EntityId(22), true, 13f, 87f, true, DamageFailureReason.None, 5f);

            Assert.That(result.AppliedDamage, Is.EqualTo(13f), "The applied damage is the total.");
            Assert.That(result.ElementalDamage, Is.EqualTo(5f));
            Assert.That(result.RemainingHealth, Is.EqualTo(87f));
            Assert.That(result.IsFatal, Is.True);
        }

        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void AResultNeverReportsAnInvalidElementalPart(float elemental) =>
            Assert.That(new DamageResult(default, true, 13f, 87f, false, DamageFailureReason.None, elemental).ElementalDamage, Is.Zero);

        [Test]
        public void WithElementalDamage_ChangesOnlyTheElementalPart()
        {
            var result = new DamageResult(new EntityId(22), true, 13f, 87f, true, DamageFailureReason.None);

            DamageResult copy = result.WithElementalDamage(5f);

            Assert.That(copy.ElementalDamage, Is.EqualTo(5f));
            Assert.That(copy.TargetId, Is.EqualTo(result.TargetId));
            Assert.That(copy.IsApplied, Is.True);
            Assert.That(copy.AppliedDamage, Is.EqualTo(13f));
            Assert.That(copy.RemainingHealth, Is.EqualTo(87f));
            Assert.That(copy.IsFatal, Is.True);
            Assert.That(copy.FailureReason, Is.EqualTo(DamageFailureReason.None));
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

                DamageResult result = resolver.Resolve(Request(100f, ImbueElement.Toxic, 3));

                Assert.That(result.IsApplied, Is.True);
                Assert.That(target.LastRequest.ElementalElement, Is.EqualTo(ImbueElement.Toxic));
                Assert.That(target.LastRequest.ElementalLevel, Is.EqualTo(3));
                Assert.That(target.LastRequest.ElementalBase, Is.EqualTo(12f).Within(0.0001f));
                Assert.That(target.LastRequest.Amount, Is.EqualTo(100f));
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
        public void TheAllyMultiplier_ScalesTheElementalBase_WithTheBasePart()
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

                resolver.Resolve(Request(100f, ImbueElement.Fire, 4));

                Assert.That(target.LastRequest.IsAllyDirectDamage, Is.True);
                Assert.That(target.LastRequest.Amount, Is.EqualTo(50f));
                Assert.That(target.LastRequest.ElementalElement, Is.EqualTo(ImbueElement.Fire));
                Assert.That(target.LastRequest.ElementalLevel, Is.EqualTo(4));
                Assert.That(target.LastRequest.ElementalBase, Is.EqualTo(7f).Within(0.0001f), "14% of the scaled 50, not of the original 100.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(attackerObject);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void TheResolver_ReportsTheTargetsResult_WithItsElementalPart_ToTheFeedbackSink()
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
                var target = new Target { Result = new DamageResult(new EntityId(22), true, 17f, 83f, false, DamageFailureReason.None, 5f) };
                registry.TryRegisterEntity(target.Id, target, Array.Empty<Collider2D>());

                DamageResult result = resolver.Resolve(Request(100f, ImbueElement.Ice, 1));

                Assert.That(result.AppliedDamage, Is.EqualTo(17f));
                Assert.That(result.ElementalDamage, Is.EqualTo(5f), "The resolver returns the target's result untouched.");
                Assert.That(sink.LastEvent.Result.AppliedDamage, Is.EqualTo(17f), "Feedback reads the total.");
                Assert.That(sink.LastEvent.Result.ElementalDamage, Is.EqualTo(5f));
                Assert.That(sink.LastEvent.Request.ElementalElement, Is.EqualTo(ImbueElement.Ice));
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
