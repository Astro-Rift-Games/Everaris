#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Fusion;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;
using Assert = NUnit.Framework.Assert;

namespace Tests.EditMode.Scenario
{
    public sealed class ManaFountainRulesTests
    {
        private const string FountainPrefabPath = "Assets/Prefabs/ManaFountain.prefab";

        [Test]
        public void DefaultConfiguration_MatchesDocAndProvisionalBalance()
        {
            Assert.That(ManaFountainRules.DefaultRestoreAmount, Is.EqualTo(40f));
            Assert.That(ManaFountainRules.DefaultInteractionDurationSeconds, Is.EqualTo(2.5f));
            Assert.That(ManaFountainRules.DefaultRechargeDurationSeconds, Is.EqualTo(60f));
            Assert.That(ManaFountainRules.IsValidConfiguration(40f, 2.5f, 60f), Is.True);
        }

        [TestCase(0f, 2.5f, 60f)]
        [TestCase(-10f, 2.5f, 60f)]
        [TestCase(40f, 0f, 60f)]
        [TestCase(40f, 2.5f, 0f)]
        [TestCase(float.NaN, 2.5f, 60f)]
        [TestCase(40f, float.PositiveInfinity, 60f)]
        public void InvalidConfiguration_IsRejected(float restore, float channelSeconds, float rechargeSeconds)
        {
            Assert.That(ManaFountainRules.IsValidConfiguration(restore, channelSeconds, rechargeSeconds), Is.False);
            Assert.That(
                ManaFountainRules.EvaluateStart(false, false, false, true, 50f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.InvalidConfiguration));
        }

        [Test]
        public void EvaluateStart_PriorityAndFullManaBlockingFollowDesignRules()
        {
            Assert.That(ManaFountainRules.EvaluateStart(true, true, false, true, 50f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.Recharging));
            Assert.That(ManaFountainRules.EvaluateStart(true, false, true, true, 50f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.InUse));
            Assert.That(ManaFountainRules.EvaluateStart(true, false, false, false, 50f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.InteractorUnavailable));
            Assert.That(ManaFountainRules.EvaluateStart(true, false, false, true, 100f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.ManaAlreadyFull));
            Assert.That(ManaFountainRules.EvaluateStart(true, false, false, true, 110f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.ManaAlreadyFull));
            Assert.That(ManaFountainRules.EvaluateStart(true, false, false, true, 80f, 100f),
                Is.EqualTo(ManaFountainStartVerdict.Accepted));
        }

        [Test]
        public void EvaluateTick_InterruptionsBeatExpiredDeadlineAndFollowDeterministicOrder()
        {
            var healthy = new ManaFountainActorSnapshot(
                isPresent: true, isAlive: true, isDowned: false, isStunned: false,
                isDefending: false, isExtracted: false, hasIncompatibleAction: false,
                tookDamage: false, hasMoved: false, isInRange: true, hasManaRoom: true);

            Assert.That(ManaFountainRules.EvaluateTick(false, in healthy).Action, Is.EqualTo(ManaFountainTickAction.Continue));
            Assert.That(ManaFountainRules.EvaluateTick(true, in healthy).Action, Is.EqualTo(ManaFountainTickAction.Complete));

            var movedOnDeadline = new ManaFountainActorSnapshot(true, true, false, false, false, false, false, false, true, true, true);
            ManaFountainTickVerdict movedVerdict = ManaFountainRules.EvaluateTick(true, in movedOnDeadline);
            Assert.That(movedVerdict.Action, Is.EqualTo(ManaFountainTickAction.Interrupt));
            Assert.That(movedVerdict.Reason, Is.EqualTo(ManaFountainInterruptReason.Moved));

            var damagedAndFull = new ManaFountainActorSnapshot(true, true, false, false, false, false, false, true, false, true, false);
            ManaFountainTickVerdict damagedVerdict = ManaFountainRules.EvaluateTick(true, in damagedAndFull);
            Assert.That(damagedVerdict.Action, Is.EqualTo(ManaFountainTickAction.Interrupt));
            Assert.That(damagedVerdict.Reason, Is.EqualTo(ManaFountainInterruptReason.Damage));

            var disconnectedOnDeadline = new ManaFountainActorSnapshot(false, true, false, false, false, false, false, false, false, true, true);
            ManaFountainTickVerdict disconnectedVerdict = ManaFountainRules.EvaluateTick(true, in disconnectedOnDeadline);
            Assert.That(disconnectedVerdict.Action, Is.EqualTo(ManaFountainTickAction.Interrupt));
            Assert.That(disconnectedVerdict.Reason, Is.EqualTo(ManaFountainInterruptReason.Disconnected));
        }

        [Test]
        public void ShouldDiscardInheritedChannel_OnlyDiscardsChannelsStartedBeforeHostMigration()
        {
            Assert.That(ManaFountainRules.ShouldDiscardInheritedChannel(true, false), Is.True);
            Assert.That(ManaFountainRules.ShouldDiscardInheritedChannel(true, true), Is.False);
            Assert.That(ManaFountainRules.ShouldDiscardInheritedChannel(false, false), Is.False);
        }

        [Test]
        public void PromptText_DistinguishesAvailableInUseAndRechargingStates()
        {
            Assert.That(ManaFountainPromptText.Prompt(ManaFountainState.Available), Is.EqualTo("Fuente de maná"));
            Assert.That(ManaFountainPromptText.Prompt(ManaFountainState.InUse), Is.EqualTo("Fuente en uso"));
            Assert.That(ManaFountainPromptText.Prompt(ManaFountainState.Recharging, 12.1f), Is.EqualTo("Fuente recargando (13s)"));
            Assert.That(ManaFountainPromptText.Prompt(ManaFountainState.Recharging, 0f), Is.EqualTo("Fuente en recarga"));
            Assert.That(ManaFountainPromptText.ChannelingProgress(0.5f), Is.EqualTo("Canalizando fuente de maná… 50%"));
        }

        [Test]
        public void ManaFountainPrefab_HasRequiredAuthoringCompositionAndSerializedDefaults()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FountainPrefabPath);
            Assert.That(prefab, Is.Not.Null, FountainPrefabPath);
            Assert.That(prefab.layer, Is.EqualTo(8), "ManaFountain root must live on the Interactable layer.");
            Assert.That(prefab.GetComponent<NetworkObject>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<NetworkManaFountain>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<ManaFountainPresenter>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<EntityVisibilityPresenter>(), Is.Not.Null);

            NetworkManaFountain fountain = prefab.GetComponent<NetworkManaFountain>();
            Assert.That(fountain.RestoreAmount, Is.EqualTo(ManaFountainRules.DefaultRestoreAmount));
            Assert.That(fountain.InteractionDurationSeconds, Is.EqualTo(ManaFountainRules.DefaultInteractionDurationSeconds));
            Assert.That(fountain.RechargeDurationSeconds, Is.EqualTo(ManaFountainRules.DefaultRechargeDurationSeconds));

            SerializedObject so = new SerializedObject(fountain);
            Assert.That(so.FindProperty("_interactionCollider").objectReferenceValue, Is.Not.Null);
            Assert.That(so.FindProperty("_interactionConfig").objectReferenceValue, Is.Not.Null);
            BoxCollider2D trigger = so.FindProperty("_interactionCollider").objectReferenceValue as BoxCollider2D;
            Assert.That(trigger, Is.Not.Null);
            Assert.That(trigger.isTrigger, Is.True);
        }
    }
}
#endif
