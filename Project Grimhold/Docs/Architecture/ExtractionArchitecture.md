# Extraction Architecture

## Context and status

The authoritative extraction core owns zones, the player extraction process and terminal gameplay restrictions. The local HUD and replicated player visuals project only its confirmed state. The core does not despawn the player, create rewards, persist loot, close the session, or depend on UI, animation, audio or VFX.

## Sources of truth

| Concern | Owner | Representation |
| --- | --- | --- |
| Stable balance & capacity | `ExtractionConfig` | Immutable `ScriptableObject` (`SoloProgressQuota`, `DuoProgressQuota`, `MaxTeamsPerRaid`) |
| Team launch identity & roster | `RaidTeamRoster` | Pure C# immutable projection of frozen cohort (`RaidTeamId`, initial team sizes 1-2) |
| Team progress & quota | `TeamExtractionProgress` | `[Networked, Capacity(RaidSessionRules.MaxTeams)]` on `NetworkMatchController` |
| Producer forwarder | `PlayerExtractionProgressController` | Implements `IExtractionProgressReceiver/Reader`, forwards to team progress |
| Zone identity & geometry | `ExtractionZone` | `EntityId` derived from `NetworkObject`, serialized `Collider2D` |
| Zone availability | `ExtractionZone` | Private `[Networked] NetworkBool`, exposed as `bool` |
| Team sanctuary assignment | `ExtractionSanctuaryAssignmentService` | Runner-local deterministic assignment by `RaidTeamId` |
| Team sanctuary ritual | `ExtractionSanctuary` | `[Networked, Capacity(RaidSessionRules.MaxTeams)]` slots `{TeamId, RitualState, RitualTimer}`, one per assigned team (several teams may share a Sanctuary) |
| Team countdown coordination | `TeamExtractionCoordinator` | `NetworkBehaviour` (order 115) on `NetworkMatchController`, slots by `RaidTeamId` |
| Individual player outcome | `PlayerExtractionController` | Individual terminal `ExtractionState.Extracted`, restrictions, loot saver hooks |
| Death & Downed state | `ICharacter` / `PlayerCharacter` | `IsAlive`; Downed counts as alive for extraction |
| Pending extracted ownership | `NetworkPlayer` Raid loot states | Inventory, Equipment and Raid provenance retained until persistence ACK |

`EntityRegistry` is runner-scoped and stores zone and participant capabilities independently from character, damage, interaction, collider and loot capabilities. Every peer registers its local instances. Registration grants discovery only; it never grants authority to mutate gameplay. Conflicts are rejected and unregistration removes only the expected instance.

## Responsibilities and flow

`ExtractionZone` owns identity, exact geometry, candidate detection and availability. It does not read `ExtractionConfig`, own a timer, write player state, block controls, change inventory, cancel or complete a process, or despawn a player.

`PlayerExtractionController` owns the individual state machine, active zone, timer, cancellation and completion consequences. Its `ValidationPoint` is the authoritative point used by both zone entry and continuation checks.

```text
authoritative movement, damage, interaction, loot, projectiles and AI
    -> ExtractionZone (execution order 100)
    -> PlayerExtractionController (execution order 110)
```

Enemy AI keeps its existing execution orders. Movement and all ordinary gameplay for the tick therefore finish before extraction reads the final authoritative position and state. A zone may request a start before the participant controller runs in the same tick. The controller evaluates zone existence, availability, vitality and geometry before timer expiry, so loss of required presence or eligibility takes precedence over timer expiry.

An operation legitimately processed while the player was still `InProgress` is not rolled back if extraction completes later in that tick. Once `State` is written as `Extracted`, later operations cannot mutate gameplay; from the next tick all owner validations observe the terminal state or the disabled control APIs.

## Geometry and occupancy

Entry always uses `ContainsExact(ValidationPoint)`. Continuation uses `ContainsWithTolerance(ValidationPoint, BoundaryTolerance)`. Geometry rejects non-finite points, invalid tolerances, and disabled or incorrectly composed colliders. Exact containment uses the concrete collider and tolerant continuation uses `ClosestPoint`.

The zone runs one reusable non-alloc broadphase buffer filtered to the `Character` layer, resolves collider identities through `EntityRegistry`, deduplicates by `EntityId`, and performs a narrowphase check against each participant's validation point. The local occupant set is auxiliary: it deduplicates candidates and identifies possible exact-volume exits, but it is not authoritative process state.

On a complete scan the zone may request start for every exactly present participant. `TryBeginExtraction` is idempotent through the participant state check. An exact-volume exit only calls `NotifyExtractionZoneExit`; the participant resolves the active zone again and applies the same tolerant continuation policy used by its tick revalidation.

If the broadphase fills its buffer, the scan is incomplete: it creates no starts, infers no exits and does not replace the confirmed occupant set. One diagnostic is emitted per saturation episode. The participant controller still resolves and revalidates its active zone directly every tick, so saturation cannot preserve an invalid process.

An unavailable zone requests no starts and does not modify participants. Active participants observe unavailability through their own tick revalidation and cancel. Re-enabling permits starts on the next complete scan.

## Player process

Start requires State Authority, complete prefab composition, a valid configuration, a valid participant identity and registration, `State == None`, a registered available zone, exact containment, and an eligible living participant (Active or Downed). A second or overlapping zone cannot replace an active process.

Additionally, a participant must be `Connected` to initiate or complete extraction (the connectivity gate). A disconnected participant cannot start or continue extraction, and any active extraction process is cancelled upon disconnection.

Team composition considers any `Raiding` member (Active or Downed), regardless of connectivity, as an active member (see `RaidConnectivityContinuityArchitecture.md`). Team extraction mechanics, shared quota, team sanctuary assignment, and team countdown coordination are coordinated authoritatively per team via `TeamExtractionProgress`, `TeamExtractionCoordinator`, `RaidTeamRoster`, and `ExtractionSanctuary` team slots.

While `InProgress`, evaluation order is:

1. Resolve the active zone.
2. Validate availability.
3. Validate vitality; Downed is not definitive defeat.
4. Validate continued presence using the configured boundary tolerance.
5. Evaluate timer expiration.

Cancellation writes `None`, invalidates `ActiveZoneId` and clears the timer. An exit notification from a non-active zone is ignored. Leaving the required area cancels the countdown; zone loss and unavailability are also authoritative cancellation causes. Damage and enemy presence are not cancellation conditions.

Completion writes `Extracted` first, preserves the completing zone identity, clears the timer and applies movement and attack restrictions through `TrySetControlEnabled(false)` and `TrySetAttackEnabled(false)`. These calls are reapplied idempotently while terminal. Player movement and combat retain only their existing enabled, vitality, cooldown and input rules; they do not depend on extraction types.

`TryGetProgress(out ExtractionCountdownSnapshot)` is side-effect free. The contract was renamed from
`ExtractionProgressSnapshot` when individual quota progress was introduced, to distinguish the zone countdown from the individual quota snapshot:

- `None`: valid, zero time and zero progress.
- `InProgress`: valid only when runner, configuration, running timer and remaining time are available; no value is invented otherwise.
- `Extracted`: valid, zero remaining time, progress one, and the completing zone identity preserved.

Duration, remaining time and percentage are derived and are not networked. Presentation must consume this query and must not run a parallel local clock.

## Terminal gameplay restrictions

`Extracted` is terminal and does not mean dead. `PlayerCharacter.CanReceiveDamage` returns false while extracted, while `ICharacter.IsAlive`, health and inventory remain unchanged.

Interaction, loot transfer and world drop revalidate extraction inside their authoritative owner protocols. Interaction records `InteractorUnavailable`, advances `InteractionSequence`, sends the normal directed confirmation and publishes it during `Render` without querying or invoking an interactable. Transfer and drop return their `PlayerUnavailable` reasons through normal confirmations so pending state and `HasRequestInFlight` are released; Take All follows its existing success/rejection continuation policy.

Enemy AI has no extraction dependency. `EnemyMovementAIController` owns one atomic target reference whose canonical identity is `EntityId` and whose `Transform` is only a cache. Acquisition and maintenance resolve `ICharacter` and `IDamageable` for that identity and require `IsAlive && CanReceiveDamage`. Invalidating an expected identity clears identity, transform, pursuit and attack flags together, allowing the existing FSM to leave `Chase` or `Attack`. `EnemyCombatAIController` repeats the same registry-backed validation before committing an attack and immediately before executing pending damage. Existing projectiles continue simulation, but impact resolution rejects an unavailable damage target.

## Extraction presentation boundary

`RaidHudPresenter` is bound only to the Input Authority player's `PlayerExtractionController`. It reads `TryGetProgress` during presentation updates and renders the confirmed local countdown, a one-shot cancellation message, or the terminal `Extracted` label in the ritual/extraction status section of the HUD (`RaidHudView.ExtractionText`, inside `RitualBlock` of `RaidRightPanel`). It does not start, cancel or complete extraction and does not maintain a gameplay timer. The cancellation message uses an unscaled presentation-only duration.

`PlayerExtractionPresenter` observes the replicated `ExtractionState` on every peer. When the state is `Extracted`, it hides only the serialized `Body` and `CombatVisuals` roots. The NetworkObject, colliders, camera, HUD, interaction and authoritative gameplay components remain active. Disabling the presenter restores its serialized visual state; re-enabling it reapplies the terminal visual from the current confirmed state.

`ExtractionZone` is simulation-only; the co-located Sanctuary owns the Off/On world presentation
described under “Ritual presentation boundary”, with no availability or state color tints. This presentation boundary does not add world-space UI, audio, particles, a second extraction clock or another networked state source.

## Lifecycle and validation

Zones clear overlap buffers' logical sets, occupant state and saturation diagnostics during despawn and destroy. Participants and zones unregister only their expected capabilities. Destroying the runner destroys its registry, preventing state from leaking into a later session.

Automated coverage should include configuration and geometry boundaries, progress semantics, registry composition/conflicts, atomic enemy target invalidation, owner-protocol rejection, exact entry versus tolerant continuation, saturation behavior, authority, terminality and lifecycle. Fusion availability, timing, overlapping zones, independent players, despawn and clean-session behavior require runner tests plus the documented Host/Client manual checklist when no automated multi-runner harness proves them.

## Extraction ownership snapshot

