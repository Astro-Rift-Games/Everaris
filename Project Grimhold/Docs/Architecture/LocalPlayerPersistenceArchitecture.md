# Local Player Persistence Architecture

## Context

Project Grimhold currently keeps the character aggregate alive across scenes and
`NetworkRunner` replacement during one application process. The backend owns character identity
and is the target source of truth for durable metagame state. The Unity file cache must not stand
in for backend authority; cache initialization and save failures can stop profile hydration after
authentication.

## Decision

The application owns one process-local profile aggregate identified by the backend `CharacterId`,
represented locally as `ProfileId`. `LocalProfileProvider` remains invalid before authentication
and never generates or restores a productive identity through `PlayerPrefs`. A successful login
injects the remote `CharacterId` before initializing profile services.

`ApplicationStashServiceBootstrapper` creates one `ApplicationStashContext` before the first scene
but defers store initialization until a valid remote identity is available. It composes a
`LocalProfileRepository` backed by `LocalProfileFileStore`, using the per-ProfileId JSON cache.
The context remains `DontDestroyOnLoad`; the aggregate survives scene and runner transitions.
Login fetches backend inventory and progression with consistent revisions, hydrates an isolated
candidate and saves it before publishing application services. The file cache preserves local-only
and unsent fields across restarts; it is not a backend acknowledgement.

