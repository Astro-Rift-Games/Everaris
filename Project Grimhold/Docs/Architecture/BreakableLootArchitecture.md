# Breakable Loot Architecture

## Context and decision

Breakable world obstacles are authoritative network entities spawned from scene
points. They receive the same `DamageRequest` used by character combat and release
ordinary `NetworkLootPickup` objects directly into the world. A destroyed
breakable is never inspectable and never becomes a loot container.

Random content reuses `LootContainerContentTable`,
`LootContainerContentTableValidation`, `LootContainerContentRoller` and
`LootDefinitionCatalog`. This keeps one catalog identity and one weighted-roll
implementation for containers and world drops.

## Responsibilities and data flow

```text
NetworkSpawnSceneConfiguration (Breakables points and amount)
  -> NetworkSpawnManager (State Authority)
  -> validate table/catalog/prefabs and additional-stack capacity
  -> derive group-scoped seed and frozen-cohort Luck probability
  -> Runner.Spawn(BreakableObject, OnBeforeSpawned)
  -> BreakableObject replicates the Pending generation descriptor

DamageRequest
  -> DamageResolver
  -> BreakableObject.ApplyDamage
  -> partial damage leaves generation Pending
  -> fatal damage consumes Pending as Resolved or Failed
  -> confirm fatal damage and IsDestroyed independently of generation outcome
  -> disable/unregister damage and blocking colliders
  -> on Resolved only, Runner.Spawn(NetworkLootPickup, OnBeforeSpawned) per stack
  -> pickup replicates catalog index and quantity
  -> existing interaction and inventory transfer flow
```

## Sources of truth and ownership

- `BreakableObject.Health` and `IsDestroyed` are networked simulation state.
- Seed, effective additional-Loot probability and `LootSourceGenerationState` are networked descriptor state. `Pending` may transition only once to terminal `Resolved` or `Failed`.
- State Authority alone applies damage, confirms destruction and spawns pickups.
- The content table, catalog, pickup prefab and local offsets are immutable prefab configuration.
- The materialized `LootEntry[]` exists only on State Authority after a successful fatal resolution. Proxies receive the descriptor and terminal state through snapshots but never roll.
- Each spawned pickup owns the replicated catalog index, quantity and consumed state. Static display data is resolved locally from the shared catalog.
- `NetworkLootPickup` is spawned at an authoritative world position and therefore its root requires `Fusion.NetworkTransform`, registration in `NetworkedBehaviours`, and `HasMainNetworkTRSP`. This is transform replication, not an AOI workaround.
- `IsDestroyed` is committed before pickup spawning and is the one-shot guard against simultaneous or repeated damage. Descriptor state survives Host Migration, so neither `Resolved` nor `Failed` can roll again.

## Boundaries and failure policy

`BreakableObject` implements only `IDamageable`; it does not implement
`IInteractable`, `ILootExtractor`, `ILootQuantityReader`, or contain
`NetworkLootContainer`. Presentation observes replicated destruction and never
changes gameplay state.

Invalid prefab, catalog, table, capacity without one additional-stack slot or
pre-spawn descriptor initialization skips the affected breakable spawn. An invalid
returned network object is immediately despawned. At fatal damage, any generation
failure first commits terminal `Failed` and produces zero pickups; it never rejects
or rolls back the fatal damage, destruction, collider removal or registry removal.
Runtime pickup initialization failure is logged and the invalid pickup is despawned;
destruction and generation state are not rolled back or retried.

## Destruction presentation

`JarBreakable.prefab` adds `BreakableDestructionPresenter` (a `NetworkBehaviour`) to the jar variant only; the crate prefab and any other breakable keep their current presentation.

