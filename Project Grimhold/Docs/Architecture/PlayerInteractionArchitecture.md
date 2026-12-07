# Player Interaction Architecture

This document defines the architecture and data flow of the interaction system in **Project Grimhold**.

The system allows characters to perform contextual actions on world objects, such as collecting loot, activating mechanisms, and opening doors. Interaction is network-authoritative and safe under Fusion resimulation.

## 1. Structure and data flow

The flow keeps these responsibilities separate:

1. **Local input capture (Input Authority):** `PlayerInputReader` detects `PlayerInputButton.Interact` and writes it into `PlayerNetworkInput`.
2. **Input transport:** `FusionInputProvider` sends the input through Fusion.
3. **Network simulation (State Authority):** `PlayerInteractionNetworkController.FixedUpdateNetwork` validates and processes the interaction intent.
4. **Pure selection policy:** `InteractionResolver` selects a candidate from spatial and priority data.
5. **Interactable behavior:** each `IInteractable` owns the business rules for its interaction.
6. **Presentation:** confirmed results and local predictive candidates are published during `Render` for local presenters.

`PlayerMovementNetworkController` resolves the shared replicated `FacingDirection` before
interaction simulation. Locomotion supplies its default direction, while a same-tick
`Interact` intent may override it with a valid cursor direction resolved from the player's
post-movement position. This facing context does not select a target, alter
`InteractionResolver`, or add interaction network state.

```text
PlayerInputReader (local input)
       |
       v
FusionInputProvider (input transport)
       |
       v
PlayerInteractionNetworkController.FixedUpdateNetwork (State Authority)
       |-- candidate query (IInteractionTargetQuery / Physics2D)
       |-- selection policy (InteractionResolver)
       |     |-- distance and exclusion checks
       |     `-- authoritative IInteractable.Interact invocation
       v
[Networked] InteractionSequence increment
       |
       v
PlayerInteractionNetworkController.Render
       `-- local InteractionResolved notification
```

## 2. Core components

### 2.1 `PlayerInteractionNetworkController`

The controller coordinates interaction during network simulation ticks:

- It processes gameplay exclusively under State Authority in `FixedUpdateNetwork`.
- It detects button edges with Fusion's `WasPressed` API so holding the button does not repeat interactions.
- It validates the character's interaction eligibility.
- It obtains spatial candidates through `IInteractionTargetQuery`.
- It delegates candidate selection and interaction execution to `InteractionResolver`.
- It records target, result, tick, and `InteractionSequence` in replicated state.

### 2.2 `IInteractionTargetQuery`

This contract defines how candidates are found in the 2D world. `Physics2DInteractionTargetQuery` uses `Physics2D.OverlapCircleNonAlloc`, applies the configured layer mask and maximum distance, resolves entities through `EntityRegistry`, and avoids recurring allocations in the simulation loop.

### 2.3 `InteractionResolver`

`InteractionResolver` contains the shared deterministic selection policy:

1. Exclude the interacting character.
2. Reject invalid or out-of-range distance values.
3. Resolve the target's `IInteractable` capability.
4. Check `CanInteract`.
5. Invoke `Interact` on the first valid candidate and stop immediately, guaranteeing a single interaction attempt.

`TrySelect` uses the same policy without executing `Interact`, allowing local predictive presentation to agree with authoritative selection.

### 2.4 Contracts

- `IInteractable` exposes `CanInteract(in InteractionRequest)` and `Interact(in InteractionRequest)`.
- `InteractionRequest` is immutable and contains `InteractorId`, `TargetId`, and `SimulationTick`.
- `InteractionResult` is immutable and contains success, consumption state, and `InteractionFailureReason`.

## 3. Local presentation and confirmed results

`LocalInteractionCandidateSource` runs `InteractionResolver.TrySelect` during `Render` only for the player with Input Authority. It exposes a read-only local candidate for the predictive prompt. This prompt does not guarantee acceptance and does not synchronize text or visual resources.

For a changed candidate, the source resolves the exact runner-local `NetworkObject` and reads optional `InteractionPromptMetadata` once. The cached local text remains until the target or resolved instance changes, except for the social, Downed-revive, door, Altar and ground loot pickup branches, which refresh their dynamic prompt during `Render`; missing metadata falls back to `Interactuar`. `InteractionHudPresenter` renders the text as `[F] action` through `InteractionPromptText.Format`; the `F` label is a constant guarded by an EditMode test against the real `Gameplay/Interact` keyboard binding, and the prompt sits above the HUD action bar. A ground `NetworkLootPickup` candidate shows the resolved item name instead of the default action, with ` xN` appended above one unit (`[F] Poción de vida`, `[F] Fragmento de maná x3`); `LootPickupPromptText` formats it from the pickup's local definition and replicated amount, and falls back to `Interactuar` while the definition is unresolved. Loot containers, enemy and player corpses keep their metadata text. Candidate loss, disable, despawn or a runner/session change clears the cache. Metadata never enters `EntityRegistry`, gameplay contracts or network state.