`CharacterAttributeState` is part of that same character aggregate. New profiles initialize it
from `ProgressionBalanceDefaults.InitialCharacterAttributeState`; assigned values and available
points survive consumer, scene and runner replacement. Login hydrates attributes from backend
progression; the local aggregate is also encoded in the file cache. The backend-authoritative attribute
respec, which resets attributes, debits gold and unequips unmet items in one update, is specified in
[ProgressionArchitecture.md](ProgressionArchitecture.md#attribute-respec-task-304).

```text
IPlayerStashService / IPlayerLoadoutService
                -> LocalProfileStore
                -> ILocalProfileRepository
                -> LocalProfileRepository -> LocalProfileFileStore
```

`LocalProfileStore` remains the transactional application boundary. It builds a candidate
snapshot, asks the repository to accept it, and publishes the observable replacement and
`ProfileCommitted` only after the complete in-process transaction succeeds. It never mutates the
current snapshot before acceptance.

Town personal-inventory presentation reads the confirmed Loadout through
`IPlayerLoadoutService`. `LocalLoadoutInventoryReadSource` owns a disposable, read-only
`LootEntry` projection for the bound profile and is the only owner of its
`ApplicationStashContext.ProfileCommitted` subscription. It filters commits by `ProfileId`,
advances its local presentation revision and rebuilds the projection on demand. That reusable
buffer is never persistent or authoritative state and is not copied into `SocialPlayer`.
The same source also exposes the confirmed `PreparedEquipmentLoadout` to the shared inventory
screen, so one matching profile commit refreshes Inventory and Equipment together. Town Equip and
Unequip intentions cross a local capability endpoint and then use only
`IPlayerLoadoutService.TryAssignPreparedEquipment` or `TryClearPreparedEquipment`; neither the UI
nor its presenter calls `LocalProfileStore` directly or holds optimistic Equipment state.

`SocialPlayer` therefore has no `PlayerLootReceiver`. `HubPlayerSpawner` does not seed a networked
Town inventory, and Fusion does not replicate the Loadout or the inventory screen's open state.
The Raid `NetworkPlayer` retains its separate authoritative `PlayerLootReceiver`; admission and
extraction continue to cross the existing reservation/receipt boundaries rather than sharing the
Town projection.

Commerce crosses this aggregate only through `IShopTransactionService`, whose accepted trade is one
`LocalProfileStore` transaction performing the final funds, capacity and owned-quantity validation
and applying shop receipt idempotency. No other Commerce component mutates the Loadout, Currency or
`LocalProfileStore`, and no replicated inventory shadow participates. Draft, presentation, stock
and request-identity ownership belong to `CommerceArchitecture.md`.

Cache decoding skips and logs individual invalid, duplicate or foreign-profile shop receipts,
retaining valid receipts, the shop idempotency watermark and every other profile field, including
`PendingExtractionCommit`. A rejected shop receipt alone does not trigger backup restoration or
authenticated corrupt-cache replacement. Each warning identifies only the receipt index and validation
reason, never raw receipt/profile data. A legacy v2 shop `alreadySecured` response uses ordinary
reconciliation instead of replaying the advisory ticket locally, even if a damaged receipt was
skipped. Repository pre-save validation remains strict: an invalid,
duplicate or foreign-profile receipt rejects the candidate without writing or publishing it.
Unknown-catalog equipment retains its instance identity and transport-valid modifiers (including
ID-free pending extraction units); an instance still requires amount one. Template validation resumes
when the definition is available. Other profile validation and main-file IO safeguards remain unchanged.

The productive `LocalProfileRepository` validates candidate identity and codec compatibility,
then calls the file store's atomic-write operation before publishing a cloned Snapshot as Ready.
The current save contract is schema **13**; schemas 1–12 remain readable. Schema 13 adds the nullable `pendingDefeatCommit` receipt; older profiles without it decode with no pending defeat. Item data and prepared
Equipment retain the instance block from [Item Instances §§4.1, 6.1](ItemInstanceArchitecture.md#61-local-persistence).
Codec v10 introduced physical `slot` positions and the separate backend `inventorySchemaVersion`;
earlier decode assigns list indices as slots (including reservation items), retains the earlier
schema-specific migrations and marks inventory as version 1. Local decode never migrates the backend.
A v10 equipment stack decodes into plain instances without IDs only as transient cache state until
backend hydration; legacy equipment-ownership repair never runs on v11 or later. Cache-only initialization
(including Editor domain reload) can publish the Store without backend hydration. Decoding schemas 1–10 therefore sets `RequiresEquipmentHydration`, preserved by subsequent
current cache saves until an inventory hydration succeeds. Local Equip/Unequip, Stash Equip and remote
prepared-equipment updates reject while it is set; gem install requires a backend-issued instance ID.
Unity never synthesizes IDs for those transient entries (Item Instances §9).
Pending extraction preserves per-unit modifiers. After a successful backend extraction commit,
both the live extraction path and login retry fetch revision-consistent authoritative inventory and
progression. `LocalProfileStore.TryCompleteExtractionCommit` binds that state to the pending receipt,
validates it through the existing hydration/codec boundary and replaces the ID-free extraction
ownership with backend-issued instances while clearing `PendingExtractionCommit` in **one write**.
Level, experience and attributes are hydrated in that same write. Fetch, validation or write failure
is reported and retains the pending payload and current snapshot for idempotent login retry; ordinary
reconciliation continues to preserve pending extraction ownership. Unity never fabricates instance IDs
or relaxes reservation validation to acknowledge extraction.

Retry rule: the login replay (`ApplicationStashServiceBootstrapper.RetryPendingExtractionAsync`) retires
the matching pending extraction only when the backend answers `422 NO_AUTHORITATIVE_RESULT`. Since the
Host publishes the authoritative result before dispatching the client commit RPC, and unconsumed results
never expire, that answer cannot be cured by waiting. `LocalProfileStore.TryRetireExtractionCommit(receipt)`
clears only the record whose receipt equals the replayed one, in **one write**; a receipt mismatch (the
record was replaced meanwhile) or a write failure retires nothing and skips reconciliation. The same
write sets `RequiresEquipmentHydration`: the optimistic prepared equipment has no backend instance, which
a retired record no longer excuses, so the snapshot stays marked until reconciliation (`HydrateSnapshot`)
replaces its equipment, loadout and stash with the backend's and resets the flag. While it is set, the
existing `RequiresEquipmentHydration` gates refuse equipment mutations, reservation creation and
`RemoteInventoryService.UpdatePreparedEquipmentAsync`. After the save succeeds, one warning is logged
and, before ordinary authoritative reconciliation, the replay releases the backend reservation as a loss
through `ClearPendingReservationAsync`, guarded by the exact reservation ID the profile held at login
(captured after login hydration and before `TryConfirmLoadoutReservation`; an absent ID never invokes
unguarded cleanup). The backend never clears a reservation on a no-result outcome, and reconciliation
would otherwise restore it locally and block the next raid with a reservation ID mismatch. A failed
release never skips reconciliation: the orphan is left for the next login's orphan recovery. Reconciliation
then replaces the optimistic local loot, equipment and progression with the backend's, so the loot of that
raid and the reserved loadout are lost. Retirement is not a credit and is never reported as saved. The
pending extraction stores no `ReservationId` (no persisted-format change); the login replay takes the ID
from the profile's pending reservation instead. Every other failure (transport,
`TIMEOUT`, `REVISION_CONFLICT`, `RESULT_CONFLICT`, `RESULT_ALREADY_CONSUMED`, any other code) and a
successful commit whose hydration fails retain the record unchanged; a successful commit still completes
through `TryCompleteExtractionCommit`. The live extraction path is unchanged: it keeps deferring to the
login retry, and `NO_AUTHORITATIVE_RESULT` stays classified as retryable.

Known limitations (follow-up, not yet handled):

- **Superseded pending extraction.** Acknowledgement requires the backend's
  `lastAppliedExtractionReceipt` to match the pending receipt. If the backend has already applied a
  *later* extraction for the profile (for example from another device), the receipts never match:
  the pending payload is retained and logged on every login and keeps blocking new loadout
  reservations. This fails safe (no ownership is lost or invented) but there is no automatic
  recovery, except the `NO_AUTHORITATIVE_RESULT` retirement described above (a replay answered with
  any other code retains the record); a future rule must decide when a newer backend receipt proves
  the pending one applied.
- **Misleading live-path error.** When the pending extraction was already acknowledged (for example
  by the login retry), `PlayerExtractionLootSaver` still logs "authoritative hydration failed" after
  `CompleteExtractionAsync` returns false, although no state changed.
Older builds reject unsupported future cache
versions as `UnsupportedVersion`; backend hydration remains authoritative.
The atomic operation's boolean result is the acceptance boundary, not a claim of filesystem flush durability.

### Authenticated corrupt-cache recovery

Startup and ordinary `InitializeWithProfile` calls default to no reset permission. Only the
successful authenticated `LoginFlowController` path opts in after character/profile fetches and
inventory/progression fetches with equal revisions. Missing payloads, revision mismatch and invalid
hydration cannot reset the cache. Revisions need not be positive.

Repository eligibility is typed, not inferred from error text: an existing readable file must fail
decoding, every other existing file must also be readable, and neither may be a future schema.
Missing files alone, IO failures, missing configuration and invalid identity do not qualify.
Eligibility is cleared on every Initialize. A valid main or backup retains its existing load/repair
behavior; an unsupported main still blocks backup fallback.

Recovery builds a fresh snapshot for the initialized ProfileId, hydrates it from both backend
payloads, validates identity and codec compatibility, and attempts one atomic write before Snapshot
or Ready publication. Failure leaves the repository unavailable and does not admit the candidate;
ordinary TrySave remains fail-closed. Successful replacement emits an explicit warning that unsent
local state cannot be recovered. No deletion or backup manipulation precedes the validated write.
Healthy cached PendingExtractionCommit and local-only fields are retained through normal hydration;
the existing pending extraction retry is not replaced by corruption reset. Active missions, local
abilities, receipts and other unsent local-only state cannot be reconstructed by backend hydration.
A synchronous cache save adds login latency; save failure stops login hydration rather than admitting
an unsaved profile. Authentication/fetch failures never authorize local fallback.

### Stash capacity admission

D1 replaces the TASK-218 compact exception with persistent physical entries. The instance-aware
shape is `{ slot, lootId, amount, instance? }`: `slot` is a nonnegative integer unique within its
list, `amount` is positive, and `lootId` may repeat. Slot is a location, not item identity.
Equipment requires `instance` and `amount == 1`; non-equipment has no instance. Equipment never
stacks, merges or splits. See [Item Instances §§2, 4.1](ItemInstanceArchitecture.md#41-schema-v3)
for the instance block and validation. Removal leaves a hole; other entries are never implicitly
merged or renumbered. Backend writers copy stored subdocuments whole when moving them. The
Mongoose schema is strict: future fields require their own expand release, not arbitrary
unknown-field persistence.

Capacity counts occupied entries, not distinct IDs or quantities: Loadout 30, Stash 60.
Town Inventory (Loadout) has exactly 30 slots (`0..29`), all visible, with no pagination and no
prefab change; normal operations must never exceed 30. Loadout slots >= 30 are only a legacy
over-capacity-data case, not supported gameplay capacity. All accounts are test accounts: after
the migration dry run, correct affected test data by moving excess to Stash or resetting the
character, not through overflow UI. Stash retains its existing slot-range paging.
`LocalProfilePersistenceConfiguration.StashCapacity` supplies the shipped Stash value to the Store;
other callers default to 60 and nonpositive constructor capacity throws. Hydration and codec accept
legacy server excess without truncation. Overflow addresses (`slot >= capacity`) are reducing-only
sources, never ordinary placement/merge targets. Migration preserves legacy excess; the defensive
lossless rollback fallback below is not permission to expand normal Loadout capacity.
Town `StackMax` remains deferred (L2) for non-equipment; only integer-overflow checks bound its
merges. Equipment always occupies one entry per unit.
Town persists no Origin under D2 = O1 for MVP, **pending reconciliation of Game Design doc 07 by its
owner (G1)**. Raid provenance stays expedition-scoped; this is not a claim that Doc 07 is reconciled.

Backend v3 reception preserves the v2 placement rule for non-equipment: add to the lowest-slot
matching `lootId` inside capacity, otherwise use the lowest free slot below capacity when occupied
count is below capacity, otherwise reject `409 INVENTORY_FULL`. Equipment never merges; each
unit needs its own lowest free slot ([Item Instances §4.1](ItemInstanceArchitecture.md#41-schema-v3)).
Shop buys, transfers, unequip and extraction use these category-specific rules; equipment buy-back
is disabled. For non-equipment, Unity `ProfileInventoryRules.TryMerge`/`ExceedsCapacity` have the
previous implementation difference when the only matching stack is in overflow: they reject
rather than falling back to an in-capacity hole. This is not an additional approved rule. An
in-capacity matching non-equipment stack can still receive without adding an occupied slot,
even at/above the occupancy limit.

The Store preflights transfers, secure-loot packages and mission rewards on cloned candidates.
Rejection changes no ownership, currency, receipts or mission claim state and publishes no commit;
a refused mission package stays pending. Non-equipment aggregate inputs retain the secure-loot
duplicate-input `lootId` check (`InvalidInventory`); equipment entries remain individual instances,
including repeated template IDs. Stored slots may also repeat `lootId`.
Extraction and unequip still target Loadout, not Stash.

### Inventory order

Physical Town positions persist through the Store, the current codec and backend v3. Responses and local
lists are ordered by slot, but array index is not a slot address. The Stash screen projects holes
and pages by slot ranges. Take All / Leave All are a single `POST /character/me/inventory/transfer-all`
and at most one revision-guarded write: the backend evaluates every source `(slot, lootId)` entry in
ascending slot order under the single-transfer rules, including duplicates and entries outside the
visible pool, skips refused stacks and returns the resulting lists, revision and a per-stack result.
The local profile applies that result in one commit; failure leaves it unchanged and reconciles once.

Explicit Sort is the only compaction: `StashDisplayOrder` compares category, display name,
`lootId`, then original slot, and the selected entries are assigned slots `0..n-1`. It changes no
identity or amount and never merges stacks. `PUT /character/me/inventory/order` takes
`{ list, slotOrder, expectedRevision }`; `slotOrder` must be an exact permutation of occupied slots,
with the entry at `slotOrder[i]` moving to slot `i`. The backend rejects more occupied entries than
capacity (`INVENTORY_FULL`), a pending reservation (`RESERVATION_PENDING`), stale revision
(`REVISION_CONFLICT`) or a malformed permutation (`VALIDATION_FAILED`). Sort remains allowed while
Ready. It shares the application-owned `StashTransferCoordinator` remote-first serialized queue:
backend confirmation, then local apply; failure/divergence reconciles once and stops without retry.

Slot-addressed transfers/sales carry `sourceSlot` plus a `lootId` guard. Whole-stack
`POST /character/me/inventory/slots/move` takes
`{ fromList, fromSlot, toList, toSlot, lootId, expectedRevision }`: empty target moves, matching
non-equipment `lootId` merges all, a different `lootId` swaps atomically, within or between lists.
Equipment moves with its instance and never merges, even for matching templates
([Item Instances §4.3](ItemInstanceArchitecture.md#43-operations)). Destinations must be inside
capacity; a cross-list insertion requires free occupancy and a swap cannot return a displaced
entry to an overflow source. A backend move to the same address is a no-op without revision change.
These operations leave unrelated slots unchanged.

Reservation items retain exact Town entries and instances, including prepared Equipment slots
shaped as `null | { lootId, instance }`. Admission preserves per-unit weapon modifiers but never
transports backend instance IDs; Raid partitions entries under the
[Player Inventory rules](LootInteractionArchitecture.md#player-physical-inventory) and
[Item Instances §§4.3, 6.3](ItemInstanceArchitecture.md#63-raid-transport). Raid Sort stays disabled
and exact Raid positions never enter the cache/backend. Extraction sends
`{ lootId, amount, modifiers? }`, keeps equipment units separate and places the result into fresh
Loadout slots rather than restoring Raid addresses.
D1 supersedes the compact/no-hole exception; Game Design doc 16 reconciliation (G2) remains an
owner action, not a completed documentation change.

### Backend persistence integration boundary

Backend persistence is asynchronous and must remain outside the synchronous
`ILocalProfileRepository` contract. The authenticated integration must use the token held by
`ApplicationAuthContext` to load the complete character snapshot before Town enables dependent
flows, submit mutations or receipts to the backend, and publish server-confirmed state back into
the application context. Network errors, cancellation, revision conflicts and retries are explicit
outcomes; none may create a local identity or silently accept a local file as authoritative.

The exact HTTP DTOs, route surface, environment flags and error codes belong to the
[backend contract](../../../backend/README.md#inventario-b2-t3--contrato-v2).
`ProfileCommitted` means local transaction acceptance, not durable backend acknowledgement.

`inventory.inventorySchemaVersion` absent or 1 means legacy aggregate lists; 2 means physical
slots; **3** gates the instance-aware format, including prepared Equipment
`null | { lootId, instance }` and instance-preserving reservation entries. Instance-aware flows
require v3; see [Item Instances §4.1](ItemInstanceArchitecture.md#41-schema-v3). Inventory reads
return the version and slot-ordered lists/reservation items without changing storage. No backend
read repairs aliases, merges, migrates, increments revision or saves.

The following v1/v2 protocol and gate notes describe the preceding physical-slot rollout; they do
not authorize v2 data for instance-aware flows. Existing gate rules otherwise remain unchanged
under Item Instances §4.1. The header advertises minimum compatible capability: instance-capable
Unity clients always send `3`, including before hydration, and select v2/v3 data behavior from
`inventorySchemaVersion`. The v2 gate accepts `2` or `3`; the instance gate requires `3` and schema 3.
The gem gate (TASK-343, schema **4**) is separate and requires header `4` and a v4 document; see
[Item Instances §4.5](ItemInstanceArchitecture.md#45-schema-v4-gem-instances-task-343).

Gate-off v1 retains lootId operations, but rejects ambiguous legacy duplicates rather than
repairing them. Slot input on v1 rejects `409 INVENTORY_MIGRATION_REQUIRED`; v2 move/sell without
`sourceSlot`, or order without `slotOrder`/with `lootIds`, rejects `409 INVENTORY_SLOT_ADDRESS_REQUIRED`.

Unity backend clients send `X-Grimhold-Inventory-Protocol: 3`, including host calls.
`INVENTORY_PROTOCOL_GATE` defaults off; when true it accepts protocol 2 or 3 and schema 2 or 3.
`INVENTORY_INSTANCE_PROTOCOL_GATE` takes precedence when true and requires protocol 3 and schema 3.
On protected routes a missing/unsupported header rejects `426 CLIENT_UPGRADE_REQUIRED` before body
validation; a compatible header with an unmigrated character rejects `409 INVENTORY_MIGRATION_REQUIRED`.
Protection covers inventory reads/writes, prepared Equipment, reservations, extraction publish/commit,
Raid admission ticket/verification and character creation, including the target participant/recipient
checks. Metadata-only `GET /character/me` and `/me/profile`, profile edits, ability purchase,
progression commit and Town tickets do not rewrite lists and are exempt. Debug/legacy extraction
routes remain unavailable in production, regardless of header. Split has a separate default-off
`INVENTORY_SPLIT_ENABLED` flag; `403 FEATURE_DISABLED` precedes protocol checks when off.
New characters are v3 with the instance gate on, v2 with only the slot gate on, otherwise v1.
See the backend README for exact routes.

Hydration (`ApplicationStashServiceBootstrapper.HydrateSnapshot`, also used by reconciliation)
validates lists before applying them: invalid/repeated slot addresses, unsupported inventory versions
or negative currency reject the payload. Unknown IDs and nonpositive amounts are skipped; valid v3
entries retain instances, duplicate template IDs, holes and overflow without merge; invalid equipment
instance/amount shapes reject under Item Instances §4.1. V1 hydration assigns list indices as
slots, not a persistent migration. Login hydrates a clone and saves through the repository before
publication; pending extraction and local-only state retain their existing preservation rules.
The coordinator makes Unity Town inventory mutations unavailable on v1; remote slot mutations and
remote commerce also refuse v1. This is not a blanket Store guard: direct Store methods and the
personal Town Equipment endpoint do not themselves check inventory version.
`TryCreateLoadoutReservation` rejects more than 30 occupied Loadout entries, never silently truncating.
The personal Town read source rejects an over-30-entry Loadout; the Stash screen's fixed Loadout
pool displays only `0..29`, all at once. Legacy Loadout excess requires test-data correction after
the migration dry run, not pagination or a prefab change (see
[Loadout presentation policy](RaidInventoryUIArchitecture.md#stash-screen-composition)).

The historical v1 → v2 migration is explicit and one-time via
[`backend/scripts/migrate_inventory_slots.js`](../../../backend/scripts/migrate_inventory_slots.js),
never a GET side effect. It folds legacy duplicate/alias IDs into their first stored occurrence,
assigns slots `0..n-1` separately to Stash, Loadout and reservation items, retains unknown IDs and
overflow, then sets version 2 in one revision-guarded write per character. It checks per-ID totals,
re-reads/recomputes revision conflicts (up to three retries), aborts invalid/mismatched characters
without writing, and skips v2 on rerun. `--dry-run` reports duplicates, counts, overflow and totals
without writes; unknown-ID diagnostics use backend catalogs only, not Unity's complete catalog.
That migration left Raid results and pending extraction item payloads aggregate; receipts were not
rewritten.

The explicit **v2 → v3** migration is owned by
[Item Instances §4.2](ItemInstanceArchitecture.md#42-migration-v2--v3): an equipment stack of N
becomes N plain instances with backend-issued IDs, preserving the original slot for the first
and using lowest free slots, then reducing-only overflow addresses, for the rest. Nothing is
discarded. Prepared Equipment, pending reservations and stored extraction results migrate under
that same contract; reruns skip migrated characters and each accepted write advances revision once.
The script follows the existing migration pattern, not a GET side effect. Plain instances,
including the fallback, follow [§4.4](ItemInstanceArchitecture.md#44-plain-instances).

Historical v2 cutover notes: V10 requires a dry run on a database copy; A3 requires the owner/team window.
Use the dry-run findings to correct legacy Loadout excess in the test data (move excess to Stash or
reset the character); no Loadout overflow UI is planned. This documentation does not perform that
cleanup. Complete the slot-aware B1/B2 rollout and drain old backend instances, distribute U2 clients/hosts,
then enable the gate and back up/migrate in maintenance before reopening. Backend v2 behavior is
implemented even with the gate off; that is not permission to migrate production without the gate.
Before gate activation the rollback floor is B1 (no older backend), with any client. After migration,
retain at least B1 and U2 and never turn the gate off; older writers can merge/drop slot data.
Backup restore is safe only inside the window before the first post-migration write. Split enablement
is independent of migration/protocol activation; the TASK-282 "Dividir" UI calls it and reports the remote
failure while the flag is off.

### Retired loot ids

A loot item can be retired by product decision: its `LootDefinition` leaves the catalog and every stored copy is **deleted, not converted** (no alias, no replacement stack). The explicit list is `RetiredLootIds` (`Assets/Scripts/Loot/RetiredLootIds.cs`), currently only `bone`, replaced by `RES_WITHERED_BONE`. It is exact-match and deliberately small: any other unknown id keeps the content-drift behavior above (retained as stored, hydration skips it); there is no catch-all drop of unknown ids.

- **Local profile.** `LocalProfileSaveCodec.TryReadItems` skips a retired id before slot, duplicate and amount validation, on every schema version, for Stash, Loadout, the pending reservation items and the pending extraction items. Slots are kept, never compacted; the next save omits the stack. A Quick Slot bound to a retired id loads unassigned through the existing definition-left-the-catalog path (`TryReadQuickSlots`), and the other bindings are kept. No schema bump is needed: the step is idempotent, depends on no stored format, and the backend never trusts the cached payload (extraction commit uses the stored authoritative result). The current save schema and its rollback floor are unchanged. Shop receipts store only transaction identity, so they hold no loot id.
- **Hydration.** `HydrateSnapshot` already skips ids missing from the catalog, so a backend that still lists a retired id cannot put it back in the cache.
- **Backend.** The id leaves `SELL_CATALOG`, so it is no longer a known id (`UNKNOWN_LOOT_ID` for published Raid results, `ITEM_NOT_SELLABLE` for a sale). Stored data is cleaned only by the explicit [`backend/scripts/migrate_retired_loot_ids.js`](../../../backend/scripts/migrate_retired_loot_ids.js) (dry-run by default, `--apply` to write, idempotent, revision-guarded; stash, loadout, pending reservation items, buy-back entries and stored authoritative results). Applied shop receipts and telemetry are history and stay untouched. Run order: back up, deploy the backend without the id, run the migration, then release clients and Hosts that no longer know the item. See the backend README, section "Ítem retirado `bone`".
- **Catalog indices shift; update every build together.** Retiring an id removes its definition from `LootDefinitionCatalog`, and the network indices are derived by ordinal-sorting the remaining ids (`PlayerCombatArchitecture.md`, "derives network indices by ordinal-sorting loot ids, not by serialized list order"), so every id that sorts after the retired one moves down by one (all lowercase ids after `bone`). Indices are in-flight wire values only (pickup replication, merchant trade lines, Raid origin keys, extraction staging) and persistence stores `LootId` strings, so nothing stored is affected; but a Host and a client built before and after the retirement would resolve the same index to different items. Such a mismatch cannot occur inside one session: every session start sets the Photon `AppVersion` to a fingerprint of the loot, ability and mission ids (`ContentFingerprint`, `SessionAppSettings`), so builds whose catalogs differ never see or join each other, in Town or in a Raid, and Host Migration stays inside one build (`SessionLifecycleAndSpawning.md`, section 11, "Build/content segregation"). The admission token still carries `LootId` strings and no catalog version, and an outdated client is separated rather than rejected at join. Tests that pin the serialized `_definitions` order (`ArmorSetCatalogTests`) are updated deliberately when an entry before them is retired.
- **Adding a retirement.** Add the id to `RetiredLootIds` and to `RETIRED_LOOT_IDS` in the migration script (a backend test pins both lists together), remove its definition from the catalog, container tables, value catalog and merchant stock, and follow the same run order.

### Backend error classification and retry (FIX-26)

`BackendErrorClassifier` is pure C# and defines the client operational classes below.
Unknown codes fail closed as terminal; transport classification remains exclusively in
`BackendErrorUtility.IsTransportFailure` (including its existing cancellation behavior).

| Class | Codes | Client action |
| --- | --- | --- |
| Retryable | `TOO_MANY_REQUESTS`, `CONCURRENT_MUTATION`, `EXTRACTION_RESULT_PENDING`, `NO_AUTHORITATIVE_RESULT` | Bounded backoff for idempotent operations |
| Conflict | `REVISION_CONFLICT`, `RESULT_CONFLICT`, `RESULT_RESERVATION_MISMATCH`, `RESERVATION_MISMATCH`, `RESERVATION_RAID_MISMATCH` | Stop blind retry; re-read authoritative state before another operation |
| Terminal | `RESULT_ALREADY_CONSUMED`, `LOADOUT_NOT_EMPTY`, `PREPARED_WEAPON_REQUIRED`, `RESERVATION_ADMITTED`, `RESERVATION_PENDING`, `NO_ACTIVE_RESERVATION`, `EXCEEDS_*`, `HOST_NOT_IN_RAID`, `INVALID_HOST_SIGNATURE`, `UNKNOWN_LOOT_ID`, `INSUFFICIENT_*`, `BUYBACK_ENTRY_NOT_FOUND`, `ITEM_NOT_FOUND`, `INVALID_QUANTITY`, `VALIDATION_FAILED`, `TRANSACTION_RETENTION_EXCEEDED` | No automatic retry; Spanish guidance from `BackendErrorMessages` |

`RESULT_ALREADY_CONSUMED` is an idempotent success **only for a commit**, not for result
publication. Extraction HTTP clients require authoritative inventory metadata whose
`lastAppliedExtractionReceipt` matches the exact raid and sequence before returning `alreadySecured`.
Defeat metadata exposes no raid-bound receipt, so `RESULT_ALREADY_CONSUMED` stays a rejection;
an exact defeat replay already acknowledged by the server remains success. No default revision or
locally fabricated inventory is applied. Extraction still passes through `CompleteExtractionAsync`
and its matching-receipt validation; the remote service does not save extraction revision early.
For extraction, a failed metadata fetch or hydration retains the pending payload for the existing login recovery.
This does not resolve superseded pending-receipt recovery described above.

`RemoteIdempotentRetryPolicy.MaxRetries = 3` means **three total attempts**, not three additional
retries. Retryable and transport failures wait 1 s, then 2 s between attempts; the exponential
schedule and honored hints are bounded to 30 s. A positive server wait hint is a minimum;
a hint above 30 s ends in-session retry immediately without waiting (extraction retains login
recovery), rather than retrying sooner than requested or blocking runner shutdown. Other
terminal/conflict outcomes return immediately. Exactly five `RemoteInventoryService` operations
opt into bounded `REVISION_CONFLICT` retry: save/admit/clear/rollback reservation and unified
extraction commit. Those endpoints re-read authoritative revision **server-side** and do not
replay a client `expectedRevision`. Defeat commit and both publications retain stop-on-conflict.
Loss clear treats `EXTRACTION_RESULT_PENDING` as an expected outcome: one attempt, no delay and
no error-level log for that code.

The existing one-request, revision-guarded Town move/order/split, Equipment and commerce flows
are not added to this policy: their reconcile-once/stop-without-retry boundaries above remain.
In-session unified extraction and defeat commits use this single retry budget, never nested
retry loops. Extraction exhaustion retains the existing retry-at-login recovery. Review finding M4 adds durable defeat login replay after exhaustion: `PendingDefeatCommit` is
written with the local progression/loss transaction. The record is `{ receipt: { raidId, profileId,
resultSequence, consolidatedExperience, resultingLevel }, reservationId }`. The played reservation
ID comes from participant admission (or the current reservation for direct Store callers); login
never orphan-rolls it back, and completion discards only that exact reservation, preserving a newer
one. The receipt survives codec round trips and process restart. It carries no loot
or newly calculated reward. Ordinary hydration preserves pending defeat progression, attributes,
watermark and receipts until replay confirms the backend outcome. The bootstrapper never rolls
back this participation's orphan reservation. Both login and the live path use
`RetryPendingDefeatAsync` through `RemoteInventoryService` and its single bounded retry budget.
A successful response, including the endpoint's receipt-proven `alreadySecured`, atomically
hydrates level/XP/attributes/revision and clears only the matching pending record through
`TryCompleteDefeatCommit`. Invalid/stale responses and repository-write failures leave the current
snapshot and pending record intact. `RESULT_ALREADY_CONSUMED` without proof remains a rejection.
A pending defeat does not block new loadout reservations, but another defeat cannot overwrite its
receipt. Completion and retirement clear only the played reservation ID, never a newer reservation;
null or empty participant IDs fall back to the current reservation when the defeat is first stored.
Failures retain the receipt for login retry except `422 NO_AUTHORITATIVE_RESULT`: the backend can no
longer credit that result, so live and login replay atomically retire the matching receipt and emit
one warning after the save succeeds. Before ordinary authoritative reconciliation, both callers
loss-clear the backend reservation with `ClearPendingReservationAsync(pending.ReservationId)`.
The expected-ID guard targets only the played reservation, never a newer one; an absent played ID
never invokes unguarded cleanup. If loss-clear fails, retirement still stands and the next login's
orphan recovery owns cleanup. Reconciliation can replace the former optimistic defeat progression
now that no pending receipt protects it.
Retirement is not a successful credit. If the retirement write fails, the receipt remains; if the
subsequent hydration fails, the receipt stays retired and later ordinary hydration owns progression.
The local cache commit and Fusion ACK are not delayed by backend retries. Per-operation `BackendCommitFeedback` is a local
presentation projection, not a second persistence store or replicated gameplay state. The raid
menu/Results status shows Spanish saving/retrying, deferred-until-login (all extraction failures,
including terminal/conflict, since the pending record is kept) or defeat login-deferral guidance
except for an uncreditable result, which explicitly says its defeat XP could not be saved,
without raw codes and without changing Return eligibility. A second defeat rejected locally with
`ReservationPending` stops local frame retries and explicitly reports that this defeat could not
be recorded locally because another defeat is pending; it is not presented as saved or retryable
at login. Text is cached per feedback state,
not formatted each frame. Extraction preserves the local loot confirmation and progression
correction before the backend status on the next line. Extraction reports saved only after
its existing authoritative hydration succeeds.

### Progression transaction

`LastAppliedProgressionResultSequence` is the aggregate's at-most-once mechanism. A new
`ProgressionReceipt` is accepted only at `watermark + 1`; the exact receipt at the current
watermark is `AlreadyApplied`, a different payload at that sequence is `Conflict`, an older
sequence is `Stale`, and a sequence gap is invalid. The bounded receipt list is audit history
only and may be pruned without weakening rejection of an old result.

Level, current Experience, available attribute points, watermark, `LastProgressionReceipt` and
receipt history are one candidate mutation. Watermark zero requires no last receipt. A positive watermark requires
the last receipt to exist, match that sequence and belong to the snapshot ProfileId.
`LocalProfileStore` reuses `ConsolidatedExperienceApplicationRules`; it does not duplicate the
curve, and delegates point calculation to `CharacterAttributePointGrantRules`. A zero-XP
resolution still advances the watermark. Only `Success` publishes a
commit event; `AlreadyApplied` performs no second write or notification.

Town attribute assignment is another `LocalProfileStore` transaction. The store delegates the
single-point operation and configurable maximum to `CharacterAttributeAssignmentRules`, submits a
complete candidate and publishes `ProfileCommitted` only after repository acceptance. Town UI
reads the confirmed `CharacterAttributeState` through the store's try-pattern query and treats
`ProfileCommitted` for the matching `ProfileId` as its sole refresh signal. This observable commit
does not imply cross-process durability.

## Domain and authority boundaries

Stash and loadout transfers, prepared Equipment assignments, loadout reservations and extraction
receipt application are complete aggregate transactions. `PreparedEquipmentLoadout` covers eight
slots: Set A and Set B each own Main Hand and Off Hand, plus Helmet, Armor, Gloves and Boots.
Inventory and prepared Equipment are mutually exclusive ownership locations. Equip moves one
`{ lootId, instance }` unit from Inventory to its Equipment slot, while Unequip moves it back;
identity and modifiers remain attached
([Item Instances §4.3](ItemInstanceArchitecture.md#43-operations)). Equip requires `instanceId`;
`EquipmentSlotRules` decides which slot an identity may occupy and weapon slots additionally require
a usable Weapon definition. A weapon assignment also evaluates its `WeaponAttributeRequirements` against the
confirmed `CharacterAttributeState` already owned by the aggregate. The same pure eligibility
rule is rechecked before preparation, reservation and rollback; armors have no attribute
requirements during the MVP. Ordinary Town Inventory Equip reads only Inventory. The Stash screen
also supports direct Stash Equip through `EvaluateEquipFromStash` / `TryEquipFromStash`: both share
one planner over an isolated snapshot clone. It removes exactly one Stash unit, returns displaced
units (including same-ID replacement and both hands for a two-handed weapon) to Loadout, and checks
final occupied-slot capacity before any commit. A full 30-slot Loadout can equip into an empty
Equipment slot only if no displaced unit needs another occupied Loadout slot; equipment cannot
merge into matching-template entries. Backend-hydrated excess remains accepted; this operation
cannot grow it. Evaluation publishes nothing;
application replans against current state and commits the whole candidate once.

The Stash coordinator checks the Ready gate, availability and Store rules, then sends an addressed
one-unit transfer from the lowest-slot matching Stash stack, then `UpdatePreparedEquipment(projected)`,
then the atomic local application.
The coordinator copies Stash, Loadout and prepared Equipment ownership before sending and checks
that ownership after each successful remote await. Drift reconciles once as divergence (or failed
recovery), without sending the next endpoint or applying the Stash equip. Revision metadata alone
is not drift. The final guard and Store revalidation/application have no intervening await; the
Store still rejects changed attributes or reservation state.
No local ownership or Equipment state changes during either request. Production
`RemoteInventoryService` calls `SetRemoteRevision` after each successful response, producing two
revision-only saves/events in addition to the single final ownership transaction. The test fake
does not save revisions by default. These two remote mutations
are **not** one transaction: the first may remain committed if the second fails. Failure or an
unknown remote result reconciles once and stops without retry or compensation; a local refusal
after remote success also reconciles and reports divergence (or failed recovery). Ordinary Loadout
Equip/Unequip retain their existing local-first synchronization behavior.

Design debt: Inventory document 16 section 4 says displaced Stash equipment returns to Stash,
whereas Game Design document 12 section 6 says Inventory. The user explicitly approved Loadout
(Inventory) for U5; this is an approved exception pending reconciliation of those live documents,
not a claim that their conflict has been resolved.

Ordinary Inventory replacement removes the new
unit before returning up to two displaced hand units so capacity is evaluated against the final state
without exposing an intermediate state. A two-handed weapon exists only in Main Hand and derives the
blocked state of its Set's Off Hand. Direct assignment to a blocked Off Hand is rejected and never
silently removes the two-handed weapon. Unequip rejects atomically when the returned unit would exceed Inventory
capacity. A rejected operation moves nothing and never creates a Pickup.
Extraction receipts and the rest of the aggregate are cached across processes; remote durability
and replay acceptance remain backend responsibilities.

### Ability Repertoire Hydration Contract (TASK-224)

Unlocked abilities (`UnlockedAbilities`) are durable and authoritative in the backend (`Character.unlockedAbilities`).
They are returned at login and during profile reconciliation via `GET /character/me/progression` and hydrated in
`ApplicationStashServiceBootstrapper.HydrateSnapshot`. Hydration populates `snapshot.UnlockedAbilities` strictly from
the authoritative backend list, dropping any unrecorded local unlocks and filtering unknown definitions against
`AbilityDefinitionCatalog`. Revalidation of prepared abilities (`PreparedAbilityLoadout.TryRevalidateAfterAttributeChange`)
is subsequently evaluated against this hydrated set.

Schema version 4 persists this Weapon Set contract. Schema 3 maps historical Weapon Slot 1 to Set A
Main Hand and Weapon Slot 2 to Set B Main Hand; both Off Hands start empty. Pending reservations use
the same migration. Earlier schemas did not distinguish
the former exclusive implementation from the temporary non-owning implementation. Decoding treats
a complete Inventory reference set as the latter and subtracts one unit per prepared slot; if the
complete set is absent, it preserves Inventory unchanged as an earlier exclusive save. The check is
all-or-nothing. This describes the schema-4 migration; new saves write schema 13 and never run
this legacy ownership repair ([Item Instances §6.1](ItemInstanceArchitecture.md#61-local-persistence)).

TASK-330 originally kept this migration local. The current prepared-Equipment adapter sends all
eight slots: `weaponSlot1` / `weaponSlot2` map to Set A / B Main Hand, `offHand1` / `offHand2`
map to their Off Hands, alongside Helmet, Armor, Gloves and Boots. The Stash flow above submits
that projected eight-slot value before its local ownership commit. Reservation transport and
recovery have their own contracts and are not changed by U5.

This structure does not yet implement shield defence, Dual Wield attacks or accessories.
Those behaviors require their own rules without adding a competing Equipment source of truth.

Quick Slots (TASK-214) are a local-only part of the same profile aggregate. Schema version 9 adds
`quickSlot1`..`quickSlot4`: each is a `LootId` or empty, never a stack, Origin or quantity. Older
schemas load with all four slots empty. `LocalProfileStore.TrySetQuickSlots` validates that every
bound definition is Quick Slot compatible in the loot catalog, commits through the usual
candidate/repository transaction and publishes `ProfileCommitted`. It does not check Ready, a
pending reservation or item ownership, because bindings do not move items; the caller checks that the
definition is present in the Inventory the player is looking at (the Town Loadout or the Raid
Inventory). A duplicated or malformed binding rejects the profile like other local-only state, while
a definition that left the catalog or stopped being compatible loads as an unassigned slot.
Bindings are not sent to the backend and backend hydration preserves them. Town quantity reads sum
all stacks of the bound definition without merging (`QuickSlotController.GetAvailableAmount`).
`ProfileInventoryRules.FindAmount` also sums all matching stacks, saturating its result at
`int.MaxValue`; definition-wide removal drains matching slots in ascending order.
Under Doc 14 §12.2 and TASK-230, available units dropping to zero no longer unassigns the slot. Instead, the slot binding is retained in an inactive state displaying count 0 and an unavailable overlay, automatically reactivating when units of that definition enter the inventory. Quick Slots strictly forbid assigning the same definition to more than one slot simultaneously (rejecting with QuickSlotAssignmentResult.AlreadyAssigned). Both Consumables and Utilities configured with QuickSlotCompatible = true are accepted. Explicit unassignment is performed via right-click or clear intention.

Fusion may carry `ProfileId` and session snapshots for the active runner, but it does not
own the local stash or loadout. A raid Host never reads another client's local aggregate.
`PlayerRef` is not a gameplay-persistence identity.

The confirmed `CharacterAttributeState` crosses the participation-admission boundary once when
the player starts an expedition. State Authority initializes the corresponding
`NetworkRaidParticipant`, which then owns the frozen, replicated snapshot for that participation.
Raid consumers read that participant snapshot through its read-only contract; they do not query
the application profile, UI or persistence implementation again. The admission transport does not
default, clamp or normalize the state supplied by the current profile source.

### Expedition preparation boundary

`TryPrepareExpeditionEquipment` is a read-only gate used by Town Ready and immediately before
reservation. It never grants, moves or equips an item. Prepared armor remains optional and untouched.
This rule supersedes the recovery-weapon contract under TASK-278 L20/L22 (GD Doc 04 §13 / Doc 09 §15):

* A valid weapon in Set A Main Hand is left untouched and commits nothing.
* When only Set B Main Hand is occupied, preparation leaves both Sets unchanged and admission marks
  Set B active.
* With no usable equipped weapon, preparation returns `PreparedWeaponRequired` before any
  reservation. Town directs the player to equip a weapon or ask the Trainer for a training weapon.
  Training weapons count as valid weapons. Owned `arming_sword` units in Stash or Loadout are not
  automatically equipped; `arming_sword` remains a normal lootable weapon.
* A persisted assignment that no longer resolves to a usable weapon fails explicitly as
  `InvalidPreparedWeapon` without mutating the aggregate. Corruption is never overwritten and
  never hidden behind a recovery grant.
* A prepared weapon whose requirements exceed the confirmed attributes fails explicitly as
  `AttributeRequirementsNotMet`; no assignment, ownership or reservation state is changed.

The Trainer issues the selected training weapon through the authoritative backend endpoint;
Unity hydrates the backend-issued instance rather than minting identity. The normal reservation
path carries exactly the equipped selection and its modifiers into admission, without substitution.
There is no recovery configuration, consent modal or networked consent phase. A backend reservation
rejection `409 PREPARED_WEAPON_REQUIRED` maps to the same Trainer-directed notice without retry.
The Town controller resumes pending local materialization on Render and does not ACK until the
normal reservation save succeeds. Preparation validates reserved equipment when a reservation is
already pending, without changing ownership. Raid never grants an automatic weapon.

### Loadout reservation boundary

`TryCreateLoadoutReservation` requires at least one valid prepared weapon and atomically moves
the complete local Inventory plus its eight separately owned prepared assignments into `PendingLoadoutReservation`
before the Town queue ACK. The active Town Loadout and its assignments are then empty and cannot
ambiguously reference units already reserved for Raid. The requirement stays enforced here as a
domain invariant even though preparation already guaranteed it. While a reservation is pending the
reservation owns Inventory and Equipment, so `LocalProfileStore` rejects every Stash/Loadout transfer,
`TryEquipFromStash`, `TryAssignPreparedEquipment` and `TryClearPreparedEquipment` with
`StashOperationResult.ReservationPending`, without changing or publishing anything: a later rollback
would overwrite their result and a non-empty Loadout would make `TryCommitExtraction` fail. The same
operations also fail with `InvalidInventory` instead of throwing when the profile is unavailable.
The same reservation id is idempotent; a different id is rejected while pending. Pre-admission failure restores items and assignments in
one rollback. The reservation stores complete instances with exact Town slots; admission omits
IDs but retains modifiers ([Item Instances §§4.3, 6.3](ItemInstanceArchitecture.md#63-raid-transport)). Backend rollback
first restores every free original address, then places collisions in the lowest free in-capacity
slot and finally the lowest free overflow slot, never merging or dropping units. That last branch
is defensive lossless restoration, not a normal operation allowed to exceed the 30-slot Loadout
contract; legacy excess is handled by the test-data cleanup policy above, not UI expansion.
Existing Equipment assignments are preserved; reserved assignments use empty Equipment slots and displaced units are
restored to Loadout. Unity `ProfileInventoryRules.RestoreSlots` instead visits reserved entries in
ascending order and immediately falls back to the lowest free address on collision; it does not
reserve later original addresses first. Local rollback replaces prepared Equipment after validation.
Unity's Town mutation block normally keeps Loadout/Equipment empty, but these collision semantics
are not identical to the backend and must not be described as full parity.
After participant, avatar and exact `Inventory + the eight Equipment slots`
ownership are observed, confirmation consumes the local reservation. On restart, login hydration restores
backend reservation data; bootstrap retries pending extraction or rolls back an orphaned reservation
through the existing paths.

### Backend-confirmed launch (FIX-55)

With an authenticated backend session (authenticated auth context, backend configuration and non-empty
token), Town preparation never ACKs without a successful reservation save; an absent remote inventory
service rejects preparation as `ReservationFailed` and releases the local ticket through FIX-02.
Before starting a fresh Raid runner, both Host and Client also require a confirmed reservation save
and an obtained, decoded authoritative admission ticket. Neither role may fall back to a local
snapshot after a backend rejection, transport failure, Unauthorized or ticket decode failure.
Offline/Editor without that authenticated backend session keeps its existing local-snapshot path.
The Host's own seat data is unchanged; this policy adds a symmetric gate, not Host ticket hydration.

Ordinary pre-admission aborts use the existing FIX-02 rollback/ticket-release recovery: restore local
ownership without loss/duplication and request backend rollback guarded by the reservation id.
Backend rollback remains asynchronous with its existing bounded retry; immediate remote consistency
is not proved when backend access fails. Unauthorized keeps the existing invalidation order, which
can reset identity and stash before Networking sees the response. Networking then ends in `Failed`
with the pending reservation retained, without dereferencing the reset store or starting Town.
Under Unauthorized or backend-unreachable conditions, consistency is deferred to the next login/backend
access through the existing orphan resolution (FIX-02), not promised immediately after the abort.

### Backend reservation lifetime

The backend `inventory.pendingReservation` outlives admission: it is the recipient proof that
Bounded Player-Host extraction publishing requires (see [Extraction](ExtractionArchitecture.md)).

| Moment | Backend reservation | Reserved items |
| --- | --- | --- |
| Launch (`POST /character/me/inventory/reservation`) | Created from the backend-persisted Loadout and prepared Equipment | Owned by the reservation |
| Failure before admission (`DELETE ...?rollback=true`) | Removed | Restored |
| Admission confirmed (`POST /character/me/inventory/reservation/admit`) | Kept, marked `admittedAt` (idempotent) | Owned by the Raid participation |
| Pre-start failure (`POST /character/me/inventory/reservation/refund`, FIX-95) | Removed, only while `startedAt` is null and within the refund window from `admittedAt` | Restored |
| Raid effectively started (`POST /character/me/inventory/reservation/raid-started`, FIX-95) | Kept, marked `startedAt` (idempotent) | Owned by the Raid participation; no refund |
| Extraction commit | Consumed by `ExtractionCommitService` | Replaced by the authoritative result |
| Any other ending (defeat, abandon, return without extraction, definitive disconnect, Absolute Closure, timeouts, Host Migration failure, crash or relogin) | Consumed by `DELETE ...` without rollback | Lost |

An admitted reservation is never rolled back: rollback returns `409 RESERVATION_ADMITTED`, and a new
launch never restores its items. The only way back for admitted items is the pre-start refund
(FIX-95), which follows Game Design 01 §14: a cancellation before Dungeon carries no loss.

- **Start marker.** When the raid reaches `InProgress`, the Host (State Authority) calls
  `raid-started` with `{ raidId }`. The caller's own admitted reservation must be bound to that
  `raidId` (Bounded Player-Host Authority, same rule as result publishing), else
  `403 HOST_NOT_IN_RAID`. The backend sets `startedAt` on every admitted reservation bound to
  `raidId` whose `startedAt` is null, increments their revision, and returns `{ raidId, marked }`.
  Retries are no-ops. Admission after the marker (`POST .../reservation/admit` of a reservation bound
  to a `raidId` for which any reservation already carries `startedAt`) sets `startedAt` in the same
  atomic write as `admittedAt`, so a teammate admitted late cannot refund; admission into a raid not
  yet marked leaves `startedAt` null.
- **Refund.** `refund` with `{ reservationId }` restores the reserved items exactly as a
  pre-admission rollback, clears the reservation and increments the revision, atomically filtered by
  revision, `reservationId` and `startedAt: null`. No active reservation returns `200` with
  `pendingReservation: null` and `refunded: false` (a retry after a lost response, or a reservation
  consumed elsewhere); a refund that restored the items returns `refunded: true`. Rejections never write:
  different active reservation `409 RESERVATION_MISMATCH`, `startedAt` set
  `409 RAID_ALREADY_STARTED`, admitted longer than the window `409 REFUND_WINDOW_EXPIRED`,
  unconsumed authoritative result `409 EXTRACTION_RESULT_PENDING`, applied extraction receipt for
  the reservation's `raidId` `409 RESULT_ALREADY_CONSUMED`.
- **Window.** `RESERVATION_REFUND_WINDOW_MS` (`env.reservationRefundWindowMs`, default `120000`).
  The value is a placeholder: Game Design has not defined N.
- **Unity.** Only a failure confirmed before the local raid reached `InProgress` requests the refund,
  retried idempotently; only `refunded: true` returns the reservation to Loadout/Equipment. A `200`
  with `refunded: false` (for example a retry whose first attempt already refunded but whose response
  was lost) restores nothing locally and applies no loss clear, because nothing is active on the
  backend; it is logged as a distinct outcome and the local state is left for the next profile sync.
  A response without the field reads as `refunded: false`. A terminal rejection falls back to the
  loss clear. Defeat, abandon and in-raid disconnects remain
  losses.
- **Limitation.** In Solo the Host is the player, so the start marker is self-attested there and the
  window bounds the exposure. Removing it needs a dedicated server (out of scope). A loss clear or a replacement while an unconsumed
`AuthoritativeExtractionResult` with non-empty `items` or any non-empty `preparedEquipment` slot
targets the character returns `409 EXTRACTION_RESULT_PENDING`, so extracted loot, including
equipment-only results, is never discarded. Empty slots are absent, null, `''`, the legacy string
`'null'` or an empty object `{}` in both defeat validation and the loss-clear database filter.
Empty ownership is defeat-compatible under the current publish contract and does not block
loss-clear or subsequent defeat XP credit. On login, an admitted reservation without a local pending
extraction commit is discarded locally without restoring items and cleared on the backend as a loss;
a pending extraction commit keeps its retry path. Previously admission deleted the backend
reservation, which made every player-hosted extraction publish fail with `NO_ACTIVE_RESERVATION`
and left the backend Loadout empty for the next Raid.

**Admission pending proof (FIX-56).** Local raid admission
(`IPlayerLoadoutService.TryConfirmLoadoutReservation` -> `LocalProfileStore.TryAdmitLoadoutReservation`)
discards the reservation and, in the same local write, stores its id as
`AdmissionPendingReservationId` (local profile schema 14; older caches decode with no mark). The mark
is the local proof that the items were used in a Raid even while the backend still lacks
`admittedAt`:

- `RemoteInventoryService.EnsureReservationAdmittedAsync` retries the idempotent admit in bounded
  rounds with progressive pauses on top of the per-request retry policy. Only backend proof clears
  the mark: a successful admit, or `NO_ACTIVE_RESERVATION` (the backend no longer holds that
  reservation). Exhaustion, `401` or a terminal code keep the mark.
- A reservation whose id is marked is never rolled back: the local store returns
  `ReservationAdmitted` and `RollbackPendingReservationAsync` for that id sends no request.
- On login, an un-admitted backend reservation whose id matches the mark is not an orphan to restore:
  it is discarded locally as a loss, re-admitted and then cleared on the backend as a loss. If the
  admit still fails, nothing is rolled back and the mark stays for the next login. A mark the backend
  contradicts (no reservation, another id, or that id already admitted) is cleared, and the existing
  admitted-loss path then applies.

**Backend reservation ownership (FIX-19).** The backend enforces the same ownership as
`LocalProfileStore`: while any reservation is pending, `POST .../stash/move-to-loadout`,
`POST .../loadout/move-to-stash` and `PUT .../prepared-equipment` return `409 RESERVATION_PENDING`
in every inventory schema version and leave the document, revision included, unchanged; the write
filter also requires no pending reservation. Unlike Unity, the backend still accepts a launch with a
different reservation id while an unadmitted one is pending, because orphan recovery relies on it: it
first restores the old reservation exactly as a rollback does, then derives the new one. Replacement
and rollback always restore, whatever the active Loadout and Equipment hold, so the total per
`lootId` is unchanged; legacy (v1) lists merge restored units into their single entry per `lootId`.
A defeat commit clears the pending reservation only when it is the one the result was played with:
the same `reservationId` (whether or not admission was recorded) or, for results without one, an
admitted reservation of the same raid. A later reservation keeps its items.

**Loss notice (FIX-53).** Technical Raid failures still consume the reservation as a loss, but no
longer silently: before `ClearLostParticipationReservation`, `SessionConnectionCoordinator` captures
the lost set (reserved items plus prepared Equipment of its own reservation) as a `RaidLossNotice`
(`RaidLossNotice.TryCreate`, built with `RaidResultsLootSummaryBuilder.TryBuildLost`) into the one-shot
`RaidLossNoticeSlot`. The first capture of a departure wins. Town consumes it once through
`TownRaidLossNoticePresenter` and shows the loss Results. The covered causes are:

- `RaidLossNoticeReason.RaidStartFailed`: a `BootstrapFailure` closure, which includes the
  expected-admission deadline.
- `RaidLossNoticeReason.ConnectionLost`: an unexpected shutdown of the participant's own runner without
  a retained reconnect ticket and outside an outgoing Host handoff
  (`RaidLossNoticePolicy.ShouldReportConnectionLoss`).

Defeat, voluntary abandonment and extraction keep their in-Raid Results and capture no notice.
Closing the application or crashing mid-Raid remains a loss without any notice: no code runs to
capture it and the loss is only cleared on the next login (accepted exception, FIX-53 S6). Neither the
notice nor the cleanup changes the rule above: admitted reservations are never rolled back.

**Reservation identity binding (FIX-22).** Unity loss clear and orphan rollback send
`expectedReservationId`, captured before local confirmation/rollback removes the reservation. The
participation coordinator retains the launch/reconnect reservation proof after admission consumes
the local pending snapshot; transport retries resend that same proof, never a newer Store value.
Login also binds remote-only orphan cleanup to the ID in the authenticated inventory payload.
Only a participation with no local reservation proof (for example a legacy reconnect ticket with
no reservation ID) retains the legacy omitted-ID cleanup behavior.

The backend retains guarded reservation clear and rollback support for callers that supply a reservation ID. `DELETE /character/me/inventory/reservation?rollback=true`
accepts optional `expectedReservationId` (query, or request body when omitted from the query). It must
be a 1–128 character identifier containing only letters, digits, `_` or `-`; invalid values return
`400 VALIDATION_FAILED`. A different active ID returns `409 RESERVATION_MISMATCH` without writes.
The ID is also part of the atomic account/revision write filter, so a replacement after the read
cannot be deleted; a failed atomic match returns `409 REVISION_CONFLICT`. Guarded already-absent
reservations are read-only, making repeated cleanup harmless. Omitted-ID callers retain the legacy
rollback/clear behavior, including its revision semantics; admitted-reservation protections remain.

TASK-278 removes the recovery-grant-specific Unity cleanup stage. Ordinary pre-admission
cancellation and failed-start rollback retain the normal reservation path described above;
automatic recovery grants and their consent bindings no longer exist. Full inventory/progression
reconciliation remains the authoritative hydration boundary for ordinary inventory reconciliation
and extraction completion.

### Extraction boundary

State Authority retains the raid result snapshot while Input Authority commits it to its
application-level Loadout. A valid admission consumes the pending reservation and leaves
that Loadout empty during the raid. Result items are `{ lootId, amount, modifiers? }`; equipment
units remain separate with `amount = 1`, while non-equipment may fold by `lootId`. The backend
validates legal modifiers against template rules and the gem set, never regenerates seeds, and
issues new instance IDs on commit for every equipment entry and every gem unit
([Item Instances §7](ItemInstanceArchitecture.md#7-extraction-and-reservation)). Reception uses
physical Town slots `0..n-1`; Equipment remains separately assigned. Raid slot positions and
provenance are not persisted; only gem instances carry an Origin, assigned on commit
([Item Instances §2](ItemInstanceArchitecture.md#2-model), §7). Stash is not an automatic extraction destination.
A new receipt is accepted only when the Loadout is empty and fits its capacity, so an unexpected pre-existing Loadout
fails without changing either inventory. An ACK is sent only after the current aggregate accepts
the transaction, and the raid inventory is cleared only after the ACK. Transport duplicates cannot
duplicate loot during the current process because extraction receipts remain in the aggregate.
Cross-process idempotency requires backend receipt persistence before this can be considered a
durable guarantee.

## Temporary limitations and failure policy

- The per-profile schema-13 file cache survives process exit but is not backend authority.
- PlayerPrefs never supplies a productive identity. Unsupported or unreadable caches block hydration;
  confirmed corruption can be replaced only through the explicit authenticated flow above.
- A backend load failure must remain visible and must not be replaced by a generated identity or
  legacy local profile.
- Durable progression and extraction acknowledgement require backend-confirmed, idempotent
  operations. In-memory success is temporary gameplay evidence only.

## Validation strategy

EditMode tests verify the process-local lifetime, profile boundaries, progression watermark
semantics and existing aggregate transactions. Codec and fake-file repository tests cover productive
cache behavior, including authenticated corruption recovery and rejection without writes. Manual
validation covers restart login, cache save failures and a complete Town-Raid-Town cycle. Backend
integration must add restart hydration, network failure/retry, revision-conflict, receipt-idempotency
and real Host/Client validation.
