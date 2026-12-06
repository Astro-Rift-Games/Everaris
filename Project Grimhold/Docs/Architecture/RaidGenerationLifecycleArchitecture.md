# Raid Generation Lifecycle Architecture

## Context

Each Host/Client Raid owns one Fusion `NetworkRunner`. The Raid lifecycle closes that
generation without touching Town, profile, stash or loadout state. `RaidId` from
the launch manifest is the generation identity; direct development sessions create
one equivalent local identifier.

## Decision

`NetworkMatchController` remains the sole authoritative lifecycle owner. It closes
admission, rejects new gameplay spawns, waits for pending extraction persistence,
asks `NetworkSpawnManager` to perform idempotent runner-scoped cleanup, and then
publishes a retained Results state. It never orders a Town transition. A different
runner is created for the next raid only after an explicit return request is consumed.

The lifecycle is:

```text
WaitingForPlayers (Gameplay prepared; no initial PvPvE generation)
  -> Starting / one-time bootstrap
  -> InProgress
InProgress
  -> Closing / AwaitingPersistence
  -> Cleaning
  -> Finished / ResultsRetained

Starting / bootstrap failure
  -> Closing / AwaitingPersistence
  -> Cleaning
  -> Finished / ResultsRetained
```

`Start Raid` is authoritative and closes the session before invoking
`NetworkSpawnManager`'s one-time bootstrap API. A failed bootstrap uses
`RaidClosureReason.BootstrapFailure`; it does not pass through `InProgress` and
cleanup remains idempotent.

No participant, including the Host, can cancel the Raid (Cancel Raid was removed by FIX-49).
A Host abandonment, Defeat or extraction is an individual participant result. When the Host then
returns while another participant is still `Raiding`, the Host role is handed to that participant
through Host Migration and the Raid continues in the same generation
(`HostMigrationRecoveryArchitecture.md#voluntary-host-exit-handoff`); when none remains, the Raid
closes normally with `NaturalCompletion`.

## Ownership and boundaries

- `NetworkMatchController`: replicated phase, closure reason, generation identity,
  persistence barrier and cleanup diagnostics; State Authority only.
- `NetworkSpawnManager`: runner-scoped participant and connectivity queries, spawn
  blocking and one-shot cleanup of gameplay world objects while retaining participants,
  Results avatars, player routing and Controlled Return state.
- `EncounterRegistry` (on the match controller prefab): replicated room Encounter state; Results
  cleanup resets it so nothing carries to the next generation
  (`EncounterLifecycleArchitecture.md#35-raid-closure-and-scene-reset`).
- `NetworkRaidParticipant`: authoritative participant result and generation ID;
  no stash or loadout mutation during abort/cleanup.
- `SessionConnectionCoordinator`: never translates `Finished` directly into Town.
  Clients retain their individual Controlled Return path. The Host records an explicit
  request and consumes it only after `OnPlayerLeft`/runner connectivity confirms that no
  remote peer remains.
- `PlayerExtractionLootSaver`: the only source of extraction commit confirmation. A pending commit
  prevents cleanup and is never silently discarded.

Runner scope is the isolation boundary: cleanup cannot affect another raid because
the next generation uses a new runner. The retained Results cleanup is idempotent and
does not clear participant routing before `OnPlayerLeft`; shutdown performs the final
runner-scoped cleanup. Fusion Host Migration remains valid only while the phase is
`InProgress`; a closing generation is not resumed.

## Dungeon socket Altar spawn (TASK-349)