In Town, `SocialPlayerInteractable` shares the avatar `EntityId` and registers only its
dedicated layer-8 trigger. Its replicated `SocialPlayerIdentity.DisplayName` supplies the
small dynamic prompt `Invitar a Grupo a <Nombre>`; the existing nearest-valid-candidate
policy is unchanged. `TownPartyInvitationPresenter` binds the single preauthored Town
`InteractionHudPresenter` and projects invitation state replicated by `TownPartyDirectory` into
its serialized modal. Invitations mutate only the authoritative Solo/Duo Party roster and never
create or join a Raid preparation. Only an incoming modal suppresses gameplay input.

`TownPartyHudPresenter` is a separate local projection on `SocialPlayer.prefab`. Its preauthored
view is enabled only for `HasInputAuthority`, resolves member names through replicated
`SocialPlayerIdentity` values with `ProfileId` fallback, and exposes `Abandonar Party` only for a
Duo. The HUD forwards that explicit intent to `TownPartyDirectory`; it does not own roster state.

Every interaction press processed by State Authority increments `InteractionSequence`, including disabled control, unavailable interactor (dead or `Extracted`), and missing-target failures. The result retains target, tick, success, consumption, and its typed failure reason.

An intent consumed after the player is already `Extracted` follows this same confirmed path with `InteractorUnavailable`: it records the authoritative tick, advances exactly one sequence, sends the directed result to Input Authority and publishes it during `Render`. It does not run the target query, selection policy or `IInteractable.Interact`.

State Authority sends each result through a reliable RPC directed to Input Authority. The RPC handler only queues the payload; `PlayerInteractionNetworkController.Render` publishes `InteractionResolved`. The presenter deduplicates by sequence, ignores initial replicated state, and resets when bound to a player object from a new session.

`LocalPlayerHudBinder` enables the prefab HUD only when `HasInputAuthority`. Proxies, animations, and views do not execute interactions or modify authoritative state.

The three functional Town NPCs (Stash, Raid preparation, and Merchant) retain their existing single `IInteractable` endpoints. On a confirmed interaction, local presentation temporarily faces the NPC toward the player and starts its data-only dialogue. Their existing Town presenters defer panel opening until `DialoguePresenter` reports normal completion after hiding the dialogue and releasing its input suppression; each presenter re-resolves and validates the target before opening its existing panel. Cancellation, invalid targets, distance loss, and session teardown do not open a panel, and temporary facing is restored when the flow ends. This handoff adds no authoritative interaction path or cosmetic network state.

## 4. Loot-container interaction adapter

`NetworkLootContainerInteractable` is a same-root adapter over `NetworkLootContainer`. Both must share exactly one `NetworkObject` and therefore one `EntityId`. The container owns loot-source and collider registration; the adapter independently registers only `IInteractable`, accepting either spawn order. Expected-instance unregistration means either despawn order preserves the other capability and an obsolete owner cannot remove a later instance.

The adapter accepts initialized and available containers even when empty. `Interact` runs only under State Authority, returns a successful non-consumed result, and never changes contents, availability, `LootChangeSequence` or object lifecycle. Invalid prefab composition is diagnosed once and disabled.

The defeated `NetworkPlayer` is one composition of this generic endpoint, not a separate interaction type. While the player is alive its co-located container is initialized but unavailable, so the adapter rejects it. After `PlayerCorpseGenerationController` completes the authoritative inventory handoff, the same adapter and `EntityId` become eligible. Emptying the container does not disable interaction, close presentation, or despawn the player.

The confirmed event is only an opening signal. `RaidInventoryPresenter` requires the exact adapter/container composition and registry mapping before entering loot mode; merely finding a container on another successful interactable is insufficient. It deduplicates sequences per bound player object and advances its baseline even for failures, while a failed result leaves the current mode unchanged.

When in loot mode, a subsequent press of the interaction input raises `PlayerInputReader.InteractPressedLocally`. `RaidInventoryPresenter` catches this local event to close the UI immediately without executing gameplay, sending RPCs, calling `Interact()`, or modifying container state. The closing press is consumed locally and suppressed from network transport.

