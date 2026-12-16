#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Tests.EditMode.Audio
{
    public sealed class WeaponCombatWwiseAudioTests
    {
        private sealed class RecordingSink : IWwiseWeaponAudioSink
        {
            public readonly List<(string Kind, WeaponAudioHand Hand, uint Id, int Extra)> Calls = new();
            private uint _nextPlayingId = 100u;

            public void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId) =>
                Calls.Add(("Switch", hand, weaponSwitchId, 0));

            public void SetPlayerArmorMaterialSwitch(uint materialSwitchId) { }

            public void SetPlayerBootsMaterialSwitch(uint bootsMaterialSwitchId) { }

            public void PostWeaponEquip(WeaponAudioHand hand) =>
                Calls.Add(("Equip", hand, 0u, 0));

            public void PostAttackSwing(WeaponAudioHand hand) =>
                Calls.Add(("Swing", hand, 0u, 0));

            public void PostAttackHit(WeaponAudioHand hand, uint weaponSwitchId, uint materialSwitchId, GameObject targetEmitter, Vector3 worldPosition) =>
                Calls.Add(("Hit", hand, materialSwitchId, unchecked((int)weaponSwitchId)));

            public uint PostWeaponCharge(WeaponAudioHand hand)
            {
                uint id = _nextPlayingId++;
                Calls.Add(("Charge", hand, id, 0));
                return id;
            }

            public void PostWeaponRelease(WeaponAudioHand hand) =>
                Calls.Add(("Release", hand, 0u, 0));

            public void PostPlayerStep(uint groundMaterialSwitchId) { }

            public void PostShieldAttackBlocked() { }

            public void StopPlayingId(uint playingId, int fadeOutMs) =>
                Calls.Add(("Stop", WeaponAudioHand.Main, playingId, fadeOutMs));
        }

        private static AttackPerformedEvent CreateAttack(
            AttackType type,
            EquipmentSlot slot,
            float scheduledWindupSeconds = 0.4f,
            bool aimed = false,
            int sequence = 1) =>
            new(new EntityId(1), type, Vector2.zero, Vector2.right, 10, 1, sequence, 18,
                scheduledWindupSeconds, aimed, slot);

        [Test]
        public void WwiseIdHash_CombatEventIds_MatchWwiseIdsAndAreUniqueNonZero()
        {
            Assert.That(WwiseIdHash.AttackSwingMainEventId, Is.EqualTo(2684651110u));
            Assert.That(WwiseIdHash.AttackSwingOffEventId, Is.EqualTo(1546826112u));
            Assert.That(WwiseIdHash.WeaponChargeMainEventId, Is.EqualTo(WwiseIdHash.Compute("Weapon_Charge_Main")));
            Assert.That(WwiseIdHash.WeaponChargeOffEventId, Is.EqualTo(WwiseIdHash.Compute("Weapon_Charge_Off")));
            Assert.That(WwiseIdHash.WeaponReleaseMainEventId, Is.EqualTo(WwiseIdHash.Compute("Weapon_Release_Main")));
            Assert.That(WwiseIdHash.WeaponReleaseOffEventId, Is.EqualTo(WwiseIdHash.Compute("Weapon_Release_Off")));

            var all = new HashSet<uint>
            {
                WwiseIdHash.EquipWeaponMainEventId,
                WwiseIdHash.EquipWeaponOffEventId,
                WwiseIdHash.AttackSwingMainEventId,
                WwiseIdHash.AttackSwingOffEventId,
                WwiseIdHash.WeaponChargeMainEventId,
                WwiseIdHash.WeaponChargeOffEventId,
                WwiseIdHash.WeaponReleaseMainEventId,
                WwiseIdHash.WeaponReleaseOffEventId
            };
            Assert.That(all.Count, Is.EqualTo(8));
            Assert.That(all.Contains(WwiseIdHash.InvalidId), Is.False);
        }

        [TestCase(EquipmentSlot.WeaponSetAMainHand)]
        [TestCase(EquipmentSlot.WeaponSetAOffHand)]
        public void MeleeAttackCue_TriggersSwingAtExactClipMarker_NeverCharges_AndNeverReplays(EquipmentSlot slot)
        {
            var cue = new WeaponAttackAudioCue();
            uint swordId = WwiseIdHash.Compute("arming_sword");
            // Authored release = 0.30s, scheduled windup = 0.30s, audio swing marker placed at 0.15s in clip.
            cue.Accept(CreateAttack(AttackType.Melee, slot, scheduledWindupSeconds: 0.30f),
                swordId, triggerClipSeconds: 0.15f, authoredReleaseSeconds: 0.30f, drawnClipSeconds: 0f);

            cue.Evaluate(0.05f, out bool charge, out bool trigger);
            Assert.That(charge, Is.False, "Melee attacks never play ranged charge.");
            Assert.That(trigger, Is.False);

            cue.Evaluate(0.149f, out charge, out trigger);
            Assert.That(charge, Is.False);
            Assert.That(trigger, Is.False);

            cue.Evaluate(0.15f, out charge, out trigger);
            Assert.That(charge, Is.False);
            Assert.That(trigger, Is.True, "Melee swing must trigger when clip time reaches the marker.");

            // Subsequent frames or clock rewind never double-fire.
            cue.Evaluate(0.25f, out charge, out trigger);
            Assert.That(trigger, Is.False);
            cue.Evaluate(0.15f, out charge, out trigger);
            Assert.That(trigger, Is.False);
        }

        [Test]
        public void MeleeAttackCue_CancelledOrResumed_StaysSilent()
        {
            var cue = new WeaponAttackAudioCue();
            cue.Accept(CreateAttack(AttackType.Melee, EquipmentSlot.WeaponSetAMainHand, 0.30f),
                WwiseIdHash.Compute("arming_sword"), 0.15f, 0.30f, 0f);
            cue.Cancel();
            cue.Evaluate(0.20f, out bool charge, out bool trigger);
            Assert.That(charge, Is.False);
            Assert.That(trigger, Is.False);

            var resumed = new WeaponAttackAudioCue();
            resumed.Accept(CreateAttack(AttackType.Melee, EquipmentSlot.WeaponSetAMainHand, 0.30f),
                WwiseIdHash.Compute("arming_sword"), 0.15f, 0.30f, 0f, resumed: true);
            resumed.Evaluate(0.20f, out charge, out trigger);
            Assert.That(charge, Is.False);
            Assert.That(trigger, Is.False, "Late join / Host Migration resume must not replay swing.");
        }

        [TestCase(EquipmentSlot.WeaponSetAMainHand)]
        [TestCase(EquipmentSlot.WeaponSetAOffHand)]
        public void RangedDirectShotCue_ChargesDuringWindup_AndTriggersReleaseAtDeadline(EquipmentSlot slot)
        {
            var cue = new WeaponAttackAudioCue();
            cue.Accept(CreateAttack(AttackType.Ranged, slot, scheduledWindupSeconds: 0.45f, aimed: false),
                WwiseIdHash.Compute("magic_wand"), triggerClipSeconds: 0.45f, authoredReleaseSeconds: 0.45f, drawnClipSeconds: 0f);

            cue.Evaluate(0.0f, out bool charge, out bool trigger);
            Assert.That(charge, Is.True, "Non-aimed ranged wind-up must start Weapon_Charge.");
            Assert.That(trigger, Is.False);
            cue.SetChargePlayingId(555u);

            cue.Evaluate(0.25f, out charge, out trigger);
            Assert.That(charge, Is.False, "Charge must not restart mid-windup.");
            Assert.That(trigger, Is.False);

            cue.Evaluate(0.45f, out charge, out trigger);
            Assert.That(charge, Is.False);
            Assert.That(trigger, Is.True, "Release must trigger at deadline.");
            Assert.That(cue.ConsumeChargePlayingId(), Is.EqualTo(555u));
            Assert.That(cue.ConsumeChargePlayingId(), Is.EqualTo(0u));
        }

        [Test]
        public void RangedAimedShotCue_SkipsSecondCharge_AndReleasesAtAimedDeadline()
        {
            var cue = new WeaponAttackAudioCue();
            // Aimed shot starts at drawnClipSeconds = 0.44s and reaches authoredRelease = 0.45s in 0.10s.
            cue.Accept(CreateAttack(AttackType.Ranged, EquipmentSlot.WeaponSetAMainHand, scheduledWindupSeconds: 0.10f, aimed: true),
                WwiseIdHash.Compute("long_bow"), triggerClipSeconds: 0.45f, authoredReleaseSeconds: 0.45f, drawnClipSeconds: 0.44f);

            cue.Evaluate(0.0f, out bool charge, out bool trigger);
            Assert.That(charge, Is.False, "Aimed shots were already charged during Aim Stance.");
            Assert.That(trigger, Is.False);

            cue.Evaluate(0.05f, out charge, out trigger);
            Assert.That(trigger, Is.False);

            cue.Evaluate(0.10f, out charge, out trigger);
            Assert.That(trigger, Is.True);
        }

        [Test]
        public void AimStanceObserver_SeedsSilently_ChargesOnStart_AndStopsOnCancelOrRelease()
        {
            var observer = new WeaponAimStanceAudioObserver();
            var sink = new RecordingSink();
            uint bowId = WwiseIdHash.Compute("long_bow");

            // Pre-spawn unreadable frames ignored.
            observer.Observe(false, true, 10, bowId, sink);
            Assert.That(sink.Calls, Is.Empty);

            // First readable frame while already aiming seeds silently (late join / Host Migration).
            observer.Observe(true, true, 10, bowId, sink);
            Assert.That(sink.Calls, Is.Empty);

            // Exiting seeded stance without an active playingId does not stop anything.
            observer.Observe(true, false, -1, bowId, sink);
            Assert.That(sink.Calls, Is.Empty);

            // Entering Aim Stance sets switch and posts Charge_Main.
            observer.Observe(true, true, 25, bowId, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, bowId, 0),
                ("Charge", WeaponAudioHand.Main, 100u, 0)
            }));
            sink.Calls.Clear();

            // Holding same stance does not re-trigger.
            observer.Observe(true, true, 25, bowId, sink);
            Assert.That(sink.Calls, Is.Empty);

            // Cancelling Aim Stance stops playingId 100.
            observer.Observe(true, false, -1, bowId, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Stop", WeaponAudioHand.Main, 100u, WeaponAimStanceAudioObserver.DefaultStopFadeMs)
            }));
            sink.Calls.Clear();

            // Entering again then releasing stops active charge once; subsequent stance exit does not double-stop.
            observer.Observe(true, true, 40, bowId, sink);
            sink.Calls.Clear();
            observer.NotifyAimedRelease(sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Stop", WeaponAudioHand.Main, 101u, WeaponAimStanceAudioObserver.DefaultStopFadeMs)
            }));
            sink.Calls.Clear();
            observer.Observe(true, false, -1, bowId, sink);
            Assert.That(sink.Calls, Is.Empty);
        }

        [Test]
        public void ClipMarkerCache_ReadsAudioEventTime_AndFallsBackWhenAbsent()
        {
            var cache = new WeaponAudioClipMarkerCache();
            Assert.That(cache.ResolveTriggerSeconds(null, 0.35f), Is.EqualTo(0.35f));

            var unmarked = new AnimationClip { name = "Unmarked" };
            var marked = new AnimationClip { name = "Marked" };
            try
            {
                AnimationUtility.SetAnimationEvents(marked, new[]
                {
                    new AnimationEvent { time = 0.12f, functionName = "Audio_SwingMain" }
                });
                Assert.That(cache.ResolveTriggerSeconds(unmarked, 0.35f), Is.EqualTo(0.35f));
                Assert.That(cache.ResolveTriggerSeconds(marked, 0.35f), Is.EqualTo(0.12f).Within(0.0001f));
                // Second lookup hits cache with same value.
                Assert.That(cache.ResolveTriggerSeconds(marked, 0.99f), Is.EqualTo(0.12f).Within(0.0001f));
            }
            finally
            {
                Object.DestroyImmediate(unmarked);
                Object.DestroyImmediate(marked);
            }
        }

        [Test]
        public void NetworkPlayerPrefab_PlayerAudio_WiredForCombat_AndLegacyWeaponAudioDisabled()
        {
            const string prefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null);

            var playerAudio = prefab.GetComponent<PlayerAudio>();
            var combat = prefab.GetComponent<PlayerCombatNetworkController>();
            var movement = prefab.GetComponent<PlayerMovementNetworkController>();
            var legacyPresenter = prefab.GetComponent<WeaponAudioPresenter>();

            Assert.That(playerAudio, Is.Not.Null);
            Assert.That(combat, Is.Not.Null);
            Assert.That(movement, Is.Not.Null);

            var so = new SerializedObject(playerAudio);
            Assert.That(so.FindProperty("_combatController").objectReferenceValue, Is.SameAs(combat),
                "PlayerAudio._combatController must be wired on NetworkPlayer.prefab.");
            Assert.That(so.FindProperty("_movementController").objectReferenceValue, Is.SameAs(movement),
                "PlayerAudio._movementController must be wired on NetworkPlayer.prefab.");

            if (legacyPresenter != null)
            {
                Assert.That(legacyPresenter.enabled, Is.False,
                    "Obsolete native WeaponAudioPresenter must be disabled on NetworkPlayer.prefab now that Wwise owns weapon audio.");
            }
        }
    }
}
#endif
