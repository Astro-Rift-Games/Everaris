# ODD Task Tracker: FIX-45 — Reubicar fixtures EditMode fuera de Editor y sanear tests

- **Work item:** HacknPlan #718 (FIX-45), Sprint 23. Includes the leftover of FIX-140 (#950). FIX-91 (#785) depends on its multi-peer decision.
- **Objective:** every test is discovered in the right mode and the suite is green, telling real regressions apart from stale tests.
- **Branch:** `New-Testing`, base `64e37378`.
- **Pre-existing dirty files, not part of this task:** `Assets/UniversalRenderPipelineGlobalSettings.asset`, `Assets/Data/Minimap/CatacombsMinimapLayout.asset`.
- **Rule:** a test changes only when a commit, task, architecture document or live GD section authorizes the new value. Otherwise the product is fixed or the failure is linked to a task.

## Acceptance criteria (quoted from #718)

- **S1** — "Los 22 fixtures aparecen en la pestaña EditMode y pasan."
- **S2** — "Las suites EditMode y PlayMode completas quedan en verde o cada fallo restante tiene una tarea asociada."
- **S3** — "Decisión registrada sobre el soporte multi-peer."

Out of scope (#718): rewriting passing tests; adding dependencies without approval.

## Baseline (2026-12-28, Unity CLI, open Editor)

| Suite | Total | Passed | Failed |
| --- | --- | --- | --- |
| EditMode | 14486 | 14424 | 62 |
| PlayMode | 1652 | 1517 | 106 (+29 inconclusive) |

The first PlayMode run was discarded: 481 failures were Wwise "Voice Starvation" after a long Editor session. The table shows the clean run made right after a domain reload, before any PlayMode fix.

**S1:** the relocation was already delivered by `0048b1892` (2026-11-10): 28 files moved. 27 exist today, are discovered in EditMode and passed entirely in the baseline. `QuickSlotReleaseGateTests` was removed by `6d4f3b867`, which eliminated the gate it covered. No test file remains under `Assets/Tests/EditMode` outside `Editor`.

## Triage: EditMode

### Product defects

| Failure | Cause and evidence | Fix |
| --- | --- | --- |
| `WeaponCatalogTests.TrainingWeapons_...` | `1a1e5cac0` (a corpse UI commit) changed `TrainingWand` `_range` 5 -> 20. GD 09 §15 keeps the Magic Wand range; §6 gives 5 | Restore 5 |
| `RaidLootValueCatalogTests.ProductiveCatalog_...` | `936de15fd` (TASK-356) added `UTIL_PORTABLE_LADDER` and `UTIL_ROPE` without a Raid value, so the catalog fails its own validation | Add both with the placeholder 100 every non-gem uses. GD 14 gives no value; the user approved 100 for now (2026-12-28) |
| `PlayerAnimatorViewTests.GenericAttack_...` | `7ee3f2ced` (audio events) left the six `GenericAttack_*` clips with `m_StopTime` 0.1 -> 0 | Restore 0.1, keep the audio event |

### Stale tests

| Failure | Authority for the new value |
| --- | --- |
| `ReservationAdmissionMarkerTests` | Schema is 21; the marker exists from 14 |
| `ProfileInventoryRulesTests` x3, `MerchantTradePreviewTests` (buy-back) | US-102 D2 / GD 07 §6: compatible stacks merge and keep per-unit lots |
| `GemInstanceBackendTests.SchemaAboveSix_...` | Supported inventory schema is `MaxInventorySchemaVersion` (8, US-102) |
| `InventoryProtocolSlotTests` | Protocol 9 (US-102 T5) |
| `StashTransferCoordinatorTests.Sort_*` x6 | `4473acbe6` renamed `bone` to `RES_WITHERED_BONE`; without a catalog that sorts after `rapier`, so the seeded order was already sorted |
| `StashCapacityTests.MissionClaim_*` x2 | `ab9eb782c`: item rewards go to the Loadout first, then the Stash |
| `TownEquipmentMutationEndpointTests` (`RESERVATION_PENDING`) | `884331ab5`: reconciles when there is no local reservation |
| `AttackBehaviorPreservationConfigurationTests` x3 | GD "Slime de Catacumbas" §9 (red damage 12.5, cooldown 2); GD "Esqueleto Lanzahuesos" (damage 7.5) |
| `EnemyCrowdAndRangedTests` | GD "Esqueleto Lanzahuesos": minimum distance 2 |
| `FirstOpenExperienceConfigurationTests` | `2d828e0bc`: living enemies no longer carry a container; it is `EnemyCorpseLootContainer` |
| `RaidLootOriginWordCountTests` x2 | Player +4: `GuardBreakSequence`, `IsChannelingManaFountain`, `ManaFountainDisplayTimer`, `ManaFountainDisplayDuration`. Enemy +6: `RecoveryTimer`, `IsDormant`, `IsActivating`, `ActivationTimer`, `SlowTimer`, `SlowSpeedMultiplier` |
| `KillExperiencePrefabTests` x5 | Read `[Networked]` state on objects that were never spawned |
| `MerchantShopUIBoundaryTests` | `a08d1f801` added the rotation countdown to the header |
| `CharcoalUiMigrationTests` | `da3f92e4a` moved `InteractionPrompt` to a shared prefab; the manifest still lists the old file id |

### Order and environment

| Failure | Cause |
| --- | --- |
| `CatacombsSceneCompositionTests` x10, `CatacombsMinimapSceneTests` x3, `CatacombsEncounterRoomPreservationTests` x1 | The guard rejects the runner's own untitled scene, which any earlier test dirties |
| `LocomotionGripRuntimeTests` x2 | Caused by this session: CLI probes logged errors in the Editor during the run |

### Resolved after the first triage

| Failure | Cause and fix |
| --- | --- |
| `AttackPreviewValidatorTests` x3 | Product: `AttackReleaseBurstLifetime` reparented an enabled `Light2D` across scenes. The burst is now instantiated under its root. New regression test in `AttackPreviewRigTests` |
| `DirectionalAnimationGeneratorTests` | Product: slopes of `Zweihander_Attack_NW.anim` restored |
| `ThrustPresentationTests` (Rapier SE) | Product, value approved by the user (2026-12-28): `ThrustVfx_FollowsBlade...` measured the glint behind the grip. The pose changed from `(-0.24, 0.13)` to `(-0.18, -0.07)`, chosen here to satisfy that geometry check; no document fixes it. The authored-pose expectation follows the asset |
| `SlotIconBoxSizingTests` | Product: `RaidInventorySlot` icon anchored y 0 -> 5 (also moves the Quick Slot icons 5 px; approved by the user, 2026-12-28) |
| `NetworkProjectileImpactTests` x2 | Product: `NetworkProjectile` uses `shooter.IsPveEnemy` |
| `ExtractionSanctuaryPrefabTests` | Both: `043f89da4` changed the box to a capsule on purpose (stale expectation), but left `_visibilityCollider` empty and the trigger off (product, restored) |
| `SessionCompositionConfigurationTests` | Stale: `RaidInventoryUIArchitecture.md` states that `ContainerLootPanel.prefab` authors 38 base slots (39 in its Raid host) |
| `ChestOpeningPresenterTests` | Over-specified: it required the presenter to be the last baked behaviour. It now checks the order that matters, after the interactable it observes |

`AudioConfigKeyValidationTests` stays red on purpose: Bone Golem and Skeleton Warrior have no sound content.

### Final full run (2026-12-28)

14486 total, 14485 passed, 1 failed (`AudioConfigKeyValidationTests`; baseline: 62 failed). The run changed no file.

## Triage: PlayMode

### Fixed

| Failure | Cause and fix |
| --- | --- |
| "No default Switch value" on group `WeaponMain` (40) | Product: `PlayerAudio` posted weapon events with no weapon switch, so a pooled emitter could also borrow the previous weapon. It now posts only with a switch |
| Precondition failures and inconclusive audio fixtures | `HubSessionLauncherTests` loads the Town and leaked its `DontDestroyOnLoad` `AudioManager`; its TearDown now removes it |
| `ImmobilizeEffect` x7, `NetworkTrap` x1 | Stale since `39c674478`: PvE creatures cannot damage each other. The source is now `RecordingAttacker`, which is not a creature |
| `AreaUnlimitedTargets` x2 | Stale: live slimes deal contact damage (US-105). The targets are inert |
| `PlayerEquipment` snapshot x4 | Stale since `1a1e5cac0`: expedition units carry their `EquippedSlot` |
| `LootContainerPreSpawn.EnemyDrops_WeaponUnits` | Stale since `7a640a011`: creature tables roll no weapons. The test injects the general enemy table |
| `KillExperienceSource.AssistYieldsHalf...` | Stale since `91cb0f467`: half of 15 is rounded away from zero, 8 |
| `TownAbilitiesPresenter.Register_...` | Stale since `5013e60e9`: the developer overlay is a shared object, not a host component |
| `LobbyStashPresenter.GemModal_Escape*` x2 | Queued keyboard input needs a focused Game view; the test now sets the input policy and restores it |
| `EncounterReactivation`, Arcane open-space flight, Specter Stun | Timing: they assumed an exact number of ticks per wait |

### First full run after the fixes (2026-12-28)

1652 total, 1593 passed, 59 failed, 0 inconclusive (baseline: 1517 / 106 / 29).

- 45 failures belong to the three causes below: 32 native audio, 12 missing Wwise events, 1 off-hand switch.
- 14 were not expected. The machine was at 100 % CPU and the run took 26 min instead of 19.
  - 3 tests were fixed afterwards: they assumed that few ticks pass between two waits (`Trap_AlliesUnknown...`, `SeismicStrike_InvalidTargetsMixed...`, `CombatContributionTrackerCopyState...`). Two more with the same flaw were fixed in the same classes (`SeismicStrike_MoreThan64ValidEnemies...`, `Trap_CasterAvatarGoneAfterTheTrigger...`).
  - 11 passed unchanged when their classes ran alone: `SocketAltar` x3, `SocketAltarPresentation` x2, `ItemEnhancementGlowRender` x2, `DungeonDoor`, `TownPartyDirectoryMembership`, `ExtractionProgress`, `CombatActionExclusivity`. All 11 also passed in the previous full run. The second full run settled it: 9 did not fail again (load); `ExtractionProgress` and the `ItemEnhancementGlowRender` ring did (leaked scene and shader clock, below).
- After those test-only fixes the affected tests were rerun (`PlayerImmobilization` 25/25, `AreaUnlimitedTargets` 4/4, `CombatContributionTrackerCopyState...` alone).

### Second full run (2026-12-28)

1652 total, 1604 passed, 48 failed, 0 inconclusive, 19 min. 45 are the audio causes below. The other 3 were fixed afterwards:

| Failure | Cause and fix |
| --- | --- |
| `ExtractionProgress.GameplayScene_...` | `ElevationIntegration` loads the URP template scene in `Single` mode and left it, with its global light, for every later fixture. It was hidden while the leaked `AudioManager` made that test inconclusive. Its TearDown now restores an empty scene |
| `PlayerEquipment.EffectiveAttributeRevision_...` | Passive Stamina regeneration ran during the waits; disabled as in the sibling tests |

Also fixed: `ItemEnhancementGlowRender` measured a single frame of an animated effect, so a spark could land on the measured pixel (`AnIceItem...`, `TheElementOutline...`). It now samples for up to two seconds.

Verification of these last fixes: the affected tests in suite order, 14/14 in three consecutive passes. 

### Final full run (2026-12-28)

1652 total, 1606 passed, 46 failed, 0 inconclusive, 19 min: the 45 audio failures below and `ItemEnhancementGlowRender.TheApplyRing_IsTinted...`.

That last one was a **product defect**, fixed afterwards. The socketing ring started on `Time.timeSinceLevelLoad`, but URP feeds `_Time` from `Time.time` (`ScriptableRenderer.cs`). After any non-additive scene load the ring had already ended for the shader and drew nothing. Measured on an overlay canvas, as in the HUD: 0 blue pixels with the scene clock, 508 with `Time.time`. `ItemEnhancementBadgeView` now uses `Time.time`; the new test `TheApplyCeremony_StartsOnTheShaderClock_AfterASceneChange` failed before the fix and passes after it.

After this fix only the affected classes were rerun (84/84), not the full suite; the expected result is 1608 passed, 45 failed of 1653.

### Remaining, not fixed here

**User decision (2026-12-28):** these audio failures are deferred, because many audio implementations are still missing. The tests stay red and unmodified, and no HacknPlan item was created. S2 asks for an associated task per failure, so that part of the criterion is knowingly left open.

| Failure | Cause | Needs |
| --- | --- | --- |
| Native audio tests (32): `WeaponAudioPresenter` x10, `SpecterAudioPresenter` x5, `AnimationAudioListener` x4, `ObservedImpactAudio` x4, `PlayerAudioPresenter` x4, `EnemyAudioPresenterHealth` x3, `LootPickupFeedback` x1, crossbow `WeaponAudio` x1 | `ca9305737` (Integrate Wwise) set `m_DisableAudio: 1`, so no `AudioSource` ever plays. Every sound still routed through `AudioManager.PlaySfx` is silent in the game too | Task: migrate the remaining native sounds to Wwise and retire their tests, or enable native audio again |
| `Us103SkeletonWarrior` x7, `Us104BoneGolem` x5 | Their Wwise events are not in the SoundBank | SFX-09 and SFX-10, named by US-103/US-104 but not found in HacknPlan |
| EditMode `AudioConfigKeyValidationTests` | Bone Golem and Skeleton Warrior audio configs lack `TakeDamage`, `Step` and attack content | SFX-09 and SFX-10 |
| `EquippedMelee_ConfirmationKeepsMainAndOffHandIdentity`, or the test right after it | `Attack_Hit_Off` resolves through the `WeaponMain` group in the Wwise project, while the code sets `WeaponOff`; Wwise reports the error late | Task for the audio owner |

## Multi-peer support (S3)

Facts: `com.unity.multiplayer.playmode` 3.0.0 is installed (`d39a56ace`, 2026-11-10). Real Host + Client fixtures exist with `PeerMode.Multiple` on a cloned configuration; they are `Explicit` because they need Photon connectivity. The global configuration stays in `Single`.

**User decision (2026-12-28):** the global configuration stays in `PeerMode.Single`. Real Host + Client coverage stays in the `Explicit` fixtures, which use a cloned `PeerMode.Multiple` configuration and are run by hand with Photon connectivity. FIX-91 (#785) builds on this.

## Progress

- [x] T1 (S1) — Verify the relocation and the discovery of the fixtures.
- [x] T2 (S2) — EditMode triage and fixes.
- [x] T3 (S2) — PlayMode triage and fixes.
- [x] T4 (S3) — Record the multi-peer decision.
- [x] T5 (S2) — Full EditMode and PlayMode runs; diff review. The last test-only fixes were verified by group, not by another full run.
- [ ] T6 (S2) — Associate a task with each remaining failure cause. **Deferred by the user** until the audio work is implemented.

## Not to include in the commit

Editor churn, not part of this task: `LiberationSans SDF - Fallback.asset`, `DungeonGrayboxMinimapLayout.asset` (only a regenerated file id), `ShaderGraphSettings.asset` and `Shield_Defend_*.anim` (line endings), plus the two pre-existing dirty files. `ArtSource/DownedStates/` appeared during the session and belongs to other work. The untracked `Assets/Tests/EditMode/Player/` holds only an empty folder.