## 5. Loot pickup integration

### TASK-235: contextual lockpicking

`NetworkLootContainer` optionally starts locked (`_startsLocked`, default false). Its replicated
`IsLocked` is initialized only on fresh spawn, blocks loot transfers and random-content resolution,
and can only transition to unlocked through forward State Authority simulation. Snapshot restoration
does not reset the lock. Existing chest, enemy and corpse configurations remain unlocked by default.

`PlayerInteractionNetworkController` owns the contextual `CON_LOCKPICK` channel and its replicated
target, start position and deadline. Its serialized duration defaults to 3 seconds. Starting does
not open the container, generate contents, award first-open progress or spend inventory. Missing
inventory produces `LockpickRequired`, displayed as "Requiere Ganzúa". Pending execution uses
`LockpickingStarted`, not a successful loot-panel opening signal.

Movement intent or displacement, positive committed damage, invalid actor/target state, range loss
or missing inventory cancels without spending. Completion runs in `IAfterTick`, after movement and
committed damage on the deadline tick. It revalidates inventory/provenance, unlocks once and spends
exactly one unit through the existing PlayerFirst extraction without yielding. Only then does the
normal interaction adapter resolve first opening and publish the confirmed opening result. A second
participant observing an already unlocked chest cancels their channel without a second spend.
After Host Migration, a copied in-flight channel is cancelled without spending on its first forward
tick: its target EntityId has not been remapped. The restored container lock itself is preserved.

`LockedChest.prefab` uses the static `LockedChest` sprite as its sole presentation frame and starts
locked. Gameplay's scene spawn configuration assigns this variant a 10% chance per existing chest
point; the total count and points remain unchanged. Selection is deterministic from the container
seed, independent of content generation, so retries keep the same variant. Both prefab references
and the chance are copied to the runner-owned manager. Scenes without variant configuration retain
the normal-only path. Enabled variants must pass the same Fusion/content preflight plus a locked
initial-state check before any chest spawning begins.
For testing, Gameplay enables `Guarantee First Locked Chest For Testing`: the first existing chest
point is forced locked in the Editor and development builds, while the remaining points retain
their configured 10% rolls. The flag defaults to false elsewhere and is ignored by release builds.
It does not add a chest when the configured spawn count is zero, bypass spawning failures or
change the total count, content seed or idempotent retry policy.

For manual tests, the existing `RaidLootTestSpawner` Custom Item slot can spawn `CON_LOCKPICK` on
the Host, then normal pickup supplies inventory for contextual interaction. The item already exists
in the shared catalog; this integration does not add natural loot-table entries or merchant stock.

`NetworkLootPickup` implements `IInteractable` while preserving a strict reservation transaction:

1. `CanInteract` verifies that the pickup is not consumed.
2. `Interact` validates State Authority, the request, and availability.
3. It resolves `ILootReceiver` and builds the unified `LootTransferRequest`.
4. It reserves the pickup with `IsConsumed = true`.
5. It calls `ValidateReceive` without mutating the destination.
6. If prevalidation rejects, it restores `IsConsumed = false` and maps the precise loot reason to a general interaction result.
7. If prevalidation succeeds, it calls `CommitReceive` immediately without yielding State Authority or allowing an intervening mutation.
8. Only after the commit does it return `InteractionResult.Succeeded(isConsumed: true)` and despawn through `Runner.Despawn(Object)`.

The pickup is a consumable source with its own reservation. It does not implement extraction and does not coordinate transfers between two storage endpoints.

`LootTransferResult` preserves precise loot semantics. `InteractionResult` and `InteractionPresentationEvent` retain the nested `LootTransferFailureReason` when the general result is `LootRejected`, without expanding `InteractionFailureReason` with every transfer-specific case. This lets Input Authority distinguish `InventoryFull` from technical failures after authoritative confirmation.

For a full pickup, local presentation animates only the pickup's `WorldVisual` child through a short jump and complete rotation, then restores its exact local pose. The root `NetworkObject`, collider, identity and inventory remain untouched. The interaction sequence deduplicates the signal across proxies and resimulation. Contextual invalid/out-of-range rejections pulse the existing prompt; technical failures retain their diagnostic text.

## TASK-276: Dungeon doors

