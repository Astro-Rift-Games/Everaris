# Progression Architecture

## Sources of truth

`05 - Progresión Persistente, Experiencia y Niveles` owns the Game Design rules for
Expedition Experience, consolidation, levels and persistent Experience. This document
defines only their technical boundaries.

Persistent Level and Experience remain outside the Raid simulation. The Raid ledger owns
only provisional Expedition Experience. It does not apply `CharacterProgressionRules`,
write a profile, consolidate a result or present Results UI.

## Provisional experience ownership

Each admitted Raid participation owns one `PlayerExpeditionExperienceLedger`, co-located
with its `NetworkRaidParticipant` PlayerObject. The ledger belongs to the participation,
not to its temporary avatar, body, Input Authority or runner-local `PlayerRef`.

The ledger replicates four non-negative `long` accumulators:

- Kill Experience;
- Assist Experience;
- Exploration Experience;
- Extracted Loot Experience.

It also replicates the committed activity counts required by Results: PvE and PvP Kills,
PvE and PvP Assists, and valid first chest openings. Normal rewards enter through an explicit
`ExpeditionExperienceSource`; `None` and unknown values are invalid. A valid source maps to the
existing Kill, Assist or Exploration category, and its complete Experience candidate plus one
activity-count increment are committed atomically.

PvE Assists are produced authoritatively by Combat during the fatal resolution of a valid target. 
`DamageResolver` extracts the `RaidParticipantId` from the attacker and stores contributions within
a deterministic tick window in `CombatContributionTracker`. On death, eligible participants are
frozen via bitmask into `KillExperienceSource` (`EligibleAssistMask`). 

Rewards are applied to ledgers one by one, recording successes in `GrantedAssistMask`.
If a ledger is locked or rejects the reward, its bit is not granted. To guarantee partial completion
recovery, `KillExperienceSource` acts as the authoritative retry owner: it runs a local, tick-driven
retry loop in `FixedUpdateNetwork` that exclusively attempts to grant pending bits until `GrantedAssistMask == EligibleAssistMask`.
This preserves exact once-per-target rewards even across Host Migration without global polling or RPCs.

PvP Last Hit and Assists are produced by the victim avatar's
`PlayerPvpCombatCreditNetworkController` (TASK-246), not `KillExperienceSource`.
It freezes provisional credit on Active -> Downed, confirms it only on definitive Defeat of
that cycle, and cancels it on revive through direct `IDownedCycleObserver` notifications.
GD 19 §§4–6, 14 owns attribution: initial enemy/team affiliation, effective Active-target
damage, effective Restoration support and effective Empower basic attacks qualify; no new
contributions are recorded by the downing hit or against an already Downed victim.
Only provisional credits reset each cycle: contribution/support history stays eligible until
its configured tick window expires, including after revive. Latest effect kinds and ticks
are replicated beside their target-owned registers for audit. CC/debuff and orb blocks are excluded.

The player serializes non-negative `long` base PvP Experience (default 25). Confirmation
requests `PvpKill` for that base and `PvpAssist` independently for each selected teammate
(`_maxAssistsPerTarget` defaults to 0 = unlimited per Doc 19 §6.2, and a positive value optionally caps it; most recent contribution wins, ties to the lowest participant id)
at integer-floor base / 2 (25 -> 12). Ledger acceptance atomically advances the matching XP
and activity count before the producer consumes its pending bit. Missing recipients or rejected
ledgers remain pending and retry each second; non-Raiding recipients and non-positive amounts
are dropped without XP, while the confirmed attribution remains readable. Original source
Downed/Defeat state does not invalidate the relationship.

Cycle, source participant value, masks, confirmation, retry timer and contribution/support
ticks/kinds are `[Networked]`; `CopyStateFrom` restores them and a restore-spawn guard prevents
fresh initialization. Stable participant IDs require no remapping. Still-spawned defeated support
recipients use a runner-scoped fallback after current-avatar clearing. Known limits: despawned
original avatars/participants cannot resolve from the avatar `EntityId` in `DamageRequest`;
victim-avatar despawn loses pending retries, and unresolved participants can leave bits pending
until that despawn.
Single-runner state-copy coverage is not proof of real Host Migration.

Total Expedition Experience is derived from these accumulators and is never replicated as
a second source of truth. The public snapshot exposes only this gameplay breakdown.
Combat Experience is likewise derived as Kill plus Assist. Non-negative accumulators and a valid
complete `long` total make both projections safe without another replicated total or overflow rule.

