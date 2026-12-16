#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Tests.EditMode.Audio
{
    public sealed class WwiseAudioIntegrationTests
    {
        private readonly List<Object> _created = new();

        private sealed class RecordingVolumeSink : IWwiseVolumeRtpcSink
        {
            public bool IsReady { get; set; } = true;
            public readonly List<(uint RtpcId, float Value)> Calls = new();

            public void SetGlobalRtpc(uint rtpcId, float value) => Calls.Add((rtpcId, value));
        }

        private sealed class RecordingEnemySink : IWwiseEnemyAudioSink
        {
            public readonly List<(uint EventId, uint GroupId, uint SwitchId, GameObject Emitter)> Calls = new();

            public void PostEnemyEvent(uint eventId, uint switchGroupId, uint enemyTypeSwitchId, GameObject emitter) =>
                Calls.Add((eventId, switchGroupId, enemyTypeSwitchId, emitter));
        }

        private sealed class RecordingDestructibleSink : IWwiseDestructibleAudioSink
        {
            public readonly List<(uint EventId, uint GroupId, uint SwitchId, GameObject Emitter)> Calls = new();

            public void PostDestructibleEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, GameObject emitter) =>
                Calls.Add((eventId, switchGroupId, destructibleSwitchId, emitter));
        }

        private sealed class RecordingProjectileSink : IWwiseProjectileImpactAudioSink
        {
            public readonly List<(uint EventId, uint GroupId, uint SwitchId, GameObject Emitter, Vector3 Position)> Calls = new();

            public void PostProjectileImpact(uint eventId, uint switchGroupId, uint materialSwitchId, GameObject emitter, Vector3 worldPosition) =>
                Calls.Add((eventId, switchGroupId, materialSwitchId, emitter, worldPosition));
        }

        private sealed class RecordingWeaponSink : IWwiseWeaponAudioSink
        {
            public readonly List<(WeaponAudioHand Hand, uint WeaponSwitchId, uint MaterialSwitchId, GameObject TargetEmitter, Vector3 Position)> Hits = new();
            public readonly List<uint> ArmorMaterials = new();
            public readonly List<uint> BootsMaterials = new();
            public readonly List<uint> PlayerStepGrounds = new();
            public int ShieldBlockCount;

            public void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId) { }
            public void SetPlayerArmorMaterialSwitch(uint materialSwitchId) => ArmorMaterials.Add(materialSwitchId);
            public void SetPlayerBootsMaterialSwitch(uint bootsMaterialSwitchId) => BootsMaterials.Add(bootsMaterialSwitchId);
            public void PostWeaponEquip(WeaponAudioHand hand) { }
            public void PostAttackSwing(WeaponAudioHand hand) { }
            public void PostAttackHit(WeaponAudioHand hand, uint weaponSwitchId, uint materialSwitchId, GameObject targetEmitter, Vector3 worldPosition) =>
                Hits.Add((hand, weaponSwitchId, materialSwitchId, targetEmitter, worldPosition));
            public uint PostWeaponCharge(WeaponAudioHand hand) => 0u;
            public void PostWeaponRelease(WeaponAudioHand hand) { }
            public void PostPlayerStep(uint groundMaterialSwitchId) => PlayerStepGrounds.Add(groundMaterialSwitchId);
            public void PostShieldAttackBlocked() => ShieldBlockCount++;
            public void StopPlayingId(uint playingId, int fadeOutMs) { }
        }

        private sealed class StubEquipmentVisualSource : MonoBehaviour, IEquipmentVisualSource
        {
            public readonly Dictionary<EquipmentSlot, LootDefinition> Slots = new();
            public int ObservedEquipmentRevision => 1;

            public bool TryGetSlotDefinition(EquipmentSlot slot, out LootDefinition definition) =>
                Slots.TryGetValue(slot, out definition) && definition != null;
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();
        }

        private T Track<T>(T obj) where T : Object
        {
            _created.Add(obj);
            return obj;
        }

        [Test]
        public void WwiseIdHash_MaterialVolumeEnemyDestructibleAndPlayerIds_MatchWwiseGeneratedIds()
        {
            // Material group & Wwise switches
            Assert.That(WwiseIdHash.MaterialSwitchGroupId, Is.EqualTo(3865314626u));
            Assert.That(WwiseIdHash.MaterialWallSwitchId, Is.EqualTo(2108779961u));
            Assert.That(WwiseIdHash.MaterialClothSwitchId, Is.EqualTo(1367384683u));
            Assert.That(WwiseIdHash.MaterialLeatherSwitchId, Is.EqualTo(3624926856u));
            Assert.That(WwiseIdHash.MaterialLeatherClothSwitchId, Is.EqualTo(1771326556u));
            Assert.That(WwiseIdHash.MaterialPlateSwitchId, Is.EqualTo(282449107u));
            Assert.That(WwiseIdHash.MaterialChainMailSwitchId, Is.EqualTo(1842129769u));
            Assert.That(WwiseIdHash.MaterialShieldSwitchId, Is.EqualTo(1161967626u));
            Assert.That(WwiseIdHash.MaterialGrassSwitchId, Is.EqualTo(4248645337u));
            Assert.That(WwiseIdHash.MaterialGravelSwitchId, Is.EqualTo(2185786256u));
            Assert.That(WwiseIdHash.MaterialStoneSwitchId, Is.EqualTo(1216965916u));
            Assert.That(WwiseIdHash.MaterialGhostSwitchId, Is.EqualTo(4023194814u));
            Assert.That(WwiseIdHash.MaterialWoodSwitchId, Is.EqualTo(2058049674u));
            Assert.That(WwiseIdHash.MaterialCeramicSwitchId, Is.EqualTo(1968058251u));
            Assert.That(WwiseIdHash.MaterialMetalSwitchId, Is.EqualTo(2473969246u));

            // Player step, boots, ground, and shield block IDs match Wwise_IDs.h
            Assert.That(WwiseIdHash.PlayerStepEventId, Is.EqualTo(3461836331u));
            Assert.That(WwiseIdHash.ShieldAttackBlockedEventId, Is.EqualTo(603880810u));
            Assert.That(WwiseIdHash.PlayerBootsMaterialSwitchGroupId, Is.EqualTo(WwiseIdHash.Compute("PlayerBootsMaterial")));
            Assert.That(WwiseIdHash.GroundMaterialSwitchGroupId, Is.EqualTo(WwiseIdHash.Compute("GroundMaterial")));

            // 5 armor AudioSurfaces map cleanly to cloth / leather / plate
            Assert.That(WwiseIdHash.GetPlayerClothLeatherPlateSwitchId(AudioSurface.Cloth), Is.EqualTo(WwiseIdHash.MaterialClothSwitchId));
            Assert.That(WwiseIdHash.GetPlayerClothLeatherPlateSwitchId(AudioSurface.Leather), Is.EqualTo(WwiseIdHash.MaterialLeatherSwitchId));
            Assert.That(WwiseIdHash.GetPlayerClothLeatherPlateSwitchId(AudioSurface.LeatherCloth), Is.EqualTo(WwiseIdHash.MaterialLeatherSwitchId));
            Assert.That(WwiseIdHash.GetPlayerClothLeatherPlateSwitchId(AudioSurface.ChainMail), Is.EqualTo(WwiseIdHash.MaterialPlateSwitchId));
            Assert.That(WwiseIdHash.GetPlayerClothLeatherPlateSwitchId(AudioSurface.Plate), Is.EqualTo(WwiseIdHash.MaterialPlateSwitchId));

            // Volume RTPCs
            Assert.That(WwiseIdHash.VolumeMasterRtpcId, Is.EqualTo(3695994288u));
            Assert.That(WwiseIdHash.VolumeMusicRtpcId, Is.EqualTo(3891337659u));
            Assert.That(WwiseIdHash.VolumeSfxRtpcId, Is.EqualTo(3673881719u));

            // Melee + Projectile impact events
            Assert.That(WwiseIdHash.AttackHitMainEventId, Is.EqualTo(2610636565u));
            Assert.That(WwiseIdHash.AttackHitOffEventId, Is.EqualTo(3931965393u));
            Assert.That(WwiseIdHash.AttackHitProjectileEventId, Is.EqualTo(4168432423u));

            // Unified EnemyType switch group & events
            Assert.That(WwiseIdHash.EnemyTypeSwitchGroupId, Is.EqualTo(3807720919u));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.Skeleton), Is.EqualTo(3478279848u));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.Slime), Is.EqualTo(3803999823u));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.Specter), Is.EqualTo(3069358513u));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.None), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.EnemyDamageTakenEventId, Is.EqualTo(1678451289u));
            Assert.That(WwiseIdHash.EnemyDamageImmuneEventId, Is.EqualTo(2322772043u));
            Assert.That(WwiseIdHash.EnemyDeathEventId, Is.EqualTo(1205999388u));
            Assert.That(WwiseIdHash.EnemyAttackEventId, Is.EqualTo(1781417190u));
            Assert.That(WwiseIdHash.EnemyStepEventId, Is.EqualTo(3434276988u));

            // Unified DestructibleType switch group & events
            Assert.That(WwiseIdHash.DestructibleTypeSwitchGroupId, Is.EqualTo(526754303u));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.WoodCrate), Is.EqualTo(1778046662u));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.CeramicJar), Is.EqualTo(322749345u));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.BreakableFloor), Is.EqualTo(2736592221u));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.None), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.DestructibleDamageEventId, Is.EqualTo(3632218329u));
            Assert.That(WwiseIdHash.DestructibleBreakEventId, Is.EqualTo(2267473127u));
            Assert.That(WwiseIdHash.DestructibleWarningEventId, Is.EqualTo(1702559286u));

            // All 14 AudioSurface enum values map uniquely via GetMaterialSwitchId
            var mapped = new HashSet<uint>();
            foreach (AudioSurface surface in System.Enum.GetValues(typeof(AudioSurface)))
            {
                uint id = WwiseIdHash.GetMaterialSwitchId(surface);
                Assert.That(id, Is.Not.EqualTo(WwiseIdHash.InvalidId));
                Assert.That(mapped.Add(id), Is.True, $"Duplicate Wwise switch id for {surface}");
            }
            Assert.That(mapped.Count, Is.EqualTo(14));
        }

        [Test]
        public void AudioManager_VolumeMethods_PushClampedNormalizedRtpcsToWwiseSink()
        {
            float prevMaster = PlayerPrefs.GetFloat("Grimhold.Audio.MasterVolume", 1f);
            float prevMusic = PlayerPrefs.GetFloat("Grimhold.Audio.MusicVolume", 1f);
            float prevSfx = PlayerPrefs.GetFloat("Grimhold.Audio.SfxVolume", 1f);

            var go = Track(new GameObject("TestAudioManager"));
            var manager = go.AddComponent<AudioManager>();
            var sink = new RecordingVolumeSink { IsReady = true };
            manager.SetWwiseVolumeSinkOverride(sink);

            try
            {
                manager.SetMasterVolume(0.45f);
                manager.SetMusicVolume(0.75f);
                manager.SetSfxVolume(0.25f);
                manager.SetMasterVolume(1.5f);
                manager.SetMusicVolume(-0.3f);

                Assert.That(sink.Calls, Is.EqualTo(new[]
                {
                    (WwiseIdHash.VolumeMasterRtpcId, 0.45f),
                    (WwiseIdHash.VolumeMusicRtpcId, 0.75f),
                    (WwiseIdHash.VolumeSfxRtpcId, 0.25f),
                    (WwiseIdHash.VolumeMasterRtpcId, 1f),
                    (WwiseIdHash.VolumeMusicRtpcId, 0f)
                }));
            }
            finally
            {
                PlayerPrefs.SetFloat("Grimhold.Audio.MasterVolume", prevMaster);
                PlayerPrefs.SetFloat("Grimhold.Audio.MusicVolume", prevMusic);
                PlayerPrefs.SetFloat("Grimhold.Audio.SfxVolume", prevSfx);
                PlayerPrefs.Save();
            }
        }

        [Test]
        public void EnemyAudioPresenter_PostsUnifiedEnemyEventsDirectlyOnEntityEmitter()
        {
            var slimeConfig = AssetDatabase.LoadAssetAtPath<EnemyAudioConfig>("Assets/Scriptable Objects/Audio/SlimeAudioConfig.asset");
            var skeletonConfig = AssetDatabase.LoadAssetAtPath<EnemyAudioConfig>("Assets/Scriptable Objects/Audio/SkeletonAudioConfig.asset");
            var specterConfig = AssetDatabase.LoadAssetAtPath<EnemyAudioConfig>("Assets/Scriptable Objects/Audio/SpecterAudioConfig.asset");
            Assert.That(slimeConfig, Is.Not.Null);
            Assert.That(skeletonConfig, Is.Not.Null);
            Assert.That(specterConfig, Is.Not.Null);
            Assert.That(slimeConfig.EnemyType, Is.EqualTo(EnemyAudioType.Slime));
            Assert.That(skeletonConfig.EnemyType, Is.EqualTo(EnemyAudioType.Skeleton));
            Assert.That(specterConfig.EnemyType, Is.EqualTo(EnemyAudioType.Specter));

            var enemyGo = Track(new GameObject("TestEnemyAudio"));
            var presenter = enemyGo.AddComponent<EnemyAudioPresenter>();
            var sink = new RecordingEnemySink();
            presenter.SetWwiseSinkOverride(sink);

            FieldInfo configField = typeof(EnemyAudioPresenter).GetField("_audioConfig", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(configField, Is.Not.Null);

            configField.SetValue(presenter, slimeConfig);
            presenter.PlayCue(EnemyAudioCue.Step);
            presenter.PlayCue(EnemyAudioCue.Attack);
            presenter.PlayCue(EnemyAudioCue.DamageTaken);
            presenter.PlayCue(EnemyAudioCue.Death);

            Assert.That(sink.Calls.Count, Is.EqualTo(4));
            Assert.That(sink.Calls[0], Is.EqualTo((WwiseIdHash.EnemyStepEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo)));
            Assert.That(sink.Calls[1], Is.EqualTo((WwiseIdHash.EnemyAttackEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo)));
            Assert.That(sink.Calls[2], Is.EqualTo((WwiseIdHash.EnemyDamageTakenEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo)));
            Assert.That(sink.Calls[3], Is.EqualTo((WwiseIdHash.EnemyDeathEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo)));

            sink.Calls.Clear();
            configField.SetValue(presenter, skeletonConfig);
            presenter.PlayAudio(AudioKeys.Step);
            presenter.PlayAudio(AudioKeys.TakeDamage);
            presenter.PlayAudio(AudioKeys.Death);

            Assert.That(sink.Calls.Count, Is.EqualTo(3));
            Assert.That(sink.Calls[0], Is.EqualTo((WwiseIdHash.EnemyStepEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSkeletonSwitchId, enemyGo)));
            Assert.That(sink.Calls[1], Is.EqualTo((WwiseIdHash.EnemyDamageTakenEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSkeletonSwitchId, enemyGo)));
            Assert.That(sink.Calls[2], Is.EqualTo((WwiseIdHash.EnemyDeathEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSkeletonSwitchId, enemyGo)));

            sink.Calls.Clear();
            configField.SetValue(presenter, specterConfig);
            presenter.PlayCue(EnemyAudioCue.DamageImmune);
            presenter.PlayCue(EnemyAudioCue.DamageTaken);
            presenter.PlayCue(EnemyAudioCue.Death);

            Assert.That(sink.Calls.Count, Is.EqualTo(3));
            Assert.That(sink.Calls[0], Is.EqualTo((WwiseIdHash.EnemyDamageImmuneEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSpecterSwitchId, enemyGo)));
            Assert.That(sink.Calls[1], Is.EqualTo((WwiseIdHash.EnemyDamageTakenEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSpecterSwitchId, enemyGo)));
            Assert.That(sink.Calls[2], Is.EqualTo((WwiseIdHash.EnemyDeathEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSpecterSwitchId, enemyGo)));
        }

        [Test]
        public void EnemyAnimatorView_ResolvesAttackAnimationFromAnticipationAndFollowThrough_NotCooldownMovement()
        {
            // During cooldown: hasValidCombat = true, movement.IsAttacking = true, IsPreparingAttack = false, followThrough = 0 -> must NOT animate attack.
            Assert.That(EnemyAnimatorView.ResolveAttackAnimationActive(
                hasValidCombat: true,
                isPreparingAttack: false,
                followThroughRemaining: 0f,
                movementIsAttacking: true), Is.False);

            // During anticipation wind-up -> animates attack.
            Assert.That(EnemyAnimatorView.ResolveAttackAnimationActive(
                hasValidCombat: true,
                isPreparingAttack: true,
                followThroughRemaining: 0f,
                movementIsAttacking: true), Is.True);

            // Right after AttackPerformed -> follow-through keeps attack animation active briefly.
            Assert.That(EnemyAnimatorView.ResolveAttackAnimationActive(
                hasValidCombat: true,
                isPreparingAttack: false,
                followThroughRemaining: 0.1f,
                movementIsAttacking: false), Is.True);

            // Without valid combat controller (legacy fallback) -> falls back to movement flag.
            Assert.That(EnemyAnimatorView.ResolveAttackAnimationActive(
                hasValidCombat: false,
                isPreparingAttack: false,
                followThroughRemaining: 0f,
                movementIsAttacking: true), Is.True);
        }

        [Test]
        public void DestructibleAudioObservers_SeedSilently_AndFireDamageWarningBreakOncePerTransition()
        {
            var breakableObserver = new DestructibleAudioObserver();
            Assert.That(breakableObserver.Observe(false, 25f, false), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.IsSeeded, Is.False);
            Assert.That(breakableObserver.Observe(true, 15f, false), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.IsSeeded, Is.True);
            Assert.That(breakableObserver.Observe(true, 10f, false), Is.EqualTo(DestructibleAudioCue.Damage));
            Assert.That(breakableObserver.Observe(true, 10f, false), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.Break));
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.None));

            breakableObserver.Reset();
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.None));

            var floorObserver = new BreakableFloorAudioObserver();
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Intact, 6), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Intact, 3), Is.EqualTo(DestructibleAudioCue.Damage));
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Intact, 3), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Warning, 0), Is.EqualTo(DestructibleAudioCue.Warning));
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Warning, 0), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Broken, 0), Is.EqualTo(DestructibleAudioCue.Break));
            Assert.That(floorObserver.Observe(true, BreakableFloorState.Broken, 0), Is.EqualTo(DestructibleAudioCue.None));
        }

        [Test]
        public void BreakableAndFloorPresenters_PostDestructibleEventsDirectlyOnEntityEmitter()
        {
            var crateGo = Track(new GameObject("TestCrate"));
            var presenter = crateGo.AddComponent<BreakableWwiseAudioPresenter>();
            var sink = new RecordingDestructibleSink();
            presenter.SetSinkOverride(sink);

            presenter.StepObservation(true, 25f, false);
            presenter.StepObservation(true, 15f, false);
            presenter.StepObservation(true, 0f, true);

            Assert.That(sink.Calls.Count, Is.EqualTo(2));
            Assert.That(sink.Calls[0], Is.EqualTo((WwiseIdHash.DestructibleDamageEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleWoodCrateSwitchId, crateGo)));
            Assert.That(sink.Calls[1], Is.EqualTo((WwiseIdHash.DestructibleBreakEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleWoodCrateSwitchId, crateGo)));

            var floorGo = Track(new GameObject("TestFloor"));
            var floorPresenter = floorGo.AddComponent<BreakableFloorWwiseAudioPresenter>();
            sink.Calls.Clear();
            floorPresenter.SetSinkOverride(sink);

            floorPresenter.StepObservation(true, BreakableFloorState.Intact, 6);
            floorPresenter.StepObservation(true, BreakableFloorState.Intact, 3);
            floorPresenter.StepObservation(true, BreakableFloorState.Warning, 0);
            floorPresenter.StepObservation(true, BreakableFloorState.Broken, 0);

            Assert.That(sink.Calls.Count, Is.EqualTo(3));
            Assert.That(sink.Calls[0], Is.EqualTo((WwiseIdHash.DestructibleDamageEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleBreakableFloorSwitchId, floorGo)));
            Assert.That(sink.Calls[1], Is.EqualTo((WwiseIdHash.DestructibleWarningEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleBreakableFloorSwitchId, floorGo)));
            Assert.That(sink.Calls[2], Is.EqualTo((WwiseIdHash.DestructibleBreakEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleBreakableFloorSwitchId, floorGo)));
        }

        [Test]
        public void PlayerAudio_SetsArmorAndBootsSwitches_PostsPlayerStep_AndObservesShieldBlocks()
        {
            var playerGo = Track(new GameObject("TestPlayerAudio"));
            var playerAudio = playerGo.AddComponent<PlayerAudio>();
            var sink = new RecordingWeaponSink();
            playerAudio.SetSinkOverride(sink);

            var equip = playerGo.AddComponent<StubEquipmentVisualSource>();
            equip.Slots[EquipmentSlot.Armor] = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/HeavyArmorBreastplate.asset");
            equip.Slots[EquipmentSlot.Boots] = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/ForestRangerTrousers.asset");

            // Equips set two separate Switch Groups: Material (plate) and PlayerBootsMaterial (leather)
            playerAudio.StepMaterialObservation(equip);
            Assert.That(sink.ArmorMaterials, Is.EqualTo(new[] { WwiseIdHash.MaterialPlateSwitchId }));
            Assert.That(sink.BootsMaterials, Is.EqualTo(new[] { WwiseIdHash.MaterialLeatherSwitchId }));

            // Switching boots updates only PlayerBootsMaterial, leaving Armor Material intact
            equip.Slots[EquipmentSlot.Boots] = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/LightArmorChainMailTrousers.asset");
            playerAudio.StepMaterialObservation(equip);
            Assert.That(sink.ArmorMaterials, Is.EqualTo(new[] { WwiseIdHash.MaterialPlateSwitchId }));
            Assert.That(sink.BootsMaterials, Is.EqualTo(new[] { WwiseIdHash.MaterialLeatherSwitchId, WwiseIdHash.MaterialPlateSwitchId }));

            // Player_Step posts ground surface without overwriting Armor Material
            playerAudio.PostPlayerStep(AudioSurface.Grass);
            Assert.That(sink.PlayerStepGrounds, Is.EqualTo(new[] { WwiseIdHash.MaterialGrassSwitchId }));

            // Shield block observer seeds silently and fires ShieldAttackBlocked once per block sequence increase
            playerAudio.StepShieldBlockObservation(false, 0);
            playerAudio.StepShieldBlockObservation(true, 2); // seed silently at late-join sequence 2
            Assert.That(sink.ShieldBlockCount, Is.EqualTo(0));
            playerAudio.StepShieldBlockObservation(true, 2);
            Assert.That(sink.ShieldBlockCount, Is.EqualTo(0));
            playerAudio.StepShieldBlockObservation(true, 3);
            Assert.That(sink.ShieldBlockCount, Is.EqualTo(1));
            playerAudio.StepShieldBlockObservation(true, 1); // host migration / restore rewind must re-seed silently
            Assert.That(sink.ShieldBlockCount, Is.EqualTo(1));
        }

        [Test]
        public void AudioMaterialResolver_ResolvesArmorGhostAndTownGroundTiles()
        {
            var specterGo = Track(new GameObject("SpecterTarget"));
            var props = specterGo.AddComponent<AudioProperties>();
            props.audioSurface = AudioSurface.Ghost;
            Assert.That(AudioMaterialResolver.ResolveTargetSurface(specterGo.transform, Vector2.right), Is.EqualTo(AudioSurface.Ghost));

            var playerGo = Track(new GameObject("ArmoredTarget"));
            var equipment = playerGo.AddComponent<StubEquipmentVisualSource>();

            var cases = new (string LootAsset, AudioSurface Expected)[]
            {
                ("Assets/Scriptable Objects/Loot/Definitions/HeavyArmorBreastplate.asset", AudioSurface.Plate),
                ("Assets/Scriptable Objects/Loot/Definitions/LightArmorChainMailArmor.asset", AudioSurface.ChainMail),
                ("Assets/Scriptable Objects/Loot/Definitions/ForestRangerLeatherArmor.asset", AudioSurface.Leather),
                ("Assets/Scriptable Objects/Loot/Definitions/ArmyRangerArmor.asset", AudioSurface.LeatherCloth),
                ("Assets/Scriptable Objects/Loot/Definitions/FireMageGarb.asset", AudioSurface.Cloth),
            };

            foreach (var (assetPath, expected) in cases)
            {
                LootDefinition loot = AssetDatabase.LoadAssetAtPath<LootDefinition>(assetPath);
                Assert.That(loot, Is.Not.Null, assetPath);
                equipment.Slots[EquipmentSlot.Armor] = loot;
                Assert.That(
                    AudioMaterialResolver.ResolveTargetSurface(playerGo.transform, Vector2.right),
                    Is.EqualTo(expected),
                    assetPath);
            }

            equipment.Slots.Clear();
            Assert.That(AudioMaterialResolver.ResolveTargetSurface(playerGo.transform, Vector2.right), Is.EqualTo(AudioSurface.Cloth));

            var catalog = AssetDatabase.LoadAssetAtPath<TileAudioSurfaceCatalog>("Assets/Scriptable Objects/Audio/TownFloorAudioSurfaceCatalog.asset");
            Assert.That(catalog, Is.Not.Null);

            TileBase grassTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Placeholder/Lobby-BasicTileset-Tiles16x16_0.asset");
            TileBase stoneTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Placeholder/Lobby-StonePath-Tileset_0.asset");
            Assert.That(grassTile, Is.Not.Null);
            Assert.That(stoneTile, Is.Not.Null);
            Assert.That(catalog.ResolveOrDefault(grassTile), Is.EqualTo(AudioSurface.Grass));
            Assert.That(catalog.ResolveOrDefault(stoneTile), Is.EqualTo(AudioSurface.Stone));

            var gridGo = Track(new GameObject("TestGrid"));
            gridGo.AddComponent<Grid>();
            var tilemapGo = Track(new GameObject("TestFloor"));
            tilemapGo.transform.SetParent(gridGo.transform, false);
            var tilemap = tilemapGo.AddComponent<Tilemap>();
            var provider = tilemapGo.AddComponent<GroundAudioSurfaceProvider>();

            var runtimeCatalog = Track(ScriptableObject.CreateInstance<TileAudioSurfaceCatalog>());
            var gravelTile = Track(ScriptableObject.CreateInstance<Tile>());
            gravelTile.name = "Gravel_Path_01";
            var catalogSo = new SerializedObject(runtimeCatalog);
            SerializedProperty entries = catalogSo.FindProperty("_tileEntries");
            entries.InsertArrayElementAtIndex(0);
            entries.GetArrayElementAtIndex(0).FindPropertyRelative("Tile").objectReferenceValue = gravelTile;
            entries.GetArrayElementAtIndex(0).FindPropertyRelative("Surface").enumValueIndex = (int)AudioSurface.Gravel;
            catalogSo.ApplyModifiedPropertiesWithoutUndo();
            runtimeCatalog.RebuildCache();

            var providerSo = new SerializedObject(provider);
            providerSo.FindProperty("_tilemap").objectReferenceValue = tilemap;
            providerSo.FindProperty("_catalog").objectReferenceValue = runtimeCatalog;
            providerSo.ApplyModifiedPropertiesWithoutUndo();

            tilemap.SetTile(new Vector3Int(0, 0, 0), gravelTile);
            tilemap.SetTile(new Vector3Int(1, 0, 0), stoneTile);
            tilemap.SetTile(new Vector3Int(2, 0, 0), grassTile);

            Assert.That(provider.TryResolveSurface(new Vector2(0.5f, 0.5f), out AudioSurface gravelHit), Is.True);
            Assert.That(gravelHit, Is.EqualTo(AudioSurface.Gravel));
            Assert.That(AudioMaterialResolver.ResolveGroundSurface(new Vector2(0.5f, 0.5f)), Is.EqualTo(AudioSurface.Gravel));
        }

        [Test]
        public void ProjectileAndMeleeImpact_FollowOptionB_AndPostOnTargetOrProjectileEmitters()
        {
            var projGo = Track(new GameObject("TestProjectileImpact"));
            var projPresenter = projGo.AddComponent<ProjectileImpactWwiseAudioPresenter>();
            var projSink = new RecordingProjectileSink();
            projPresenter.SetSinkOverride(projSink);

            // 1. Indestructible wall -> Attack_Hit_Projectile + Material.Stone on projectile emitter
            var wallGo = Track(new GameObject("TestWallCollider"));
            wallGo.transform.position = new Vector3(12f, 3f, 0f);
            wallGo.AddComponent<BoxCollider2D>();
            wallGo.AddComponent<AudioProperties>().audioSurface = AudioSurface.Stone;

            projPresenter.DispatchImpact(new Vector2(12f, 3f), isGeometryImpact: true, wasIntercepted: false, target: null);
            Assert.That(projSink.Calls.Count, Is.EqualTo(1));
            Assert.That(projSink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.AttackHitProjectileEventId));
            Assert.That(projSink.Calls[0].GroupId, Is.EqualTo(WwiseIdHash.MaterialSwitchGroupId));
            Assert.That(projSink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.MaterialStoneSwitchId));
            Assert.That(projSink.Calls[0].Emitter, Is.SameAs(projGo));

            // 2. Destructible BreakableObject -> suppressed (Option B)
            projSink.Calls.Clear();
            var breakableGo = Track(new GameObject("TestBreakable"));
            breakableGo.AddComponent<BreakableObject>();
            projPresenter.DispatchImpact(Vector2.zero, isGeometryImpact: false, wasIntercepted: false, target: breakableGo.transform);
            Assert.That(projSink.Calls, Is.Empty);

            // 3. EnemyCharacter -> suppressed
            var enemyGo = Track(new GameObject("TestEnemyTarget"));
            enemyGo.AddComponent<EnemyCharacter>();
            projPresenter.DispatchImpact(Vector2.zero, isGeometryImpact: false, wasIntercepted: false, target: enemyGo.transform);
            Assert.That(projSink.Calls, Is.Empty);

            // 4. PlayerCharacter wearing Plate armor -> Attack_Hit_Projectile + Material.Plate
            var playerTargetGo = Track(new GameObject("TestPlayerTarget"));
            playerTargetGo.AddComponent<PlayerCharacter>();
            var equip = playerTargetGo.AddComponent<StubEquipmentVisualSource>();
            equip.Slots[EquipmentSlot.Armor] = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/HeavyArmorBreastplate.asset");

            projPresenter.DispatchImpact(new Vector2(5f, 6f), isGeometryImpact: false, wasIntercepted: false, target: playerTargetGo.transform);
            Assert.That(projSink.Calls.Count, Is.EqualTo(1));
            Assert.That(projSink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.AttackHitProjectileEventId));
            Assert.That(projSink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.MaterialPlateSwitchId));

            // 5. Melee Attack_Hit_Main / Off via PlayerAudio -> posts on target player emitter, suppresses Breakable & Enemy
            var attackerGo = Track(new GameObject("TestAttacker"));
            var playerAudio = attackerGo.AddComponent<PlayerAudio>();
            var weaponSink = new RecordingWeaponSink();
            playerAudio.SetSinkOverride(weaponSink);
            uint swordId = WwiseIdHash.Compute("arming_sword");

            playerAudio.DispatchMeleeTargetImpact(WeaponAudioHand.Main, swordId, breakableGo.transform, Vector2.zero, Vector2.right);
            playerAudio.DispatchMeleeTargetImpact(WeaponAudioHand.Off, swordId, enemyGo.transform, Vector2.zero, Vector2.right);
            Assert.That(weaponSink.Hits, Is.Empty);

            playerAudio.DispatchMeleeTargetImpact(WeaponAudioHand.Off, swordId, playerTargetGo.transform, new Vector2(1f, 2f), Vector2.right);
            Assert.That(weaponSink.Hits.Count, Is.EqualTo(1));
            Assert.That(weaponSink.Hits[0].Hand, Is.EqualTo(WeaponAudioHand.Off));
            Assert.That(weaponSink.Hits[0].WeaponSwitchId, Is.EqualTo(swordId));
            Assert.That(weaponSink.Hits[0].MaterialSwitchId, Is.EqualTo(WwiseIdHash.MaterialPlateSwitchId));
            Assert.That(weaponSink.Hits[0].TargetEmitter, Is.SameAs(playerTargetGo));
            Assert.That(weaponSink.Hits[0].Position, Is.EqualTo(new Vector3(1f, 2f, 0f)));
        }

        [Test]
        public void AssetsAndPrefabs_HaveRequiredWwiseAudioWiring()
        {
            string[] enemyPrefabs =
            {
                "Assets/Prefabs/Enemies/NetworkEnemy.prefab",
                "Assets/Prefabs/Enemies/NetworkEnemyRanged.prefab",
                "Assets/Prefabs/Enemies/NetworkEnemySpecter.prefab",
                "Assets/Prefabs/Enemies/Slimes/BlueSlime.prefab",
                "Assets/Prefabs/Enemies/Slimes/GreenSlime.prefab",
                "Assets/Prefabs/Enemies/Slimes/RedSlime.prefab"
            };
            foreach (string path in enemyPrefabs)
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.That(prefab, Is.Not.Null, path);
                Assert.That(prefab.GetComponentInChildren<AkGameObj>(true), Is.Not.Null, $"Missing AkGameObj on {path}");
            }

            // Breakables & BreakableFloor wired with AkGameObj + DestructibleType presenter
            GameObject cratePrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BreakableObject.prefab");
            Assert.That(cratePrefab, Is.Not.Null);
            Assert.That(cratePrefab.GetComponentInChildren<AkGameObj>(true), Is.Not.Null, "Missing AkGameObj on BreakableObject.prefab");
            BreakableWwiseAudioPresenter cratePresenter = cratePrefab.GetComponentInChildren<BreakableWwiseAudioPresenter>(true);
            Assert.That(cratePresenter, Is.Not.Null, "Missing BreakableWwiseAudioPresenter on BreakableObject.prefab");
            Assert.That(cratePresenter.DestructibleType, Is.EqualTo(DestructibleAudioType.WoodCrate));

            GameObject jarPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/JarBreakable.prefab");
            Assert.That(jarPrefab, Is.Not.Null);
            Assert.That(jarPrefab.GetComponentInChildren<AkGameObj>(true), Is.Not.Null, "Missing AkGameObj on JarBreakable.prefab");
            BreakableWwiseAudioPresenter jarPresenter = jarPrefab.GetComponentInChildren<BreakableWwiseAudioPresenter>(true);
            Assert.That(jarPresenter, Is.Not.Null, "Missing BreakableWwiseAudioPresenter on JarBreakable.prefab");
            Assert.That(jarPresenter.DestructibleType, Is.EqualTo(DestructibleAudioType.CeramicJar));

            GameObject floorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Elevation/BreakableFloor.prefab");
            Assert.That(floorPrefab, Is.Not.Null);
            Assert.That(floorPrefab.GetComponentInChildren<AkGameObj>(true), Is.Not.Null, "Missing AkGameObj on BreakableFloor.prefab");
            BreakableFloorWwiseAudioPresenter floorPresenter = floorPrefab.GetComponentInChildren<BreakableFloorWwiseAudioPresenter>(true);
            Assert.That(floorPresenter, Is.Not.Null, "Missing BreakableFloorWwiseAudioPresenter on BreakableFloor.prefab");
            Assert.That(floorPresenter.DestructibleType, Is.EqualTo(DestructibleAudioType.BreakableFloor));

            // Indestructible doors/chests/coffins have AudioProperties
            string[] woodProps =
            {
                "Assets/Prefabs/Doors/DungeonDoor.prefab",
                "Assets/Prefabs/Doors/CatacombsDoor.prefab",
                "Assets/Prefabs/CoffinLootContainer.prefab"
            };
            foreach (string path in woodProps)
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.That(prefab, Is.Not.Null, path);
                AudioProperties props = prefab.GetComponentInChildren<AudioProperties>(true);
                Assert.That(props, Is.Not.Null, $"Missing AudioProperties on {path}");
                Assert.That(props.audioSurface, Is.EqualTo(AudioSurface.Wood), path);
            }

            GameObject chestPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/LockedChest.prefab");
            Assert.That(chestPrefab, Is.Not.Null);
            AudioProperties chestProps = chestPrefab.GetComponentInChildren<AudioProperties>(true);
            Assert.That(chestProps, Is.Not.Null, "Missing AudioProperties on LockedChest.prefab");
            Assert.That(chestProps.audioSurface, Is.EqualTo(AudioSurface.Metal));

            // Projectiles have both ProjectileImpactWwiseAudioPresenter and AkGameObj
            string[] projectilePrefabs =
            {
                "Assets/Prefabs/PlaceholderProjectile.prefab",
                "Assets/Prefabs/DartProjectile.prefab",
                "Assets/Prefabs/BoneProjectile.prefab",
                "Assets/Prefabs/MagicProjectile.prefab",
                "Assets/Prefabs/Consumables/ThrowingDaggerProjectile.prefab",
                "Assets/Prefabs/Abilities/ArcaneProjectile.prefab"
            };
            foreach (string path in projectilePrefabs)
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.That(prefab, Is.Not.Null, path);
                Assert.That(
                    prefab.GetComponentInChildren<ProjectileImpactWwiseAudioPresenter>(true),
                    Is.Not.Null,
                    $"Missing ProjectileImpactWwiseAudioPresenter on {path}");
                Assert.That(
                    prefab.GetComponentInChildren<AkGameObj>(true),
                    Is.Not.Null,
                    $"Missing AkGameObj on {path}");
            }
        }
    }
}
#endif
