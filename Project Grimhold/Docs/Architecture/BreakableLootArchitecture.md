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

`BreakableObject.prefab` (the crate) owns the one `BreakableDestructionPresenter` (a `NetworkBehaviour`) and the two remains renderers it drives, `Remains` and `RemainsShards`. `JarBreakable.prefab` is a variant of it that overrides the sprites, frames, durations, scale and colliders; it never adds a second presenter or a second set of remains. A breakable prefab outside this family keeps its current presentation.

- **Crate:** `Crate-Intact` while undamaged, `Crate-Damaged` while alive and damaged (the "cracked" state below), and on destruction `Remains` shows `Crate-Broken-Base` (the low stump, on the `Floor` sorting layer, see Sorting) and `RemainsShards` shows `Crate-Broken-Debris` (the pieces on the floor). The crate has no break animation art, so its `_baseFrames` and `_shardFrames` hold one frame each with one 0.15 s duration: the presenter shows that frame at the destruction edge and keeps it as the remains. Its sprites are 24x24 px art on a 64x64 canvas at 16 PPU with a shared centre pivot, so the root scale is 1 and the crate measures 1.5 x 1.5 world units; the jar overrides the root scale to 2. The five crate sprites carry `_NormalMap` secondary textures generated with the project's Sprite Normal Map Generator defaults (relief 2, detail 1, smoothing 1, Flat edge).
- **Jar:** the rules below are described for the jar sheets and apply to the crate with its single frame.
- **Cracked:** while the jar is alive and damaged (`0 < Health < MaximumHealth` and not destroyed), the intact renderer shows sheet frame 1 (the crack lines) instead of `Pot-Close`. This is a state, not a one-shot: it is recomputed from replicated `Health` each frame, with no timer.
- **Explosion:** the presenter observes `BreakableObject.IsDestroyed` in `LateUpdate` on every peer. A false-to-true edge seen after `Spawned()` plays the explosion once (sheet frames 2 to 7, 0.47 s) and then holds the last frame as the remains (the shards layer is then handed over to individual debris pieces, see Debris pieces). It plays the same way from the intact or the cracked look, so a one-hit kill and a two-hit kill both explode. The explosion art is split into two layers drawn by two renderers that advance in lockstep from the same state and durations: `Remains` shows the base/stump cells (`Pot-Break-Base-Sheet`), and `RemainsShards` shows the flying and landed shards and dust (`Pot-Break-Shards-Sheet`). The split frame (frame 2, the jar still nearly whole) lives entirely in the base layer.
- **Late join and restore:** `Spawned()` seeds the presenter from replicated state. A jar that is already destroyed shows frame 7 directly, and a damaged but alive jar shows the cracked frame directly. Neither plays a sequence.
- **Sorting:** the remains of every breakable lie on the `Floor` sorting layer so characters walk over them. `Remains` (the stump) is at order 31, just above its `RemainsShards`: colliders are disabled on destruction, so characters walk over the low stump and must draw above it. The jar is only a variant of the crate and inherits that sorting without overrides, so jar and crate remains resolve to the same layer and order; the consequence is that the foot of a wall can cover remains lying next to it. `RemainsShards` is on the `Floor` sorting layer (order 30, above every Floor-layer renderer in the dungeon content), so shards lie on the floor, under walls and characters instead of over them. The Catacombs global light targets `Floor`, so the remains on that layer stay lit like the floor. Both remains renderers are listed in `_destroyedRenderers` and in the visibility presenter.
- **Ownership:** the presenter only assigns sprites. `BreakableObject` still owns `IsDestroyed`, collider and registry removal, renderer enabling and Loot generation, so Loot and pickups never wait for the animation. `BreakableObject` only exposes the read-only `MaximumHealth` for this.
- Playback uses unscaled time and is local to each peer; it is never replicated and cannot affect gameplay state.

### Debris pieces

The static debris image (the last frame of `RemainsShards`) becomes loose pieces that characters can push. This is local, visual-only presentation: it is never replicated and cannot affect gameplay state.