## Deterministic domain and Fusion boundary

`ExpeditionExperienceRules` is pure C#. It validates the current breakdown, category,
positive amount, category overflow and total overflow, then produces a complete candidate
snapshot without mutating external state. It has no dependency on Unity, Fusion,
`RaidParticipantState`, persistence or Results.

`PlayerExpeditionExperienceLedger` is the Fusion boundary. It validates State Authority,
its co-located participant and the participant lifecycle before asking the pure rules for a
candidate. Normal Dungeon rewards are accepted only while the participant is `Raiding`.
The ledger commits all four accumulator values only after the candidate succeeds; every
rejection leaves the replicated breakdown unchanged.

Terminal participant states reject normal Dungeon rewards but do not erase the snapshot.
`PlayerExpeditionProgressionResolver` freezes the ledger only after every resolution and
application calculation has succeeded. The frozen breakdown remains the canonical provisional
snapshot used to reconstruct committed history.

## Derived character statistics

`CharacterDerivedStatisticsCalculator` is a pure C# projection over the effective
`CharacterAttributeState` plus aggregated external equipment resource modifiers. During a Raid,
consumers obtain the attribute snapshot from
`NetworkRaidParticipant`; the participant composes its frozen admitted state with any
session-only developer override before exposing it. The calculator does not query persistence,
testing UI or an avatar-owned copy.
Its immutable configuration supplies the current balance values for maximum Health, maximum
Stamina, maximum Mana and additional-Loot probability. Equipment bonuses and the flat bonuses of the conventional gems
(Fortaleza, Energía, Maná; `GemEffectTotals`, supplied to the `CharacterDerivedStatisticsCalculator.TryCalculate` overload that
takes them) are added directly to their matching maximum and do not modify Vitality, Resistance or Intelligence. The
maximum is `floor(base derived + equipment flat + gem flat)`; a percentage term, today only the Chaos Coin multiplier, is applied
afterwards by `CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier` to that floored maximum and floored again, so the
rounding comes last (Doc 25 §8, 08 §5-§7). The gem totals are owned by
[Item Instances §6.5](ItemInstanceArchitecture.md#65-conventional-gem-effects-task-345-as-built). Probabilities use integer basis points so deterministic
consumers can preserve fractional percentages without floating-point state.

In development, `ApplicationStashContext` owns one process-local
`RuntimeAttributeOverrideSession`. The local Town player can configure that state without mutating
`LocalProfileStore`; the same state is submitted to the Raid participant after the runner transition,
where State Authority validates and replicates it through
`RuntimeAttributeOverrideNetworkController`. Town is configuration-only: its persistent assignment
and prepared-Equipment commits keep their normal profile rules. The developer panel is attached only
to the local Town or Raid player presentation and can be collapsed without changing its state.

The projections own no runtime or persistent state and are not separately replicated. Strength,
Dexterity and Intelligence remain raw competencies read from `CharacterAttributeState`; they are
not copied into a parallel offensive-statistics model. `CharacterDerivedStatistics` includes
maximum Health, Stamina and Mana plus Luck, but excludes equipment defense because defense is not
derived from character attributes. `PlayerRuntimeStatistics` is the final immutable view that adds
Physical and Magical Defense from `EquipmentStatisticsModifiers`. Current Health, current Stamina,
equipment scaling and the authoritative Loot roll remain owned by their respective consuming systems.

`PlayerCharacter` consumes the final view through its `RaidAvatarParticipantLink` and co-located
Equipment controller. It caches the equipment-only projection against `EquipmentRevision`, then
caches the final view against that revision, the active Weapon Set (the gem totals depend on it) and the participant's
effective-attribute revision. An attribute change therefore invalidates maximum Health and Stamina even when Equipment is
unchanged. An unresolvable gem configuration leaves the statistics unresolved, like an unresolved link; no default is applied.
A runtime maximum increase does not heal; a
decrease clamps current Health authoritatively to the new maximum. `CharacterBase.Health` remains the
single networked current-Health value, while
`CharacterBase.MaxHealth` is a local projection and is not separately replicated. Fresh State
Authority player spawns initialize current Health from that effective maximum and the existing healing
pipeline uses the same value as its cap. `PlayerStaminaNetworkController` consumes the same final
view, initializes fresh Stamina to its equipment-adjusted maximum and clamps decreases without
recovering increases. Maximum Mana is exposed only as a calculated maximum because no Current Mana
owner exists yet. Non-player characters continue to use their authored prefab
maximum. A temporarily unresolved link uses the authored fallback without caching it so restored
participant/avatar references can resolve after Host Migration fixup.

## Definitive experience resolution

`ExpeditionExperienceResolutionRules` is a pure C# transition from a validated provisional
snapshot to one immutable `ExpeditionExperienceResolution`. Its outcome domain contains only
the definitive Progression results `Extracted`, `Defeated`, `Abandoned` and
`DefinitivelyDisconnected`; temporary disconnection, pre-Dungeon cancellation and the cause or
history that produced an outcome remain outside this domain.

`ExpeditionExperienceRetentionPolicy` supplies one independently configurable `0..10000`
basis-point percentage per outcome. The initial policy retains 100% after extraction, 20% after
defeat and 0% after abandonment or definitive disconnection. Resolution derives the validated
total from the preserved `ExpeditionExperienceSnapshot` and applies the percentage with integer
quotient-and-remainder arithmetic, so the result is floored without floating-point arithmetic or
an overflow at `long.MaxValue`. The complete original category breakdown remains available and
no second provisional total is stored.

The transition accepts an immutable previous resolution and rejects replacement once completed.
This deterministic one-shot rule does not store state by itself. `PlayerExpeditionExperienceLedger`
continues to own only provisional Raid Experience and does not resolve or apply it.

`ConsolidatedExperienceApplicationRules` is the separate pure C# transition that applies one
completed resolution to persistent Level and Experience. Its immutable application value has only
pending and applied states; an applied value retains the complete `ExperienceApplicationResult`.
Repeated application rejects before reevaluating the resolution or progression state. A completed
zero-Experience resolution is still consumed and produces a no-op result, while positive Experience
delegates level processing to `CharacterProgressionRules`.

`CharacterAttributePointGrantRules` is a separate pure consequence that consumes a structurally
consistent `ExperienceApplicationResult` and the current `CharacterAttributeState`. It never reads
an Experience curve or recalculates Experience, Level or `LevelsGained`; it only grants the configured
points per effective Level gained and preserves every assigned attribute. Its immutable grant has
pending and applied states, and a valid zero-Level transition is consumed as a no-op.

This one-shot protection depends on the consumer preserving and resubmitting the previous grant.
It prevents reuse of that consumed application but does not globally identify a Level transition,
deduplicate two fresh pending applications, or introduce a receipt, sequence or journal.

The local character aggregate stores the confirmed `CharacterAttributeState`. During progression
commit, `LocalProfileStore` gives the already calculated `ExperienceApplicationResult` to
`CharacterAttributePointGrantRules` and commits Level, Experience, available attribute points,
watermark and receipt as one process-local candidate. Receipt classification occurs first, so an
exact replay cannot grant points again. The store does not preserve a second point-grant receipt or
recalculate Level gains.

`CharacterAttributeAssignmentRules` is the separate pure transition that assigns exactly one
available point to one selected attribute. The caller supplies the current balance maximum; the
operation consumes one available point, preserves every other attribute and rejects atomically when
the identifier is unknown, no point is available or the selected value is already at or above that
maximum. The current maximum is 30 in both `ProgressionBalanceDefaults.InitialMaximumAttributeValue`
and backend `MAX_ATTRIBUTE_VALUE`. The backend rejects a maxed assignment with HTTP 422
`ATTRIBUTE_MAXED` and guards the atomic update with `$lt`. Loaders never clamp attributes:
profiles with values of 25 keep loading and can assign up to 30.
The maximum is an operational balance rule rather than a structural invariant, so an
existing `CharacterAttributeState` may remain structurally valid above it. The consumer is responsible
for exposing assignment only in Town; this domain rule has no UI, networking or persistence context.

The pure application domain does not identify a Raid participation, store state or write a profile.
`PlayerExpeditionProgressionResolver`, co-located with the participant and ledger, owns that
authoritative mapping and preserves one resolution together with its single application state.
Fresh admission injects and validates the confirmed Level/Experience baseline from the admitted
local profile. Level zero is the only missing-baseline sentinel. Fusion restoration preserves
the baseline and never replaces it with a fresh-composition fallback.

The resolver prepares all fallible work before mutation: authority, baseline, semantic cause,
participant lifecycle, unfrozen ledger snapshot, resolution and consolidated application. Its
commit then only freezes the ledger, copies outcome, retained basis points, consolidated Experience
and resulting Level/Experience, and writes `Committed` last. Public baseline, resolution and
application snapshots are side-effect-free; committed percentage and Experience are historical and
are not recalculated if balance changes. Repeated finalization returns `AlreadyCommitted`.

The commit also captures the three historical facts that cannot be recovered after the transaction
advances: exact eligible extracted-Loot Value, the next-Level Experience requirement and whether the
resulting Level is maximum. Extraction validates that its retained candidate belongs to the current
result and that its awarded Experience matches the ledger before capturing its Value; every other
outcome captures zero eligible Value. Maximum Level always stores a zero next-Level requirement,
while a non-maximum result stores one positive requirement.
The pending extraction candidate remains readable through `ProgressionPending`; it is cleared only
after the resolver has committed and the participant advances the transaction to `Complete`.

`TryGetProgressionResult` is available only after the resolver is committed and the ledger frozen.
It combines the existing committed resolution and application snapshots, frozen activity counts,
eligible Value and Level-progress facts into an immutable `ExpeditionProgressionResult`. Reading it
never evaluates producers, retention, Level application, the Experience curve or persistence.
Results presentation captures the first successful read as its local immutable snapshot and does
not query or replace it again during that active binding. Resolver commitment therefore makes the
summary available independently from profile commit: pending, retryable or failed commit
may change its own feedback and keep Return disabled, but cannot hide or alter an available summary.

The accepted semantic causes are extraction confirmed, defeat confirmed, voluntary abandonment
confirmed and definitive disconnection confirmed. `Aborted` is only a technical lifecycle state and
never implies an outcome. Bootstrap/pre-Dungeon cancellation has no participation Experience to
resolve. There is no active Host cancellation (removed by FIX-49); a Host abandons with the same
voluntary-abandon outcome as any participant.

## Process-local result sequence and consolidation

`LastAppliedProgressionResultSequence` is the last progression result confirmed by the current
process-local profile aggregate. It is not durable across application restart and is not a counter
of every result ever produced by State Authority. It does not restart at zero for every
participation. Each fresh admission transports the current
watermark. `NetworkRaidParticipant` initializes `ResultSequence` from that baseline, and its one
definitive result proposes exactly `baseline + 1`.

The local profile accepts a new result only when its sequence equals the current process-local
watermark plus one. After a successful atomic aggregate commit, that sequence becomes the new
watermark. If a result cannot be committed to the process-local profile, including one produced for a
definitively disconnected client, it does not permanently consume a profile sequence. A later
admission may therefore propose the same `watermark + 1`. This deliberate local-only contract
does not add backend recovery, remote synchronization or another authoritative store.

After the resolver commits its immutable resolution, Input Authority asks `LocalProfileStore`
to persist the matching `ProgressionReceipt`. `Success` and an exact `AlreadyApplied` permit an
ACK. `PersistenceFailed` remains retryable without ACK. `Stale`, `Conflict` and `Invalid` are
terminal local failures and never ACK. `AlreadyApplied` requires the sequence to equal the
current watermark and `LastProgressionReceipt` to match exactly; an older sequence is always
`Stale`, because later profile progress does not prove which historical receipt was applied.

State Authority accepts an ACK only for the participant's current Input Authority, ProfileId,
raid generation, definitive resolution and current `ResultSequence`. Extraction, defeat and
voluntary abandonment cannot authorize Return before this process-local commit ACK. The ACK flag and resolver
state are networked with the participant, so Host Migration preserves confirmed and pending work.
The ACK confirms the process-local profile commit only and never publishes `IsReturnAuthorized`. After a snapshot is
available and the ACK plus outcome-specific barriers are observable, presentation may enable its
button and issue an explicit `RequestReturn`. State Authority revalidates the request before
publishing `IsReturnAuthorized`; `SessionConnectionCoordinator` remains the sole owner of the
subsequent Raid-to-Town transition.

The complete terminal flow is:

```text
resolver Committed + ledger frozen
-> Results snapshot available
-> process-local profile commit ACK
-> Return button locally eligible
-> explicit RequestReturn
-> State Authority validation
-> IsReturnAuthorized
-> SessionConnectionCoordinator
-> Town
```

## Town progression presentation

Town presents only the confirmed Level and Experience already stored by the local profile:

```text
LocalProfileStore
-> ApplicationStashContext.ProfileCommitted
-> TownProgressionBinding
-> local Town progression HUD
```

The binding subscribes before its initial read so a commit cannot be missed between those two
operations. That initial read is always performed when the local `SocialPlayer` enters or returns
to Town, because the relevant commit may have completed during the Raid before the Town HUD existed.
Later `ProfileCommitted` notifications refresh an active HUD only when they identify the observed
local `ProfileId`.

The Town HUD does not consume `ExpeditionProgressionResult` or any Results presentation snapshot.
Results retains its independent immutable, read-only summary of one participation; Town observes
only the current confirmed values exposed by `LocalProfileStore` and never recalculates or grants
Experience.

Town attribute assignment follows the same confirmed-profile presentation boundary. Its binding
reads `CharacterAttributeState` through `LocalProfileStore`, refreshes after a matching
`ProfileCommitted`, and derives button availability from `CharacterAttributeAssignmentRules` and
the Town Ready gate. `TownAttributeAssignmentPresentation` and its binding disable all assignment
buttons while Ready; the presenter also refreshes when the panel opens and after a blocked attempt.
`TownAttributeMutationEndpoint` checks `TownEquipmentMutationGate.CanMutate` before touching
`LocalProfileStore`. A blocked attempt reaches neither the store nor
`POST /character/me/progression/commit`. Ready is host-authoritative Fusion session state, not
backend state: as with equipment and abilities, this gate is enforced at the Unity mutation
boundary. Backend Ready validation remains a limitation/follow-up.
The UI neither grants Level-up points nor mutates attributes optimistically. Attributes and points
form part of the character state currently maintained by the process-local aggregate and are
intended for durable persistence through the future backend integration.

The attribute panel is a tab of the Town player menu (`TownPlayerMenuArchitecture.md`). The menu owns
its hotkey, Escape handling and input-suppression token; the presenter only registers the tab and keeps
the binding and assignment flow described above.

## Attribute respec (TASK-304)

GD 04 §11 and GD 22 §6 own the Respec rule and its gold sink; this section defines only the
technical contract. Respec is backend-authoritative: the backend resolves the cost, debits gold,
resets attributes and re-evaluates equipment in one guarded update. Unity sends the request and
applies the authoritative response; it never computes the cost, the pool or the unequipped items.

As with attribute assignment, Unity enforces the Town Ready gate: Respec is available only while
the player is No Listo, checked at the Unity mutation boundary (see
[Town progression presentation](#town-progression-presentation)). Backend Ready validation remains
a follow-up. The backend independently rejects Respec while an expedition reservation is pending,
matching ability purchase.

### Town flow: the Mentor NPC

The Town entry point is a dedicated interactable NPC, the Mentor (provisional display name, owned
by Game Design). The attribute panel only assigns points and carries no respec widget.

- `TownRespecNpc.prefab` has a `NetworkObject`, `TownRespecNpcInteractable`, `InteractionPromptMetadata`,
  `TownNpcDirectionalView` and a `TownNpcDialogueTrigger` with one short line. Like the other
  Town NPCs, the interactable registers in the runner's `EntityRegistry` and its `Interact` only
  confirms the interaction; it never changes the profile. The art is a placeholder: the modular
  base body on the shared `TownNpcIdle` controller, with no NPC-exclusive set.
- `TownRespecNpcPresenter` lives on `SocialPlayer` and acts only for Input Authority, because
  `InteractionResolved` and the dialogue completion are raised on the owning client alone. After a
  confirmed interaction and the NPC's dialogue it opens `TownRespecPanelView`: the six current
  attributes, the points that will return to the pool, the cost (the server value `respecCost`,
  read through the existing cost refresh when the profile does not know it yet), the block or
  result message, and Confirmar / Cancelar with the explicit confirmation text. Opening offers the
  confirmation straight away; a blocked state shows its reason and only Cancelar remains.
- Confirmar sends one request through `TownRespecSession` and `AttributeRespecService`; only the
  authoritative response reaches the profile, through `LocalProfileStore.ApplyConfirmedRespec`. The
  rule, the endpoint and the idempotency below are unchanged by the entry point.
- The presenter and the attribute presenter share one `TownAttributeAssignmentGate` per local
  player: the Ready lock (`TownEquipmentMutationGate`, as every Town build change), a respec waits
  for an attribute commit in flight, and assignment waits for a pending respec.
- While the panel is open the presenter owns the gameplay input suppression, closes on the close
  key, the interact key or when the player moves away, restores the NPC's facing, and keeps a
  request that is still awaiting the backend (and its interlock) when the panel is closed.

### Rule

- All six attributes become 0 (the GD minimum per attribute) and `availablePoints` becomes every
  owned point: previously assigned points plus the existing pool. Level and Experience are unchanged
  and no point is created or destroyed.
- Requirements are re-evaluated against the reset attributes in the same atomic update. Prepared
  weapons that no longer meet their minimums return to the loadout, preserving their instance on
  inventory v3 (see [Item Instances §4.1](ItemInstanceArchitecture.md#41-schema-v3)), and their
  prepared slots clear. Prepared ability slots that no longer meet their requirements become `''`.
  `unlockedAbilities` is never touched.
- A loadout without room for every unequipped weapon rejects the whole Respec with
  `409 INVENTORY_FULL` before any write; gold, attributes and equipment are unchanged. Moving a
  weapon also requires a migrated inventory (`409 INVENTORY_MIGRATION_REQUIRED` otherwise).
- Rejections (no assigned points, insufficient gold, pending reservation, stale revision, full
  loadout) never modify gold, attributes or equipment.

### Endpoint

| Route | Request | Success |
| --- | --- | --- |
| `POST /character/me/progression/respec` | `{ transactionId, expectedRevision }` | `200 { alreadySecured, transactionId, cost, currency, characterAttributes, level, experience, preparedEquipment, preparedAbilities, stash, loadout, revision }` |
| `GET /character/me/progression` | none | Existing payload plus `respecCost` (the configured cost, for display) |

`currency` is the remaining gold, `cost` the amount debited, and `revision` the new revision
(incremented once). `preparedEquipment`, `preparedAbilities`, `stash` and `loadout` carry the
authoritative post-Respec state so Unity can replace its local copy without a second fetch.

Errors use the standard backend body, with the code in the `error` field:

| Status | Code | Cause |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | Missing/empty `transactionId` or invalid `expectedRevision` (rejected by the route validator) |
| 400 | `INVALID_TRANSACTION_ID` | `transactionId` is not a non-blank string when it reaches the service |
| 400 | `INVALID_REVISION` | `expectedRevision` is not a non-negative integer number when it reaches the service; e.g. over HTTP the string `"1"` passes the validator's integer check, but the service requires a JSON number |
| 404 | `CHARACTER_NOT_FOUND` | The account has no character |
| 422 | `NO_ASSIGNED_POINTS` | All six attributes are already 0 |
| 422 | `INSUFFICIENT_FUNDS` | Gold is below the configured cost |
| 409 | `RESERVATION_PENDING` | An expedition reservation is pending |
| 409 | `REVISION_CONFLICT` | `expectedRevision` is stale |
| 409 | `TRANSACTION_ID_REUSED` | The `transactionId` belongs to a receipt of another operation |
| 409 | `TRANSACTION_RETENTION_EXCEEDED` | A timestamped id is older than the receipt window |
| 409 | `INVENTORY_FULL` | The loadout cannot take an unequipped weapon |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | A weapon must be unequipped but the inventory is not migrated for the active protocol gate, so it cannot be moved to the loadout |

### Idempotency

A successful Respec records a receipt of `type: 'respec'` (with the debited cost) in
`appliedShopReceipts`, in the same update as the debit. It shares the 64-receipt window and the
`shopReceiptWatermark` with the other receipt writers (`ShopReceiptRetention`). Replaying a
`transactionId` that has a receipt, including a concurrent duplicate that lost the guarded update,
returns `200` with `alreadySecured: true` and the recorded `cost`, and never charges twice. The
replay response reports the character's current attributes, equipment and revision, not a snapshot
frozen at the first call. Receipt classification precedes the reservation, revision and funds
checks, so a replay succeeds even after the revision advanced.

### Configuration and requirement mirror

- The cost lives in `backend/src/config/commerceConfig.json` as `services.respecGoldCost`
  (provisional `100`; the final value is balanceable per GD 22 §13) and is resolved by
  `backend/src/config/respecConfig.js`. An absent value falls back to the default; a value that is
  not a non-negative safe integer fails at load. Changing the cost requires no change to the rule
  or the flow. Unity displays the server value (`respecCost`) and never hardcodes a cost.
- `backend/src/config/attributeRequirements.js` mirrors the Unity `WeaponDefinition` and
  `AbilityDefinition` attribute requirements so the backend can re-evaluate equipment.
  `backend/tests/attribute.requirements.parity.test.js` fails when the mirror drifts from the Unity
  assets. Items and abilities without an entry have no requirements.

## Producer idempotency

The ledger receives only a reward that its authoritative producer has already recognized
as valid. It does not maintain a universal reward identifier or a replicated journal.
Each Kill, Assist, chest and extracted-Loot producer owns the exact one-shot state
appropriate to its domain.

Each producer must use authoritative, deterministic state that survives resimulation and,
when required, Host Migration. `PlayerRef`, a remappable `NetworkId`, `SimulationTick`, a
process-local counter or other non-restorable state is not sufficient by itself. Existing
one-shot damage results, first-opening state and Loot provenance/consumption are examples
to inspect, not a mandatory shared abstraction.

The producer integration order is:

1. validate that the producer-specific one-shot reward remains available;
2. synchronously request ledger application from State Authority;
3. let the ledger calculate, validate and commit its candidate internally;
4. preserve the producer reward when the ledger rejects it;
5. after acceptance, immediately complete the producer's one-shot transition in the same
   synchronous State Authority execution.

No producer may place an `await`, intermediate RPC or irreversible effect between ledger
acceptance and its one-shot transition. This is a direct simulation relationship, not a
generic transaction service or coordinator. Each producer integration must validate its own
resimulation and Host Migration behavior.

## Kill Experience producer

Each eligible PvE target owns one `KillExperienceSource`, registered in the runner-scoped
`EntityRegistry` under the target's canonical `EntityId`. Its serialized non-negative `long`
is independent from Extraction Progress configuration. The source replicates only `IsGranted`;
availability is derived from a positive configured value and that one-shot flag being false.
Its ledger source is explicitly `PveKill`; the current producer guarantees creature targets and
must not be reused for PvP without a separate authoritative affiliation integration.

After an authoritative applied fatal result, `DamageResolver` resolves the Last Hit attacker as
a current Raid avatar, follows `RaidAvatarParticipantLink` to its stable
`NetworkRaidParticipant`, and passes the co-located ledger directly to the source. The source
uses the required synchronous ledger-before-consumption order: it revalidates availability,
requests `Kill` application, preserves availability on rejection, and sets `IsGranted` only
after ledger acceptance in the same State Authority execution. There is no pending state,
retry, RPC, generic transaction service or coordinator.

Fusion snapshots and `CopyStateFrom` preserve `IsGranted` with the defeated target. Fresh
State Authority spawns initialize it to false; Host Migration restore spawns do not overwrite
the copied value and require no reference fixup. The current Kill Experience producer integrates creatures only.
Player Kill Experience has its own Downed-cycle producer described above. It uses the existing
`RaidInitialAffiliationSnapshot` contract to distinguish initial enemies/allies, failing closed
when affiliation cannot be resolved; runtime role and connection identity never substitute for it.

## First-open Exploration Experience producer

`NetworkLootContainerInteractable` owns a serialized non-negative first-open Experience
reward and two replicated pieces of producer state: the resolved one-shot and its stable
owner `ProfileId`. These are independent from the existing `FirstOpenResolved` state and
first-open Extraction Progress reward. Container contents affect only the existing Progress
path; an empty eligible chest may still grant Exploration Experience.

On every otherwise valid authoritative interaction while the Experience reward remains
unresolved, the interactable resolves the `InteractorId` as a current Raid avatar, follows
its `RaidAvatarParticipantLink`, and validates the co-located participant. The first valid
participant claims ownership before ledger resolution. An absent ledger or ledger rejection
keeps both that owner and the one-shot pending; another participant cannot replace the owner,
while a later interaction by the owner may retry. Ledger acceptance is followed immediately
by `FirstOpenExperienceResolved` in the same execution.

The owner uses the participant's replicated `NetworkString<_32>` `ProfileId`, not a
remappable `NetworkId`, `PlayerRef` or avatar identity. Fusion snapshots and `CopyStateFrom`
preserve the owner and resolved state with the container. Fresh State Authority spawns clear
both fields, while Host Migration restore spawns do not overwrite copied values. XP success,
rejection or ineligibility never gates the existing interaction or Extraction Progress path,
and the Progress result cannot undo or repeat accepted Experience.
An accepted reward uses `FirstOpenChest`, so its Exploration Experience and first-opening count
advance in the same authoritative operation.

## Extracted Loot Experience

The normal Dungeon API continues to reject the `ExtractedLoot` category. Confirmed extraction
uses a separate ledger operation that accepts the matching `ResultSequence`, changes only
`ExtractedLootExperience`, and preserves Kill, Assist and Exploration Experience. The ledger stores
the resolved extraction sequence because retry and Host Migration must distinguish a newly applied
candidate from the same candidate already applied. This is a single producer marker, not a generic
reward journal.

Raid loot provenance preserves quantified `Dungeon` and `Player(RaidParticipantId)` buckets through
transfers, Equipment, world drops, corpses, snapshots, Host Migration and the pending extraction
boundary. The authority assigns the stable Raid-scoped ID from the frozen admission cohort while
`NetworkRaidParticipant` retains the independent logical `ProfileId`. Provenance therefore accepts
the repository's full ProfileId domain without storing, hashing, truncating or normalizing it.

`RaidLootEligibilityResolver` is a pure projection over `PlayerExpeditionLootSnapshot` and
`RaidInitialAffiliationSnapshot`. Dungeon quantities are eligible; Player quantities are eligible
only when their original participant belongs to a different initial `RaidTeamId` than the extractor.
The resolver validates exact totals and never mutates provenance or Experience state.

`IRaidLootValueSource` is independent from `ExtractionValuePerUnit` and `SellValuePerUnit`.
The current `RaidLootValueCatalog` is a replaceable local source with one positive `long` Value
per productive `LootId`; its values are provisional configuration, not economic balance.
`ExtractedLootExperienceCalculator` multiplies only eligible quantities by their configured Value,
sums with checked `long` arithmetic and applies a `1..10000` basis-point rate using integer quotient
and remainder. The current rate is 1000 basis points. Missing or invalid Values for eligible
quantities, invalid rates and overflow reject the complete calculation without mutating eligibility.

`ExtractedLootExperienceProducer` remains a non-networked owner of the static Value catalog and
rate. Before persistence, State Authority calculates one candidate from retained authoritative
ownership and stores its eligible Value and awarded Experience on the participant, bound to the
current `ResultSequence`. This durable candidate is not granted Experience and is never
recalculated for the same transaction after retry or Host Migration.

The extraction phases are `AwaitingExperiencePreparation`, `AwaitingPersistenceAck`,
`ExtractedLootPending`, `ProgressionPending` and `Complete`. After persistence ACK and exact-clear,
the ledger applies the candidate idempotently. New application, the same sequence already resolved,
or a valid zero award advances to `ProgressionPending`; a real failure keeps the candidate pending
and leaves Progression unfrozen. Once pending Progression begins, retries never execute extracted
Loot again. Only resolver `Success` or `AlreadyCommitted` completes the transaction.

## Host Migration and reconnection

The ledger is a NetworkBehaviour on the participant NetworkObject. Fusion snapshots and
`CopyStateFrom` therefore restore its accumulators together with the participant. The
ledger has no restore-time initialization and no NetworkId reference requiring remapping.

Mid-Raid reconnection is supported for retained `Raiding` participants. Reconnecting rebinds
the same `ProfileId` to the existing participation and ledger, as detailed in
`RaidConnectivityContinuityArchitecture.md`. A definitive disconnection (which triggers
progression resolution for defeat/abandonment) now only occurs when a disconnected
participant falls back due to exhaustions/no recovery decider.

## Transient Town progression feedback (TASK 220)

`LocalProfileStore.ProgressionCommitted` publishes an immutable `ExperienceApplicationResult` only
after a newly committed authoritative Raid progression receipt has persisted. It is not the generic
profile notification: login synchronization, development changes, duplicate receipts and failed saves
do not publish it. `ApplicationStashContext` owns `ConfirmedProgressionFeedbackQueue` and records that
notification before forwarding the generic profile refresh. This transient application-scoped queue
survives the Raid-to-Town runner transition but is cleared when the profile context is reinitialized.
It is not persisted and is never reconstructed from old login progress or a Results snapshot.

Town presentation drains the matching profile's queued facts only after its authored view exists.
`TownProgressionView` performs a short initial pulse, continuously fills through every intermediate
level threshold, and ends at the exact confirmed level/remainder with a slightly larger completion
pulse. All interpolation is local presentation; no progression rule or profile mutation runs from it.
Opening the player menu pauses the view without replaying or re-consuming the notification.
The existing Town menu owns a serialized Attributes access button and count badge; the count projects
confirmed available points and the badge is hidden at zero, including after cleanup.
