#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using ProjectGrimhold.Gameplay.Enemies.Specter;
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
            public readonly List<(bool Detached, uint EventId, uint GroupId, uint SwitchId, GameObject Emitter, Vector3 Position)> Calls = new();

            public void PostEnemyEvent(uint eventId, uint switchGroupId, uint enemyTypeSwitchId, GameObject emitter) =>
                Calls.Add((false, eventId, switchGroupId, enemyTypeSwitchId, emitter, emitter != null ? emitter.transform.position : Vector3.zero));

            public void PostEnemyDetachedEvent(uint eventId, uint switchGroupId, uint enemyTypeSwitchId, Vector3 worldPosition) =>
                Calls.Add((true, eventId, switchGroupId, enemyTypeSwitchId, null, worldPosition));
        }

        private sealed class RecordingDestructibleSink : IWwiseDestructibleAudioSink
        {
            public readonly List<(bool Detached, uint EventId, uint GroupId, uint SwitchId, GameObject Emitter, Vector3 Position)> Calls = new();

            public void PostDestructibleEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, GameObject emitter) =>
                Calls.Add((false, eventId, switchGroupId, destructibleSwitchId, emitter, emitter != null ? emitter.transform.position : Vector3.zero));

            public void PostDestructibleDetachedEvent(uint eventId, uint switchGroupId, uint destructibleSwitchId, Vector3 worldPosition) =>
                Calls.Add((true, eventId, switchGroupId, destructibleSwitchId, null, worldPosition));
        }

        private sealed class RecordingProjectileSink : IWwiseProjectileImpactAudioSink
        {
            public readonly List<(uint EventId, uint GroupId, uint SwitchId, Vector3 Position)> Calls = new();

            public void PostProjectileImpact(uint eventId, uint switchGroupId, uint materialSwitchId, Vector3 worldPosition) =>
                Calls.Add((eventId, switchGroupId, materialSwitchId, worldPosition));
        }

        private sealed class RecordingWeaponSink : IWwiseWeaponAudioSink
        {
            public readonly List<(WeaponAudioHand Hand, uint WeaponSwitchId, uint MaterialSwitchId, Vector3 Position)> Hits = new();

            public void SetWeaponSwitch(WeaponAudioHand hand, uint weaponSwitchId) { }
            public void PostWeaponEquip(WeaponAudioHand hand) { }
            public void PostAttackSwing(WeaponAudioHand hand) { }
            public void PostAttackHit(WeaponAudioHand hand, uint weaponSwitchId, uint materialSwitchId, Vector3 worldPosition) =>
                Hits.Add((hand, weaponSwitchId, materialSwitchId, worldPosition));
            public uint PostWeaponCharge(WeaponAudioHand hand) => 0u;
            public void PostWeaponRelease(WeaponAudioHand hand) { }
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
        public void WwiseIdHash_MaterialVolumeEnemyDestructibleAndImpactIds_AreDeterministicAndUnique()
        {
            // Material group & existing Wwise switches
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
            Assert.That(WwiseIdHash.MaterialWoodSwitchId, Is.EqualTo(WwiseIdHash.Compute("Wood")));
            Assert.That(WwiseIdHash.MaterialCeramicSwitchId, Is.EqualTo(WwiseIdHash.Compute("Ceramic")));
            Assert.That(WwiseIdHash.MaterialMetalSwitchId, Is.EqualTo(WwiseIdHash.Compute("Metal")));

            // Volume RTPCs
            Assert.That(WwiseIdHash.VolumeMasterRtpcId, Is.EqualTo(3695994288u));
            Assert.That(WwiseIdHash.VolumeMusicRtpcId, Is.EqualTo(3891337659u));
            Assert.That(WwiseIdHash.VolumeSfxRtpcId, Is.EqualTo(3673881719u));

            // Melee + Projectile impact events
            Assert.That(WwiseIdHash.AttackHitMainEventId, Is.EqualTo(2610636565u));
            Assert.That(WwiseIdHash.AttackHitOffEventId, Is.EqualTo(3931965393u));
            Assert.That(WwiseIdHash.AttackHitProjectileEventId, Is.EqualTo(WwiseIdHash.Compute("Attack_Hit_Projectile")));
            Assert.That(WwiseIdHash.AttackHitProjectileEventId, Is.Not.EqualTo(WwiseIdHash.InvalidId));

            // Unified EnemyType switch group & events
            Assert.That(WwiseIdHash.EnemyTypeSwitchGroupId, Is.EqualTo(WwiseIdHash.Compute("EnemyType")));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.Skeleton), Is.EqualTo(WwiseIdHash.Compute("skeleton")));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.Slime), Is.EqualTo(WwiseIdHash.Compute("slime")));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.Specter), Is.EqualTo(WwiseIdHash.Compute("specter")));
            Assert.That(WwiseIdHash.GetEnemyTypeSwitchId(EnemyAudioType.None), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.EnemyDamageTakenEventId, Is.EqualTo(WwiseIdHash.Compute("Enemy_Damage_Taken")));
            Assert.That(WwiseIdHash.EnemyDamageImmuneEventId, Is.EqualTo(WwiseIdHash.Compute("Enemy_Damage_Immune")));
            Assert.That(WwiseIdHash.EnemyDeathEventId, Is.EqualTo(WwiseIdHash.Compute("Enemy_Death")));
            Assert.That(WwiseIdHash.EnemyAttackEventId, Is.EqualTo(WwiseIdHash.Compute("Enemy_Attack")));
            Assert.That(WwiseIdHash.EnemyStepEventId, Is.EqualTo(WwiseIdHash.Compute("Enemy_Step")));

            // Unified DestructibleType switch group & events
            Assert.That(WwiseIdHash.DestructibleTypeSwitchGroupId, Is.EqualTo(WwiseIdHash.Compute("DestructibleType")));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.WoodCrate), Is.EqualTo(WwiseIdHash.Compute("wood_crate")));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.CeramicJar), Is.EqualTo(WwiseIdHash.Compute("ceramic_jar")));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.BreakableFloor), Is.EqualTo(WwiseIdHash.Compute("breakable_floor")));
            Assert.That(WwiseIdHash.GetDestructibleTypeSwitchId(DestructibleAudioType.None), Is.EqualTo(WwiseIdHash.InvalidId));
            Assert.That(WwiseIdHash.DestructibleDamageEventId, Is.EqualTo(WwiseIdHash.Compute("Destructible_Damage")));
            Assert.That(WwiseIdHash.DestructibleBreakEventId, Is.EqualTo(WwiseIdHash.Compute("Destructible_Break")));
            Assert.That(WwiseIdHash.DestructibleWarningEventId, Is.EqualTo(WwiseIdHash.Compute("Destructible_Warning")));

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
        public void EnemyAudioPresenter_PostsUnifiedEnemyEventsWithEnemyTypeSwitch_AndDetachedPoolForDeath()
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
            enemyGo.transform.position = new Vector3(4f, 7f, 0f);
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
            Assert.That(sink.Calls[0], Is.EqualTo((false, WwiseIdHash.EnemyStepEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo, new Vector3(4f, 7f, 0f))));
            Assert.That(sink.Calls[1], Is.EqualTo((false, WwiseIdHash.EnemyAttackEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo, new Vector3(4f, 7f, 0f))));
            Assert.That(sink.Calls[2], Is.EqualTo((false, WwiseIdHash.EnemyDamageTakenEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, enemyGo, new Vector3(4f, 7f, 0f))));
            Assert.That(sink.Calls[3], Is.EqualTo((true, WwiseIdHash.EnemyDeathEventId, WwiseIdHash.EnemyTypeSwitchGroupId, WwiseIdHash.EnemyTypeSlimeSwitchId, (GameObject)null, new Vector3(4f, 7f, 0f))));

            sink.Calls.Clear();
            configField.SetValue(presenter, skeletonConfig);
            presenter.PlayAudio(AudioKeys.Step);
            presenter.PlayAudio(AudioKeys.TakeDamage);
            presenter.PlayAudio(AudioKeys.Death);

            Assert.That(sink.Calls.Count, Is.EqualTo(3));
            Assert.That(sink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.EnemyStepEventId));
            Assert.That(sink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.EnemyTypeSkeletonSwitchId));
            Assert.That(sink.Calls[1].EventId, Is.EqualTo(WwiseIdHash.EnemyDamageTakenEventId));
            Assert.That(sink.Calls[2].EventId, Is.EqualTo(WwiseIdHash.EnemyDeathEventId));
            Assert.That(sink.Calls[2].Detached, Is.True);

            sink.Calls.Clear();
            configField.SetValue(presenter, specterConfig);
            presenter.PlayCue(EnemyAudioCue.DamageImmune);
            presenter.PlayCue(EnemyAudioCue.DamageTaken);
            presenter.PlayCue(EnemyAudioCue.Death);

            Assert.That(sink.Calls.Count, Is.EqualTo(3));
            Assert.That(sink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.EnemyDamageImmuneEventId));
            Assert.That(sink.Calls[0].GroupId, Is.EqualTo(WwiseIdHash.EnemyTypeSwitchGroupId));
            Assert.That(sink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.EnemyTypeSpecterSwitchId));
            Assert.That(sink.Calls[1].EventId, Is.EqualTo(WwiseIdHash.EnemyDamageTakenEventId));
            Assert.That(sink.Calls[2].EventId, Is.EqualTo(WwiseIdHash.EnemyDeathEventId));
            Assert.That(sink.Calls[2].Detached, Is.True);
        }

        [Test]
        public void DestructibleAudioObservers_SeedSilently_AndFireDamageWarningBreakOncePerTransition()
        {
            var breakableObserver = new DestructibleAudioObserver();
            // Pre-spawn invalid frames are ignored
            Assert.That(breakableObserver.Observe(false, 25f, false), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.IsSeeded, Is.False);
            // First valid sample seeds silently (even if already damaged on late join)
            Assert.That(breakableObserver.Observe(true, 15f, false), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.IsSeeded, Is.True);
            // Non-fatal health drop -> Damage
            Assert.That(breakableObserver.Observe(true, 10f, false), Is.EqualTo(DestructibleAudioCue.Damage));
            // Same health -> None
            Assert.That(breakableObserver.Observe(true, 10f, false), Is.EqualTo(DestructibleAudioCue.None));
            // Fatal break -> Break once
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.Break));
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.None));

            // Already destroyed on late join -> silent
            breakableObserver.Reset();
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.None));
            Assert.That(breakableObserver.Observe(true, 0f, true), Is.EqualTo(DestructibleAudioCue.None));

            // Breakable floor observer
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
        public void BreakableAndFloorPresenters_PostDestructibleEventsWithDestructibleTypeSwitch()
        {
            var crateGo = Track(new GameObject("TestCrate"));
            crateGo.transform.position = new Vector3(2f, 5f, 0f);
            var presenter = crateGo.AddComponent<BreakableWwiseAudioPresenter>();
            var sink = new RecordingDestructibleSink();
            presenter.SetSinkOverride(sink);

            presenter.StepObservation(true, 25f, false); // seed
            presenter.StepObservation(true, 15f, false); // damage
            presenter.StepObservation(true, 0f, true);   // break

            Assert.That(sink.Calls.Count, Is.EqualTo(2));
            Assert.That(sink.Calls[0], Is.EqualTo((false, WwiseIdHash.DestructibleDamageEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleWoodCrateSwitchId, crateGo, new Vector3(2f, 5f, 0f))));
            Assert.That(sink.Calls[1], Is.EqualTo((true, WwiseIdHash.DestructibleBreakEventId, WwiseIdHash.DestructibleTypeSwitchGroupId, WwiseIdHash.DestructibleWoodCrateSwitchId, (GameObject)null, new Vector3(2f, 5f, 0f))));

            var floorGo = Track(new GameObject("TestFloor"));
            floorGo.transform.position = new Vector3(-3f, 8f, 0f);
            var floorPresenter = floorGo.AddComponent<BreakableFloorWwiseAudioPresenter>();
            sink.Calls.Clear();
            floorPresenter.SetSinkOverride(sink);

            floorPresenter.StepObservation(true, BreakableFloorState.Intact, 6);
            floorPresenter.StepObservation(true, BreakableFloorState.Intact, 3);
            floorPresenter.StepObservation(true, BreakableFloorState.Warning, 0);
            floorPresenter.StepObservation(true, BreakableFloorState.Broken, 0);

            Assert.That(sink.Calls.Count, Is.EqualTo(3));
            Assert.That(sink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.DestructibleDamageEventId));
            Assert.That(sink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.DestructibleBreakableFloorSwitchId));
            Assert.That(sink.Calls[1].EventId, Is.EqualTo(WwiseIdHash.DestructibleWarningEventId));
            Assert.That(sink.Calls[2].EventId, Is.EqualTo(WwiseIdHash.DestructibleBreakEventId));
            Assert.That(sink.Calls[2].Detached, Is.True);
        }

        [Test]
        public void AudioMaterialResolver_ResolvesArmorGhostAndTownGroundTiles()
        {
            // Specter / explicit AudioProperties -> Ghost
            var specterGo = Track(new GameObject("SpecterTarget"));
            var props = specterGo.AddComponent<AudioProperties>();
            props.audioSurface = AudioSurface.Ghost;
            Assert.That(AudioMaterialResolver.ResolveTargetSurface(specterGo.transform, Vector2.right), Is.EqualTo(AudioSurface.Ghost));

            // Player equipped armors -> Plate / ChainMail / Leather / LeatherCloth / Cloth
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

            // Empty armor falls back to Cloth
            equipment.Slots.Clear();
            Assert.That(AudioMaterialResolver.ResolveTargetSurface(playerGo.transform, Vector2.right), Is.EqualTo(AudioSurface.Cloth));

            // Ground Tilemap + TownFloorAudioSurfaceCatalog (Grass, Gravel, Stone)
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
        public void ProjectileAndMeleeImpact_FollowOptionB_SuppressingDestructiblesAndEnemies_WhilePlayingGeometryAndPlayers()
        {
            var projGo = Track(new GameObject("TestProjectileImpact"));
            var projPresenter = projGo.AddComponent<ProjectileImpactWwiseAudioPresenter>();
            var projSink = new RecordingProjectileSink();
            projPresenter.SetSinkOverride(projSink);

            // 1. Indestructible wall -> Attack_Hit_Projectile + Material.Stone
            var wallGo = Track(new GameObject("TestWallCollider"));
            wallGo.transform.position = new Vector3(12f, 3f, 0f);
            wallGo.AddComponent<BoxCollider2D>();
            wallGo.AddComponent<AudioProperties>().audioSurface = AudioSurface.Stone;

            projPresenter.DispatchImpact(new Vector2(12f, 3f), isGeometryImpact: true, wasIntercepted: false, target: null);
            Assert.That(projSink.Calls.Count, Is.EqualTo(1));
            Assert.That(projSink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.AttackHitProjectileEventId));
            Assert.That(projSink.Calls[0].GroupId, Is.EqualTo(WwiseIdHash.MaterialSwitchGroupId));
            Assert.That(projSink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.MaterialStoneSwitchId));

            // 2. Destructible BreakableObject -> suppressed (Option B)
            projSink.Calls.Clear();
            var breakableGo = Track(new GameObject("TestBreakable"));
            breakableGo.AddComponent<BreakableObject>();
            projPresenter.DispatchImpact(Vector2.zero, isGeometryImpact: false, wasIntercepted: false, target: breakableGo.transform);
            Assert.That(projSink.Calls, Is.Empty, "Option B: projectile hits on BreakableObject must not post Attack_Hit_Projectile.");

            // 3. EnemyCharacter -> suppressed (enemies use Enemy_Damage_Taken / Enemy_Death)
            var enemyGo = Track(new GameObject("TestEnemyTarget"));
            enemyGo.AddComponent<EnemyCharacter>();
            projPresenter.DispatchImpact(Vector2.zero, isGeometryImpact: false, wasIntercepted: false, target: enemyGo.transform);
            Assert.That(projSink.Calls, Is.Empty, "Enemy hits must not double-post Attack_Hit_Projectile.");

            // 4. PlayerCharacter wearing Plate armor -> Attack_Hit_Projectile + Material.Plate
            var playerTargetGo = Track(new GameObject("TestPlayerTarget"));
            playerTargetGo.AddComponent<PlayerCharacter>();
            var equip = playerTargetGo.AddComponent<StubEquipmentVisualSource>();
            equip.Slots[EquipmentSlot.Armor] = AssetDatabase.LoadAssetAtPath<LootDefinition>("Assets/Scriptable Objects/Loot/Definitions/HeavyArmorBreastplate.asset");

            projPresenter.DispatchImpact(new Vector2(5f, 6f), isGeometryImpact: false, wasIntercepted: false, target: playerTargetGo.transform);
            Assert.That(projSink.Calls.Count, Is.EqualTo(1));
            Assert.That(projSink.Calls[0].EventId, Is.EqualTo(WwiseIdHash.AttackHitProjectileEventId));
            Assert.That(projSink.Calls[0].SwitchId, Is.EqualTo(WwiseIdHash.MaterialPlateSwitchId));

            // 5. Melee Attack_Hit_Main / Off via PlayerAudio -> plays on Player, suppresses Breakable & Enemy
            var attackerGo = Track(new GameObject("TestAttacker"));
            var playerAudio = attackerGo.AddComponent<PlayerAudio>();
            var weaponSink = new RecordingWeaponSink();
            playerAudio.SetSinkOverride(weaponSink);
            uint swordId = WwiseIdHash.Compute("arming_sword");

            playerAudio.DispatchMeleeTargetImpact(WeaponAudioHand.Main, swordId, breakableGo.transform, Vector2.zero, Vector2.right);
            playerAudio.DispatchMeleeTargetImpact(WeaponAudioHand.Off, swordId, enemyGo.transform, Vector2.zero, Vector2.right);
            Assert.That(weaponSink.Hits, Is.Empty, "Option B: melee hits on BreakableObject and enemies must be suppressed.");

            playerAudio.DispatchMeleeTargetImpact(WeaponAudioHand.Off, swordId, playerTargetGo.transform, new Vector2(1f, 2f), Vector2.right);
            Assert.That(weaponSink.Hits.Count, Is.EqualTo(1));
            Assert.That(weaponSink.Hits[0].Hand, Is.EqualTo(WeaponAudioHand.Off));
            Assert.That(weaponSink.Hits[0].WeaponSwitchId, Is.EqualTo(swordId));
            Assert.That(weaponSink.Hits[0].MaterialSwitchId, Is.EqualTo(WwiseIdHash.MaterialPlateSwitchId));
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
            }
        }
    }
}
#endif