`NetworkDoor` implements `IInteractable` on a `NetworkObject`. State Authority owns the
replicated `DungeonDoorState` (`Closed`, `Opening`, `Open`, `Closing`) and `TransitionTimer`.
The existing interaction controller invokes it during `FixedUpdateNetwork`; only stable
states accept a toggle. Repeated presses during transitions are ignored without changing
door state or the timer. Closing is rejected with `TargetUnavailable` while a non-trigger
body on the `Character` or `Enemies` layer penetrates the doorway blocker bounds.
Merely touching a doorway face does not prevent closing from either side: the physics
overlap query includes edge contacts, so closing requires positive overlap on both axes
(greater than 0.0001 units to tolerate float noise). All hits are checked so a boundary
contact cannot hide another body inside the doorway. The interactor is not exempt.
`NetworkDoor.FixedUpdateNetwork` completes transitions when the timer expires.

On `Closed` → `Opening`, State Authority resolves the interactor through the runner's
`EntityRegistry.TryGetTransform` and sets replicated `DungeonDoorOpenDirection`: interactor Y
strictly above the door pivot opens `South`; below or equal opens `North`. An unresolved
interactor rejects with `InteractorUnavailable` without changing state, direction or timer.
Direction persists through `Open` and `Closing` and is chosen again only on the next opening.
This replicated value is retained for snapshot compatibility; the current approved visual
always opens north, independently of the interactor's side.

The `LocalInteractionCandidateSource` selects eligible doors through `NetworkDoor.CanInteract`
and reads `NetworkDoor.PromptText` during `Render`, producing `[F] Abrir puerta` when closed
and `[F] Cerrar puerta` only when open and the doorway is clear. State Authority evaluates
live doorway occupancy (`ProbeDoorwayOccupancy`: `OverlapBox` over the blocker bounds with
positive penetration) for both selection (`CanInteract`) and execution (`Interact`), and
replicates its verdict every tick in a private networked flag exposed as
`NetworkDoor.IsDoorwayOccupied` (true only while `Open` and occupied). Non-authority peers select the `Cerrar puerta` prompt from that
replicated verdict instead of their local physics world, so the prompt does not depend only on
local occupancy when the host would reject the close. The host still validates live on
`Interact`; a verdict up to about one tick stale can at most show a prompt the host rejects
with `TargetUnavailable` without mutation. Clearing the body restores the prompt on the
next presentation update without an additional distance requirement. Transitioning doors
and open doors with an occupied doorway are not eligible candidates and have no HUD prompt.
The label itself remains contextual by state; eligibility controls prompt visibility. Only the dedicated
`Interactable` trigger is registered with the door in `EntityRegistry`, never the blocker;
expected-instance unregistration releases it on despawn or destruction.

The non-trigger `WorldCollision` blocker stops characters, enemies, projectiles and vision.
Its closed-door width is 2.125 units and its Y footprint spans the door base through
base +1.0 unit, matching adjacent horizontal wall colliders. A player approaching from
the north stops at that north face rather than walking into the drawn door. Occupancy,
pathfinding refresh and vision all use this same blocker, not a separate footprint.
It stays enabled until opening completes and becomes enabled as soon as closing begins;
only `Open` disables it. Every simulated peer applies the blocker from replicated
`DungeonDoorState` only in `FixedUpdateNetwork`, on every (re)simulated tick and before the
State Authority transition logic, so 2D physics matches the tick being simulated, including
client resimulation. `NetworkDoor` uses `[DefaultExecutionOrder(-20)]` so it simulates before
all player simulation (mana `-12` through movement `-10`); movement casts therefore hit the
blocker of the tick being simulated, not the one left by the previous tick. `Render()` never reads or mutates the blocker. `Spawned` performs the
one-time initialization of the blocker from replicated state. Fusion 2 does not run
`FixedUpdateNetwork` on proxies by default, so remote clients (`GameMode.Client`, no State
Authority) call `Runner.SetIsSimulated(Object, true)` in `Spawned`; their predicted movement
then collides with the blocker of each tick. Pathfinding refresh stays State Authority only:
applying a changed blocker state there calls `PathfindingGrid.RefreshRegion` over the
doorway bounds when the grid is built, updating local walkability without rebuilding the
whole grid. Vision already queries live colliders (see [Local vision](VisibilityArchitecture.md)).
For Host Migration, `Spawned` initializes `Closed` and clears the timer only under State
Authority when `HostMigrationRestoreUtility.IsRestoreSpawn(this)` is false; restore spawns
must preserve copied state, timer and opening direction. Fresh spawns alone initialize the
direction to `North` under the same guard.