The Dungeon socket Altar ([Player Interaction, TASK-349](PlayerInteractionArchitecture.md#task-349-dungeon-socket-altar)) is part of the
one-time bootstrap. Doc 25 section 7: "Probabilidad de aparición: 15% por Dungeon, máximo uno, ubicación válida aleatoria; activo desde
el inicio."

- *When.* `NetworkSpawnManager.SpawnConfiguredSocketAltar` runs once, on State Authority, after the loop over the spawn groups in
  `TryExecuteInitialRaidBootstrap` and before the room Encounters. The per-group loop does not spawn it
  (`InitialSpawnGroupPolicy.SpawnKind.SocketAltar` is its own integration), because the roll is one per Raid over the points of every Altar
  group, not one per group. A failed Altar bootstrap (no server seed could be created, or a compensating despawn failed) fails the
  bootstrap like any other group; a roll that passes nothing, a missing group or a missing prefab is not a failure.
- *Roll.* One roll per Raid, from the loot session seed with its own domain constant (`ALTAR_SK`), independent of the chest, jar and coffin
  rolls that start from seeds of the same family: `SocketAltarSpawnRules.TryChoosePoint` passes with `ChancePercent` = 15 through
  `SeededChanceRoll.Passes`. At most one Altar spawns. The seed is `SocketAltarSpawnRules.RaidSeed(lootSessionSeed, sceneLoadGeneration)`, that
  is `LootContainerSeedRules.Derive(lootSessionSeed, sceneLoadGeneration, (int)SpawnGroupType.SocketAltar, 0)`, so the roll is made only on State
  Authority from a server field; the Altar reaches the peers as an ordinary spawned `NetworkObject`. The decision for a Raid is
  `SocketAltarSpawnRules.TryDecideForRaid(lootSessionSeed, sceneLoadGeneration, pointCount, out pointIndex)` over `RaidSeed`; the spawn step reaches
  it through `SocketAltarSpawnRules.TryRoll`, so what is pinned on that function is what a Raid gets. `NetworkSpawnManager` has two internal test
  seams with no production callers, `Test_SetLootSessionSeed` and `Test_RunSocketAltarBootstrapStep`; they are not compiled out of builds.
- *Point.* The points of every group of type `SpawnGroupType.SocketAltar` are pooled in scene order and one is chosen with a separately
  mixed value of the same seed (a second domain, `ATPT`), never from the bits that decided the chance. `SocketAltar` is appended at the end
  of `SpawnGroupType` (value 8) because scenes serialize the integer and no existing group may be renumbered.
- *Active from the start.* The Altar spawns unspent and unreserved; nothing activates it later.
- *No points, no Altar.* A scene without Altar points (Gameplay is one) rolls nothing, spawns nothing and logs nothing, and the roll stays
  available. Points with no Altar prefab reference on the manager log one warning for the Raid and spawn nothing. When there are points the roll
  is spent whatever its result: `SocketAltarSpawnState` records it ("rolled and got nothing" cannot be derived from a per-point record), and it
  is cleared with the loot and breakable spawn states on a new scene generation and on shutdown.
- *Spawn.* `SpawnSocketAltar` follows the loot container spawn: the Fusion prefab-table check, the `onBeforeSpawned` capture, the validation of the
  spawned object and the compensating despawn of a failed one; only a failed compensating despawn is fatal.
- *Host Migration.* A resumed runner never rolls: the bootstrap refuses it, and the Altar comes back by state copy
  ([Host Migration recovery](HostMigrationRecoveryArchitecture.md#dungeon-socket-altar-task-349)).
- *Catacombs points are provisional and owned by Level Design.* The Catacombs scene holds a group object `MapMarkers/SocketAltarPoints
  (provisional)` with seven child points (`SocketAltar_1` to `SocketAltar_7`) and one `SocketAltar` spawn group of amount 1, placed by code
  on reachable floor away from the Sanctuaries, player spawns and doors, as a stand-in for the "valid location" of Doc 25. Level Design
  replaces them with authored locations without any code change; only the child points of the group need to move, be added or be removed.
- *Validation status.* The automated coverage of the decision, the bootstrap wiring and the Host plus Client replication was observed RED then GREEN on
  2026-12-05; what remains manual is a real multi-process Host Migration, a real disconnect, the in-game appearance rate and a real backend extraction
  round trip.

## Failure and validation

Cleanup attempts every object and records failures. A partial cleanup publishes a
diagnostic failure and keeps the session closed. Persistence failures remain in the
pending barrier until `PlayerExtractionLootSaver` retries or confirms the transaction.
The persistence timer is diagnostic only: expiration never releases this barrier, and a missing
timer is armed while waiting. Only pending extracted participants with Input Authority can still
ACK and hold the barrier. Retained disconnected participants without Input Authority do not
hold closure; their retained participant/avatar objects remain protected from world cleanup.

Validation must distinguish compilation, EditMode, PlayMode and manual Host/Client
evidence. Two consecutive raids must not retain objects, seeds, registry entries or
temporary progress from the first runner.