- **Components:** `BreakableDebrisPresenter` (a plain `MonoBehaviour`, not a `NetworkBehaviour`) sits on the base prefab root beside `BreakableDestructionPresenter` and is referenced by it through the optional `_debris` field. `BreakableDebrisSimulation` is the pure C# simulation (no `UnityEngine.Object`, no allocation per step); `BreakableDebrisTuning` and `BreakableDebrisPusher` are its value inputs. A prefab without a debris presenter keeps the static image.
- **Art:** each piece is its own sprite, cut from a texture whose pixels equal the static image: `Crate-Broken-Debris-Pieces.png` (12 pieces, same pixels as `Crate-Broken-Debris.png`) and `Pot-Break-Shards-Pieces.png` (6 pieces, same pixels as the last cell of `Pot-Break-Shards-Sheet.png`). One sprite rect per 8-connected component, tight, pivot at the rect centre, named `<texture>_0..N` ordered by top row then left column. The crate pieces link the same `Crate-Broken-Debris_NormalMap` texture as the static debris, so lighting does not change at the hand-off; the jar shards have no normal map, so neither do the pieces. The crate prefab carries the crate pieces in `_pieceSprites`; the jar variant overrides only that array.
- **Hand-off:** when the destruction playback finishes naturally after a live false-to-true `IsDestroyed` edge observed on this peer (`BreakableDestructionPresentationState.PlayedToEnd`; `Complete()` from despawn or disable never sets it), `BreakableDestructionPresenter` asks the debris presenter to begin and, in the same call, clears the shards renderer's sprite and stops assigning it. Each piece is placed from its centre texel measured from the static sprite's pivot, so the pieces composite to exactly the static pixels and nothing jumps, including under a rotated root: the pieces take the shards renderer's world rotation and their spin is relative to it. There is never a frame with both images or with neither. `BreakableObject` still owns `IsDestroyed`, colliders, registration, Loot and renderer enabling (the shards renderer stays enabled and just has no sprite); gameplay never reads the debris.
- **Rendering:** the piece renderers are children created once in `Awake` (no gameplay-time searches), disabled until the hand-off, and copy the sorting layer and order, material and rendering settings of the shards renderer, so they are lit and sorted like it (`Floor`, order 30, below every character). Their alpha is the piece's own fade multiplied by `EntityVisibilityPresenter.AppliedAlpha` and they stop rendering when that is zero, so pieces never show where the static shards would be hidden.
- **Pushers:** characters are read with a non-allocating `Physics2D.OverlapBox` over the live pieces plus a margin, on the Character and Enemies layers (7 and 10), solid bodies only (trigger hitboxes are ignored). A pusher's velocity is the movement of its collider's transform between frames, so the local avatar, proxies and enemies all work without touching Fusion input or movement classes; a character seen for the first time (or visible again after being hidden) has no velocity yet, and one slower than `MinPusherSpeed` does not push. Only bodies with a `Rigidbody2D` are tracked, so static solid decoration never takes a slot, and the buffers hold 32 bodies, more than the worst realistic crowd, because the overlap query returns bodies in no useful order and a moving character must not be crowded out by idle ones. A character this client cannot see (its own `EntityVisibilityPresenter.AppliedAlpha` is 0, resolved once per tracked body; a body without that component pushes as before) does not push, so debris never reveals a hidden player or enemy. There are no `Rigidbody2D`, colliders, layers or `ProjectSettings` changes for the debris.
- **Simulation:** while a moving pusher overlaps a piece, the piece's velocity approaches the pusher's speed times `PushSpeedFactor` along the walking direction plus an outward share (`OutwardFraction`) that scatters pieces, with a little spin; it is clamped to `MaxSpeed`, loses `Deceleration` per second until it stops, and spin decays likewise. A piece that has travelled more than `TravelBeforeFade` world units fades over `FadeDuration` and is removed for good; untouched pieces stay indefinitely. Defaults: factor 1.25, response 30/s, outward 0.35, minimum pusher speed 0.3, deceleration 10, max speed 6, spin 120 deg/s per unit of speed (max 540, decaying 720 deg/s per second), travel 0.75, fade 0.4 s. All distances and speeds are world units, so the jar's root scale of 2 needs no override.
- **Time and lifecycle:** driven from `LateUpdate` with `Time.deltaTime` (the simulation step is clamped to 0.05 s; pusher speed uses the real frame time), never from `FixedUpdateNetwork`. The loop returns immediately when no piece lives, and the presenter clears itself when the last one fades. `Spawned()` (reseed), `Despawned()` and `OnDisable` of the destruction presenter drop the pieces and restore the static image (`OnDisable`, `Spawned`) so one of the two is always shown. Disabling only the debris component clears the pieces and the destruction presenter restores the static image on its next `LateUpdate`.
- **Limitations:** a breakable that spawns already destroyed (late join, Host Migration restore, reseed) shows the static debris and never gets pieces; pieces do not collide with walls or each other; positions and which pieces faded differ between peers because each peer simulates what it sees; a disable/enable cycle restores the static debris image.