`DungeonDoorPresenter` drives `Assets/Animations/Doors/DungeonDoor.controller` only in
`Render`. It uses four explicit states with editable sprite-only AnimationClips:
`Door_Closed` (frame 3), `Door_Open_North`, `Door_Opening_North`, `Door_Closing_North`
(frame 0 fully open). No south animation states or clips remain.
Opening plays 3→2→1→0 and closing 0→1→2→3, at 10 fps for exactly 0.4 seconds;
transition clips do not loop and the single-pose idle clips loop. The controller has no
automatic transitions or gameplay events. On replicated state changes or first
Render after spawn/restore, `Animator.Play` selects the north lifecycle state at the replicated
timer's normalized progress (idle at 0). Transition drift beyond half a sprite-frame is
corrected against the same timer. The View Animator uses Normal update, AlwaysAnimate
culling and no root motion. `Spawned` validates its controller and the four required states once.

`Door-Open-Sheet.png` contains the approved v2 north artwork: frame 3 is closed,
frames 1–2 are the original hand-drawn swing and frame 0 is completely edge-on, with
the small exposed hinge details. Active clips use the imported sheet sprites directly,
without custom mesh deformation or the rejected fixed-strip artwork. Import settings
remain PPU 16, Point, uncompressed, four full 128 x 128 cells and custom pivot (0.5, 0.3671875).
The unused south source sheet is preserved as art input; the south clips and earlier
generated mesh experiments have been removed.
The presenter retains placeholder opening/closing audio through `AudioSource.PlayOneShot`
on observed transition entry in `Render`, deduplicated by state; spawn/restore and drift
corrections do not replay audio. Neither Animator nor clip completion advances door state,
toggles collision, or executes any gameplay.

`Assets/Prefabs/Doors/DungeonDoor.prefab` has `NetworkObject`, `NetworkDoor`,
`DungeonDoorPresenter` and `AudioSource` on its root. Children include `SortAnchor/View` (`SpriteRenderer` + `Animator`,
`Characters` sorting layer, order 0, Pivot sort point), `Blocker` (2.125 x 1.0 non-trigger box on `WorldCollision`,
center Y +0.5) and `InteractionTrigger` (2.5 x 2.5 trigger on `Interactable`, center Y +0.5,
covering base -0.75 through base +1.75). This keeps the trigger reachable within
`PlayerInteractionConfig.MaximumDistance` from either blocked side with the player's
root..root +0.5 body collider. Layers, registration and references are unchanged. The transition duration is
0.4 seconds; Play On Awake is disabled. Only the front animated door is implemented;
the import-configured side sprite is reserved for a follow-up.
Door/character Y-sort uses Renderer2D Custom Axis `(0,1,0)` and `Characters/0` groups: door `SortAnchor` at Y +0.6875 matches the player's root-to-feet offset, with `View` at Y -0.6875 preserving art/collider positions; walls remain `Default/1` (see [Rendering](VisibilityArchitecture.md#vision-fog)).

`Gameplay.unity` contains one native-size test door. Only its test passage is narrowed
from 3 to approximately 2 units with wall tiles and collision; final placement belongs to
Level Design. Required validation is EditMode `DungeonDoorStateRulesTests`,
`DungeonDoorOpenDirectionRulesTests`, `DungeonDoorAnimationTests`, `DungeonDoorSortingTests`,
`PathfindingGridRefreshRegionTests` and `VisibilityPrefabCoverageTests`, plus PlayMode
`DungeonDoorPlayModeTests` and `VisionOcclusionPlayModeTests` for passage, north-side body
stopping depth, projectile/vision occlusion, the same north Animator states and sprites from either side,
direction retention, presentation re-adoption/drift correction and rejection without
mutation for an unresolved opening interactor. TASK-292 adds PlayMode
`Render_NeverMutatesBlocker_NextSimulationTickReappliesReplicatedState` and
`DoorwayOccupancy_IsReplicatedFromAuthoritativeTicks_OnlyWhileOpen` in
`Assets/Tests/PlayMode/DungeonDoorPlayModeTests.cs`. Remote-client simulation of the door and
the client `Cerrar puerta` prompt require a manual Host/Client (Multiplayer Play Mode) check.
Manual Host/Client validation of state, collision,
frames and prompts is still required; automated checks do not prove multiplayer behavior.

## TASK-220: timed consumable execution

Consumables now execute through `PlayerConsumableNetworkController` with a per-definition finite,
positive duration (initially 2 seconds). Input Authority sends intent; State Authority starts and
resolves execution during forward Fusion ticks. Catalog index, deadline and request sequence are
replicated and are not reinitialized by `Spawned` after state restoration.

The character's consumption gate blocks voluntary movement/sprint, primary attacks, shield use,
ability activation, interactions, loot transfers/drops and equipment changes. The main-hand
presenter temporarily shows the consumable WorldSprite without modifying real equipment; the
off hand remains visible. An already-pending attack release prevents starting consumption.