- **Cracked:** while the jar is alive and damaged (`0 < Health < MaximumHealth` and not destroyed), the intact renderer shows sheet frame 1 (the crack lines) instead of `Pot-Close`. This is a state, not a one-shot: it is recomputed from replicated `Health` each frame, with no timer.
- **Explosion:** the presenter observes `BreakableObject.IsDestroyed` in `LateUpdate` on every peer. A false-to-true edge seen after `Spawned()` plays the explosion once (sheet frames 2 to 7, 0.47 s) and then holds the last frame as the remains. It plays the same way from the intact or the cracked look, so a one-hit kill and a two-hit kill both explode. The explosion art is split into two layers drawn by two renderers that advance in lockstep from the same state and durations: `Remains` shows the base/stump cells (`Pot-Break-Base-Sheet`), and `RemainsShards` shows the flying and landed shards and dust (`Pot-Break-Shards-Sheet`). The split frame (frame 2, the jar still nearly whole) lives entirely in the base layer.
- **Late join and restore:** `Spawned()` seeds the presenter from replicated state. A jar that is already destroyed shows frame 7 directly, and a damaged but alive jar shows the cracked frame directly. Neither plays a sequence.
- **Sorting:** `Remains` (the stump) stays on `Characters` with the intact renderer's order, so it draws in front of the foot of a wall exactly like the intact jar did. `RemainsShards` is on the `Floor` sorting layer (order 30, above every Floor-layer renderer in the dungeon content), so shards lie on the floor, under walls and characters instead of over them. The Catacombs global light targets `Floor`, so the shards stay lit like the floor. Both remains renderers are listed in `_destroyedRenderers` and in the visibility presenter.
- **Ownership:** the presenter only assigns sprites. `BreakableObject` still owns `IsDestroyed`, collider and registry removal, renderer enabling and Loot generation, so Loot and pickups never wait for the animation. `BreakableObject` only exposes the read-only `MaximumHealth` for this.
- Playback uses unscaled time and is local to each peer; it is never replicated and cannot affect gameplay state.

## Scene authoring

Add a `SpawnGroupType.Breakables` entry to the scene's
`NetworkSpawnSceneConfiguration`, assign unique points and set `Amount` no higher
than the point count. Assign `BreakableObject.prefab` to the scene-owned
`NetworkSpawnManager`. The current `Gameplay` scene intentionally has no
Breakables group or points.

The prefab uses a Character-layer trigger for combat targeting and a separate
WorldCollision-layer solid collider for movement blocking. Both are disabled
after destruction.

## Validation

- EditMode validates group dispatch, seed-domain separation, prefab composition, table/catalog compatibility and point idempotence.
- PlayMode validates the jar cracking after non-fatal damage, the explosion after a one-hit and a two-hit kill (first frame first, ordered frames, last frame held, Loot present while it plays), and the already-destroyed and damaged-alive spawns that show their state without playing. It also validates that partial damage leaves generation pending, fatal success creates one deterministic batch, fatal failure still destroys with zero pickups, repeated hits cannot resolve again, and colliders/renderers are removed.
- Manual Host/Client validation must confirm replicated descriptor and terminal state, simultaneous fatal hits, identical pickups, collection, late joining and Host Migration before and after both `Resolved` and `Failed`.

## Pickup first-acquisition provenance

Every `NetworkLootPickup` replicates both total quantity and first-acquisition eligible quantity. Existing manually configured pickups and pickups spawned from natural or breakable content initialize eligibility equal to their quantity. A pickup provisionally spawned by `PlayerLootDropNetworkController` receives explicit eligibility zero and cannot be published otherwise. No separate pickup type is introduced.

The pickup reserves its one-shot state before validating reception. A rejection releases the reservation without consuming eligibility. After `CommitReceive`, it computes `ExtractionValuePerUnit * EligibleAmount` with `long`, contributes directly to the receiving player's individual progress, clears eligibility, publishes the existing feedback and despawns. This ordering prevents rejected pickups, inventory drops and reacquisition from duplicating progress. Breakable destruction remains authoritative and non-rollback; only a failed provisional pickup spawn is compensated by despawning the invalid publication.
