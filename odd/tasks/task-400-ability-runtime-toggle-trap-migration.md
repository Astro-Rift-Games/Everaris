# ODD Execution Tracker — TASK-400 (#1077): Runtime de habilidades: Toggle, Trampa y Host Migration

- **HacknPlan:** TASK-400 (#1077), no parent story.
- **Task size:** substantial.
- **Out of scope:** new active abilities beyond the 9 of the MVP; ability art, animation, VFX and audio.

## Acceptance criteria (quoted from HacknPlan)

- [x] Una habilidad configurada como Toggle/continua cobra coste inicial, drena recurso por segundo, respeta cooldown de alternancia, se
      corta automáticamente al agotarse el recurso y mantiene el estado ante CC declarados como no interruptivos.
- [x] Intentar colocar una Trampa sobre vacío, abertura o suelo no navegable se rechaza limpiamente sin consumir cooldown ni recurso.
- [x] Un proyectil de habilidad ya lanzado sobrevive a una Host Migration con emisor ausente manteniendo su trayectoria, colisión y
      atribución segura sin errores.

## Sources

- Doc 11 §8.1 (continuous abilities), §9 (interruptions), §14.3 (Trap). Doc 21 §6.3, §6.4, §7.2, §8.2 (periodic Mana). Doc 25 §8
  (Concentración).
- `AbilitySystemArchitecture.md`, `HostMigrationRecoveryArchitecture.md`, `ElevationArchitecture.md`.

## Design

### S1 — Ability projectile with an absent shooter

- **Defects found:** `HostMigrationSnapshotRestorer` throws when the owner of a projectile is not in the snapshot, which aborts the whole
  restore. A restored bounded projectile (Arcane since FIX-81) has no damage resolver, so it hits without damage.
- The resolver supplied by the shooter is used while it exists; otherwise the `DamageResolver` of the projectile prefab, if any.
- Owner missing: a committed player participant plus a local resolver detaches the owner (`NetworkTrap.GoneEntityIdValue`); anything else
  logs a warning and expires. The restore never fails because of one projectile.
- The contribution of a gone shooter goes to the committed participant, with the same rule the trap damage already used. That rule is
  shared, not copied.

### S2 — Continuous (Toggle) abilities

- Optional data on `AbilityDefinition`: continuous flag, cost per second, tolerated Stun / Knockback. `_cooldownSeconds` is the toggle
  cooldown; it starts on activation and again on manual deactivation.
- The drain is charged in whole one-second payments, the first one second after activation, with a networked timer in the execution
  snapshot. An unpayable payment ends the ability without charging. Concentración reduces each Mana payment (Doc 25 §8 does not
  distinguish the activation cost from the periodic one).
- Pressing the slot of an active toggle ends it; nothing is charged.
- Downed, Fall, end of participation and invalid configuration always end it. Disconnection ends only Mana ones (Doc 21 §8.2);
  `RaidParticipantConnectivity.IsDisconnected` is set only by a real departure, not by a restore in progress.

### S3 — Walkable floor for Trap

- `WalkableFloorSurface` declares a floor tilemap with its floor index and band range. A position is walkable when a declared tile covers
  it and it is not inside an open breakable floor or a drop edge of that band. Colliders are still checked as before.
- No declared floor means the placement is rejected and a configuration error is logged once; there is no permissive fallback.
- `PathfindingGrid` is not used: it exists only on the Host and treats a void without a collider as walkable.
- Access tilemaps count as floor: 70 of the 187 access cells of CatacombsMap have no floor tile under them.

## Evidence

### S1

- RED: `Task400_*` 4 of 4 failed (restorer `InvalidOperationException: Cannot resolve old EntityId` twice, missing contribution, missing
  warning).
- GREEN: 4 of 4. The first GREEN run had one failure caused by the fixture: the despawned shooter's body stayed in the scene until the end
  of the frame and stopped the shot; a new runner never has that body, so the fixture disables it.

### S2

- RED: EditMode 5 of 20 `AbilityDefinitionTests` and 2 of 17 `AbilityFeedbackPolicyTests`; PlayMode 8 of 11
  `ContinuousAbilityPlayModeTests` (no drain, no deactivation, crowd control and disconnection ignored).
- GREEN: `AbilityDefinitionTests` 20 of 20, `AbilityFeedbackPolicyTests` 17 of 17, `ContinuousAbilityPlayModeTests` 11 of 11.

### S3

- RED: `WalkableFloorSurfaceTests` 8 of 8; the 6 new tests of `TrapAbilityPlayModeTests` (the 10 previous ones passed).
- GREEN: `WalkableFloorSurfaceTests` 8 of 8, `TrapAbilityPlayModeTests` 16 of 16, `PlayerAbilityRuntimeCompositionTests` 22 of 22.
- Scene and prefab diffs contain only the added component. No arch cell of CatacombsMap lacks a declared floor or access tile.
- Reachability check: the only walkable cells without a floor tile were the doorways of 7 `CatacombsDoor` instances. RED
  `CatacombsMap_EveryDoorwayIsWalkable`, then the door prefab declares its 2x3 doorway.
- The minimap layouts hash the scene bytes, so they were regenerated; their cells are equal to HEAD. Both files were already modified
  before this task.

### Full suites (one run each)

- EditMode: 14731 of 14741. One failure was from this task: the word budget of `NetworkPlayer.prefab` (2134 -> 2136, the new timer of each
  slot), updated and passing. The other nine are in code and assets this task does not touch: `EnemySpawnIntegrationTests` (1),
  `AudioConfigKeyValidationTests` (1), `RaidParticipant_WordCount` (576 -> 580), `ProjectileVisualAssignmentTests` (5) and
  `ConsumableUseAnimatorTests` (1). The last six pass when their classes run alone.
- PlayMode: 1661 of 1708. One failure was a regression of this task: `WeaponProjectile_RoundTripsTag...`, because a magic weapon
  projectile ignored the resolver supplied by its shooter. Fixed (see S1). The other 46: 44 are Wwise or audio presenter failures
  (sound not played, "Event ID not found"), plus `LootPickupFeedbackTests` (1), and `TownPartyDirectoryMembershipPlayModeTests` (1).
- These other failures were not compared with a clean checkout. The full PlayMode suite was not repeated after the last fix; the affected
  classes were: `ArcaneProjectileAbilityPlayModeTests` 18 of 18, `ProtectiveOrbs*` 35 of 35, `PlayerImmobilizationPlayModeTests` 25 of
  25, `PlayerCombatNetworkControllerPlayModeTests` 33 of 35 (both failures are Wwise; one passes alone).

## Limits and follow-ups

- An active toggle keeps the existing `HasActiveExecution` restrictions (attacks, consumables, loot, weapon change).
- Not verified here: a real Host Migration between processes with a shot in flight and a shooter that left. The tests run the restorer
  fixups and the component state copy in one runner.
- Weapon shots whose shooter left now credit the committed participant too, because the rule is shared.
- Found, not changed: a projectile without its own resolver (arrows) resolves damage through its spawner, so after a restore it has no resolver even with its
  shooter present.