`PlayerExpeditionLootSnapshot` captures Inventory, each of the eight Equipment slots, per-unit
weapon modifiers, Inventory origin buckets, each Equipment origin and aggregate quantity/origin
projections. It validates duplicate buckets, positive quantities, overflow and exact per-LootId
equality before exposing a snapshot; equipment units must not collapse into a template aggregate.
Raid Inventory, Equipment, pickups, containers and corpses preserve modifiers, never backend
instance IDs ([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)). Persistent result
items are `{ lootId, amount, modifiers? }`, with `amount = 1` for equipment; from inventory schema 7 a
stackable result item also carries `origin` and `expeditionId`. **Owner decision S16 (2026-12-08, Sprint 21
FIX-104) reverses "Raid provenance never enters stash or backend storage" for stackables:** the backend persists
`origin` (`town`/`dungeon`) and `expeditionId` on every stackable entry, so CON_E_005/CON_E_006 (Doc 12.1)
survive hydration. Persisted equipment instances still carry no provenance, and a gem instance carries only its
Town/backend `origin`, assigned on commit
([Item Instances §§2, 7](ItemInstanceArchitecture.md#7-extraction-and-reservation)). Stacks of different
provenance never merge, which deviates from Doc 16 INV-AC-02 and matches the Unity
`ProfileInventoryRules.CanMerge`. The wire contract, the canonical expedition id (the backend `raidId`, equal
to the Unity `RaidGenerationId`), the schema 7 / protocol 7 gate and the commit-time reconciliation against the
admitted reservation (units carried in keep their admitted provenance and are never re-stamped; whatever the
authoritative result cannot prove is `town`) are in
[Loot provenance (schema 7)](LocalPlayerPersistenceArchitecture.md#loot-provenance-schema-7). Per-unit
`acquiredBy` (Doc 12.1 section 6) is a separate follow-up.

When a participant becomes `Extracted`, State Authority's `PlayerExtractionLootSaver` retains the
authoritative ownership snapshot while the commit remains unconfirmed. Inventory, Equipment,
weapon modifiers, logical Raid participant origins and every bucket stay in Fusion state until
Input Authority ACKs the idempotent persistent commit. The local durable snapshot is only a
verified projection. A snapshot may contain up to 38 entries: thirty Inventory slots plus eight
Equipment slots; the catalog's index range is independent of this ownership bound.

Town placement uses the [persistent physical-slot model](LocalPlayerPersistenceArchitecture.md#stash-capacity-admission),
not Raid addresses. `AuthoritativeExtractionResult.items`, the RPC payload and
`PendingExtractionCommit` retain each equipment unit's modifiers; only non-equipment aggregates
by `lootId`. Equipment remains separate. The backend validates modifiers against the template
rules and catalog gem set, never regenerates seeds, and issues a new backend instance ID for
every equipment unit and every gem unit on commit. Each extracted gem takes the Origin of an
equivalent reserved gem, else `dungeon` (*provisional*)
([Item Instances §7](ItemInstanceArchitecture.md#7-extraction-and-reservation)).

Since TASK-344 T6a-5 the commit is two RPCs, `RPC_StageExtractionUnitsOnInputAuthority` (every equipment unit, plain ones included, and the eight slot records, each with its two-word record) and `RPC_CommitExtractionOnInputAuthority` (the non-equipment aggregates, the eight slot indices, a count and a digest), paired on `resultSequence` by Input Authority; no equipment is an aggregate any more. `ExtractionPayloadBuilder` derives the stash items and the prepared equipment from those arrays, and the State Authority publish and the Input Authority local commit both use it, so they always agree on the unit set. A staged unit with a non-zero record becomes an ID-less `EquipmentInstance` (weapon scaling and sockets, shield sockets, armor level and sockets by the template kind); a zero record is a plain unit. Input Authority validates every record against its template and catalog before committing. Both RPCs are bounded by slot counts (about 440 and 312 bytes at the worst case, computed in `WeaponInstanceGenerationDefaultsTests`). The details are in "T6a-5 as built" below.
`POST /character/raid/extraction-result` is always sent in the ID-free instance form (equipment
`{ lootId, amount: 1, modifiers? }`, slots `null | { lootId, modifiers? }`, including both off-hand
slots) and is therefore valid only for recipients on the v3 inventory schema (the pre-migration
string slot form is not produced; migration precedes rollout); the commit bodies stay quantity-only and merge units of one template because the backend
reads the stored result, not the commit items. The Results loot summary remains presentation-only
and aggregate.

For a new commit, `ExtractionCommitService` rejects a non-empty Loadout (`409 LOADOUT_NOT_EMPTY`)
and applies v3 reception: equipment takes one free slot per unit and never merges; non-equipment
uses the lowest matching in-capacity stack, otherwise the lowest free slot below capacity.
Starting empty therefore produces slots `0..n-1`, without restoring Raid holes, provenance or old
instance IDs and without changing Stash. A payload needing more than 30 occupied Loadout slots
rejects `409 INVENTORY_FULL` **before claiming the authoritative result**, leaving the result
unconsumed and the character unchanged; it is never truncated. Producer ingest separately caps
item entries at 30 (`422 EXCEEDS_INVENTORY_CAPACITY`).
`LocalProfileStore.TryCommitExtraction` also requires an empty Loadout and validates final capacity
without merging equipment. Town `StackMax` remains deferred only for non-equipment; adding capped
Town stacks requires renewed amount/capacity validation. Stored extraction results migrate under
[Item Instances §4.2](ItemInstanceArchitecture.md#42-migration-v2--v3); only Town destination entries
acquire persistent slots and IDs.

On Host Migration restore, Fusion `CopyStateFrom` restores weapon modifiers, `RaidParticipantId` values, bucket identities and quantities together ([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)). `Spawned()` recaptures the pending projection from that restored authoritative state when the participant is still `Extracted` and unconfirmed; it does not rebuild or reassign identities.

Before sending the persistent payload, State Authority projects initial affiliation, eligibility,
eligible Value and candidate extracted-Loot Experience from the retained snapshot. The participant
stores that candidate durably for the matching `ResultSequence`; it is not provisional Experience
until confirmed extraction lets the ledger resolve it. Preparation failure retains ownership and
retries without starting persistence.

In the same preparation step State Authority publishes the Results loot summary on the participant
(`ResultsLootKind.Extracted`). Its grid contains only the quantities classified as eligible by the
same Raid origin resolution that feeds the Experience candidate: Dungeon origin plus players of another
initial team. Loot that left Town with the player, or came from a teammate, is omitted, and the
displayed total Value matches the eligible Value of the candidate. Publication is write-once and
presentation-only: a failure is reported but never blocks or retries the extraction transaction. Equipment is listed piece
by piece (see "Results loot grid" in the socketed-units subsection below): an eligible quantity of N pieces of one template is N
entries of amount 1.

The authoritative phases are `AwaitingExperiencePreparation -> AwaitingPersistenceAck ->
ExtractedLootPending -> ProgressionPending -> Complete`. A valid ACK exact-clears ownership and
enters `ExtractedLootPending`. Ledger success, the same sequence already resolved, or a valid zero
award advances; a real failure remains retryable and cannot freeze Progression. After
`ProgressionPending`, retries execute only TASK-110. Resolver `Success` or `AlreadyCommitted`
completes the authoritative Raid calculation; Input Authority must then durably commit and ACK
the matching progression receipt before Return is permitted. Fusion restoration resumes the
stored phase, candidate, resolver result and ACK without recalculation.

State Authority paces preparation with the same one-second retry interval as the dispatch (FIX-30): a
preparation that keeps failing is attempted, and logged, once per interval instead of once per tick.

Before publication/persistence, State Authority calls
`PlayerExpeditionProgressionResolver.TryPrepareExtractionProgression` for the matching participant
result sequence. Once per participation it combines the authoritative ledger with the stored
extracted-Loot candidate and calls the resolver's pure `TryCalculateProgression`, using only its
admitted baseline. Missing/invalid inputs keep preparation pending; neither peer falls back to an
application Store or a loot-only award.

Preparation reuses the resolver's existing replicated outcome, retention, consolidated XP and
resulting level/XP fields. Positive resulting level is the write-last preparation marker;
`Committed` stays false, so no public committed Results are exposed early. No networked fields
are added to either avatar or resolver. Fusion state copy restores the prepared values; retries
read them rather than calculating again. `PlayerExtractionLootSaver` keeps only local copies.
Publication reads that projection; the State-Authority-to-Input-Authority commit RPC carries the
exact same values, so client ledger replication timing cannot change the local commit. The extra
RPC values are 20 bytes and are confirmed terminal state, not predicted rewards. Existing
persistence ACK, loot clearing and subsequent ledger/finalization ordering remain unchanged:
after the ACK applies the same candidate to the ledger, extraction finalization consumes the
prepared resolution/application without recalculating the award, validates the confirmed candidate,
freezes the ledger and publishes `Committed`. Other outcomes retain their existing calculation.

### Socketed units in the extraction commit (TASK-344 T6a, as built)

**Status: as built (TASK-344 T6a): the unit-staging and commit RPCs, the builder, the capture and the result body are built (TASK-344 T6a-5, see "T6a-5 as built" at the end of this subsection); the Results loot grid lists equipment piece by piece (TASK-344 T6a-5b, see "Results loot grid" below).** The record layout and the other Raid transport points are in [Item Instances, section 6.4](ItemInstanceArchitecture.md#64-raid-transport-of-gem-sockets-on-every-piece-task-344-t6a-as-built).

**Problem.** `RPC_CommitExtractionOnInputAuthority` carries per-unit modifiers only for weapons (`modifiedIndices` and
`modifiedPacked`, one word each, plus four hand words), and `ExtractionPayloadBuilder.TryResolve` accepts a packed word only for
a weapon template. A socketed shield or armor piece, or a weapon with three or four sockets, would come back plain or be
refused, and an upgraded armor piece already comes back at level 0 (the TASK-303 gap, fixed here by carrying the level in the
record). The worst case of the current shape is about 420 bytes (test bound 480, project figure for Fusion's RPC limit 512,
*unverified* against Fusion documentation); a record of two words per unit plus eight slot records does not fit the same
RPC: about 590 bytes with the same catalog assumptions.
The same-catalog assumption is now enforced by AppVersion segregation (`SessionLifecycleAndSpawning.md`, section 11).

**Contract.**

- No equipment aggregates or stacks (user decision 2026-12-02, "ningun tipo de equipamiento tiene que apilarse"). The staged
  unit set is every equipment unit in the backpack, of every kind, plain ones included, each with its own catalog index and
  record (a plain unit stages the zero record), plus the record of each of the eight equipment slots (zero for an empty slot). No
  equipment unit is implied by an aggregate amount any more, and the aggregate arrays hold only non-equipment items (resources,
  consumables, gems, utilities), which keep their stacks. The 30-unit bound is unchanged.
- The commit becomes two reliable RPCs, both State Authority to Input Authority, both carrying the same `resultSequence`:
  - `RPC_StageExtractionUnitsOnInputAuthority(resultSequence, unitCatalogIndices[<=30], unitWords[<=60], slotWords[16])`:
    one catalog index and two record words per backpack equipment unit, and two record words per equipment slot in the existing
    slot order. At most 107 ints (1 + 30 + 60 + 16), about 430 bytes.
  - `RPC_CommitExtractionOnInputAuthority`: the aggregates of non-equipment items, the eight slot catalog indices and the
    progression values, without `modifiedIndices`, `modifiedPacked` and the four hand words; it adds `stagedUnitCount` and
    `stagedDigest` (an int hash of the staged arrays). At most 30 aggregate entries (a non-equipment type needs a backpack slot),
    so at most 83 ints (2 x 30 + 8 slot indices + 13 fixed + 2), about 330 bytes.
  - Both bounds follow from the slot counts, not from the catalog, and the backpack slots are shared: staged units plus
    non-equipment types never exceed 30, so one payload is at its worst only while the other is nearly empty.
  - Size verdict under the no-stacking rule: the two-RPC split still fits the 480-byte test bound (about 430 and about 330 bytes,
    margins of about 50 and 150 bytes; 80 and 180 against the 512 project figure). A single RPC would not: with every backpack slot
    an equipment unit it needs about 128 ints, about 510 bytes, at or over the 512 limit. *Unverified*: Fusion's per-array overhead
    (three arrays in the staging RPC) and whether two reliable RPCs of one object arrive in order; the design does not assume
    either. Contingency if the measured overhead eats the staging margin: split the staging into two chunks of at most 15 units,
    extending the pairing below with `chunkIndex` and `chunkCount`; no other change.
- Pairing and validation on Input Authority, before any local commit: process a pair only when both halves for the same
  `resultSequence` are present, `stagedUnitCount` equals the staged unit count and `stagedDigest` matches; every staged catalog
  index is an equipment template and no aggregate entry names an equipment template; every record decodes against its template
  with the rules of Item Instances section 6.4; a slot record is non-zero only for an occupied slot. A newer complete pair for the
  same sequence replaces a partial or older one. A failure sets `ExtractionLootSaveStatus.PersistenceFailed`, retains ownership
  and follows the existing retry path (State Authority re-dispatches both halves); nothing is truncated.
- One builder serves both authorities. `ExtractionPayloadBuilder.TryBuildItems` and `TryBuildPrepared` take the staged arrays;
  every staged unit becomes an ID-less `EquipmentInstance` or a plain equipment item (a zero record is a plain unit, no longer
  "the aggregate amount minus the modified units"), with `Modifiers` for a weapon, `GemSockets` for a shield or armor piece and
  `ArmorUpgradeLevel` for an armor piece, the kind coming from the template; non-equipment stays aggregated. `TryResolve` no
  longer requires a weapon template or a non-zero word: it resolves by kind.
- Result body: `POST /character/raid/extraction-result` keeps its shape: equipment `{ lootId, amount: 1, modifiers? }` with the
  schema 5 Raid result forms of Item Instances section 4.8: weapon `{ primary?, secondary?, gemSocketCount, gems }` (0 to 4
  sockets), shield `{ gemSocketCount, gems }`, armor `{ upgradeLevel, gemSocketCount, gems }` with the `upgradeLevel` (0..3) carried
  through the Raid (decided 2026-12-02; an armor piece with a level and no sockets is the section 4.4 form `{ upgradeLevel }`,
  valid for owners below schema 5), `gems` holding socketable `lootId` strings or `null`. Canonical zero form per Item Instances
  section 4.8: a Helmet, Armor, Gloves or Boots piece with no sockets omits both socket fields, a shield with no sockets has no
  `modifiers`, and a weapon keeps `gemSocketCount: 0` as today. Only the new forms (any socket on a non-weapon piece, a weapon with
  more than two sockets) require an owner on schema 5; otherwise the backend answers `400 INVALID_INVENTORY` before claiming the
  result. A weapon with up to two sockets and a piece with no sockets keep the pre-5 contract and stay valid for an owner on
  schema 3 or 4, as today. The backend validators already accept all of these (`validateResultItems`, `validateResultEquipment`).
- Ownership snapshot: `PlayerExpeditionLootSnapshot` lists `ExpeditionEquipmentUnit` entries for every equipment unit (backpack
  slots, then the eight equipment slots), plain ones included, in place of `ModifiedWeaponUnits`; its `Combined` aggregate keeps
  only non-equipment items. The exact-clear checks compare the full record, so a socket changed between snapshot and ACK keeps
  ownership instead of clearing it. The 38-entry bound is unchanged.
- Results loot grid (**built**, TASK-344 T6a-5b; user decision 2026-12-02, "Sí, pieza por pieza"): the Results screen lists
  equipment one entry per piece and never as an aggregate, for the extracted summary and for the lost summary and the Town loss
  notice. Non-equipment keeps one entry per `LootId` with its amount. As built (paths under `Project Grimhold/Assets/Scripts`):
  - Entry and builder: an equipment entry always has amount 1 and the same `LootId` repeats for equipment only
    (`Progression/RaidResultsLootEntry.cs`, `RaidResultsLootSummaryBuilder.cs`). `TryBuildExtracted` and `TryBuildLost` take an
    equipment rule (`Func<LootId, bool>`, built by `CreateEquipmentPredicate` from the snapshot's `EquipmentUnits` and, for the
    lost path, the loot catalog); a template selected by it with an eligible or carried quantity of N gives N entries, and a
    `LootEntry` flagged as an equipment unit is equipment with no rule. The duplicate rule still rejects a repeated `LootId` of
    non-equipment. An expansion beyond `MaximumEntries` (38) is rejected before it is built. The eligibility count is by Raid
    origin and does not say which physical piece is eligible, so the grid shows the template name and icon per entry, no
    sockets and no level. The total Value is unchanged (each piece adds the per-unit Value once, as the aggregate did).
  - Carrier, no Fusion word added: `NetworkRaidParticipant.ResultsLootAmounts` stays a `NetworkDictionary<int, int>` of capacity
    `PlayerExtractionLootSaver.MaximumSnapshotEntries` (38) and its key is now `(unitOrdinal << 8) | catalogIndex`
    (`Progression/RaidResultsLootWire.cs`). The ordinal is 0 for an entry that is alone for its template and 0, 1, 2, ... for the
    pieces of a template that repeats; a repeated template holds single units only, so a repeated stack stays a duplicate. The
    decoder rejects a negative or repeated key, an ordinal gap and a repeated stack, and lists the pieces of one template
    together by catalog index whatever order the dictionary enumerates. The 38 bound is proven by a test
    (`RaidResultsLootWireTests.ResultsEntryBound_EqualsTheRaidSlotsAndTheReplicatedDictionaryCapacity`): each entry is a
    non-equipment type or one equipment piece and occupies one of the 30 Raid inventory slots or one of the 8 equipment slots.
    The catalog index must stay below 256 (the Raid origin catalog index width); the encoder rejects a larger one.
  - Loss notice: `Networking/RaidLossNotice.cs` is an in-memory `RaidLossNoticeSlot`, so it needed no versioned decode.
    `FoldByLootId` folds non-equipment only; every equipment unit, or legacy stack of a template the catalog classifies as
    equipment, stays separate and is listed piece by piece. `TownRaidLossNoticePresentation` prints one line per entry and adds
    "x{amount}" only above 1, so three identical pieces are three lines with no "x".
  - Presentation: `RaidMenuView.PresentResultsLootSlots` already fills one slot per entry and `RaidResultLootSlotView` shows the
    amount label only above 1, so neither changed; a PlayMode test drives the real carrier and the view.
- Backend result: equipment is already one amount-1 entry per unit and never aggregated (`validateResultItems`; see
  "No equipment stacking in the Raid" in Item Instances section 6.4); the Raid side now produces exactly that, with no implied units.
- Signed legacy encoding: `sortedItems` (`lootId:amount`, sorted) in the canonical string below can merge entries of one
  `lootId`; how per-unit equipment enters it stays the unresolved question already noted there. This contract does not change it.
- Local durability: `PendingExtractionCommit` stores `ItemData` and `PreparedEquipmentData`, not packed words; it must keep
  non-weapon sockets through its round trip (covered by the schema 5 persistence tests, extended in the implementation).
- Gem Origin on commit is the rule of Item Instances section 7: the reservation pools already read `instance.modifiers.gems` of
  any piece, with cross-class fallback. A gem socketed in the Dungeon returns with the Origin of an equivalent reserved gem,
  otherwise `"dungeon"`; it never keeps its Raid provenance or its backend id. A socketed gem is not Raid XP eligible and carries
  no per-socket origin (decided 2026-12-02), as for weapon gems today. The split into the two RPCs above was approved by the
  orchestrator on 2026-12-02. The Doc 25 contradictions on Origin and `InstanceID` stay open for Game Design (Item Instances
  section 6.4).
- Host Migration: State Authority recaptures the pending projection from the restored state and dispatches both halves again;
  the Input Authority staging buffer is local, never networked, and is discarded and rebuilt.
- Replacing the worst-case test: the bound of `ExtractionRpc_WorstCasePayloadStaysBelowTheRpcLimit` is recomputed for both RPCs
  from the slot counts and each must stay under 480 bytes, including the case of 30 backpack equipment units and the case of 30
non-equipment types.

**T6a-5 as built (extraction transport).** The commit is two reliable RPCs, both State Authority to Input Authority, and every
equipment piece, plain ones included, travels as its own staged unit. Paths are under `Project Grimhold/Assets/Scripts`.

- *Transport.* `PlayerExtractionLootSaver.RPC_StageExtractionUnitsOnInputAuthority(resultSequence, unitCatalogIndices[<=30],
  unitWords[<=60], slotWords[16])` carries one catalog index and two record words per backpack equipment unit and two record words
  per equipment slot (`ExtractionPayloadBuilder.SlotOrder`: set A main hand, set B main hand, helmet, armor, gloves, boots, set A
  off hand, set B off hand). `RPC_CommitExtractionOnInputAuthority(resultSequence, catalogIndices[<=30], amounts[<=30], eight slot
  catalog indices, stagedUnitCount, stagedDigest, consolidatedExperience, resultingLevel, resultingExperience)` carries only
  non-equipment aggregates. `modifiedIndices`, `modifiedPacked` and the four hand words are gone. State Authority sends both halves
  on every retry (`DispatchCommitExtractionRpc`).
- *Size, computed from the real parameter list of each RPC* (`WeaponInstanceGenerationDefaultsTests`: reflection on the two RPC
  methods, array bounds from slot counts, 4 bytes of length header per array, an unverified Fusion assumption): the stage is 440
  bytes at the worst case, the commit 312 bytes, each under the 480-byte test bound (512 is the unverified project figure for
  Fusion's RPC limit). Neither bound depends on the catalog size any more. Adding a parameter or an array to either RPC without a
  bound in that test fails it.
- *Pairing* (`ExtractionPayloadBuilder.TryPair`, pure and tested without Fusion). Input Authority keeps at most one stage and one
  commit in local, never networked buffers, separate from the pending fields that State Authority prepares (the Host that extracts
  its own avatar runs both RPCs on the same component). It never assumes an arrival order. Three outcomes: `Incomplete` (one half has
  not arrived: nothing is built, nothing fails, the retry re-sends both halves), `Rejected` (the halves disagree on the result
  sequence, `stagedUnitCount` or `stagedDigest`, a unit or slot record does not decode for its template, a staged index is not an
  equipment template, an aggregate names an equipment template, a slot record is non-zero for an empty slot, or the staged units and
  the aggregate types exceed the thirty backpack slots) and `Paired`. A rejection sets `ExtractionLootSaveStatus.PersistenceFailed`,
  logs one error per cause and commits nothing; ownership stays with State Authority and the existing retry path continues. A half
  of an older result sequence is dropped when a newer one arrives, and a stale half is ignored.
- *Repeated extraction* (FIX-27). Input Authority checks each half before validating or buffering it. A half of a result sequence
  that State Authority already confirmed is dropped silently: `LocalSaveStatus` stays `Committed` and Results shows no error. A half
  of an extraction this peer committed but State Authority has not confirmed yet is not processed again; its commit half only sends
  the ACK again, because State Authority resends until it accepts one. The RPC signatures are unchanged.
- *Digest.* A 32-bit FNV-1a hash of the result sequence, the staged unit indices and words, the eight slot catalog indices of the
  commit and the slot words, each array prefixed by its length. It is a superset of the "hash of the staged arrays" of the proposal
  and ties the two halves together; it is an integrity check, not a security boundary.
- *Capture.* `PlayerExtractionLootSaver.TryCaptureUnits` reads `PlayerExpeditionLootSnapshot.EquipmentUnits` (backpack units first,
  then the occupied slots in `EquipmentSlotRules.AllSlots` order, mapped to `SlotOrder` by slot), the same list the ACK compares and
  clears (`TryClearExact`), so what is staged is what is cleared. The commit aggregates are the non-equipment entries of
  `ownershipSnapshot.Inventory`. `Inventory` and `Combined` themselves are unchanged: they keep the derived per-template equipment
  counters that Raid origin and XP read (S13, "No equipment stacking in the Raid"), so the proposal sentence "`Combined` keeps only
  non-equipment items" is not applied. The T6a-4 guard (`TryValidateArmorRecordsCarriable`) and `TryCaptureModifiers` are removed.
- *Builder.* `TryBuildItems(catalog, aggregateIndices, aggregateAmounts, unitIndices, unitWords, ...)` and `TryBuildPrepared(catalog,
  slotIndices, slotWords, ...)` resolve every record by kind (weapon scaling and sockets, shield sockets, armor level and sockets);
  the zero record is a plain unit with no instance, exactly as a plain item was extracted before; the `EquipmentInstance` constructor
  is never reached with data the decode refused. The State Authority publish and the Input Authority local commit both call them.
- *Result body.* Unchanged shape. `InventoryRequestJson` and `EquipmentInstanceData` already wrote the section 4.8 Raid result forms,
  and `ExtractionSocketedUnitsTests` pins them for every kind (weapon with 3 or 4 sockets, shield, leveled and socketed armor, a
  leveled piece as `{ upgradeLevel }`, a plain piece without `modifiers`) and reads each body back to the same record. Backend, read
  only: `RaidResultService` and `ExtractionCommitService` pass the owner's inventory schema to `validateResultItems` and
  `validateResultEquipment`, so no backend change is needed.
- *Owner below inventory schema 5 (decision).* The two new forms, any gem socket on a non-weapon piece and a weapon with more than two
  sockets, are rejected explicitly with the error "which need inventory schema 5" (`ExtractionPayloadBuilder.TryRequireOwnerSchema`),
  applied by Input Authority before its local commit using `LocalProfileStore.InventorySchemaVersion`; the extraction is not
  committed and `PersistenceFailed` is raised. `{ upgradeLevel }`, a plain piece and a weapon with up to two sockets stay valid on
  schema 3 and 4. State Authority does not know the owner's schema, so for the publish it relies on the backend answering
  `400 INVALID_INVENTORY` before claiming the result. In practice such an owner cannot hold the piece.
- *Gem Origin (S11).* No change: a socketed gem keeps no Raid provenance, is not Raid XP eligible and takes the Origin of the backend
  resolution (an equivalent reserved gem, else `"dungeon"`).
- *Host Migration.* No new `[Networked]` field. The staged arrays and the incoming buffers are plain C# state; after a migration
  the new State Authority rebuilds the pending projection in `Spawned()` through `PreparePendingTransaction` from the records that
  T6a-2 and T6a-3 restore with `CopyStateFrom`, and sends both halves again. The state-copy tests of T6a-6 read back the records the projection starts from (Host Migration, "T6a-6 as built"); the real Host plus two Clients check stays manual.
- *Local durability.* `PendingExtractionCommit` stores the built `StashItem` and `PreparedEquipmentLoadout` and needed no
  change. Its reader in `Stash/LocalProfileSaveCodec.cs` (the pending-extraction branch of `TryDecode`) did not pass `pieceSockets` to
  `TryReadItems` and `TryToLoadout`, so a save that held a socketed non-weapon or a weapon with 3 or 4 sockets in its pending
  extraction could not be read back. Both reads now pass `pieceSockets` (the same flag the loadout, the reservation and the prepared
  equipment use); `SocketSchemaV5PersistenceTests.PendingExtraction_*` (3 tests) covers it.
- *Not built here.* The two RPCs themselves are not driven end to end by
  a PlayMode test: no existing harness runs an `Extracted` participant, an `ApplicationStashContext` with a matching store and the
  experience producer together. PlayMode covers the capture from a real player through the pairing and the builder
  (`PlayerEquipmentPlayModeTests.ExtractionCapture_*`).
- *Not verified (T6a-6).* The two RPCs over the wire between two peers (argument shapes, pairing on `resultSequence` with no ordering
  assumption between two reliable RPCs, Fusion's 512-byte RPC limit, a project figure) are checked by size bounds and single-runner
  tests only; the real multi-process Host Migration with an extraction in flight is manual (T7). The mutation checks owed for the
  builder (T6a-5) and the Results presentation (T6a-5b) were not run: the Editor was blocked by a modal dialog.

#### Imbued units in the extraction commit (TASK-348)

The elemental imbuing ([Item Instances, sections 4.9 and 6.4](ItemInstanceArchitecture.md#49-schema-v6-elemental-imbuing-task-348)) rides in the
two-word unit record, so the unit-staging and commit RPCs, the staged arrays and the pending projection need no new field and keep their
size; the builder reads it from the record like the sockets and the armor level.

- *Result body.* Same shape; the id-free result `modifiers` JSON writes `imbue: { element }` **last**, in the canonical shapes of
  Item Instances section 4.9: weapon `{ primary?, secondary?, gemSocketCount, gems, imbue }`, shield `{ imbue }` with no sockets or
  `{ gemSocketCount, gems, imbue }`, and armor `{ upgradeLevel, gemSocketCount?, gems?, imbue }`.
- *Owner schema 6.* An imbued unit requires an owner on inventory schema 6, the same explicit rule as the schema 5 forms above
  (`ExtractionPayloadBuilder.TryRequireOwnerSchema`, applied by Input Authority before the local commit), and the backend answers `400 INVALID_INVENTORY`
  before claiming a result that carries `imbue` for an owner below 6 (`validateResultItems` and `validateResultEquipment` take the owner's
  schema). A unit without an imbuing keeps its previous contract on every schema.
- *Host Migration.* No new `[Networked]` field (the record is already restored); the manual Host plus two Clients check of an extraction in
  flight includes an imbued unit.

#### Dungeon socket Altar outcomes in the extraction commit (TASK-349)

The Dungeon socket Altar ([Item Instances, section 6.7](ItemInstanceArchitecture.md#67-dungeon-socket-altar-task-349-as-built)) changes what a
player carries in the Raid in three ways, and **all three pass the extraction with no backend change**:

| Altar outcome | What the result carries | Why it is accepted today |
| --- | --- | --- |
| One more socket, within the piece maximum | The piece with a higher `gemSocketCount` (a weapon with 4, a chest piece with 5, a helmet with 1) in `items` or `preparedEquipment` | `validateResultItems` and `validateResultEquipment` check each returned piece against its own maximum (`maxSockets` of its piece kind) and the owner schema (5 or 6), not against the NPC-unlockable count or what was admitted. One socket above the maximum is `400 INVALID_INVENTORY` before the result is claimed |
| Materials spent | Fewer or no Rune Fragments and Attunement Gems in `items` | A result is a list of what the host returns; nothing compares it with the admitted reservation |
| A sacrificed piece | The piece is absent from `items` or `preparedEquipment` | The same: an item that does not come back is simply not restored. The commit clears the pending reservation and takes `preparedEquipment` from the result, so a slot returned empty stays empty |

There is no admitted-versus-returned comparison anywhere in the commit (the reservation is consumed by the extraction, "not restored as extra
loot"), so the Altar needs no receipt, no new field and no schema: the unit-staging and commit RPCs, the result body and the owner schema rules
above are unchanged, and a piece with more sockets travels in the same two-word record. The trust model is the existing one, not a new
guarantee: the host is trusted to report what the player really holds ([Producer Authorization and Bounded Host Trust](#producer-authorization-and-bounded-host-trust-task-223--sec-223--400)),
and the backend validates the shape and the maximum of what it receives, not that an Altar was used or that a cost was paid.
`backend/tests/raid.result.socket.altar.test.js` pins the three cases at the validators and through `ExtractionCommitService.commit` so a
future change to those rules cannot break the Altar silently. The pin was observed passing on 2026-12-05; a real backend extraction round trip
remains a manual check (tracker `odd/tasks/task-349-socket-altar.md`). A piece beyond the schema 4 contract (a weapon with more than 2 sockets, any
socket on another piece) still requires an owner on schema 5 or later, as the schema 5 forms above already state.

#### Loot secondary of a new Perfect gem in the extraction commit (TASK-350)

**Status: as built (TASK-350, Doc 25 section 4).** The tests are written (`backend/tests/extraction.gem.secondary.test.js`); the independent
RED and GREEN run is recorded in `odd/tasks/task-350-gem-economy.md`.

A gem that drops in a Raid is a plain loot entry with no identity ([Loot Interaction](LootInteractionArchitecture.md#gem-loot-sources-task-350-as-built)),
so the 10% secondary effect of a Perfect obtained as loot cannot be rolled in the Raid. It is rolled **at the extraction commit**, when the
backend gives the returning gem its instance, and nothing in the Raid result, the unit records or the RPCs changes:

- *The roll.* A **new** conventional Perfect gem (`rollsLootSecondary`: family conventional, size Perfect) gains a secondary effect with a 10%
  chance, 8% conventional and 2% special (`LOOT_SECONDARY_CHANCE` in `backend/src/config/gemRewards.js`). The effect is chosen uniformly among the
  ones of its category compatible with the primary (Item Instances section 2.1; `GemOperations.rollLootSecondary`, the same rule as the fusion roll with its own
  chances). The issuer is `GemOperations.lootGemIssuer`, which `ExtractionCommitService` and the extraction path of `InventoryService` pass to
  `receiveItem` and to the equipment re-issue, so a loose Perfect and an installed Perfect that returns inside a piece follow the same rule.
- *Who never rolls.* A gem that matches a **reserved** gem of the same loot id that the player took into the Raid keeps its Origin and takes no roll
  (it is not new loot, whatever its Origin); an elemental Perfect never rolls (the fusion precedent, an assumption to be confirmed by Game Design),
  and neither does a gem of any smaller size or a special gem.
- *Persistence and replay.* The instance and its secondary are stored by the commit's own write, in the same guarded `findOneAndUpdate` as the loadout, the
  prepared equipment and the extraction receipt. A replay of the same `raidId` returns the stored loadout (`alreadySecured`) and never reaches the issuer, so the roll is never repeated.

**Known open point.** A Perfect that the player takes into a Raid returns **without its secondary effect**: no secondary crosses the Raid (the
reservation and the result carry gems by catalog index, see [Item Instances, section 9](ItemInstanceArchitecture.md#9-open-points-to-confirm-during-implementation)),
and a reserved gem takes no new roll, so the effect it had in Town is lost on the round trip. Carrying gem identity through the Raid is the
existing follow-up of Item Instances.

#### Loot provenance in the extraction commit (FIX-104, S16)

Unity maps the Raid origin of the extracting participant to the persistent provenance of each non-equipment aggregate
(`ExtractionProvenanceResolver`, pure and deterministic; State Authority publishes the result with it and Input Authority commits
the same split locally). Only stackable loot that is neither equipment nor a gem carries provenance, decided from the catalog definition
(`LootDefinition.GemDefinition`) at `ExtractionPayloadBuilder.TryBuildItems`: a gem, carried or looted, travels as one plain stack with no
origin and no expedition, exactly as before provenance existed (the backend rejects provenance on a gem or equipment result item and issues
the gem instance itself), and equipment units are instances.

| Raid origin of the units | Persistent provenance |
| --- | --- |
| `Dungeon` bucket | `Dungeon` of the current expedition (`RaidGenerationId`); published as `{ origin: "dungeon" }` without expedition, the server stamps the `raidId` |
| `Player(self)` (carried in from Town) | the provenance they were admitted with; when fewer survive than were admitted the survivors take the `Town` key first and then the oldest Dungeon keys (admission order), so an ambiguity resolves toward the non-eligible side |
| `Player(other)` (received from a Duo partner) | `Town` |
| anything the origin snapshot cannot prove, or no origin snapshot at all | `Town` (fail closed: nothing is labeled `Dungeon`) |

- **Admitted provenance.** The admission ticket (signed with the whole payload) carries `origin` and `expeditionId` on every schema 7
  stackable. `RaidAdmissionSnapshotMapper.ProjectCarriedProvenance` reads them into `AdmittedProvenanceEntry` records kept next to the
  folded `RaidAdmissionData.ReservedLoadout` (which stays one entry per loot id) and never serialized by `RaidAdmissionDataCodec`.
  `NetworkSpawnManager.TryInitializeRaidAdmission` records them on the participant's `PlayerLootReceiver` under State Authority. It is
  plain, non-networked Host-side data: no `[Networked]` layout changed. After a **Host Migration** a restored avatar has none: the new
  Host publishes its carried units as `Town` (fail closed; the backend never upgrades a unit it did not admit), except for its own
  participant, whose peer still holds the admission it joined with (`LocalPlayerJoinContext`). A carried Dungeon unit therefore loses
  eligibility across a migration instead of being re-stamped.
- **Publishing.** `RemoteInventoryService.MapItemsToDto` coalesces only stacks whose loot id, origin and expedition are all equal and
  emits provenance only on items that declare an origin (so never on gems or equipment) whenever the client speaks inventory protocol 7
  (`RemoteInventoryService.MapResultItems`, `InventoryRequestJson.ResultItems`); it does not depend on the publishing peer's own store
  schema, because the Host publishes for other participants and the backend ignores the fields for a recipient below schema 7. The
  commit bodies stay loot id and amount only: the server takes provenance from the stored authoritative result and the admitted
  reservation.
- **Local commit (optimistic).** `LocalProfileStore.TryCommitExtraction` normalizes provenance once (only an exact `Dungeon` stays Dungeon, an
  empty or unknown origin is stored as `Town`) and keeps the 30-slot invariant with the **same placement rule as the backend commit**
  (`ProfileInventoryRules.TryFoldProvenanceSplits`, mirroring `InventoryEntries.receiveItem` with `foldSplit` and the emission order of
  `ItemProvenance.reconcileResultProvenance`): every equipment unit and the first stack of each loot id in publication order, then the further
  stacks of each loot id; the stacks of a loot id are ordered Town, carried Dungeon (publication order), then the units acquired in this raid;
  each takes the lowest free slot; a split that finds no free slot folds into the Town stack of its loot id, otherwise the smallest stack of that
  loot id (lowest slot on a tie) becomes `Town` and receives it; a gem aggregate counts one slot per unit, as the backend issues one instance per
  gem. A fold never upgrades eligibility, units are never lost and the receipt is never rejected because of a split; only a genuine overflow (a
  first stack, a gem unit or an equipment unit with no slot) still fails. The backend vectors and the full-loadout scenario (Town 1, old Dungeon 2,
  raid Dungeon 10) are pinned in `LootProvenanceTests`. This is the same placement rule, not parity of the result: the backend additionally
  reconciles the published result against the admitted reservation (carried claims bounded by what was admitted, acquired units bounded by the
  surplus), which Unity does not reproduce. **The local commit is optimistic and the hydration after the ACK is authoritative:** mission counters
  can drop when the authoritative lists replace the local ones (carried units that were dropped or consumed, or a reconcile downgrade).
- **Hydration.** After the backend ACK the profile is rebuilt from the authoritative document (`TryCompleteExtractionCommit`), which maps
  the wire provenance and orders by slot (the response is not slot sorted).

#### Per-unit loot traceability in the extraction commit (US-102 / TASK-383, schema 8)

In inventory schema 8 (protocol 9), extraction extends `FIX-104` with exact per-unit traceability while preserving the two client extraction RPCs (`<= 480` B) and Doc 05 §8 pre-seal XP/`ObjectValue` hooks:

- **Admission & State Authority ledger:** `RaidAdmissionSnapshotMapper` decodes schema 8 `lots[]`, `traceability`, and `gemTraceabilities` into `AdmittedTraceabilityEntry` (Host-side only) and `PreparedEquipmentLoadout`. `NetworkSpawnManager.TryInitializeRaidAdmission` seeds `RaidLootTraceabilityLedger` keyed by participant/entity ID and canonical `ProfileId`.
- **Publish & backend reconciliation:** At extraction, `PlayerExtractionLootSaver` enriches the frozen payload (`StashItem.TraceabilityLots` for stackables, single-unit `StashItem.UnitTraceability` for loose gems, and `EquipmentInstance.Traceability` / `WeaponGemSocket` traceabilities for equipment) before `RemoteInventoryService.PublishExtractionResultAsync`. `ItemInstances.validateResultItems` and `LootTraceability.reconcileExtractionTraceability` validate carried claims against all reservations admitted to the raid, whether still pending or already closed by their owner (`ClosedRaidReservations`, see `LocalPlayerPersistenceArchitecture.md`; preventing relabeling across carried/looted units or Duo teammates), evaluate Doc 05 §8 XP eligibility pre-seal, and apply `markFirstExtraction(raidId, extractorCharacterId)` write-once atomically inside `ExtractionCommitService` (idempotent on `appliedExtractionReceipts` retries; fails closed to `town` after Host Migration reset).

## Team quota progress (supersedes Individual quota progress)

The expedition supports team progress and shared quotas across participants. Initial team roster and team sizes are defined immutably at raid launch via `RaidTeamRoster` (MVP supports teams of size 1 and 2 per rule A-1).

Quota balances are configured in `ExtractionConfig`:
- `SoloProgressQuota`: 100 points.
- `DuoProgressQuota`: 150 points.
- `MaxTeamsPerRaid`: 4 teams (capped at `RaidSessionRules.MaxTeams` = 16).
Quota resolution is pure and immutable per team size via `ExtractionTeamQuotaRules`.

Team progress is networked authoritatively on `NetworkMatchController` via `TeamExtractionProgress` (`[Networked, Capacity(RaidSessionRules.MaxTeams)]`), tracking `CurrentProgress` and `AssignmentRequested` indexed by `RaidTeamId`. State Authority is the only writer. The pools come only from the frozen launch roster or from a Host Migration restore. A launch whose roster is invalid (a team without one or two members) gets no pool at all, contributions are rejected, and State Authority logs one error; no default Team 1 pool is created.

`PlayerExtractionProgressController` on each player implements `IExtractionProgressReceiver` and `IExtractionProgressReader`. Rather than storing individual progress, it forwards contributions directly to `TeamExtractionProgress` using the participant's assigned `RaidTeamId`. That team comes only from the frozen launch affiliations: an avatar whose team cannot be resolved has no team, no default team stands in for it, and its contributions are rejected with a warning that names their source (FIX-28). Contributions are accepted only during the matching authoritative simulation tick while the player is alive and not `Extracted`, and accumulate into the team's shared pool saturating at the team's quota. Reaching quota triggers assignment request once for the team.

`ExtractionProgressSnapshot` provides the team quota projection: current progress, quota, percentage, completion, and pending assignment.

## Team sanctuary assignment (supersedes Individual sanctuary assignment)

The pre-ritual flow is `team quota -> team request -> team assignment -> sanctuary reservation`. When a team completes its quota under State Authority, `TeamExtractionProgress` triggers `ExtractionSanctuaryAssignmentService` for the team's `RaidTeamId`.

**Shared Sanctuary (Game Design 10 section 8, TASK-334):**
Several teams may receive the same Sanctuary simultaneously. Doc 10 section 8 states that Duo members share the assigned Sanctuary and that several teams may receive the same one, and that the point can be selected even while players or enemies are present. The owner decision of 2026-11-22 is that the newer Doc 10 governs. Doc 06 section 10 still describes the Sanctuary as exclusive; that discrepancy is a Game Design blocker (the Doc 06 correction is owned by Game Design) and does not change this contract. This reverses the former exclusive reservation and returns to the shared model of the former divergence D-3 (US-53).

Each `ExtractionSanctuary` keeps its networked team slots (`[Networked, Capacity(RaidSessionRules.MaxTeams)]`) storing `{TeamId, RitualState, RitualTimer}`; the replicated layout is unchanged. Each assigned team owns exactly one slot, so the capacity is `RaidSessionRules.MaxTeams` and every team of the Raid can hold a slot on the same Sanctuary. `TryAssignTeam` accepts any valid team while a slot is free and never rejects because another team already holds one; a repeated assignment of the same team remains idempotent. All reservation paths, including the legacy `TryReserve`, go through `TryAssignTeam`. `IsReserved` means "at least one team is assigned", not "reserved for one team"; the legacy `OwnerId` returns only the first assigned slot's team and must not be used to decide ownership. Team-level checks (`IsAssignedToTeam`, `CanUseExtraction(RaidTeamId)`, `TryGetRitualProgress(RaidTeamId, ...)`) are the contract. Assignment is keyed by `RaidTeamId`, so both members of a Duo always resolve to the same Sanctuary.

**Unresolved team (FIX-28):** the player-keyed lookups (`TryGetAssignment(EntityId)`, `TryAssign(EntityId)`, `TryReserve`, `IsOwnedBy`, `CanUseExtraction(EntityId)`) and the ritual interaction resolve the team from the frozen launch affiliations and fail closed when there is none. Neither Team 1 nor the player's entity identity stands in for the missing team. The service answers `InvalidPlayer`; the Sanctuary rejects the interaction, and State Authority logs each unresolved interactor once per Sanctuary because interaction selection polls `CanInteract`. Presentation reads stay silent: with no local team the minimap hides the Sanctuary marker, and the Sanctuary presenter plays only the public world cues.

Host simulation selects over every registered Sanctuary, including those already assigned to other teams, in ascending identity order, with the pure policy: pseudorandom mixing of seed, tick, team identity and the candidate count (the number of registered Sanctuaries). Selection stays deterministic for the session seed and does not consider other teams' assignments. `NoFreeSanctuary` is no longer produced; the enum member remains only to keep the failure contract stable. A raid with more teams than Sanctuaries is valid, and Level Design no longer needs to provide one Sanctuary per team. When no Sanctuary is registered, assignment still fails closed with `NoSanctuariesConfigured`, and the team keeps its pending request, which `TeamExtractionProgress` retries on later ticks.

Scene composition currently provides four `ExtractionSanctuary` instances in `Gameplay.unity`
and eight in `CatacombsMap.unity`. Both scenes share each instance's `Spawnpoint 1–4` children
with player spawn-area configuration as an authoring convention, not an assignment-service dependency.
These counts do not change quota, team limits or the fail-closed behavior when no Sanctuary is registered.

A pending request is retried every simulation tick, so the assignment service reports `NoSanctuariesConfigured`, `ReservationConflict`, `SanctuaryRegistryInconsistent` and `DuplicateExistingAssignment` once per Raid generation (until `ResetForRaidClosure`) as a configuration failure, and retried attempts log nothing.

## Authoritative team ritual and shared extraction coordination (supersedes Authoritative individual ritual)

Each `ExtractionSanctuary` composes one `ExtractionZone` on the same root `NetworkObject`. The Sanctuary is the team interaction target for initiating the extraction ritual.

### Team Ritual Rules (`TeamRitualRules`)
1. **Initiation**: Any living, active (not Downed), connected member of the assigned team can initiate the ritual via interaction with the assigned sanctuary (`CanInitiateRitual`). Each team starts, continues, cancels and completes its own ritual in its own slot; another team's ritual on the same Sanctuary neither starts, blocks, cancels nor completes it.
2. **Continuation & Cancellation**: Once started, the ritual continues counting down. It cancels only when no member of that team is still `Raiding` (Active or Downed, connected or not; `ShouldCancelRitual`, rule A-4 / D-5), or when the running ritual loses its timer or valid composition. `Cancelled` stays visible to presentation and is not a lock (FIX-30): the initiation rule above applies again, so a living member can restart the ritual, while a team whose members are all definitively defeated has nobody who can.
3. **Completion**: Upon ritual timer expiry, the ritual transitions to `Completed`, activating the extraction zone countdown for that team.

### Team Extraction Coordination (`TeamExtractionCoordinator` & `TeamExtractionRequirementRules`)
Countdown and extraction completion are coordinated per team by `TeamExtractionCoordinator` (`NetworkBehaviour` on `NetworkMatchController`, execution order 115):

- **Required Members (Decision 3A / FIX-47)**: Evaluated via pure rules `TeamExtractionRequirementRules`. Every team member in `RaidParticipantState.Raiding` (Active or Downed) is required for extraction **regardless of connectivity** — including disconnected teammates retained in `DisconnectedParticipantRegistry`. While a required teammate is disconnected, extraction cannot start and any active countdown cancels with `RequiredMemberDisconnected` across all team controllers until the teammate reconnects or the connected teammate chooses *"Continuar sin compañero"* (`ForceDefinitiveDefeatFromAbsence`), transitioning the absent teammate to `Defeated`.
- **Zone Occupancy**: All required members must be inside the sanctuary's zone (`ContainsExact` to start, `ContainsWithTolerance` to continue).
- **Downed Extraction (Rule D-6)**: A Downed teammate inside the zone extracts together with their active teammate(s) upon countdown completion.
- **Team Composition Signature**: Evaluated dynamically over all `Raiding` members (connected or retained-disconnected). When required membership changes (e.g., death or confirmed absence via *"Continuar sin compañero"*), the composition signature updates and extraction can proceed with the remaining required roster.
- **Countdown cleanup (FIX-30)**: A member that is defeated or aborted loses `CurrentAvatarId`, so its controller can no longer be reached through the roster. The coordinator therefore tracks, per slot, the controllers it put `InProgress`. A restart cancels the tracked controllers outside the new composition; a cancellation or completion releases all of them. The tracking is runner-local and a restored Host rebuilds it from the first tick of the active countdown.
- **Completion**: When the team countdown completes, `TeamExtractionCoordinator` authoritatively transitions all present eligible team members to `ExtractionState.Extracted` via their `PlayerExtractionController`.
- **Concurrent teams on one Sanctuary**: Countdown slots are keyed by `RaidTeamId` and resolve the team's sanctuary through `TryGetAssignment(teamId)`, so teams sharing a Sanctuary run independent countdowns. A team may start only when its own ritual is `Completed` (`CanUseExtraction(teamId)`); another team completing its ritual or extraction does not extract, cancel or block it. Zone availability is Sanctuary-wide and becomes permanently available once any assigned team completes its ritual; the per-team ritual check still gates each team.
- **Host Migration**: The slots are keyed by the immutable `RaidTeamId`, so `CopyStateFrom` restores every assigned team's slot and ritual state identically. The assignment service's session seed is runner-local and not restored; a migrated Host initializes a fresh seed (`Initialize(runner, GameMode.Host)` on the replacement runner), which only affects teams assigned after the migration.

## Ritual presentation boundary

The ritual presentation is intentionally partial. The local HUD consumes the nullable
`PlayerExtractionProgressController`, runner-scoped `ExtractionSanctuaryAssignmentService`,
runner-scoped `EntityRegistry`, `IExtractionSanctuary`, `ExtractionProgressSnapshot`,
`ExtractionRitualSnapshot` and the existing `ExtractionCountdownSnapshot`. Each source is
evaluated independently: a missing assignment service or sanctuary does not hide valid
progress, and a missing progress source does not disable the rest of the HUD.

The former single extraction label is split into three independent HUD sections, each with
its own dirty check and clear operation: quota (`QuotaText`, `Progreso: n / m` or the persistent
`Cuota completada`), assigned Sanctuary (`SanctuaryText`) and ritual/extraction status
(`ExtractionText`). Individual progress also drives a bar and whole percentage in the objectives
block, derived by `ExpeditionProgressMath`; it is individual (MVP) progress, not team progress.
A missing source clears only its own section.

The ritual/extraction status has one explicit priority: terminal `Extracted`, active extraction
countdown, existing cancellation feedback, completed ritual, in-progress ritual, cancelled
ritual, and finally the unavailable placeholder. Quota completion is no longer transient
feedback: `Cuota completada` stays in the quota section while the quota is complete. Progress
and countdown maintain separate observation baselines; the first valid snapshot and the first
snapshot after an invalid interval establish a baseline, so only a countdown
`InProgress -> None` transition produces the local, unscaled cancellation feedback.

`ExtractionZone` is simulation-only and is the interaction area of the Sanctuary.
`ExtractionSanctuaryPresenter` is the only renderer owner for the Sanctuary visual. It resolves the current local PlayerObject on every presentation
update from `Runner.LocalPlayer` and never retains a private player identity. Invalid or
replaced runner/player context immediately falls back to the public visual state.

The Sanctuary presenter consumes `IExtractionSanctuary.TryGetRitualProgress` and rebuilds its
visual from the confirmed snapshot. Rivals see only public ritual progress: an unreserved/base
state, a global `InProgress` fade/pulse, or a permanent `Completed` state. The public aggregate
`TryGetRitualProgress(out snapshot)` is independent of slot order: the `InProgress` slot with the
highest progress, otherwise a `Completed` slot, otherwise the first assigned slot's snapshot, and
false when no team is assigned (a single-team Sanctuary reports exactly that team's snapshot).
On a shared Sanctuary any team's ritual lights the world for everyone (owner decision L4 of
TASK-334): the glow and the start/completion cues appear when any team ritualizes or finishes
there, so a rival or an assigned team that is idle learns of it from world signals. The local
assigned team drives its world signals from its own snapshot while its own ritual is `InProgress`
or `Completed`, and from the public aggregate otherwise; each assigned team still sees only its
own progress in the HUD and minimap, which stay team-scoped and show no Sanctuary state without a
resolved team. Reservation, the assigned
cue and the cancellation one-shot cue are private to the currently resolved local owner and
always about the owner's own team and ritual, whichever source drives the world signal; they do
not tint the world sprites. Ritual start
and completion cues are public world feedback. A first valid snapshot (including a late join or
re-enable) establishes a baseline without replaying cues, and so does a change of the resolved local team; only subsequently observed state or
reservation transitions emit them. Missing or invalid snapshots reset that baseline. Progress
raises the On overlay's opacity as an aesthetic response, but timing remains derived only
from the confirmed `TickTimer` snapshot. Audio uses the existing `AudioManager` with authored
spatial `CustomClip` cues at the Sanctuary; one-shot completion particles use
`ParticleEffectPlayer` with an authored cue reference. Missing optional cue references or
presentation services never affect gameplay.

The shared `Assets/Prefabs/ExtractionSanctuary.prefab` uses
`Assets/Art/Props/Sanctuary/New/Sanctuary-Large-Inactive.png` on `Visuals/Off` and
`Sanctuary-Large-Active.png` in the same folder on `Visuals/OnOverlay` (128×128, 16 PPU,
FullRect). These Large sprites supersede the initial V1 selection. `Visuals` has local XY scale
0.6666667 to compensate for the unchanged 1.5 gameplay-root scale; its sprite children have local
scale 1, yielding world XY scale 1 without resizing the collider, zone or spawn children.

`SanctuaryActivationVisual.ResolveAlpha` returns 0 for free, assigned/not-started or cancelled
states; during `InProgress` it returns `Clamp01(progress) × Lerp(0.75, 1, Clamp01(pulse))`;
`Completed` returns 1 permanently. The presenter keeps Off opaque and both renderers white,
using an unscaled sine for the soft pulse (or pulse 1 when frequency is zero), with no color tints.
Disable/destroy restores authored sprites and colors. Presentation components write no simulation
state and add no replicated properties, RPCs or gameplay timers.

The local minimap presentation is described below.

## Local minimap presentation

`RaidMinimapPresenter` is an independent presentation section bound by `LocalPlayerHudBinder`
to the current Input Authority `NetworkObject`, `Transform`, `PlayerExtractionController`,
runner-local assignment service and `EntityRegistry`. Missing assignment infrastructure affects
only the private Sanctuary marker and never disables the remaining HUD.

`RaidMinimapView` is composed on the existing `LocalGameplayHud` Canvas, as the first child of the `RaidRightPanel` column. Its north-up
`RaidMinimapGraphic` renders the immutable `MinimapLayout` generated from the serialized `Floor`,
`Walls` and `Obstacles` Tilemaps under the loaded scene's `RaidSceneMinimap.SourceTilemapRoot`,
including saved authored overrides. Gameplay declares `DungeonGrayboxMinimapLayout.asset` and
CatacombsMap declares `CatacombsMinimapLayout.asset` (both under `Assets/Data/Minimap/`);
Catacombs uses a plain `Dungeon_Graybox` root, not a required prefab instance. The editor generator retains cell
bounds, size, world pivot and occupancy, and resolves the original sprites into geometry, UVs,
Tilemap/cell tint and transformed positions in renderer layer/cell order. It does not use schematic
colours: each source atlas is baked into an alpha-weighted 2x2 box-averaged copy stored as a Point-filtered
sub-asset of the generated layout, so 8 PPU art drawn at about 4 screen pixels per tile keeps its
average colour instead of losing alternate 1-texel rows to Point decimation. Original UVs are reused
unchanged; the source PNG and its import settings are never modified, and no standalone PNG is written. Sprite
overhang expands the render rectangle without moving the world pivot. Contiguous texture runs
are split below uGUI's vertex limit; only continuation batches get transient masked child graphics,
never one object per tile. The layout contains no runtime entities, and no minimap camera or
RenderTexture exists. The viewport is masked with `RectMask2D`;
the local marker remains centered while the generated geometry translates beneath it. Its encoded
world pivot is the sole map-pivot source used by the presenter.
The layout pivot and geometry are generated in the saved scene world coordinate frame, so
`RaidMinimapPresenter` never adds a second scene offset. The legacy serialized origin field is
retained only to preserve prefab overrides and is not used. The Editor reads an isolated preview
scene and closes it without saving/applying changes; runtime tracking does not discover the scene.

`RaidMinimapView` rounds only the background's actual screen pivot to whole physical pixels,
including the inherited viewport position, Canvas scaling and render camera. For a Screen Space
Overlay Canvas the pivot is rounded in root-canvas pixel space (canvas-local position minus the
canvas rect origin, times `scaleFactor`), never in world space: `LocalGameplayHud` is parented to
the moving `NetworkPlayer`, and Unity does not re-centre an overlay canvas transform, so world
coordinates drift by the player's fractional position. This keeps the Point-filtered tile art at a
stable sampling phase during movement without changing source texture import settings or enabling
pixel-perfect rendering for the entire HUD. Translation is quantized by at most half a physical
pixel per axis; the local player stays centered.

`MinimapProjection` is pure math. `_uiUnitsPerWorldUnit` means local RectTransform units per
world unit at the Canvas reference resolution, not physical monitor pixels. The map offset is
`(mapPivotWorldPosition - playerWorldPosition) * uiUnitsPerWorldUnit * zoom`. Sanctuary markers
use the same scale, intersect the direction vector with the useful rectangular bounds when
outside, and treat exact boundary points as interior. `MinimapProjectionResult.AngleDegrees`
uses `atan2(y, x)`: east `0`, north `90`, west `180`, south `-90`. Arrow orientation correction
is applied only by `RaidMinimapView`; zero displacement is a valid centered marker.

The presenter samples state only during `LateUpdate`. Extraction comes from
`PlayerExtractionController.TryGetProgress`; `Extracted` hides only the private Sanctuary
marker. Assignment comes from `ExtractionSanctuaryAssignmentService.TryGetAssignment`, and the
capability is resolved and revalidated through `EntityRegistry.TryGetExtractionSanctuary`.
The cached Sanctuary instance and Transform are presentation references only, never a second
assignment source. Ritual state comes from `IExtractionSanctuary.TryGetRitualProgress` and maps
to assigned, in-progress, cancelled and enabled visual states. Interior markers use a fixed,
unrotated icon; exterior markers use a separate edge arrow. All visual state is rebuilt from
current confirmed state after enable, rebind, replacement or a new session.

Only the local player and its privately assigned Sanctuary are marked. Quota completion permits
assignment; the assigned Sanctuary is shown before its ritual completes, so the player can find
it. An absent/foreign/invalid assignment or an extracted player hides both Sanctuary visuals.
No marker is baked into the background, and no loot, enemy or remote-player markers are added.

### Minimap regeneration contract

Each Raid scene opts in with exactly one `RaidSceneMinimap` referencing its own layout asset
and source Tilemap root. Discovery is declaration-based, not restricted to Gameplay or a prefab.
`DungeonGrayboxMinimapLayout.asset` (Gameplay) and `CatacombsMinimapLayout.asset` (CatacombsMap)
are generated, version-controlled snapshots of their saved `Floor`, `Walls` and `Obstacles`
Tilemaps. Neither is read from the live Tilemap at runtime.

Triggers. `MinimapLayoutGenerator.EnsureCurrentLayout` runs on:

- a coalesced Editor refresh after saving a declared Raid scene or changing its source prefab, or after
  importing, moving or deleting any tile-art dependency (Tile assets, sprites, textures and their
  `.meta` import settings);
- Editor load (`DungeonMinimapLayoutBootstrap`);
- every player build (`MinimapLayoutBuildPreprocessor`), which throws `BuildFailedException` if
  source validation or generation fails;
- manually: `Tools/Project Grimhold/Regenerate Dungeon Minimap Layout`.

Expected result:

| Saved change | Minimap result |
| --- | --- |
| Paint/erase tiles in `Floor`, `Walls` or `Obstacles` | Bounds, occupancy, geometry and art regenerate |
| Swap a tile's sprite or transform/tint a cell | Geometry, UVs and tint regenerate |
| Edit a tileset PNG or its import settings | The 2x2 averaged atlas is re-baked from the PNG bytes |
| Nothing relevant changed | No write; the asset is not dirtied |

The hash covers the generation version tag (`scene-tile-art-v3-avg2`), direct source/dependency
file bytes and importer metadata, occupancy, and resolved geometry/UV/colour buffers. It does not
hash the scene's transitive dependency graph, which may include this generated asset through HUD
references, and the generated asset is excluded from its own invalidation inputs. A layout whose
batches do not reference art embedded in the layout itself is also regenerated. Saving is
restricted to the generated asset rather than all dirty project assets. Bump the version tag
whenever the generated representation changes.

Not generation sources: unsaved scene/prefab edits, runtime Tilemap changes, other Tilemaps,
and objects outside the declaration's source Tilemap root.

Constraints and team workflow:

- Every tile texture referenced by those Tilemaps must have even width and height (2x2 averaging);
  otherwise generation fails and the build stops.
- Commit the affected scene's regenerated layout asset together with the scene, prefab or
  art change that caused it, so other clones and builds start from a fresh layout.
- Verify after a dungeon change: the layout asset appears modified in Git, the minimap matches
  the Tilemap in play, and the `Minimap` EditMode tests pass.

## Authoritative Extraction Result and Producer Boundary (US-58 / SEC-58)

### Producer Authorization and Bounded Host Trust (TASK-223 / SEC-223 / #400)
1. **No Shared Client Secrets**: The Unity client does not ship, store, or serialize `WebhookSecret` in assets or builds.
2. **Dual-Mode Producer Verification**:
   - **Dedicated Server Mode**: Infrastructure holding `WEBHOOK_SECRET` signs the canonical payload using HMAC-SHA256. Verified requests create `AuthoritativeExtractionResult` records.
   - **Catalog validation (both modes, FIX-18)**: Every item and equipment `lootId` must name a game item in the backend registry (`backend/src/config/itemCatalog.js`, the union of the backend catalogs after legacy alias normalization; matching is exact, so padded identifiers are unknown); `items` must be a list (`400 INVALID_RESULT_PAYLOAD`); otherwise the result is rejected with `422 UNKNOWN_LOOT_ID` and no document is created. `tests/item.catalog.parity.test.js` keeps the registry a superset of Unity's LootDefinitions.
   - **Raid-reservation binding (FIX-18)**: Issuing the raid admission ticket (`POST /character/me/raid/admission-ticket`, `{ raidCode, reservationId }`) binds the pending reservation to `raidId = raid-<raidCode>`, the same identity the host publishes. The binding does not change the inventory `revision`. A reservation not yet admitted may be re-bound by a later ticket; an admitted reservation rejects a ticket for another raid with `409 RESERVATION_RAID_MISMATCH`.
   - **Bounded Player-Host Authority (MVP)**: In player-hosted Fusion sessions, the host submits extraction results via authenticated JWT without a shared secret. The backend validates:
     - Recipient character possesses an active `pendingReservation` for the raid (`422 NO_ACTIVE_RESERVATION`) whose bound `raidId` equals the published `raidId` (`422 RESERVATION_RAID_MISMATCH`; an unbound reservation fails closed). This also applies to self-publication. Admission marks that reservation `admittedAt` instead of deleting it; only the extraction commit or a loss clear consumes it ([reservation lifetime](LocalPlayerPersistenceArchitecture.md#backend-reservation-lifetime)).
     - Host is an active participant in that raid: its own reservation is bound to the same `raidId`, or it already holds an extraction or progression receipt for it (`403 HOST_NOT_IN_RAID`). A Host that was defeated and committed its defeat keeps hosting, so its progression receipt lets it publish the teammate's result.
     - The result stores the recipient's `reservationId`. Both extraction and defeat commits enforce one credited result per reservation, recording `reservationId` on the character's extraction and progression receipts as a durable credit barrier (`409 RESULT_RESERVATION_MISMATCH`, result left unconsumed). Extraction additionally requires that reservation to remain pending and bound to the result's raid. Defeat does not require a pending reservation, so a loss clear before the defeat commit preserves legitimate XP. Signed and legacy results without `reservationId` skip these gates.
     - Item loadout capacity is capped at 30 slots (`422 EXCEEDS_INVENTORY_CAPACITY`) with catalog loot identifiers and bounded amounts (`422 INVALID_ITEM_SPECIFICATION`). Equipment result entries are `{ lootId, amount: 1, modifiers? }`; modifiers must obey the template rules and catalog gem set ([Item Instances §§2, 7](ItemInstanceArchitecture.md#7-extraction-and-reservation)). Seeds are not regenerated; this retains today's trusted-host model.
     - Experience granted is capped at the maximum raid budget of 5,000 XP (`422 EXCEEDS_EXPERIENCE_BUDGET`). Together with the single result per `(raidId, accountId)` and the commit reservation gate, this bounds each raid and character to 5,000 XP and 30 slots. FIX-22 enforces atomic publication uniqueness with unique indexes on `resultId` and `(raidId, accountId)`.
     - Forged signatures or tampered payloads presenting invalid keys are rejected (`401 INVALID_HOST_SIGNATURE`).
3. **Dedicated Server Target Architecture**: Full simulation authority isolation remains scheduled for Dedicated Server migration (#400). Bounded Player-Host Authority contains item and experience minting within legitimate gameplay parameters during the MVP.

### Canonical Result Contract

The legacy signature encoding below does not specify how per-unit modifiers enter `sortedItems`
or `sortedEquipment`. [Item Instances §7](ItemInstanceArchitecture.md#7-extraction-and-reservation)
approves modifier rule validation for today's trusted-host path but does not resolve that signed
encoding. It must not be treated as a defined modifier-integrity contract; signed-result encoding
remains unresolved here.

The HMAC-SHA256 signature is evaluated over a deterministic canonical pipe-delimited string (`RaidResultCanonicalizer` in Unity, `raidResultCanonicalizer.js` in Backend):
```text
raidId|resultId|targetIdentifier|sortedItems|sortedEquipment|experienceGranted|issuedAt
```
- **`targetIdentifier`**: `targetAccountId` or `targetCharacterId` (binding extraction outcome strictly to the admitted participant).
- **`sortedItems`**: Deterministically normalized and sorted alphabetically by lowercase `lootId` (`lootId:amount`, comma-separated).
- **`sortedEquipment`**: Fixed alphabetical sequence of all 8 equipment slots (`armor`, `boots`, `gloves`, `helmet`, `offHand1`, `offHand2`, `weaponSlot1`, `weaponSlot2`) formatted as `slot=lootId` (semicolon-separated).
- **`experienceGranted`**: Non-negative integer.
- **`issuedAt`**: ISO 8601 UTC timestamp string.

Any alteration of items, amounts, equipment slots, XP, recipient identity, or raid session invalidates the signature and results in HTTP `401 INVALID_HOST_SIGNATURE`.

### Defeat commit validation

The published payload has no explicit outcome field. A result is defeat-compatible only when
`items` is empty and every `preparedEquipment` slot is absent, null, `''`, the legacy string
`'null'` or an empty object `{}`; equipment-only
results are extractions, not defeats. An entirely empty extraction is indistinguishable from
defeat under this existing wire contract. Defeat commits reject incompatible ownership or a
sequence mismatch with `422 NO_AUTHORITATIVE_RESULT`, without consuming the result.
The backend stores the producer's positive safe-integer `resultSequence`; for older results it
can recover that sequence from Unity's generated `<raidId>:<characterId>:<sequence>` result ID
(or a legacy account recipient). After the exact `<raidId>:` prefix, any single non-empty recipient
segment is accepted, followed by a canonical positive safe-integer sequence; the result does not
persist `characterId`, so recovery does not compare that segment to the account ID.
A result with neither source fails closed; the commit caller never supplies the persisted sequence.
Existing receipt replay and already-consumed/reservation-credit errors retain their precedence.
Defeat writes are guarded by the character's read `revision` and increment it once. On a lost
revision race the server holds the result claim, re-reads the character, revalidates reservation
credit and recomputes progression and reservation clearing, for at most three write attempts.
This preserves concurrent attribute or progression changes without requiring a client retry.
Exhausted races release the result claim and return the existing `409 CONCURRENT_MUTATION`;
failed non-revision guards are not retried. Duplicate requests cannot credit the held result twice.

### Immutability, Single Consumption, and Anti-Replay Invariants
1. **Atomic Consumption Lock**: An `AuthoritativeExtractionResult` can only be consumed once. `ExtractionCommitService` acquires an atomic conditional lock (`findOneAndUpdate({ _id, consumed: { $ne: true } }, { $set: { consumed: true } })`).
2. **Conflict Prevention (FIX-22)**: Unique indexes on `resultId` and `(raidId, accountId)` arbitrate concurrent publications. A duplicate-key loser re-reads the winner and uses the same reward-equivalence check as a sequential retry: an equivalent unconsumed result returns `alreadyPublished: true`, conflicting rewards return `409 RESULT_CONFLICT`, and a consumed winner returns `409 RESULT_ALREADY_CONSUMED`. Exactly one document remains; the existing commit lock and durable receipts prevent duplicate reward credit.
3. **Republication Lock**: Attempting to republish an extraction result that has already been consumed is rejected with `409 RESULT_ALREADY_CONSUMED`.
4. **Multi-Sequence Replay Defense**: If a player empties their loadout into their stash and attempts to re-commit the same raid using a fabricated incremented sequence (`resultSequence: 2`), the backend detects that the raid extraction was already recorded/consumed and rejects the commit with `409 RESULT_ALREADY_CONSUMED`, preventing duplicate XP, level-ups, or loot replication.
5. **Idempotent Retry**: Legitimate retries with the exact same `(raidId, resultSequence)` (e.g. dropped network ACK) are recognized via `appliedExtractionReceipts` and return `200 OK` with `alreadySecured: true` without mutating character state. The backend checks the exact applied receipt before requiring the authoritative result, so an exact replay after the consumed result's 24 h TTL still returns `alreadySecured` instead of `NO_AUTHORITATIVE_RESULT`.
6. **Unity recovery and feedback (FIX-26)**: Unified extraction and defeat commits retry classified transient or transport failures in-session with at most **three total attempts**, using exponential backoff (1 s, 2 s; schedule capped at 30 s) and respecting the longer `Retry-After` / `retryAfter` wait up to 30 s. A longer hint exhausts in-session retry immediately with no delay. Conflicts and terminal codes stop immediately except the opt-in unified extraction `REVISION_CONFLICT` retry: that endpoint re-reads revision server-side and does not replay a client `expectedRevision`. Save/admit/clear/rollback reservation use the same opt-in; defeat and both publications stop on revision conflict. Loss clear stops on the expected `EXTRACTION_RESULT_PENDING` without retry or error-level logging. `RESULT_ALREADY_CONSUMED` is extraction commit success only after metadata proves the exact raid/sequence; defeat metadata lacks that proof and preserves the rejection. Exact replays already acknowledged by the server remain success. Publication keeps its terminal rejection. The existing pending extraction/login recovery and receipt-validation boundary remain after every extraction failure (including terminal/conflict) or failed hydration, with these exceptions: the login replay of a pending extraction that receives `422 NO_AUTHORITATIVE_RESULT` atomically retires the matching pending extraction (receipt-matched, one write), warns once after the save succeeds, then runs ordinary authoritative reconciliation. Retirement is not a credit: the loot of that raid is treated as lost and the backend is the source of truth. `RESULT_ALREADY_CONSUMED` and `RESULT_RESERVATION_MISMATCH` retire it too, without releasing any reservation (FIX-25, [restart recovery](LocalPlayerPersistenceArchitecture.md)). That replay uses the same three attempts, except that a missing result is not retried. All other failures retain the pending extraction, and the live extraction path is unchanged (it keeps deferring to the login retry); extraction revision is not saved before receipt-bound hydration. Review finding M4 adds durable defeat recovery: the local progression/loss transaction writes `PendingDefeatCommit` before its backend call. Login and the live path replay that exact receipt through the same remote service. Failed attempts and failed local acknowledgements retain the record and local progression, except `422 NO_AUTHORITATIVE_RESULT`: live and login replay atomically retire that matching uncreditable receipt, warn once after a successful save, then invoke ordinary backend hydration. A successful backend response (including receipt-proven `alreadySecured`) instead completes it atomically with authoritative progression. Neither path clears a newer reservation; a pending defeat does not block new reservations but still guards against storing a second pending defeat. `RESULT_ALREADY_CONSUMED` alone remains insufficient proof. RPC retransmission does not open another backend commit retry budget for the same local extraction. The raid menu/Results status projects local `BackendCommitFeedback` through Spanish `BackendErrorMessages`: saving/retrying, deferred until login (extraction and retryable defeat recovery), or explicit could-not-credit guidance for an uncreditable defeat, never backend diagnostics. It keeps local loot confirmation and progression-correction text first, followed by backend status on the next line; feedback strings are cached by state, not allocated per frame. This does not change the local commit/Fusion ACK timing, ownership clearing, progression calculation or Return gates. See the [full classification policy](LocalPlayerPersistenceArchitecture.md#backend-error-classification-and-retry-fix-26).

**Existing-data rollout (FIX-22):** `backend/scripts/dedupe_authoritative_results.js` is dry-run by default; only `--apply` deletes losing result documents, never other collections. It groups both identity keys, prioritizes consumed results then oldest `createdAt` (`_id` breaks ties), resolving overlapping keys in that global order. It does not reconcile historical reward credits. The owner must back up, drain writers, inspect dry-run output and apply during maintenance, then replace any legacy non-unique `resultId_1` and build/verify both unique indexes before reopening traffic. Startup attempts index build and logs a non-fatal error if required unique indexes are missing; that log is not a substitute for rollout verification. The existing `createdAt` 24-hour TTL remains unchanged (retention is FIX-21). See [backend maintenance instructions](../../../backend/README.md#resultados-autoritativos-unicidad-y-dedupe-fix-22). Deployed execution remains explicitly owner-authorized.

