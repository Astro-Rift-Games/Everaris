#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// Authoritative coordinator for the redesigned CatacombsElevationTest Gun-Range.
/// Spawns and resets pickups, breakables, containers, dummies, looping enemy choreographies,
/// live AI waves, ability unlocks, player test states, and music mute.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class GunRangeSceneController : NetworkBehaviour
{
    private const int MaxChoreographySlots = 8;
    private const int MaxDummySlots = 4;
    private const int MaxLiveCombatEnemies = 12;
    private const int AttributeUnlockBoost = 25;

    [Header("Catalogs & Fonts")]
    [SerializeField] private LootDefinitionCatalog _lootCatalog;
    [SerializeField] private AbilityDefinitionCatalog _abilityCatalog;
    [SerializeField] private TMP_FontAsset _labelFont;

    [Header("Network Prefabs")]
    [SerializeField] private NetworkPrefabRef _lootPickupPrefab;
    [SerializeField] private NetworkPrefabRef _breakableObjectPrefab;
    [SerializeField] private NetworkPrefabRef _jarBreakablePrefab;
    [SerializeField] private NetworkPrefabRef _lootContainerPrefab;
    [SerializeField] private NetworkPrefabRef _lockedChestPrefab;
    [SerializeField] private NetworkPrefabRef _coffinContainerPrefab;
    [SerializeField] private NetworkPrefabRef _trainingDummyPrefab;
    [SerializeField] private NetworkPrefabRef _blueSlimePrefab;
    [SerializeField] private NetworkPrefabRef _greenSlimePrefab;
    [SerializeField] private NetworkPrefabRef _redSlimePrefab;
    [SerializeField] private NetworkPrefabRef _skeletonRangedPrefab;
    [SerializeField] private NetworkPrefabRef _specterPrefab;
    [SerializeField] private NetworkPrefabRef _meleeBasePrefab;

    [Header("Scene References")]
    [SerializeField] private SandboxPlayerController _sandboxPlayerController;
    [SerializeField] private SceneMusicPresenter _sceneMusicPresenter;
    [SerializeField] private GunRangeRiftShowcase _riftShowcase;
    [SerializeField] private NetworkBreakableFloor[] _breakableFloors;
    [SerializeField] private NetworkDeployableConnection[] _deployableConnections;

    [Networked, Capacity(MaxChoreographySlots)]
    private NetworkArray<NetworkId> ChoreographyIds => default;

    [Networked, Capacity(MaxChoreographySlots)]
    private NetworkArray<byte> ChoreographyKinds => default;

    [Networked, Capacity(MaxChoreographySlots)]
    private NetworkArray<Vector2> ChoreographyAnchors => default;

    [Networked, Capacity(MaxChoreographySlots)]
    private NetworkArray<int> ChoreographyGenerations => default;

    [Networked, Capacity(MaxDummySlots)]
    private NetworkArray<NetworkId> DummyIds => default;

    [Networked, Capacity(MaxDummySlots)]
    private NetworkArray<int> DummyGenerations => default;

    [Networked] private NetworkBool MusicMuted { get; set; }
    [Networked] private int RiftCycleSequence { get; set; }

    public bool IsMusicMuted => Object != null && Object.IsValid && MusicMuted;

    private readonly List<NetworkObject> _dynamicObjects = new();
    private readonly List<NetworkObject> _liveCombatObjects = new();
    private readonly HashSet<NetworkId> _justDespawnedIds = new();
    private readonly int[] _observedChoreographyGen = new int[MaxChoreographySlots];
    private readonly int[] _observedDummyGen = new int[MaxDummySlots];
    private bool _observedMusicMuted;
    private int _observedRiftCycle;
    private bool _attributesBoosted;
    private int _spawnResetCount;

    // Showcase layout constants matching GunRangeSceneBuilder wings.
    private static readonly Vector2[] BreakableObjectPositions =
    {
        new(-11.0f, 30.5f), new(-8.5f, 30.5f), new(-6.0f, 30.5f), new(-3.5f, 30.5f)
    };

    private static readonly Vector2[] JarBreakablePositions =
    {
        new(-11.0f, 27.5f), new(-8.5f, 27.5f), new(-6.0f, 27.5f), new(-3.5f, 27.5f)
    };

    private static readonly Vector2 LootContainerPos = new(-29.5f, -8.2f);
    private static readonly Vector2 LockedChestPos = new(-25.0f, -8.2f);
    private static readonly Vector2 CoffinContainerPos = new(-20.5f, -8.2f);

    private static readonly (Vector2 Pos, string Title)[] DummyPlacements =
    {
        (new Vector2(-6.0f, 18.0f), "DUMMY MELEE"),
        (new Vector2(6.0f, 28.0f), "DUMMY RANGED (15m)")
    };

    private static readonly (EnemyChoreographyKind Kind, Vector2 Pos, ElevationBand Band)[] ChoreographyPlacements =
    {
        (EnemyChoreographyKind.BlueSlime, new Vector2(21.0f, 5.5f), ElevationBand.Base),
        (EnemyChoreographyKind.GreenSlime, new Vector2(29.0f, 5.5f), ElevationBand.Base),
        (EnemyChoreographyKind.RedSlime, new Vector2(37.0f, 5.5f), ElevationBand.Base),
        (EnemyChoreographyKind.SkeletonRanged, new Vector2(21.0f, -4.5f), ElevationBand.Base),
        (EnemyChoreographyKind.Specter, new Vector2(29.0f, -4.5f), ElevationBand.Base),
        (EnemyChoreographyKind.BaseMelee, new Vector2(37.0f, -4.5f), ElevationBand.Base),
        // Extra Z-1 showcase to test elevation audio attenuation & dynamic roof occlusion.
        (EnemyChoreographyKind.GreenSlime, new Vector2(-35.0f, -29.0f), ElevationBand.Lower)
    };

    private static readonly Vector2[] LiveArenaSpawnPoints =
    {
        new(22.0f, -23.0f),
        new(29.0f, -27.0f),
        new(36.0f, -23.0f)
    };

    public void ConfigureInEditor(
        LootDefinitionCatalog lootCatalog,
        AbilityDefinitionCatalog abilityCatalog,
        TMP_FontAsset labelFont,
        NetworkPrefabRef lootPickupPrefab,
        NetworkPrefabRef breakableObjectPrefab,
        NetworkPrefabRef jarBreakablePrefab,
        NetworkPrefabRef lootContainerPrefab,
        NetworkPrefabRef lockedChestPrefab,
        NetworkPrefabRef coffinContainerPrefab,
        NetworkPrefabRef trainingDummyPrefab,
        NetworkPrefabRef blueSlimePrefab,
        NetworkPrefabRef greenSlimePrefab,
        NetworkPrefabRef redSlimePrefab,
        NetworkPrefabRef skeletonRangedPrefab,
        NetworkPrefabRef specterPrefab,
        NetworkPrefabRef meleeBasePrefab,
        SandboxPlayerController sandboxPlayerController,
        SceneMusicPresenter sceneMusicPresenter,
        GunRangeRiftShowcase riftShowcase,
        NetworkBreakableFloor[] breakableFloors,
        NetworkDeployableConnection[] deployableConnections)
    {
        _lootCatalog = lootCatalog;
        _abilityCatalog = abilityCatalog;
        _labelFont = labelFont;
        _lootPickupPrefab = lootPickupPrefab;
        _breakableObjectPrefab = breakableObjectPrefab;
        _jarBreakablePrefab = jarBreakablePrefab;
        _lootContainerPrefab = lootContainerPrefab;
        _lockedChestPrefab = lockedChestPrefab;
        _coffinContainerPrefab = coffinContainerPrefab;
        _trainingDummyPrefab = trainingDummyPrefab;
        _blueSlimePrefab = blueSlimePrefab;
        _greenSlimePrefab = greenSlimePrefab;
        _redSlimePrefab = redSlimePrefab;
        _skeletonRangedPrefab = skeletonRangedPrefab;
        _specterPrefab = specterPrefab;
        _meleeBasePrefab = meleeBasePrefab;
        _sandboxPlayerController = sandboxPlayerController;
        _sceneMusicPresenter = sceneMusicPresenter;
        _riftShowcase = riftShowcase;
        _breakableFloors = breakableFloors;
        _deployableConnections = deployableConnections;
    }

    public override void Spawned()
    {
        Array.Clear(_observedChoreographyGen, 0, _observedChoreographyGen.Length);
        Array.Clear(_observedDummyGen, 0, _observedDummyGen.Length);
        _observedMusicMuted = MusicMuted;
        _observedRiftCycle = RiftCycleSequence;

        if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))
        {
            SpawnInitialGunRange();
        }
    }

    public override void Render()
    {
        if (Object == null || !Object.IsValid || Runner == null)
        {
            return;
        }

        SyncChoreographers();
        SyncDummyReadouts();
        SyncMusicMute();
        SyncRiftCycle();
    }

    public void ExecuteAction(
        GunRangeInteractableAction action,
        EntityId interactorId,
        GunRangeButtonInteractable sourceButton)
    {
        if (!HasStateAuthority)
        {
            return;
        }

        switch (action)
        {
            case GunRangeInteractableAction.ResetScene:
                ResetGunRangeAuthoritative();
                break;

            case GunRangeInteractableAction.UnlockAllAbilities:
                UnlockAllAbilitiesAndStatsAuthoritative();
                break;

            case GunRangeInteractableAction.RefillPlayerAndCooldowns:
                RefillPlayerAuthoritative(interactorId);
                break;

            case GunRangeInteractableAction.DamageOrDownPlayer:
                DamageOrDownPlayerAuthoritative(interactorId);
                break;

            case GunRangeInteractableAction.ToggleMusicMute:
                MusicMuted = !MusicMuted;
                if (sourceButton != null)
                {
                    sourceButton.UpdateWorldLabel(GunRangeButtonRules.GetDefaultWorldLabel(action, MusicMuted));
                }
                break;

            case GunRangeInteractableAction.SpawnLiveCombatWave:
                SpawnLiveCombatWaveAuthoritative();
                break;

            case GunRangeInteractableAction.ClearLiveCombatWave:
                ClearLiveCombatWaveAuthoritative();
                break;

            case GunRangeInteractableAction.CycleRiftPressurePhase:
                RiftCycleSequence++;
                break;
        }
    }

    private void SpawnInitialGunRange()
    {
        SpawnAllCatalogPickups();
        SpawnBreakables();
        SpawnContainers();
        SpawnDummies();
        SpawnChoreographyEnemies();
    }

    private void ResetGunRangeAuthoritative()
    {
        _spawnResetCount++;
        _justDespawnedIds.Clear();
        DespawnTrackedList(_dynamicObjects, _justDespawnedIds);
        DespawnTrackedList(_liveCombatObjects, _justDespawnedIds);
        DespawnResidualBreakableDrops(_justDespawnedIds);

        if (_breakableFloors != null)
        {
            for (int i = 0; i < _breakableFloors.Length; i++)
            {
                _breakableFloors[i]?.SandboxResetAuthoritative();
            }
        }

        if (_deployableConnections != null)
        {
            for (int i = 0; i < _deployableConnections.Length; i++)
            {
                _deployableConnections[i]?.SandboxResetAuthoritative();
            }
        }

        _riftShowcase?.ResetShowcase();
        SpawnInitialGunRange();
    }

    private void UnlockAllAbilitiesAndStatsAuthoritative()
    {
        ApplicationStashContext stashCtx = FindAnyObjectByType<ApplicationStashContext>();
        if (stashCtx != null && stashCtx.Store != null && _abilityCatalog != null)
        {
            AbilityDebugUnlocker.UnlockAll(stashCtx.Store, _abilityCatalog);
        }

        if (_sandboxPlayerController == null)
        {
            return;
        }

        _sandboxPlayerController.RequestSetIgnoreSessionRules(true);

        if (!_attributesBoosted)
        {
            _attributesBoosted = true;
            foreach (CharacterAttribute attr in Enum.GetValues(typeof(CharacterAttribute)))
            {
                _sandboxPlayerController.RequestAttributeAdjustment(attr, AttributeUnlockBoost);
            }
        }

        // Equip first two executable catalog abilities when both slots are empty so Q/E work immediately.
        if (_sandboxPlayerController.TryGetPlayer(out PlayerCharacter player) &&
            player.TryGetComponent(out PlayerAbilityRuntimeNetworkController runtime) &&
            _abilityCatalog != null &&
            !runtime.IsSlotAvailable(UniversalAbilitySlot.Slot1) &&
            !runtime.IsSlotAvailable(UniversalAbilitySlot.Slot2))
        {
            int slot1 = -1;
            int slot2 = -1;
            IReadOnlyList<AbilityDefinition> defs = _abilityCatalog.Definitions;
            for (int i = 0; i < defs.Count; i++)
            {
                if (defs[i] == null || !runtime.SandboxHasBehaviour(defs[i].AbilityId))
                {
                    continue;
                }

                if (slot1 < 0) slot1 = i;
                else if (slot2 < 0) { slot2 = i; break; }
            }

            if (slot1 >= 0)
            {
                _sandboxPlayerController.RequestAbilitySlots(slot1, slot2);
            }
        }
    }

    private void RefillPlayerAuthoritative(EntityId interactorId)
    {
        PlayerCharacter player = ResolvePlayer(interactorId);
        if (player != null && player.IsDowned)
        {
            player.TryRestoreFromDowned(player.MaxHealth);
        }

        if (_sandboxPlayerController != null)
        {
            _sandboxPlayerController.RequestRefillHealth();
            _sandboxPlayerController.RequestRefillMana();
            _sandboxPlayerController.RequestResetCooldowns();
        }
    }

    private void DamageOrDownPlayerAuthoritative(EntityId interactorId)
    {
        PlayerCharacter player = ResolvePlayer(interactorId);
        if (player == null || Runner == null)
        {
            return;
        }

        _sandboxPlayerController?.RequestSetGodMode(false);
        float hitDamage = Mathf.Max(15f, Mathf.Ceil(player.MaxHealth * 0.4f));
        player.ApplyDamage(new DamageRequest(
            default,
            player.Id,
            hitDamage,
            DamageType.TrueDamage,
            Vector2.down,
            player.transform.position,
            Runner.Tick));
    }

    private void SpawnLiveCombatWaveAuthoritative()
    {
        PruneInvalid(_liveCombatObjects);
        if (_liveCombatObjects.Count >= MaxLiveCombatEnemies)
        {
            return;
        }

        NetworkPrefabRef[] wavePrefabs = { _greenSlimePrefab, _skeletonRangedPrefab, _specterPrefab };
        for (int i = 0; i < wavePrefabs.Length && _liveCombatObjects.Count < MaxLiveCombatEnemies; i++)
        {
            NetworkPrefabRef prefab = wavePrefabs[i];
            if (!prefab.IsValid) continue;

            Vector2 pos = LiveArenaSpawnPoints[i % LiveArenaSpawnPoints.Length];
            NetworkObject spawned = SpawnEnemyObject(prefab, pos, ElevationBand.Base, assignRandomLoot: true);
            if (spawned != null)
            {
                _liveCombatObjects.Add(spawned);
            }
        }
    }

    private void ClearLiveCombatWaveAuthoritative()
    {
        DespawnTrackedList(_liveCombatObjects, null);
    }

    private void SpawnAllCatalogPickups()
    {
        if (!_lootPickupPrefab.IsValid || _lootCatalog == null)
        {
            Debug.LogError($"{nameof(GunRangeSceneController)}: Missing LootPickup prefab or LootDefinitionCatalog.", this);
            return;
        }

        IReadOnlyList<GunRangePickupSpec> specs = GunRangeInventoryLayout.BuildLayout(_lootCatalog);
        for (int i = 0; i < specs.Count; i++)
        {
            GunRangePickupSpec spec = specs[i];
            var entry = new LootEntry(spec.LootId, spec.Amount);
            NetworkObject obj = Runner.Spawn(
                _lootPickupPrefab,
                new Vector3(spec.Position.x, spec.Position.y, 0f),
                Quaternion.identity,
                inputAuthority: null,
                onBeforeSpawned: (callbackRunner, spawnedObj) =>
                {
                    if (spawnedObj.TryGetBehaviour(out NetworkLootPickup pickup))
                    {
                        pickup.TrySetSpawnContentOverride(callbackRunner, spawnedObj, in entry);
                    }

                    if (spawnedObj.TryGetBehaviour(out WorldObjectElevation elev))
                    {
                        elev.SetElevationAuthoritative(0, spec.Band);
                    }
                });

            if (obj != null)
            {
                _dynamicObjects.Add(obj);
            }
        }
    }

    private void SpawnBreakables()
    {
        int slotIndex = 0;
        if (_breakableObjectPrefab.IsValid)
        {
            for (int i = 0; i < BreakableObjectPositions.Length; i++)
            {
                SpawnBreakable(_breakableObjectPrefab, BreakableObjectPositions[i], slotIndex++);
            }
        }

        if (_jarBreakablePrefab.IsValid)
        {
            for (int i = 0; i < JarBreakablePositions.Length; i++)
            {
                SpawnBreakable(_jarBreakablePrefab, JarBreakablePositions[i], slotIndex++);
            }
        }
    }

    private void SpawnContainers()
    {
        var sampleContent = new[]
        {
            new LootEntry(new LootId("coins"), 25),
            new LootEntry(new LootId("CON_HEALTH_POTION"), 1),
            new LootEntry(new LootId("GEM_FIRE_GEM"), 1)
        };

        SpawnContainer(_lootContainerPrefab, LootContainerPos, sampleContent);
        SpawnContainer(_lockedChestPrefab, LockedChestPos, sampleContent);
        SpawnContainer(_coffinContainerPrefab, CoffinContainerPos, sampleContent);
    }

    private void SpawnContainer(NetworkPrefabRef prefab, Vector2 pos, LootEntry[] content)
    {
        if (!prefab.IsValid) return;

        NetworkObject obj = Runner.Spawn(
            prefab,
            new Vector3(pos.x, pos.y, 0f),
            Quaternion.identity,
            inputAuthority: null,
            onBeforeSpawned: (_, spawnedObj) =>
            {
                if (spawnedObj.TryGetBehaviour(out NetworkLootContainer container))
                {
                    container.TrySetInitialContentOverride(Runner, spawnedObj, content);
                }

                if (spawnedObj.TryGetBehaviour(out WorldObjectElevation elev))
                {
                    elev.SetElevationAuthoritative(0, ElevationBand.Base);
                }
            });

        if (obj != null)
        {
            _dynamicObjects.Add(obj);
        }
    }

    private void SpawnDummies()
    {
        if (!_trainingDummyPrefab.IsValid) return;

        for (int i = 0; i < DummyPlacements.Length && i < MaxDummySlots; i++)
        {
            Vector2 pos = DummyPlacements[i].Pos;
            NetworkObject obj = Runner.Spawn(
                _trainingDummyPrefab,
                new Vector3(pos.x, pos.y, 0f),
                Quaternion.identity);

            if (obj != null)
            {
                _dynamicObjects.Add(obj);
                DummyIds.Set(i, obj.Id);
                DummyGenerations.Set(i, DummyGenerations[i] + 1);
            }
        }
    }

    private void SpawnChoreographyEnemies()
    {
        for (int i = 0; i < ChoreographyPlacements.Length && i < MaxChoreographySlots; i++)
        {
            (EnemyChoreographyKind kind, Vector2 pos, ElevationBand band) = ChoreographyPlacements[i];
            NetworkPrefabRef prefab = ResolveEnemyPrefab(kind);
            if (!prefab.IsValid) continue;

            NetworkObject obj = SpawnEnemyObject(prefab, pos, band, assignRandomLoot: false);
            if (obj != null)
            {
                _dynamicObjects.Add(obj);
                ChoreographyIds.Set(i, obj.Id);
                ChoreographyKinds.Set(i, (byte)kind);
                ChoreographyAnchors.Set(i, pos);
                ChoreographyGenerations.Set(i, ChoreographyGenerations[i] + 1);
            }
        }
    }

    private NetworkObject SpawnEnemyObject(NetworkPrefabRef prefab, Vector2 pos, ElevationBand band, bool assignRandomLoot)
    {
        return Runner.Spawn(
            prefab,
            new Vector3(pos.x, pos.y, 0f),
            Quaternion.identity,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, spawnedObj) =>
            {
                if (!assignRandomLoot && spawnedObj.TryGetBehaviour(out NetworkLootContainer container))
                {
                    container.TrySetInitialContentOverride(callbackRunner, spawnedObj, Array.Empty<LootEntry>());
                }

                if (spawnedObj.TryGetBehaviour(out EnemyMovementAIController movement))
                {
                    movement.InitializePatrolRoute(null);
                }

                if (spawnedObj.TryGetBehaviour(out EntityElevationNetworkController elev))
                {
                    elev.SetElevationAuthoritative(0, band);
                }
            });
    }

    private void SpawnBreakable(NetworkPrefabRef prefab, Vector2 pos, int slotIndex)
    {
        ulong seed = unchecked((ulong)(_spawnResetCount + 1) * 1009UL + (ulong)(slotIndex + 1) * 97UL);
        NetworkObject obj = Runner.Spawn(
            prefab,
            new Vector3(pos.x, pos.y, 0f),
            Quaternion.identity,
            inputAuthority: null,
            onBeforeSpawned: (callbackRunner, spawnedObj) =>
            {
                if (spawnedObj.TryGetBehaviour(out WorldObjectElevation elev))
                {
                    elev.SetElevationAuthoritative(0, ElevationBand.Base);
                }

                if (spawnedObj.TryGetBehaviour(out BreakableObject breakable))
                {
                    if (breakable.LootTable != null && breakable.LootCatalog != null && breakable.DropCapacity > 0)
                    {
                        breakable.TrySetRandomGenerationOverride(callbackRunner, spawnedObj, seed, 0);
                    }
                    else
                    {
                        breakable.TrySetInitialDropsOverride(callbackRunner, spawnedObj, Array.Empty<LootEntry>());
                    }
                }
            });

        if (obj != null)
        {
            _dynamicObjects.Add(obj);
        }
    }

    private NetworkPrefabRef ResolveEnemyPrefab(EnemyChoreographyKind kind) => kind switch
    {
        EnemyChoreographyKind.BlueSlime => _blueSlimePrefab,
        EnemyChoreographyKind.GreenSlime => _greenSlimePrefab,
        EnemyChoreographyKind.RedSlime => _redSlimePrefab,
        EnemyChoreographyKind.SkeletonRanged => _skeletonRangedPrefab,
        EnemyChoreographyKind.Specter => _specterPrefab,
        EnemyChoreographyKind.BaseMelee => _meleeBasePrefab,
        _ => default
    };

    private PlayerCharacter ResolvePlayer(EntityId interactorId)
    {
        EntityRegistry registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        if (registry != null && interactorId.Value != 0 &&
            registry.TryGetTransform(interactorId, out Transform tf) && tf != null &&
            tf.TryGetComponent(out PlayerCharacter targetPlayer))
        {
            return targetPlayer;
        }

        if (_sandboxPlayerController != null && _sandboxPlayerController.TryGetPlayer(out PlayerCharacter fallback))
        {
            return fallback;
        }

        return null;
    }

    private void SyncChoreographers()
    {
        for (int i = 0; i < MaxChoreographySlots; i++)
        {
            int gen = ChoreographyGenerations[i];
            if (gen == 0 || gen == _observedChoreographyGen[i])
            {
                continue;
            }

            if (!Runner.TryFindObject(ChoreographyIds[i], out NetworkObject obj) || obj == null)
            {
                continue;
            }

            _observedChoreographyGen[i] = gen;
            GunRangeEnemyChoreographer choreographer = obj.GetComponent<GunRangeEnemyChoreographer>();
            if (choreographer == null)
            {
                choreographer = obj.gameObject.AddComponent<GunRangeEnemyChoreographer>();
            }

            choreographer.Initialize(
                (EnemyChoreographyKind)ChoreographyKinds[i],
                ChoreographyAnchors[i],
                _labelFont,
                HasStateAuthority);
        }
    }

    private void SyncDummyReadouts()
    {
        for (int i = 0; i < MaxDummySlots; i++)
        {
            int gen = DummyGenerations[i];
            if (gen == 0 || gen == _observedDummyGen[i])
            {
                continue;
            }

            if (!Runner.TryFindObject(DummyIds[i], out NetworkObject obj) || obj == null)
            {
                continue;
            }

            _observedDummyGen[i] = gen;
            GunRangeDummyReadout readout = obj.GetComponent<GunRangeDummyReadout>();
            if (readout == null)
            {
                readout = obj.gameObject.AddComponent<GunRangeDummyReadout>();
            }

            string title = i < DummyPlacements.Length ? DummyPlacements[i].Title : "DUMMY";
            readout.Initialize(title, _labelFont);
        }
    }

    private void SyncMusicMute()
    {
        bool muted = MusicMuted;
        if (muted == _observedMusicMuted)
        {
            return;
        }

        _observedMusicMuted = muted;
        AudioManager audio = AudioManager.Instance;
        if (audio == null)
        {
            return;
        }

        if (muted)
        {
            audio.StopMusic();
        }
        else if (_sceneMusicPresenter != null)
        {
            _sceneMusicPresenter.PlaySceneMusic();
        }
    }

    private void SyncRiftCycle()
    {
        int seq = RiftCycleSequence;
        if (seq == _observedRiftCycle)
        {
            return;
        }

        _observedRiftCycle = seq;
        _riftShowcase?.CyclePhase();
    }

    private void DespawnTrackedList(List<NetworkObject> objects, HashSet<NetworkId> despawnedIds)
    {
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            NetworkObject obj = objects[i];
            if (obj != null && obj.IsValid)
            {
                despawnedIds?.Add(obj.Id);
                Runner.Despawn(obj);
            }
        }

        objects.Clear();
    }

    private void DespawnResidualBreakableDrops(HashSet<NetworkId> alreadyDespawned)
    {
        foreach (NetworkLootPickup pickup in FindObjectsByType<NetworkLootPickup>(FindObjectsSortMode.None))
        {
            if (pickup != null && pickup.Object != null && pickup.Object.IsValid &&
                !alreadyDespawned.Contains(pickup.Object.Id))
            {
                Runner.Despawn(pickup.Object);
            }
        }
    }

    private static void PruneInvalid(List<NetworkObject> objects)
    {
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            if (objects[i] == null || !objects[i].IsValid)
            {
                objects.RemoveAt(i);
            }
        }
    }
}
#endif
