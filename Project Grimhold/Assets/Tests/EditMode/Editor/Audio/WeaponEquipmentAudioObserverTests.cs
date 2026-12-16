#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;

namespace Tests.EditMode.Audio
{
    public sealed class WeaponEquipmentAudioObserverTests
    {
        private sealed class RecordingSink : IWwiseWeaponAudioSink
        {
            public readonly List<(string Kind, WeaponAudioHand Hand, uint SwitchId)> Calls = new();

            public void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId) =>
                Calls.Add(("Switch", hand, weaponSwitchId));

            public void SetPlayerArmorMaterialSwitch(uint materialSwitchId) { }

            public void SetPlayerBootsMaterialSwitch(uint bootsMaterialSwitchId) { }

            public void PostWeaponEquip(WeaponAudioHand hand) =>
                Calls.Add(("Equip", hand, 0u));

            public void PostAttackSwing(WeaponAudioHand hand) { }

            public void PostAttackHit(WeaponAudioHand hand, uint weaponSwitchId, uint materialSwitchId, UnityEngine.GameObject targetEmitter, UnityEngine.Vector3 worldPosition) { }

            public uint PostWeaponCharge(WeaponAudioHand hand) => 0u;

            public void PostWeaponRelease(WeaponAudioHand hand) { }

            public void PostPlayerStep(uint groundMaterialSwitchId) { }

            public void PostShieldAttackBlocked() { }

            public void StopPlayingId(uint playingId, int fadeOutMs) { }
        }

        [TestCase("WeaponMain", 959059962u)]
        [TestCase("WeaponOff", 3320516260u)]
        [TestCase("Rapier", 1238745546u)]
        [TestCase("rapier", 1238745546u)]
        [TestCase("Zweihander", 1692362604u)]
        [TestCase("zweihander", 1692362604u)]
        [TestCase("Attack_Swing_Main", 2684651110u)]
        public void WwiseIdHash_MatchesKnownWwiseIds_CaseInsensitively(string name, uint expectedId)
        {
            Assert.That(WwiseIdHash.Compute(name), Is.EqualTo(expectedId));
        }

        [Test]
        public void WwiseIdHash_EmptyOrWhitespace_ReturnsInvalidId_AndConstantsAreNonZero()
        {
            Assert.That(WwiseIdHash.Compute(null), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.Compute(string.Empty), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.Compute("   "), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.WeaponMainSwitchGroupId, Is.EqualTo(959059962u));
            Assert.That(WwiseIdHash.WeaponOffSwitchGroupId, Is.EqualTo(3320516260u));
            Assert.That(WwiseIdHash.EquipWeaponMainEventId, Is.EqualTo(WwiseIdHash.Compute("Equip_Weapon_Main")));
            Assert.That(WwiseIdHash.EquipWeaponOffEventId, Is.EqualTo(WwiseIdHash.Compute("Equip_Weapon_Off")));
            Assert.That(WwiseIdHash.EquipWeaponMainEventId, Is.Not.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.EquipWeaponOffEventId, Is.Not.EqualTo(WwiseIdHash.InvalidId));
        }

        [Test]
        public void CatalogWeaponsAndShields_HaveUniqueNonZeroWwiseSwitchIds()
        {
            const string catalogPath = "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset";
            var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(catalogPath);
            Assert.That(catalog, Is.Not.Null, $"Expected catalog at '{catalogPath}'.");

            var seenIds = new Dictionary<uint, string>();
            int equippableHandCount = 0;

            for (int i = 0; i < catalog.DefinitionCount; i++)
            {
                Assert.That(catalog.TryGetByIndex(i, out LootDefinition def), Is.True);
                if (def.Category != LootCategory.Weapon && def.Category != LootCategory.Shield) continue;

                equippableHandCount++;
                uint hash = WwiseIdHash.Compute(def.Id);
                Assert.That(hash, Is.Not.EqualTo(WwiseIdHash.InvalidId), $"Invalid Wwise hash for '{def.Id}'.");
                Assert.That(seenIds.ContainsKey(hash), Is.False,
                    $"Wwise hash collision between '{def.Id}' and '{(seenIds.TryGetValue(hash, out string other) ? other : string.Empty)}'.");
                seenIds.Add(hash, def.Id);
            }

            Assert.That(equippableHandCount, Is.GreaterThanOrEqualTo(18));
        }

