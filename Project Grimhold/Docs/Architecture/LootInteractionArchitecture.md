# Loot Interaction and Transfer Architecture

## Context and decision

`LootId` identifies the shared template; every equipment unit is a non-stackable instance under
[Item Instances §§1–2](ItemInstanceArchitecture.md#2-model). Player Inventory stores physical
`LootInventorySlot` values; containers aggregate only non-equipment and retain weapon units
individually. `LootDefinitionCatalog` assigns deterministic indices by ordinal ID order. Fusion
transports catalog indices, quantities and per-unit weapon modifiers, never backend instance IDs;
every peer resolves static names, icons, rarity and value locally. Raid-born equipment uses a
session-local handle until extraction is validated. Town/backend identity issuance belongs to
[Item Instances §§3, 7](ItemInstanceArchitecture.md#7-extraction-and-reservation).
The same-catalog assumption behind these indices is now enforced by AppVersion segregation (`SessionLifecycleAndSpawning.md`, section 11).

The architecture composes a reusable synchronized source with an authoritative transfer adapter, a separate `IInteractable` adapter and local presentation for selective looting. It supports single-unit and full-stack intentions in both directions, plus ordered full-stack withdrawals performed locally without adding a bulk RPC, transaction or networked batch state.

## Components and responsibilities

- `NetworkLootContainer` owns replicated container contents, initialization, runtime availability, change sequence and the registry mapping for its loot capabilities and colliders. It implements `ILootExtractor`, `ILootQuantityReader`, `ILootContentReader` and `ILootSlotCapacityReader`, but not `ILootReceiver` or `IInteractable`.
- `NetworkLootContainerInteractable` shares the container root and `NetworkObject`, derives the same `EntityId`, and owns only its independently registered `IInteractable` capability. It never registers colliders or changes loot state.
- `PlayerLootReceiver` remains the only temporary player inventory. It owns quantity, origin and per-unit weapon modifiers together in exactly thirty replicated physical slots ([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)). Its validators own expected gameplay rejection; its joint commits apply a completely prevalidated request.
- `LootTransferTransaction` performs source validation, destination validation and synchronous commits. When both endpoints compose Raid provenance it also resolves the logical origin payload, prevalidates the destination and invokes joint quantity-plus-provenance commits. After commit, if the source exposes an active `IUtilityCooldownProvider` timer for the transferred `LootId`, the transaction forwards that `TickTimer` to the destination's `IUtilityCooldownReceiver` and clears the source timer once zero units remain on the source. It performs no entity resolution, catalog lookup, range calculation or presentation.
- `PlayerLootTransferNetworkController` is the Fusion integration boundary on the player object. Input Authority sends a quantity mode and, for addressed Inventory actions, the source slot and observed Inventory revision; State Authority derives requester, destination, exact quantity, range and tick, then executes the transaction.
- `EntityRegistry` remains runner-scoped. A grouped loot-source registration atomically publishes extractor, quantity reader and associated colliders. Independent interactable registration composes with that source in either lifecycle order and removes only the expected owner.
- `LootContainerTransferDebugHarness` is separate development tooling. It is not attached to production player prefabs or scenes.

## Sources of truth and network authority

### Player physical Inventory

`PlayerLootReceiver` replicates `NetworkArray<LootInventorySlot>` with fixed capacity 30 and `LootChangeSequence`. Each slot stores one catalog index, positive quantity and exact `Dungeon` or `Player(RaidParticipantId)` origin. A parallel `WeaponInstanceModifiersNetworkData` array is kept in lockstep by `LootInventoryRules`, empty for non-weapon slots; backend instance IDs never enter Raid state ([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)). The default slot is empty; catalog index zero with positive quantity is a valid item. Slots hold at most the definition's `StackMax` (one for nonstackables), while `MaxTransportable` applies to the item's sum across every slot and origin. `OccupiedSlotCount` counts physical slots and `DistinctLootCount` counts item identities.

Reception fills compatible partial stacks first, then holes, in ascending address order. Different participant IDs never share a slot. Legacy unaddressed extraction resolves origin quantities using the requested selection order, then consumes matching physical slots in address order without compaction. Addressed extraction instead consumes only the selected physical slot and its exact origin, including when an earlier stack has the same item and origin. Ordinary quantity-only reception is a necessary optimistic capacity check because the request has no origin. The origin-aware validator plans the entire payload, including all buckets' competition for holes, before either endpoint commits. Equipment exchanges similarly preflight outgoing removal and all displaced equipment origins together; equipping directly from a container frees no Inventory space.

Validation, initialization, replacement sync and joint commits use bounded stack-local plans. Failed operations write no network quantity, origin or revision. Successful requests advance the receiver revision once, not once per bucket or physical stack. Inventory has no parallel replicated or cached provenance store; its parallel weapon-modifier array is not provenance. `Spawned()` does not initialize, compact or overwrite slots, so Fusion `CopyStateFrom` retains their exact addresses, holes and weapon modifiers.

Production player configuration remains 30. The retained lower serialized capacity used by tests/hub configuration limits the number of occupied slots without resizing the NetworkArray or restricting addresses. Lowering it never discards existing slots; compatible partials can still be filled, extraction remains possible, and additional holes cannot be occupied above the configured limit.

`TryGetInventorySlot` exposes a read-only physical address query on every peer. Existing quantity-only read sources and Quick Slot queries remain detached aggregate projections. Expedition, extraction and corpse ownership snapshots additionally retain each weapon unit's modifiers; equipment must not collapse into template totals. Quantity/origin projections preserve canonical catalog/origin order, but Raid slot positions never persist. Extraction result items are `{ lootId, amount, modifiers? }`, with equipment `amount = 1`; the backend validates legal modifiers and issues new instance IDs on commit ([Item Instances §7](ItemInstanceArchitecture.md#7-extraction-and-reservation)). Raid provenance never enters stash or backend storage; instances carry no provenance. Direct physical-slot UI remains outside this work unit.

### Addressed Inventory actions

`LootTransferRequest`, transfer/drop request identities and additive public transfer, drop and equip overloads carry `SourceInventorySlotIndex` and `ExpectedInventoryRevision`. Existing constructors, candidates and methods remain unaddressed with the pair `-1/-1`. Mixed sentinels and addresses outside `0..29` are invalid. Revisions are opaque comparison tokens; `-1` is reserved for the unaddressed sentinel. Neither field is durable persistence or an origin payload.

`ResolveInventorySlotExtraction` validates the authoritative source and observed revision before building a request. `SingleUnit` means one unit; addressed `FullStack` means the selected slot's quantity, never the item's aggregate; addressed `ExactAmount` (TASK-282 partial drop only) means the chosen amount, accepted only in `[1, quantity - 1]` of the selected slot and never clamped. Source validation, provenance resolution, scratch planning and commit honor the same address, catalog identity and revision. Stale revisions, empty/invalid addresses, catalog mismatches and insufficient selected quantities reject without canonical fallback, retargeting or automatic retry. Incoming receivers validate metadata shape but never compare a source revision against their own revision.

The existing primitive request RPCs and bounded queues retain both fields. Transfer/drop equality, hashing and same-sequence replay conflicts include them; drop identities also include the `ExactAmount` requested amount. An addressed transfer source must be the authenticated actor's Inventory; container withdrawals cannot carry Inventory source metadata. Existing actor authentication, availability, range, quantity and deduplication guards remain in force. Equipment queues also retain the observed revision until tick processing, so a change after local submission still rejects. Equipment exchange preflight removes the selected physical unit on scratch storage before testing all displaced items together; it cannot free a different same-origin stack to manufacture capacity.

Destination reception remains authoritative fill-compatible-partials-then-holes insertion. Container withdrawal, Take All, container-equipping, unequip and legacy item-identity actions remain unaddressed. Quick Slot/consumption remains item-identity PlayerFirst. The later Raid UI must bind physical addresses and capture their revision for addressed actions; disabling Raid sorting is approved for that UI integration only. Town sorting is unchanged. This implementation does not edit UI or serialized assets.

Addressed automated coverage includes exact-stack deposit/drop, selected equipment origin, stale queued equipment requests, source/destination atomicity, malformed metadata and exact-slot exchange capacity. After observed missing-API compile-RED, Unity compiled the extension; the four request/transaction EditMode fixtures passed 46/46 cases and five new equipment cases passed with strict log checking. The receiver PlayMode job completed all 24 cases with terminal status `succeeded` and no recorded failures; its result payload was unavailable after reconnection, so no skipped count is inferred. These focused results do not establish that all broader regressions are green. Single-runner authority-processor tests do not prove multi-peer RPC delivery. Existing revive interruption on incompatible intentions remains unchanged; rejection atomicity here concerns Inventory, Equipment and world-loot state.

### Physical stack split (TASK-281)

`LootInventoryRules.ValidateSplit`/`TrySplit` and `PlayerLootReceiver.TrySplitStack(source, amount, destination, expectedRevision)` divide one addressed physical stack into one empty addressed slot on State Authority. A split is an in-place slot operation, not a transfer: the destination receives exactly `amount` with the source's catalog index and origin, and the source keeps the rest. Because every slot holds a single origin, the aggregate quantity and every Raid origin bucket are unchanged, and the canonical Dungeon-first selection used to split multi-origin `RaidLootOriginTransfer` payloads does not apply.

Equipment never stacks, merges or splits ([Item Instances §§2, 4.3](ItemInstanceArchitecture.md#43-operations)); the Town backend rejects an equipment split with `409 INSTANCE_NOT_SPLITTABLE`. For non-equipment, the amount must be in `[1, quantity - 1]`; moving a whole stack is not a split. The stale revision or extraction lock rejects before planning. Rejections reuse existing reasons without widening `LootTransferFailureReason`: non-positive or whole-stack amounts are `InvalidAmount`, out-of-range or identical addresses `InvalidLoot`, an empty source `InsufficientAmount`, an occupied destination `DestinationNotFound`, a split that would exceed the gameplay slot capacity `InventoryFull`, and stale revision, extracted state or unreadable storage `ContainerUnavailable`. Presentation must map these per operation because the directional transfer copy does not describe a split. A rejection writes nothing; a success advances the revision once.

The Raid split UI uses `LootSplitContextActionProvider` ("Dividir") and the shared quantity dialog. On confirmation it chooses the lowest-index empty address across all thirty physical slots, provided occupied-slot count is below gameplay capacity. `PlayerLootSplitNetworkController` sends the source, chosen amount, destination and observed revision from Input Authority; State Authority authenticates the actor and processes the queued intention in `FixedUpdateNetwork`. Both request and processing paths gate Downed, consumption, extracted state and match phase. State Authority validates the destination as empty and the observed revision through `TrySplitStack`; failures are reported with split-specific presentation copy, and confirmation events are deferred to `Render`. Town Inventory and Stash now implement authoritative split over the [persistent physical-slot model](LocalPlayerPersistenceArchitecture.md#stash-capacity-admission): `POST /character/me/inventory/slots/split` is behind `INVENTORY_SPLIT_ENABLED` (default off, `403 FEATURE_DISABLED`), with `LocalProfileStore.TrySplit` and remote-first `StashTransferCoordinator.SplitAsync` in the shared queue. The slot-addressed request remains `{ list, sourceSlot, amount, destinationSlot, lootId, expectedRevision }` under the v3 instance schema; it requires an empty in-capacity destination, spare occupied-slot capacity, a partial positive amount and no pending reservation. Rejections alter neither stack nor revision; success conserves the total without merging or compaction. Exact DTOs/errors belong to the [backend split contract](../../../backend/README.md#inventario-t6--split-autoritativo-task-281-c8). Town Inventory and Stash expose the same "Dividir" context action in `LobbyStashUI` for non-equipment stacks of at least two units when the list has an empty slot and spare occupied-slot capacity (the coordinator's existing split evaluation). It opens the shared quantity dialog; Confirmar re-checks the source item and quantity, chooses the lowest-index empty slot of that list and calls `StashTransferCoordinator.SplitAsync` through `LobbyStashPresenter`. While `INVENTORY_SPLIT_ENABLED` is off the remote call fails and the UI reports "No se pudo dividir el stack" without local mutation. Town persists no Origin under MVP D2 = O1, pending reconciliation of Game Design doc 07 by its owner (G1); Raid provenance and split bucket semantics above are unchanged.

### Container state

Container state includes the existing non-equipment aggregate and lifecycle fields:

```text
NetworkDictionary<catalog index, quantity> (non-equipment)
IsInitialized
IsAvailable
LootChangeSequence
LootSourceGenerationState
RandomGenerationSeedBits
AdditionalLootChanceBasisPoints
RuneCompassCooldown
ArcaneDetectorCooldown
```

Weapon units are stored individually with their full `WeaponInstanceModifiersNetworkData`, not
in the catalog-index aggregate. All equipment is non-stackable; backend IDs are never replicated.
The exact container representation and measured network budget remain the F5 implementation
check in [Item Instances §§6.3, 9](ItemInstanceArchitecture.md#9-open-points-to-confirm-during-implementation),
not a new array-size decision here. Transfers, deposits and corpse handoff preserve each unit's
modifiers atomically with quantity and origin; rejecting a request changes none of them.
A unit is addressed by `SourceUnitIndex` and its observed modifiers, and corpse conversion loads the
snapshot's modified units with their modifiers ([Item Instances §6.3, as built](ItemInstanceArchitecture.md#63-raid-transport)).

`IsEmpty` and occupied slots are derived. Initial configuration is fully validated before any stack is written and is then loaded in catalog-index order. State Authority alone initializes content and writes availability. A container with no requested override uses its serialized `LootContainerInitialEntry` values; an authoritative pre-spawn override uses its materialized `LootEntry` values; a rejected override fails closed and never falls back to manual content. Every peer registers the source and colliders locally for runner-scoped discovery, including before its replicated snapshot observes initialization. Proxy registration grants neither extraction authority nor mutation access; authoritative validation and commits still require State Authority. If grouped registration fails on State Authority, no partial registry entries remain and availability stays false.

Generated chests use `LootContainerContentTable` as stable configuration. During authoritative spawning, `NetworkSpawnManager` validates the table and reserves capacity for one additional distinct stack, derives the deterministic seed, and calculates the effective additional-Loot probability from the frozen initial Raid cohort. Solo uses its only participant; a group averages each participant's derived probability in basis points. This descriptor is applied in Fusion's `OnBeforeSpawned` callback and replicated as seed, effective probability and `Pending` state. It is never recalculated after defeat, abandonment, disconnection or Host Migration.

The first valid chest interaction consumes `Pending` before attempting any generation. The base selection uses the existing SplitMix64 seed and therefore remains identical for the same seed with or without Luck. An independent deterministic sequence evaluates Luck and, on success, selects at most one additional stack from the same table without replacing a base identity; its amount uses the table's normal range. The resulting content, full first-acquisition eligibility and Dungeon origin are committed as one initialization operation before the state becomes `Resolved`. Any validation, roll or commit failure leaves the container empty and sets `Failed`. Both `Resolved` and `Failed` are terminal: reopening, deposits, transfers and Host Migration never evaluate the descriptor again. A failed chest remains available and interactable as an empty container.

`SetAvailability(bool)` requires State Authority. Enabling requires successful initialization and registration. Repeating a value is idempotent. Availability changes neither contents, registration, despawn state nor `LootChangeSequence`. `ValidateExtraction` returns `ContainerUnavailable` when the source cannot participate.

## Prevalidation and commit invariant

Expected failures, including missing authority, invalid loot or amount, insufficient quantity, capacity, overflow, unavailable containers, non-transferable definitions (`NotTransferable`) and extracted players (`PlayerUnavailable`), are returned by endpoint validators. `NetworkLootContainer.ValidateReceive` rejects any definition for which `LootInventoryRules.CanTransferItem` is false (Doc 07 §15, `CanBeTransferred`) immediately after catalog resolution. Every Inventory-to-container deposit, including chests, Raid stashes and defeated-player containers, converges on that validator, so the source slot stays unchanged. Defeat conversion into a player container is forced loss, not a transfer, and remains ungated. A Raid-aware endpoint also validates its origin payload and per-unit weapon modifiers before mutation. After every applicable validator returns `None`, the two endpoints must apply the exact request; each Raid-aware endpoint exposes one joint commit so callers cannot commit quantity while omitting provenance or weapon modifiers.

Commits do not return rejections and do not silently skip mutation. Defensive structural checks diagnose an impossible integration state with a contextual error and exception. Because each commit verifies its structural contract before changing its own collection and the transaction runs synchronously without yielding or callbacks, a violated contract stops execution instead of allowing the destination commit to continue after an omitted extraction.

## Transport and local request lifecycle

Domain structs are never sent as RPC parameters. The request RPC contains only:

```text
source EntityId value
destination EntityId value
catalog index
quantity mode
request sequence
source Inventory slot index (-1 for legacy)
expected source Inventory revision (-1 for legacy)
```

Input Authority permits one legitimate request in flight. `HasRequestInFlight` is the only local pending source of truth. A locally rejected second request neither sends an RPC nor advances sequence. Matching confirmation or transport rejection releases it immediately; despawn/session restart clears it.

State Authority revalidates player availability when it consumes the pending request. An extracted player produces `LootTransferFailureReason.PlayerUnavailable` through the ordinary confirmation path; it never exits silently. The matching confirmation releases pending and `HasRequestInFlight`. A Take All sequence then continues or finishes according to its existing per-request rejection policy.

“Take all” snapshots only the valid `LootId` values visible in the container panel, preserving presentation order and never copying client quantities. `RaidInventoryPresenter` submits one existing `FullStack` intention, waits for its confirmation or transport rejection, refreshes both endpoint projections and then advances. A rejection does not undo earlier commits or stop later identities. Newly appearing stacks are outside the snapshot; removed or changed stacks are revalidated normally by State Authority. Closing or losing the container cancels only future local intentions, while an already accepted request completes through the normal lifecycle.

State Authority stores one local, non-networked pending identity and never overwrites it. It distinguishes an exact pending duplicate, conflicting payload with the same sequence, a different sequence while busy, an exact duplicate of the last processed request, and stale input. Pending is consumed only by `FixedUpdateNetwork`. Only the last processed identity and confirmation are cached; an exact processed duplicate resends that confirmation without executing gameplay.

The confirmation RPC contains only sequence, source/destination integer IDs, catalog index, transferred amount, success, failure reason integer and simulation tick. Input Authority first verifies sequence, then releases matching in-flight state before validating the rest of the envelope. A malformed matching payload is diagnosed without blocking later requests. An unknown sequence releases nothing and publishes no gameplay.

`LootTransferConfirmation` belongs to the adapter layer. It always preserves primitive identity, index, tick and `LootTransferResult`; resolved `LootId` metadata is optional. Success requires positive amount, `None` and a resolvable catalog entry. A valid rejection such as `InvalidLoot` can be published without local metadata.

Presentation notification is deferred through one bounded local queue. RPC and simulation callbacks may update `HasRequestInFlight`, but they do not invoke presenters. `Render` publishes a changed pending value once and then the corresponding confirmation, preserving `RequestInFlightChanged(false) -> TransferConfirmed`. Transport rejection publishes only finalization. Reset and despawn discard queued presentation without callbacks or history growth.

## Range and competition

For every consumed pending request, State Authority reruns `Physics2DInteractionTargetQuery` against registry colliders using the player's authoritative origin and interaction configuration. It never trusts client position, amount, destination or an earlier target selection.

Fusion simulation processes authoritative requests serially. A single-unit intention resolves to one. An unaddressed full-stack intention resolves from the current authoritative aggregate source amount; an addressed one resolves from the selected slot only after its revision and identity match. Each exact resolved request commits atomically before a later competing player validates, so the later request observes the remaining amount or an insufficient source rather than duplicating loot.

## Pickup presentation boundary

`CommitReceive` is generic and emits no pickup toast. `ILootPickupFeedbackSink` is an optional integration boundary implemented by `PlayerLootReceiver`. `NetworkLootPickup` invokes it only after a successful pickup commit. Its presentation RPC uses primitive values and reconstructs `LootGrantPresentationEvent` locally. Container transfers never consult this sink.

`NetworkLootPickup` also supports authoritative pre-spawn initialization for
world drops. It replicates catalog index, quantity and per-unit weapon modifiers (equipment
quantity is always one), never backend instance IDs
([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)), resolves the shared
`LootDefinition` and world sprite locally, and otherwise uses the same registry,
interaction, transfer, feedback and despawn flow. Breakables release these
pickups directly and never expose a container interaction; see
`Docs/Architecture/BreakableLootArchitecture.md`.

Pickup reception is automatically partial (Doc 07 sections 11 and 14). State
Authority first validates the whole replicated stack. Only a capacity failure
(`InventoryFull`, `MaxTransportableExceeded` or `Overflow`) triggers the partial
path; every other rejection keeps the pickup unchanged. The admissible amount is
the largest canonical prefix of the pickup's origins, taken Dungeon first and
then by participant value through `RaidLootOriginTransfer.TrySplit`, that both
side-effect-free receiver validators accept. Prefixes are nested, so the bounded
binary search over that amount is exact. Zero admissible units reject with the
one-unit failure. A partial success commits only the taken buckets, consumes
first-acquisition eligibility eligible-first through
`LootFirstAcquisitionRules`, and records treasure instability only for consumed
eligible units. Picking up loot never contributes Expedition Progress (GD 06 §6).
Pickup feedback reports the transferred
amount. The pickup then writes the remaining quantity, origin state and
eligibility, and stays published with the same `NetworkObject`. The result is
`Succeeded(isConsumed: false)`. The remainder's origin state is encoded before
the receiver commit, so a provenance failure cannot duplicate units. A complete
transfer still despawns the pickup. Authoritative interactions run serially, so
a later competitor revalidates against the remaining amount.

Single-runner PlayMode coverage
(`NetworkLootPickupPartialPickupPlayModeTests`) covers the complete, partial,
zero-capacity, mixed-origin remainder and sequential-competitor cases. Replication
of the reduced quantity to observing clients still requires Host/Client
validation.
The local F prompt of a pickup shows the item name and, above one unit, ` xN` (`NetworkLootPickup.PromptText`, formatted by `LootPickupPromptText`). `LocalInteractionCandidateSource` refreshes it every frame, so a partial pickup updates the quantity while the pickup stays the candidate. Containers and corpses are unchanged and keep their metadata prompts ([Player Interaction](PlayerInteractionArchitecture.md)).

World rendering remains prefab-owned rather than definition-owned: the generic
pickup exposes a sorting layer and order, then applies both whenever it resolves
a `LootDefinition.WorldSprite`. Dynamic loot therefore shares one configurable
map-rendering policy without requiring a prefab per loot definition.

`LootDefinition.InteractableWorldSprite` is an optional, presentation-only sprite (the `-Interactable.png` art next to the definition's world sprite, same pixels-per-unit, pivot and filter mode). It never replaces `WorldSprite`, which is also the held weapon and shield sprite, is not part of definition validation, and consumers fall back to `WorldSprite` when it is unset. The local F candidate pickup shows it while selected: the candidate source pushes a local flag and the pickup resolves its own sprite (see PlayerInteractionArchitecture.md, F-candidate pickup selection sprite); nothing about it is networked.

## Prefabs and development validation

`NetworkPlayer.prefab` contains `PlayerLootTransferNetworkController` and no debug component. `LootContainer.prefab` contains one `NetworkObject`, `NetworkLootContainer`, `NetworkLootContainerInteractable`, enabled `LootContainerRandomContentConfig`, local prompt metadata, a layer-8 collider and its provisional visual. Its serialized manual stacks remain an empty development fallback; the production spawn path requires a valid random table.

Gameplay's authoritative `NetworkSpawnManager` consumes only the `SpawnGroupType.Loot` scene group and spawns `LootContainer.prefab` at ordered, unique points without Input Authority. It owns one local session seed and derives each chest seed from session, scene-load generation and point index. It validates the compatible table and descriptor before calling Fusion, applies that descriptor in `OnBeforeSpawned`, and records the point only after callback application, initialization, availability and `Pending` are confirmed. A failed returned object is despawned immediately and does not consume the point, so a retry uses the same deterministic descriptor without leaving an orphan. Once spawned, resolution belongs to the container and is consumed exactly once. The spawn generation remains runner-scoped and idempotent; requests beyond available points are clamped rather than overlapped. Unsupported NPC, boss and miscellaneous groups are skipped and never receive an enemy fallback.

Defeated enemies remain visible in the world as their original `NetworkObject` for presentation and encounter/population accounting, while their lootable corpse container is decoupled to a dedicated static `EnemyCorpseLootContainer.prefab` spawned on authoritative death. Living enemy prefabs (`NetworkEnemy.prefab` and its variants) do not compose `NetworkLootContainer`, `ContainerRaidLootOriginState`, or `NetworkLootContainerInteractable`; instead `EnemyCharacter` carries only lightweight replicated loot metadata (`EnemyLootSeed`, `EnemyAdditionalLootChanceBasisPoints`, `EnemyLootDisabled`, `CorpseLootContainerId`) plus `LootContainerRandomContentConfig`. When authoritative damage reaches zero, `EnemyCharacter` disables movement and combat and, when `!EnemyLootDisabled` and `!CorpseLootContainerId.IsValid`, spawns `EnemyCorpseLootContainer.prefab` at its position (copying `EntityElevationNetworkController` floor/band onto `WorldObjectElevation`), pre-configured deterministically from `EnemyLootSeed` and immediately available on an Interactable-layer trigger. Storing `CorpseLootContainerId` makes death idempotent across Host Migration, and the spawned corpse container replicates independently once without moving. Its defeat presentation keeps the body visible and may later settle into a death-animation pose; presentation state never owns or changes loot.

Players keep the same `NetworkPlayer` identity after defeat. The prefab composes `NetworkLootContainer`, `NetworkLootContainerInteractable`, prompt metadata and a dedicated layer-8 trigger alongside `PlayerLootReceiver`; the container begins empty and unavailable, and its receiver capability cannot accept transfers until the authoritative defeat handoff makes it available. `CharacterBase.ApplyDamage` reaches `PlayerCharacter.HandleDeath`, which invokes `PlayerCorpseGenerationController` in the same authoritative simulation flow. Its networked one-shot state (`Waiting`, `Processing`, `Completed`, `Failed`) captures the complete expedition ownership snapshot: normal inventory plus all eight Equipment slots — both hands of Set A and Set B, Helmet, Armor, Gloves and Boots — with each weapon unit's modifiers preserved, not collapsed by `LootId` ([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)). An equipped piece is still expedition property, so armor is lost on defeat and kept on extraction exactly like a weapon. `PlayerExpeditionLootSnapshot` exposes each slot as its own named property rather than a positional array, so no caller can mismatch them. It validates and loads the co-located unavailable container, verifies Inventory and every Equipment slot exactly, clears all ownership locations exactly once, and only then enables the container. Extraction uses the same per-unit ownership snapshot before committing to Loadout through the existing backend boundary and clears those sources only after its existing ACK; modifier validation and new backend IDs follow [Item Instances §7](ItemInstanceArchitecture.md#7-extraction-and-reservation). A load or clear failure keeps the container unavailable, rolls it back to empty when necessary, and preserves player ownership. When that compensation is complete (the player's Inventory and Equipment still equal the captured snapshot and the container is verified unavailable and empty, `PlayerCorpseGenerationRetryRule.CanRetryAfterFailure`), the controller returns from `Failed` to `Waiting` so a later Abandon can retry (FIX-53). Otherwise (a failed container rollback, foreign container content or already-touched player ownership) it stays in terminal `Failed` and never retries, so a retry can neither lose nor duplicate items. No player-corpse prefab, secondary `NetworkObject`, generated Fusion prefab registration, appearance copy, or alternate transfer route exists. `PlayerDefeatPresenter` retains the defeated player's own final pose independently of this gameplay transition; presentation has no authority over content, availability, or interaction.

The defeated player then uses the same interaction and transfer route as every
other container. There is no corpse-specific RPC, transaction, controller,
registry capability, or presentation mode. Post-clear compensation must recapture and exact-clear any remaining player ownership before
enabling the retained corpse. Capture or exact-clear failure is diagnosed and leaves the corpse
unavailable in terminal Failed state, rather than exposing duplicated units. Forced-defeat
liquidation also diagnoses capture/clear failures and publishes its loss summary only after clear.

Removing the last stack increments
the existing change sequence but does not make the container unavailable or
despawn the player.

`Assets/Prefabs/Debug/LootContainerTransferDebugHarness.prefab` can be placed manually in a graybox. In Editor or Development Build it resolves the local player through `TryGetPlayerObject`, detects nearby containers directly from colliders, reads their snapshot and invokes the public or raw debug transport methods. F8 sends a public full-stack request; F9 repeats its exact envelope; F10 reuses its sequence with a conflicting catalog index; F11 sends a different sequence while the legitimate request is in flight; and F12 queues an availability toggle that only succeeds on the peer holding State Authority and is applied by the container in `FixedUpdateNetwork`. Press F8 together with F9, F10 or F11 to guarantee both envelopes arrive before the next simulation tick. In a non-development release the class remains loadable but disables itself and performs no input or searches.

## Gem loot sources (TASK-350, as built)

**Status: as built (TASK-350, Doc 25 section 4).** The tests are written; the independent RED and GREEN run is recorded in
`odd/tasks/task-350-gem-economy.md`. What stays manual is the real drop rate over many chests and kills and a Raid in which every source
yields a gem that extracts with a backend instance.

**Profiles per source.** Gem chances are configuration, not literals in code: five `GemLootSourceProfile` assets under
`Assets/Scriptable Objects/Loot/GemLoot/` hold the chance and the family split in basis points (`GemLootProfileValues`, validated: the chance
in `0..10000` and a split that adds up to `10000`). A source references its profile in a serialized `_gemProfile` field of
`LootContainerRandomContentConfig` (chests, locked chests, coffins and enemies) or of `BreakableObject` (breakables and jars):

| Profile asset | Chance | Conventional / elemental / special | Referenced by |
| --- | --- | --- | --- |
| `GemLootProfile_CommonEnemy` | 5% | 75 / 25 / 0 | `NetworkEnemy` prefab, inherited by the ranged enemy and the three slimes |
| `GemLootProfile_EliteEnemy` | 15% | 55 / 35 / 10 | `NetworkEnemySpecter` (override on its variant) |
| `GemLootProfile_CommonContainer` | 8% | 70 / 30 / 0 | `LootContainer` and `BreakableObject` prefabs (the jar inherits it) |
| `GemLootProfile_ValuableContainer` | 20% | 55 / 45 / 0 | `LockedChest` and `CoffinLootContainer` |
| `GemLootProfile_PoiTreasure` | 45% | 45 / 35 / 20 | Nothing: the game has no POI treasure source yet, so this asset is unreferenced |

A source without a profile (a null `_gemProfile`) rolls exactly as before.

**The rule (`GemLootRules`).** Given a profile and a deterministic random source it decides the gem in this order: the chance, then the family
by the split, then the specific type uniformly inside the family (`GemCatalogRules.GetTypes`: 9 conventional, 4 elemental, 3 special), then the
size. A conventional gem takes a size by Fragmento 55%, Esquirla 30%, Gema 12% and Perfecta 3%; elemental and special gems have a single size
(Gema) and roll no size (TASK-362, Doc 25 section 4). The
result is the loot id `GEM_<TYPE>_<SIZE>` (the size is part of the loot id, section 2.1 of Item Instances). Every gem resolves independently
of the others of the same roll.

**Integration with the existing roll.** Doc 25 section 4 states that gem chances are integrated into the existing Loot Tables and are not
additional independent rolls, so the gem is an **outcome of the source's own seeded roll**, not a second roll after it.
`LootContainerContentRoller.TryRoll` gained an overload that takes the validated `GemLootSnapshot`; the older overloads delegate with a null snapshot.
The gem decision is drawn in basis points from the profile on a **salted sub-stream of the same roller** (`DeterministicRandom(seed ^
GemLootSalt)`, the pattern the Chaos Coin uses with its own salt), so the table selection draws no number the gem decision uses:

- When the gem decision fails, the roll is exactly the roll of a source without a profile: the same seed gives the same content as before.
- When it succeeds, the gem takes the place of **one** of the roll's table stacks (the last selection), or is the only stack when the roll
  had none. The stack capacity is therefore never exceeded.
- The result is deterministic for a seed; it is never recalculated after defeat, abandonment, disconnection or Host Migration, like the rest of
  the descriptor.

**Validation.** `LootContainerContentTableValidation.TryCreateSnapshot(..., gemProfile, out snapshot, out gemSnapshot, out error)` validates the
table as before and, for a source with a profile, validates the profile against the catalog (`GemLootValidation`, which resolves the catalog
index of the 43 gem definitions once into a `GemLootSnapshot`). **A table that lists a gem definition is rejected while a profile is active**,
because the gem outcome would then duplicate a table stack with a second, unprofiled gem chance; the four placeholder gem entries that TASK-343
left in the default and enemy tables were removed for that reason. `NetworkLootContainer`, `NetworkSpawnManager` (the enemy roll and the two prefab
validations) and `BreakableObject` pass the source's profile, and the spawn validation fails closed like any other table error.

**A Raid drop is a plain loot entry.** The gem is a `LootEntry(GEM_<TYPE>_<SIZE>, 1)` of the container or pickup: it has no instance id, no Origin
and no secondary effect, and none crosses the Raid, in line with the ID-free Raid boundary. The backend issues the instance, with Origin
`dungeon`, at the extraction commit, and that commit also rolls the 10% secondary of a new conventional Perfect
([Extraction](ExtractionArchitecture.md#loot-secondary-of-a-new-perfect-gem-in-the-extraction-commit-task-350)).

**Materials.** `RES_RUNE_FRAGMENT` and `RES_ATTUNEMENT_GEM` are plain table entries, not part of the gem profile. The default and enemy
tables already listed them and are unchanged for these two (Rune Fragment weight 20 and 18, Attunement Gem weight 3 and 1); the Specter table gains
`RES_ATTUNEMENT_GEM` with weight 20 of 120 and amount 1 (the Specter is the main source of the Attunement Gems that the Altar needs). Valuable containers keep the shared default
table, so they do not weight the Attunement Gem higher. **Every material rate is provisional** until Game Design replaces it with its own Loot
Tables values; they are asset values, not code.

**Effect on existing seeds.** A profiled source changes only on the seeds whose gem decision succeeds (they lose their last table stack to the
gem). Removing the four placeholder gem entries shifts the share of every other entry slightly, because the table totals changed (default 599 to
593, enemy 377 to 375); that is a table change, not a gem profile effect.

## Risks and validation

Catalogs must be identical across peers because transport indices are catalog-local. Invalid success envelopes are rejected at the transport boundary. Missing/disabled random configuration, invalid tables, weight overflow and capacity without headroom for the additional stack skip only the Loot group. A descriptor callback or initial container initialization failure triggers authoritative compensating despawn. A failure after the first valid interaction is instead a terminal `Failed` resolution and preserves an empty interactable container. Registry conflicts leave containers unavailable and therefore invalidate the production spawn instead of leaving an orphan.

Edit Mode prefab tests cover the shared root, single `NetworkObject`,
initially unavailable empty container, dedicated interaction trigger and
baked network behaviours for the base, melee and ranged player prefabs. Shared
runtime `EntityId` is verified only in Play Mode. Single Runner Play Mode tests
cover the alive-to-defeated availability transition,
generic interaction resolution, local confirmed opening, single-unit and full-stack transfer,
change-sequence refresh, persistent empty state, distance close, despawn
unregistration and shutdown cleanup. These tests do not establish multi-peer
replication or visual correctness.

Host/Client validation remains required for replicated contents and
availability, real client interaction, two clients competing for one stack,
out-of-range rejection across peers, disconnect cleanup, a second session in
the same process, and the final visual transition and pose.

Automated coverage targets initialization rules, registry atomicity, transaction order, queue/idempotency semantics and prefab composition. Host/Client placement, range, capacity, competition, availability, feedback and session cleanup still require the manual development harness flow.

## First acquisition and container opening

`NetworkLootContainerInteractable` owns the networked one-shot first-open Progress state because it is the authoritative interaction boundary. On the first valid interaction it captures whether the container currently has loot and then marks the Progress open as resolved before contributing. A non-empty chest may contribute its configured Progress reward once globally; an empty first open permanently consumes that opportunity. Later interactions still open the UI. Enemy and player corpse interactables have a zero first-open Progress reward.

An independent configurable first-open Exploration Experience reward has its
own replicated resolved flag and stable owner `ProfileId`. Every base-valid interaction may
evaluate this XP branch even after the Progress one-shot has resolved. The first current Raid
participant with a valid avatar claims ownership before its co-located ledger is resolved.
Missing ledger or rejection leaves that owner and reward pending exclusively for later retry
by the same participant; acceptance marks the XP one-shot resolved immediately. XP does not
depend on current contents, so an empty chest may grant it. XP resolution and rejection never
change the interaction result or existing Progress branch, and content transfer never changes
the owner or either one-shot. Player and enemy corpse interactables configure zero XP.

Fusion snapshots and `CopyStateFrom` preserve the XP owner and both resolved flags. Fresh
State Authority spawns clear the XP owner and flag; Host Migration restore spawns retain the
copied state without a parallel persistence or remapping path because ownership uses the
participant's stable `NetworkString<_32>` `ProfileId` rather than a `NetworkId`.

`NetworkLootContainer` additionally owns a replicated first-acquisition-eligible quantity per catalog index. Natural initial chest and enemy content begins fully eligible; exact content loaded from a defeated player and player deposits add no eligibility. A stack may mix both classes. Eligibility is always positive when stored, never exceeds total quantity and never exists without the total stack.

`LootTransferRequest` carries optional source-address metadata but no provenance payload. After source validation, `LootTransferTransaction` performs the side-effect-free `ILootFirstAcquisitionSource` query, validates `0 <= EligibleAmount <= RequestedAmount`, validates reception, then executes the existing mandatory extraction and reception commits. A successful result exposes a separate immutable `LootFirstAcquisitionResult`; every rejection exposes zero. Out-of-range provenance is an integration violation. There is no second provenance commit, yield, callback or general transaction rollback. Existing provisional initialization, corpse-loading, pickup-spawn and drop-publication flows compensate total and eligibility together when they already support compensation.

No loot transfer contributes Expedition Progress (GD 06 §6): withdrawals, deposits and every other destination contribute zero. The only Progress sources are creature defeat, first valid container open and definitive enemy-player defeat. `PlayerLootTransferNetworkController` still records the withdrawal mission contribution after both commits when the destination is its own `PlayerLootReceiver`. `PlayerLootReceiver` stores no first-acquisition eligibility. Raid ownership provenance is a separate contract described below.

Economy and progression Value are independent: `ExtractionValuePerUnit` is retained catalog data that no longer feeds the Expedition Progress quota,
`SellValuePerUnit` measures money, and `IRaidLootValueSource` provides the provisional positive Value
used only to calculate extracted-Loot Experience. Inventory total-value calculations and economic
presentation use only the sell value. The current local progression catalog assigns replaceable
placeholder values to every productive `LootId`; it does not define final balance or economy.

## Raid loot origin

Raid ownership provenance is quantified per `LootId` as `Dungeon` or `Player(RaidParticipantId)` and exists only for the current Raid. `LootEntry`, first-acquisition eligibility, economic value and persistent stash/loadout contracts remain unchanged. `LootTransferRequest` adds only ephemeral source-address metadata; logical origin buckets remain separate. Natural chests, enemies, breakables and pickups initialize Dungeon provenance; admitted loadout units initialize Player provenance from the participant's authority-assigned Raid identity.

`RaidParticipantId` is a Raid-scoped value in `1..16`; zero is invalid and reserved as the physical Dungeon origin. State Authority derives it deterministically from ordinal `ProfileId` order in the immutable frozen admission cohort, writes it once to `NetworkRaidParticipant`, and thereafter restores that value through Fusion state. Host Migration reconnect resolves the participant by its separately replicated `ProfileId`, then reuses the restored `RaidParticipantId`; it never reassigns it from `PlayerRef`, `NetworkId` or arrival order. Ordinary mid-Raid reconnect remains outside the current session contract, but deterministic re-resolution against the same frozen cohort returns the same ID. This adds no roster or process-local identity source and does not narrow the repository-wide `ProfileId` domain.

Buckets store catalog index, the logical `RaidParticipantId` itself in five bits, and positive quantity. There is no endpoint-local identity table: Dungeon is `0` and Player origins are their stable values `1..16`. Payloads therefore carry logical Raid identities directly, sort Dungeon first and then by participant value (the bucket order of every `RaidLootOriginTransfer`), and remain independent of holder, endpoint layout, `ProfileId`, `PlayerRef`, `NetworkId` and process-local caches. Fusion snapshots and `CopyStateFrom` copy bucket identities and quantities without reconstruction or fixup.

`PlayerRaidLootOriginState` belongs only to Raid `NetworkPlayer` and replicates eight Equipment origin references, not Inventory provenance. Its retained Inventory read methods delegate to `PlayerLootReceiver` slots. Inventory-only origin mutation APIs were removed; receiver joint commits cannot accidentally apply an Inventory change twice through a provenance facade. `ContainerRaidLootOriginState` remains packed and belongs to `LootContainer`, `NetworkEnemy`, and the co-located defeated-player container. `NetworkLootPickup` retains its full seventeen-origin representation for its single stack. World drops resolve and copy exactly the extracted buckets while retaining first-acquisition eligibility zero. Equipment moves one resolved unit between Inventory and its target slot. Corpse conversion and exact clear validate, load, compensate and clear quantity and provenance together.

`RaidInitialAffiliationSnapshot` projects the immutable launch participants into the same `RaidParticipantId` domain by calling the canonical `RaidParticipantIdAssignment` contract. It does not reorder profiles or derive a parallel identity mapping. `RaidLootEligibilityResolver` combines that affiliation with a complete `PlayerExpeditionLootSnapshot`: Dungeon quantities and quantities introduced by a different initial team are eligible, while the extractor's own quantities and those introduced by its initial teammates are not. The result is an immutable per-`LootId` quantity projection; no Loot bucket stores mutable eligibility.

The catalog index is eight bits and supports up to 256 catalog definitions (widened by TASK-343; the highest supported gem index in the weapon modifiers word is 254, encoded as 255; [Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)). Player Inventory accepts thirty physical stacks, not thirty aggregate item types with unlimited origin subdivisions. World containers and enemy loot containers retain their six-distinct-item gameplay capacity and packed provenance. The unavailable container co-located on `NetworkPlayer` remains the deliberate full-player-inventory exception and is the only productive prefab enabling `_supportsFullPlayerInventory`; it must preserve complete expedition ownership on defeat, including individual equipment units and modifiers. The previous aggregate representation accepted thirty item types, with dictionary ceiling thirty and packed provenance reserving `30 LootIds * (Dungeon + 16 Players) = 510` quantities. Those aggregate limits alone do not define the new individual-weapon representation; its capacity and measured budget remain the F5 check in [Item Instances §9](ItemInstanceArchitecture.md#9-open-points-to-confirm-during-implementation). Inventory instead represents only the origins and quantities actually occupying its thirty slots; pickups retain seventeen origins and Equipment retains eight origin references.

### Woven sizing and validation status

Unity/Fusion measurements after the storage migration reported **61 words for `PlayerLootReceiver`, 2 for `PlayerRaidLootOriginState`, and 1557 for the complete player**, excluding the invariant 21-word `NetworkTransform`/TRSP contribution. That is 327 fewer words than the historical all-packed 1884-word player layout. The co-located corpse container remains unchanged. `RaidLootOriginWordCountTests.ProductivePrefab_UsesMeasuredCompactBudget` retains the approved 1884-word ceiling and requires reduction without guessing a new exact total. These measurements precede the later addressed-action extension and must be rechecked when replicated layout changes.

The same regression run failed the existing endpoint budgets: `LootContainer` measured 1159 words against expected 983 (ceiling 1025), `NetworkEnemy` 1219 against 1007 (ceiling 1055), and `NetworkLootPickup` 23 against 22 (ceiling 192). Later utility cooldown retention across containers (`TASK-265`) adds two `[Networked] TickTimer` words (`RuneCompassCooldown` and `ArcaneDetectorCooldown`) to `NetworkLootContainer`. These expectations and ceilings were not raised to make the tests pass. Their discrepancy remains unresolved; no baseline Unity execution is claimed. Measurements use baked gameplay behaviours and exclude Fusion's invariant 21-word `NetworkTransform`/TRSP contribution. Those historical measurements predate instance transport. Per-unit weapon modifiers must also survive `CopyStateFrom`; F5 remeasures the network budgets under [Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport), rather than treating these old sizes as the new layout.

Focused receiver PlayMode coverage includes stack partitioning, exact-origin isolation, physical capacity, competing multi-origin transfers, aggregate transport limits, atomic admission, detached snapshots, exact clear and PlayerFirst consumption selection. Behavior-state copy coverage compares all thirty slot values, including a leading hole and partial stack, before and after copy and receiver `Spawned()` replay. This is not proof of real multi-process Host Migration.

### Consumption selection order

Quantity resolution from a mixed-origin stack has a selection order separate from the canonical bucket order. Legacy unaddressed drop, transfer and equip select Dungeon first by default. Addressed actions use only their selected slot's origin and do not apply an aggregate selection order. Authoritative consumption (`PlayerConsumableNetworkController.ProcessAuthoritativeConsume`, whether requested from the Inventory or a Quick Slot) uses `RaidLootOriginSelectionOrder.PlayerFirst`: Player origins by participant value are spent before Dungeon units, as the Game Design requires. The selected buckets are re-sorted canonically before the transfer is built, so `RaidLootOriginTransfer` validation and `TryRemove` are unchanged. The order is evaluated only on State Authority.

### Runner-scoped unit traceability (`RaidLootTraceabilityLedger`, US-102 / TASK-383)

While `LootInventorySlot` and Fusion networked origin state remain unchanged to preserve `CON_E_005`/`CON_E_006` and snapshot/RPC budgets, State Authority maintains the non-networked, runner-scoped `RaidLootTraceabilityLedger` across every Raid loot interaction:

- **Natural spawns and write-once acquisition:** Natural chest contents (`NetworkLootContainer.TryCommitNaturalContent`) and natural/breakable ground pickups (`NetworkLootPickup.InitializeAuthoritativeState`) initialize unacquired Dungeon records. The first player extraction or pickup (`LootTransferTransaction`, `NetworkLootPickup.Interact`, `PlayerWeaponEquipmentNetworkController`) stamps `origin = "dungeon"`, `acquisitionRunId = RaidGenerationId`, and `acquiredByPlayerId = Character._id` (`ProfileId`) once; subsequent drops (`PlayerLootDropNetworkController`), teammate pickups, chest deposits, equip/unequip moves, and corpse loot conversions (`PlayerCorpseGenerationController`) conserve the original acquirer and run without overwriting them.
- **Mixed-stack priority and in-raid socketing:** `RaidLootTraceabilityLedger` merges compatible stackable lots and consumes/transfers units in Doc 07 §6 3-tier FIFO order (`hasBeenExtracted` first, then Town unextracted, then Dungeon unextracted). Socketing a loose gem at a Raid altar (`PlayerLootReceiver.ProcessSocketRequest`) consumes the gem lot and attaches its independent `LootTraceability` to the target equipment socket.
- **Host Migration fail-closed:** `HostMigrationLifecycleController.OnHostMigration` resets the ledger (`ResetForHostMigration`), failing closed to `town` on any subsequent extraction without carried traceability proof (same boundary as `FIX-104`).