## Scene authoring

Add a `SpawnGroupType.Breakables` entry to the scene's
`NetworkSpawnSceneConfiguration`, assign unique points and set `Amount` no higher
than the point count. Assign `BreakableObject.prefab` to the scene-owned
`NetworkSpawnManager`. The current `Gameplay` scene intentionally has no
Breakables group or points.

The prefab uses a Character-layer trigger for combat targeting and a separate
WorldCollision-layer solid collider for movement blocking. Both are disabled
after destruction. The crate's hit collider matches its 1.5 x 1.5 artwork and its
`WorldBlocker` footprint is 1.25 x 0.75 on the lower half of the artwork; the jar
variant keeps its own collider sizes. Pickup drop offsets are local, so the crate
(scale 1) and the jar (scale 2) store different local values for the same world
drop positions.

## Validation

- EditMode validates group dispatch, seed-domain separation, prefab composition, table/catalog compatibility and point idempotence. It also validates the crate and jar presentation wiring (one presenter and one `Remains`/`RemainsShards` pair, world size, colliders, drop positions, fog coverage) and the crate sprites (import settings, layer composition, generated normal maps). For the debris pieces it validates the simulation (`BreakableDebrisSimulationTests`: push direction, standing and non-overlapping pushers, friction to a stop, clamp, fade and removal, determinism, frame-rate independence, no allocation), the piece art (same pixels as the static image, one tight sprite per connected component, normal map link) and the prefab wiring (one presenter, jar overrides only the piece sprites, no physics bodies).
- PlayMode validates the jar cracking after non-fatal damage, the explosion after a one-hit and a two-hit kill (first frame first, ordered frames, last frame held, Loot present while it plays), and the already-destroyed and damaged-alive spawns that show their state without playing. It validates the crate the same way with its single frame: fresh shows `Crate-Intact`, a non-fatal hit shows `Crate-Damaged`, and a fatal hit shows the stump and the debris, removes the colliders and drops its Loot. It also validates that partial damage leaves generation pending, fatal success creates one deterministic batch, fatal failure still destroys with zero pickups, repeated hits cannot resolve again, and colliders/renderers are removed. For the debris it plays a live break on the crate and the jar and checks the hand-off (static shards first, then pieces on the static pixels, never both or neither, sorting, material and bounds), a seeded-destroyed or reseeded breakable keeping the static image without pieces, despawn and disable cleanup, the fog alpha, the hand-off compositing to the static image texel for texel under identity and rotated roots (crate and jar), a character standing in the pieces not pushing them, a hidden character not pushing them while the same one visible does, many idle bodies not crowding out a walker, one walking through pushing them along its direction until they fade away for good (crate and jar scale), and an allocation-free frame loop.
- Manual Host/Client validation must confirm replicated descriptor and terminal state, simultaneous fatal hits, identical pickups, collection, late joining and Host Migration before and after both `Resolved` and `Failed`.

## Pickup first-acquisition provenance

Every `NetworkLootPickup` replicates both total quantity and first-acquisition eligible quantity. Existing manually configured pickups and pickups spawned from natural or breakable content initialize eligibility equal to their quantity. A pickup provisionally spawned by `PlayerLootDropNetworkController` receives explicit eligibility zero and cannot be published otherwise. No separate pickup type is introduced.

The pickup reserves its one-shot state before validating reception. A rejection releases the reservation without consuming eligibility. After `CommitReceive`, it computes `ExtractionValuePerUnit * EligibleAmount` with `long`, contributes directly to the receiving player's individual progress, clears eligibility, publishes the existing feedback and despawns. This ordering prevents rejected pickups, inventory drops and reacquisition from duplicating progress. Breakable destruction remains authoritative and non-rollback; only a failed provisional pickup spawn is compensated by despawning the invalid publication.