Completion revalidates target, inventory and provenance before applying the effect and spending
one unit through the existing player-first provenance extraction. Positive committed damage
cancels directly through the character damage hook (not a presentation event). Downed, defeat,
extraction and match closure also cancel. Cancellation applies no effect and spends nothing.
Rejected/zero damage does not cancel. Confirmations and specific rejection notices are dispatched
locally during Render, outside simulation callbacks.

Serialized integration must be applied and checked in Unity before acceptance. Source compilation
alone does not validate Fusion weaving, prefab baking, Host/Client or Host Migration.


## TASK-233: offensive and tactical throwable consumables

Offensive and tactical consumables (`CON_EXPLOSIVE_BOMB`, `CON_THROWING_DAGGER`, `CON_SMOKE_BOMB`) execute through `PlayerConsumableNetworkController` using `ItemUseMode.AimedQuickSlot` triggered from Quick Slots targeting the player's aim/cursor position.

### Immediate Consumption Rule
Unlike timed consumables (potions) which deduct items only upon successful timer completion, throwables enforce immediate consumption: 1 unit is deducted from the player's inventory immediately when the State Authority confirms and begins the throw, regardless of whether the projectile hits, misses, or is blocked by geometry.

### Throwable Mechanics
- **`CON_EXPLOSIVE_BOMB`**: Thrown in a parabolic arc towards the target world position (clamped to 7.0m maximum throw distance and raycast against obstacle colliders). Detonates after a 1.5-second fuse delay from launch, dealing 50 neutral damage via `IDamageResolver` to all `IDamageable` entities within a 2.5m radius.
- **`CON_THROWING_DAGGER`**: Fast linear directional projectile launched towards the player's aim direction. Deals 20 neutral damage to the first valid target or geometry collision, stopping and despawning without dropping to the ground.
- **`CON_SMOKE_BOMB`**: Aimed throw with a short 0.5s execution channel that deploys a neutral smoke zone (`NetworkSmokeZone`) at the target location. Deals no damage; creates an area of radius 3.0m lasting 8.0s.
- **Smoke Line-of-Sight Occlusion**: Active smoke zones register in `SmokeZoneRegistry`. Both player field-of-view (`VisionQuery`) and enemy perception sensors (`EnemyMovementAIController`) query `SmokeZoneRegistry.IsLineOccluded` to block vision through or into the smoke cloud. Point-blank mutual visibility within 1.2m is preserved when both viewer and target are inside the same smoke zone.

## TASK-349: Dungeon socket Altar