        [Test]
        public void PreSpawnUnreadableFrames_WaitForFirstReadableFrame_AndSeedSwitchesSilently()
        {
            var observer = new WeaponEquipmentAudioObserver();
            var sink = new RecordingSink();
            uint swordId = WwiseIdHash.Compute("arming_sword");
            uint shieldId = WwiseIdHash.Compute("shield");

            observer.Observe(false, 0, WeaponSetSlot.None, 0u, 0u, sink);
            observer.Observe(false, 0, WeaponSetSlot.SetA, swordId, shieldId, sink);
            Assert.That(observer.IsSeeded, Is.False);
            Assert.That(sink.Calls, Is.Empty);

            observer.Observe(true, 1, WeaponSetSlot.SetA, swordId, shieldId, sink);
            Assert.That(observer.IsSeeded, Is.True);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, swordId),
                ("Switch", WeaponAudioHand.Off, shieldId)
            }), "Initial spawn / late join / Host Migration must seed switches without posting equip SFX.");
        }

        [Test]
        public void EquipMainOrOffInActiveSet_SetsSwitchAndPostsOnlyChangedHand()
        {
            var observer = new WeaponEquipmentAudioObserver();
            var sink = new RecordingSink();
            uint shortSword = WwiseIdHash.Compute("training_short_sword");
            uint armingSword = WwiseIdHash.Compute("arming_sword");
            uint shield = WwiseIdHash.Compute("shield");
            uint rapier = WwiseIdHash.Compute("rapier");

            observer.Observe(true, 1, WeaponSetSlot.SetA, shortSword, 0u, sink);
            sink.Calls.Clear();

            observer.Observe(true, 2, WeaponSetSlot.SetA, armingSword, 0u, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, armingSword),
                ("Equip", WeaponAudioHand.Main, 0u)
            }));
            sink.Calls.Clear();

            observer.Observe(true, 3, WeaponSetSlot.SetA, armingSword, shield, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Off, shield),
                ("Equip", WeaponAudioHand.Off, 0u)
            }));
            sink.Calls.Clear();

            observer.Observe(true, 4, WeaponSetSlot.SetA, armingSword, rapier, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Off, rapier),
                ("Equip", WeaponAudioHand.Off, 0u)
            }));
        }

        [Test]
        public void EquipTwoHandedReplacingOffHand_AndEquipInInactiveSet_EmitExpectedCallsOnly()
        {
            var observer = new WeaponEquipmentAudioObserver();
            var sink = new RecordingSink();
            uint armingSword = WwiseIdHash.Compute("arming_sword");
            uint shield = WwiseIdHash.Compute("shield");
            uint zweihander = WwiseIdHash.Compute("zweihander");

            observer.Observe(true, 1, WeaponSetSlot.SetA, armingSword, shield, sink);
            sink.Calls.Clear();

            // Revision increments due to modifying inactive Set B, while active Set A hands stay unchanged.
            observer.Observe(true, 2, WeaponSetSlot.SetA, armingSword, shield, sink);
            Assert.That(sink.Calls, Is.Empty, "Mutating inactive set must stay silent.");

            // Equipping 2H weapon in Set A displaces Off Hand to empty.
            observer.Observe(true, 3, WeaponSetSlot.SetA, zweihander, 0u, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, zweihander),
                ("Equip", WeaponAudioHand.Main, 0u)
            }));
        }

        [Test]
        public void WeaponSetSwap_UpdatesSwitchesWithoutRedundancy_AndPlaysEquipForActiveHands()
        {
            var observer = new WeaponEquipmentAudioObserver();
            var sink = new RecordingSink();
            uint armingSword = WwiseIdHash.Compute("arming_sword");
            uint shield = WwiseIdHash.Compute("shield");
            uint longBow = WwiseIdHash.Compute("long_bow");

            observer.Observe(true, 1, WeaponSetSlot.SetA, armingSword, shield, sink);
            sink.Calls.Clear();

            // Swap Set A (arming_sword + shield) -> Set B (long_bow 2H).
            observer.Observe(true, 2, WeaponSetSlot.SetB, longBow, 0u, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, longBow),
                ("Equip", WeaponAudioHand.Main, 0u)
            }));
            sink.Calls.Clear();

            // Swap Set B -> Set A: Main switch changes back to arming_sword; Off switch is already shield in Wwise.
            observer.Observe(true, 3, WeaponSetSlot.SetA, armingSword, shield, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, armingSword),
                ("Equip", WeaponAudioHand.Main, 0u),
                ("Equip", WeaponAudioHand.Off, 0u)
            }));
            sink.Calls.Clear();

            // Swap Set A -> Set B when both sets carry arming_sword in Main and Set B has no Off Hand.
            observer.Observe(true, 4, WeaponSetSlot.SetB, armingSword, 0u, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Equip", WeaponAudioHand.Main, 0u)
            }), "Swapping sets with identical Main LootId skips redundant SetSwitch but still plays Equip.");
        }

        [Test]
        public void UnequipToEmpty_StaysSilent_AndResetReSeedsSilently()
        {
            var observer = new WeaponEquipmentAudioObserver();
            var sink = new RecordingSink();
            uint armingSword = WwiseIdHash.Compute("arming_sword");
            uint shield = WwiseIdHash.Compute("shield");

            observer.Observe(true, 1, WeaponSetSlot.SetA, armingSword, shield, sink);
            sink.Calls.Clear();

            observer.Observe(true, 2, WeaponSetSlot.SetA, armingSword, 0u, sink);
            observer.Observe(true, 3, WeaponSetSlot.None, 0u, 0u, sink);
            Assert.That(sink.Calls, Is.Empty);

            // Re-equip from empty Set None -> Set A plays normally.
            observer.Observe(true, 4, WeaponSetSlot.SetA, armingSword, 0u, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Equip", WeaponAudioHand.Main, 0u)
            }));
            sink.Calls.Clear();

            // Disable / re-enable resets baseline and re-seeds switches silently.
            observer.Reset();
            Assert.That(observer.IsSeeded, Is.False);
            observer.Observe(true, 4, WeaponSetSlot.SetA, armingSword, shield, sink);
            Assert.That(sink.Calls, Is.EqualTo(new[]
            {
                ("Switch", WeaponAudioHand.Main, armingSword),
                ("Switch", WeaponAudioHand.Off, shield)
            }));
        }

        [Test]
        public void NetworkPlayerPrefab_PlayerAudio_ReferencesEquipmentController()
        {
            const string prefabPath = "Assets/Prefabs/NetworkPlayer.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, $"Expected prefab at '{prefabPath}'.");

            var playerAudio = prefab.GetComponent<PlayerAudio>();
            var equipment = prefab.GetComponent<PlayerWeaponEquipmentNetworkController>();
            Assert.That(playerAudio, Is.Not.Null, "NetworkPlayer.prefab must carry PlayerAudio.");
            Assert.That(equipment, Is.Not.Null, "NetworkPlayer.prefab must carry PlayerWeaponEquipmentNetworkController.");

            var serialized = new SerializedObject(playerAudio);
            SerializedProperty prop = serialized.FindProperty("_equipmentSource");
            Assert.That(prop, Is.Not.Null);
            Assert.That(prop.objectReferenceValue, Is.SameAs(equipment),
                "PlayerAudio._equipmentSource must be wired to NetworkPlayer's PlayerWeaponEquipmentNetworkController.");
        }
    }
}
#endif