`NetworkSocketAltar` (`Assets/Scripts/Scenario/Altar/`) is the Dungeon socket Altar of Doc 25 section 7: one world `NetworkObject` per Raid
where a player pays to unlock one more gem socket on a piece. The unlock rule, its cost and its two writes are in
[Item Instances, section 6.7](ItemInstanceArchitecture.md#67-dungeon-socket-altar-task-349-as-built); this section owns how a player
reaches it, the ritual and what interrupts it.

**The interaction only opens the panel.** The Altar implements `IInteractable`, but `Interact` changes no state. `CanInteract` is true for any
registered Altar, so a spent or occupied one is still reached and can say why it is unusable instead of silently leaving the candidates.
`Interact` returns `Succeeded` when the interactor may use the Altar (the local panel opens, where the player chooses the target piece and
the payment) and `TargetUnavailable` when it is spent or reserved by another player; the occupant itself is let through, so it can
reopen its own panel. A client never reaches `Interact`: it runs on State Authority, as every interaction does.

**Ritual request and cancel are RPCs on the Altar.** The panel confirms with `TryRequestRitual` and cancels with `TryCancelRitual`; each
sends an RPC to State Authority (`RpcSources.All`, `RpcTargets.StateAuthority`, reliable, also invoked locally on the Host). Nothing about
the interaction pipeline carries them. The request and the cancel are only issued from UI and `Render` callbacks, never from `FixedUpdateNetwork`,
because Fusion refuses RPCs during resimulation ticks. Sender validation: the RPC names the avatar by `NetworkId`, and State Authority honors it only
when that avatar's Input Authority is the RPC source (the player object of a participant is not the avatar), so nobody can act for
another player's avatar (a Host that raises the RPC itself is its own local player); a request that fails this check is rejected
as `RuleRejected` with `InvalidRequest` and reserves nothing. The request never carries a record or a catalog index: it
names the target (backpack slot or equipped slot), the payment kind and the sacrifice slot, and State Authority reads the real pieces
from the occupant's authoritative backpack and equipment. Requests and cancels are queued (at most 8) and resolved in arrival order on the next
forward `FixedUpdateNetwork`, so two requests of one tick give the second a "reserved" and never a lost one. A cancel is honored only
from the occupant.

**Exclusive reservation, from confirmation.** The reservation starts when State Authority accepts the confirmed request, not when the
panel opens (decision of the task): the occupant avatar, its player, the accepted request with the pinned catalog indices and records,
the 5 s timer and the damage baseline are all `[Networked]`. A second player is rejected `Reserved` while it lasts and `Spent` after
a completed ritual. A request is also rejected when the requester is not in the session, is dead or Downed, or is out of the
interaction range, and when the unlock rule refuses it (`RuleRejected` with its `SocketAltarFailure`); none of those reserves anything.

**The ritual is 5 seconds and State Authority evaluates it.** `_ritualDurationSeconds` defaults to `SocketAltarRules.RitualDurationSeconds`
(5) and the deadline is a replicated `TickTimer`. The Altar is also `IAfterTick`, as the lockpick channel is: it evaluates the occupant
after the simulation of the tick, so damage or movement committed on the deadline tick interrupts before the ritual can complete.
The pure decision is `SocketAltarRitualRules.EvaluateTick`; the Altar only gathers the snapshot of the occupant and applies the verdict.

| Interruption | Source | Reason |
| --- | --- | --- |
| Disconnect | the avatar no longer exists, or its player is no longer valid in the runner | `Disconnected` |
| Death | the occupant is not alive | `Dead` |
| Downed | `PlayerDownedGate.IsDowned` (assumption A2: Downed interrupts like death) | `Downed` |
| Damage | `PlayerCharacter.LastDamageTickPlusOne` differs from the value stored when the ritual started; a fully mitigated or blocked hit never reaches `OnDamageApplied` and does not count | `Damage` |
| Leaving range | the Altar is no longer among the targets the avatar's own `IInteractionTargetQuery` returns with the `PlayerInteractionConfig` distance and layers, which also matches floor and cota | `OutOfRange` |
| Cancel | an accepted `TryCancelRitual` from the occupant; closing the Altar panel calls it, and no input action was added | `Cancelled` |

When more than one applies on a tick the order is disconnect, death, Downed, damage, range; an interruption always wins over a deadline
reached on the same tick. **An interruption releases the reservation and consumes nothing**: the backpack and the equipment are
untouched, the Altar is not spent and the same or another player can start again.

**Completion re-validates and is single use.** When the timer expires and nothing interrupted, the unlock rule runs again on the
authoritative state of that tick, and the pinned target and sacrifice (catalog index and record) must still match what the player
accepted. If it still holds, the backpack and the equipped record are written in the same call, `Spent` is set and the reservation is
released; if not (materials dropped during the ritual, the piece changed) the ritual ends as an interruption with `RuleRejected`,
nothing consumed and the Altar not spent. `Spent` is replicated state and rejects every player for the rest of the Raid ("Uso global
único por instancia"): one successful unlock per Altar.

**Outcome delivery.** A completed or interrupted ritual is replicated (`OutcomeSequence`, kind, reason, rule failure, player and tick),
and every peer raises `OutcomeObserved` from `Render` when the sequence changes; the baseline is taken in `Spawned`, so a peer that appears
later never replays an old outcome. A **rejection of a request that never started a ritual is not replicated**: it concerns only the
requester, so it is queued locally when the requester is the local player (or the Host itself) and sent through a targeted RPC to that
player otherwise, the way interaction results reach their owner. The panel filters a rejection by the local player; the occupant and the
other players read the replicated outcome and `IsSpent`, `IsReserved`, `OccupantAvatarId` and `RitualProgress`.

**Presentation is local only.** The prompt, the panel, the progress and the "in use" and "spent" states read the replicated properties and
`OutcomeObserved` in `Render`; they never advance the simulation or write a networked property.

**Composition.** The prefab root carries the `NetworkObject`, the Altar and a trigger collider on the Interactable layer under the
`NetworkObject`, registered in the runner's `EntityRegistry` on every peer, plus the same `PlayerInteractionConfig` asset the player prefab uses. A
missing dependency logs an error and leaves the Altar unregistered, hence unreachable.

**Validation.** EditMode `SocketAltarRitualRulesTests` covers the pure decisions. PlayMode `SocketAltarPlayModeTests` runs one runner, so it
proves the State Authority behavior, the local RPC branch and the state copy; it does **not** prove a remote client's request, the targeted
rejection to a remote player, a real disconnect or a Host Migration. Those need a manual Host plus Client check (tracker
`odd/tasks/task-349-socket-altar.md`, manual checklist). The automated coverage was observed RED then GREEN on 2026-12-05; what remains manual
is a real multi-process Host Migration, a real disconnect, the in-game appearance rate and a real backend extraction round trip.

## Interactable glow

Source: live Catacombs art direction (glow rule, sections 9.1 and 14.1). The glow communicates that a direct interaction is available; it is configurable per interactable and is local presentation only.

- **Ownership:** `InteractableGlowPresenter` (`Assets/Scripts/Gameplay/Presentation/`) is a non-networked `MonoBehaviour` on the interactable root. It never reads or writes authoritative or `[Networked]` state, never affects interaction selection, and renders only in the local view. `InteractableGlowRules` is the pure, EditMode-tested rule set.
- **Rule:** the glow is hidden when the per-interactable config disables it (vases and barrels carry no glow), when the interaction is not available, or when the local player distance is unknown. When a light prop in `_illuminatingProps` is active and not extinguished, the glow shows within the lit reveal radius; otherwise (darkness) it shows only within the smaller proximity reveal radius.
- **Not colour alone:** the visual pulses between a configured minimum and maximum intensity (cosine, period configurable). The minimum is floored above zero, so a visible glow never fades out completely.
- **Inputs (explicit seams, no scene-wide searches), fail closed:** `SetInteractionAvailable(bool)` (defaults to `false`) and `SetLocalPlayer(Transform)` (defaults to none). The glow stays hidden until a presentation owner calls BOTH; neither is wired yet. No generic per-interactable availability query exists: `IInteractable.CanInteract` needs an `InteractionRequest` and is simulation-facing, so the glow is deliberately not bound to it. An opened, looted or otherwise spent interactable must be reported unavailable by whoever drives the setter; the lit context comes from serialized `DungeonLightProp` references. No new singleton or event bus. Per-frame work is one distance and one pulse evaluation without allocations.
- **Wiring pending in Editor:** the component must be added to the chest, coffin, idol and gravestone prefabs, and a local presentation owner (for example the local HUD binding that already holds `LocalInteractionCandidateSource`) must call `SetLocalPlayer` and, per interactable, `SetInteractionAvailable` from confirmed or replicated state (for loot containers, a read of the container's replicated availability is the candidate source; to be designed, not bound here). Until both are wired the glow stays hidden. Validation: EditMode `InteractableGlowRulesTests`; the in-Editor look and darkness behaviour still need a manual check.

### F-candidate pickup selection sprite

A ground loot pickup that is the local F candidate shows `LootDefinition.InteractableWorldSprite` and reverts to `WorldSprite` when it stops being the candidate. This is local presentation only: no `[Networked]` state, no RPC, never read by the simulation, and independent from the proximity glow above (the glow is a separate presenter and is not wired to this).

- **Pushed by the candidate source.** `LocalInteractionCandidateSource` calls `NetworkLootPickup.SetLocallySelected(bool)` where it already caches or replaces the candidate (`RefreshPromptMetadata`) and in `ClearPromptMetadata`, which runs from `ClearCandidate`, `OnDisable`, `Despawned` and the non-Input-Authority path. It selects the new pickup and releases the pickup it selected before, so at most one pickup per source is highlighted, and it only ever releases the pickup this source selected (never a global reset). The pickup never queries the source, because Fusion does not guarantee `Render` order between objects.
- **Owned by the pickup.** `NetworkLootPickup` keeps the local flag and resolves its renderer sprite through the pure `LootPickupWorldSprite.Resolve(world, interactable, selected)` both when the flag changes and in its per-Render `RefreshResolvedLoot`, so the swap is not undone by the pickup's own refresh. The flag is cleared in `Spawned` and `Despawned`, so a pooled or reused instance never starts highlighted. Sorting layer and order (`ApplyWorldPresentation`) do not depend on the sprite; the secondary textures travel with each sprite.
- **Fallback.** A definition without an Interactable variant keeps `WorldSprite` silently. Containers, corpses, doors, Altars and other interactables are not affected, and the held weapon sprite (`WorldSprite`) is untouched.
- **Validation.** EditMode `LootPickupWorldSpriteTests` covers the rule; PlayMode `LootPickupSelectionPlayModeTests` covers candidate gain, candidate moving between pickups, leaving range, despawn while selected, a source disabled or despawned, and a definition without a variant, against the real player and pickup prefabs. A single runner proves the local view only; the in-Editor look still needs a manual check.
