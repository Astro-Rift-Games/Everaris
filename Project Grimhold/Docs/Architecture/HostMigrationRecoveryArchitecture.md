# Host Migration recovery-only multi-client

## Context and scope

Host Migration is the single mechanism that moves the Raid Host role to another
participant while a Raid is active. A Raid never depends on one person: when the
Host leaves the Dungeon, voluntarily or not, the role passes to a connected
participant who is still inside it (decision of 2026-11-01, FIX-US-08). It is
entered only from Fusion's `OnHostMigration` callback while the source
`NetworkMatchController` is exactly `InProgress`. A crash received while the Raid
was already `Closing` or `Finished` is intentionally outside this stage.

Two triggers share the replacement flow specified below:

- **Abrupt Host loss** (crash, kill, network loss): recovers from Fusion's latest
  snapshot (automatic every 10 s, `HostMigration.EnableAutoUpdate`).
- **Voluntary Host exit** (Return after Defeat or Results, Return after a completed
  extraction, or Abandon followed by Return): the outgoing Host resolves its own
  participation first, then hands the role off. See
  [Voluntary Host exit](#voluntary-host-exit-handoff).

There is no Host-only exit and no Cancel Raid: the Host uses the standard Abandon
and Results Return of any participant. `RaidClosureReason.HostCancellation`,
`NetworkMatchController.TryCancelRaid` and the Cancel Raid menu action were removed
(FIX-49); the `RaidClosureReason` byte value `1` stays reserved so networked values
keep their meaning. A plain runner shutdown that is not a handoff does not migrate the
Raid: Photon closes the room and the Clients leave (FIX-48 report, section 1).

## Voluntary Host exit (handoff)

The Host resolves its participation through the same server paths as a Client
(corpse generation, loot settlement, progression result and commit). Only then does
the role move, so the outgoing Host loses nothing it would not lose as a Client.

1. **Requests.** `NetworkRaidParticipant.RPC_RequestAbandon` and `RPC_RequestReturn`
   use `RpcHostMode.SourceIsHostPlayer`, so a call made by the Host on its own
   participant reports the Host player as `RpcInfo.Source` (the default
   `SourceIsServer` reports `PlayerRef.None` and `TryResolveReturnRequester` would
   reject it). `HostHandoffPolicy.AcceptsExitRequest` admits the operational Host
   only while the Raid is `InProgress`; `HostHandoffPolicy.CanAuthorizeReturn`
   defers a Host Return after a voluntary Abandon until the progression result is
   committed.
2. **Routing.** While the Raid is `InProgress` and at least one remote participant is
   connected and `Raiding` (`NetworkSpawnManager.CountConnectedRaidingRemoteParticipants`),
   the Host's Results Return goes through the participant Return RPC
   (`HostHandoffPolicy.ShouldRouteHostReturnThroughParticipant`,
   `RaidResultsReturnPolicy.CanRequestHostHandoffReturn`). Abandon alone never starts
   the handoff: the Host sees the loss Results like any participant and the handoff
   starts when it presses `Volver`.
3. **Resolved exit.** The Host's exit is resolved when its own participant has
   `IsReturnAuthorized` (`NetworkSpawnManager.IsLocalHostExitResolved`).
   `SessionConnectionCoordinator.ObserveHostHandoff` then calls
   `AttemptHostHandoffAsync` -> `HostHandoffService.TryHandOffAsync`, which asks
   `HostHandoffPolicy.Decide`:
   - `HandOff`: at least one connected `Raiding` participant remains. The Host pushes
     a snapshot (`PushHostMigrationSnapshot`) and, only if Photon accepts it, shuts the
     runner down with `ShutdownReason.HostMigration`
     (`FusionHostHandoffRunner`). Fusion promotes a Client and the replacement flow
     below runs.
   - `CloseNormally`: no `Raiding` participant remains. There is no handoff; the Raid
     closes through the normal `NaturalCompletion` path and the Host leaves through
     the Results Return that waits for `Finished` and for remote peers (see
     [Lobby and Session Transition](LobbyAndSessionTransitionArchitecture.md)).
   - `Stay`: not the server, not `InProgress`, or the exit is not resolved yet.
   A rejected snapshot (`HostHandoffOutcome.SnapshotRejected`) is never a handoff: the
   Host keeps the role, retries after 3 s, and the room is never closed for the others.
4. **Outgoing peer.** `SessionConnectionCoordinator.ShouldRecoverRaidShutdown` is told
   the shutdown is the peer's own handoff (`isOutgoingHostHandoff`), so only the
   outgoing Host recovers to Town, immediately and without waiting for anyone. Every
   other peer keeps suppressing Town recovery because the replacement flow owns the
   runner.
5. **Roster.** The replacement Host classifies the historical Host with
   `HostMigrationRosterPolicy.ClassifyHistoricHost`, from replicated state only: a
   participant with `IsReturnAuthorized`, or `Aborted` with
   `VoluntaryAbandonConfirmed`, is `DepartedTerminal` (so a Host that confirmed Abandon and
   dropped before pressing `Volver` is also released); anything else is `Unresolved`.
   A departed-terminal Host is marked terminal/no-rejoin, never re-finalized as
   `Aborted` and never persisted again. `ReleaseDepartedTerminalHostMigrationProfiles`
   despawns only its `NetworkRaidParticipant` and clears the body's Input Authority;
   its corpse stays lootable.
6. **Announcement.** After adoption, `HostMigrationLifecycleController` publishes
   `HostHandoffAnnouncement.Format(...)` through `HostHandoffNoticeSlot`, and
   `RaidDownedHudPresenter` shows it to the remaining participants:
   `{Nombre} salió. {Nuevo} es el nuevo Host.`. Names come from the replicated
   `NetworkRaidParticipant.DisplayName` (set by State Authority at admission from the
   backend-signed ticket and sanitized by `RaidDisplayNamePolicy`); when unavailable the
   text falls back to `El Host` / `Otro jugador`. The notice is published for every
   completed migration, including abrupt loss.

The operational Host is runner-scoped. `NetworkSpawnManager.TryResolveReturnRequester`
derives it from the State Authority peer; the frozen `RaidLaunchContext.HostProfileId`
identifies only the historical Host of the original runner.

### Chained migration (TASK-403)

`NetworkMatchController.OperationalHostParticipantId` is replicated and records the participant that
took the Host role over. It stays invalid until the first migration, when the Host is still the frozen one
(`HostMigrationRosterPolicy.ResolveOperationalHost`). The replacement Host reads it from the restored snapshot,
which names the Host that departed, and overwrites it with itself before opening the recovery window, because
an automatic snapshot can be taken inside that window.

- The source Host and the frozen Host both count as departed: neither is awaited nor readmitted. The frozen Host
  can still be in the snapshot when the intermediate Host dropped before sealing.
- The notice names the source Host.
- After adoption the replacement Host pushes one snapshot (`HostHandoffService.TryPublishSealedSnapshotAsync`), so a
  second loss does not depend on the 10 s automatic interval. It is best effort: a rejected push is logged and never
  undoes the migration. A Host lost before that push resumes from the last snapshot Photon holds.
- Photon selects the new Host. The project has no election of its own.
- A kept corpse outlives its participant, so a later snapshot carries it with a link to an object that is not there. The
  restorer drops the stale link (`HostMigrationSnapshotRestorer.ApplyEntityIdFixups`) and the corpse stays lootable. This also
  applies to a first migration after a Client abandoned and left. A living avatar without its participant still fails the restore.
- A profile closed by an earlier migration has no participant in the next snapshot and cannot come back: reconnects without a
  retained participant are refused and the recovery window never creates a participant.
- Each peer can follow a further migration only after it adopted its own replacement runner. Before that, its launcher still
  owns the previous runner and rejects the nested migration; that peer ends by its 65 s lifecycle budget as a failed migration.
- A Client that came back through the in-app reconnect has no `RaidLaunchContext`, so `OnHostMigration` rejects it. It can
  neither follow a later migration nor be promoted. Open follow-up.

### Loot suspension (TASK-403, AUD-INV-Q10)

`HostMigrationLootSuspensionPolicy` suspends the loot operations listed below on State Authority from the moment a Host starts a
handoff until it is rejected, and on a replacement Host from its start until the roster is `Closed` (`Failed` stays
suspended). It is server only: a replacement Client never leaves `Inactive`, so a Client-side check would block it forever.

`HostMigrationLootGate.IsSuspended(runner)` is read by container transfer, drop, split/merge, sort, gem socketing, equip and
unequip, container opening, lockpicking, pickup collection, the Dungeon socket Altar, the Downed handoff and the goblin
dislodge/collection. A refused request uses the rejection its controller already had, so nothing is left in flight; an Altar
ritual is interrupted without cost. Not suspended: weapon-set swapping (moves no item), consumable use
(`PlayerConsumableNetworkController`) and the conversion of a dead body into its corpse.

## Authority and routing

Every process owns a local 65-second lifecycle budget beginning at its own
`OnHostMigration`; it is not a synchronized cross-process timestamp. Startup,
scene replacement, and snapshot restore may use at most the first 30 seconds.
The authoritative recovery window may remain open for up to 30 seconds after
restore, within the remaining local budget.

The replacement role is derived from the started runner, not assumed from the
old peer:

```text
GameMode.Host + IsServer     -> RecoveredAsHost
GameMode.Client + !IsServer -> RecoveredAsClient
anything else               -> failure
```

Only `RecoveredAsHost` receives `HostMigrationSnapshotRestorer` as its resume
callback and publishes authoritative completion. `RecoveredAsClient` never runs
the restorer or server completion. It waits for its replicated local
`PlayerObject`, durable `ProfileId`, Raid generation, and authorities, then
adopts the replacement runner.

## Sources of truth and ownership

`NetworkRunnerFactory` initializes `NetworkSpawnManager` before `StartGame`.
Consequently that runner-scoped manager owns the entire recovery roster,
including arrivals received before the restored `NetworkMatchController` exists:

- `ProfileId -> new PlayerRef` early arrivals;
- `ProfileId -> restored participant NetworkObject`;
- eligible and unresolved profile sets;
- `ProfileId -> current PlayerRef` recovered mappings;
- terminal/no-rejoin profiles for the restored Raid generation;
- recovery state `Inactive -> Open -> Sealing -> Closed`, or `Failed`.

`HostMigrationLifecycleController` owns only asynchronous orchestration, local
deadlines, role routing, cleanup, and final launcher adoption. Stable identity is
always `ProfileId`; an old `PlayerRef` is diagnostic snapshot data only.

Normal admission and recovery admission are disjoint. A valid early arrival is
queued without creating a participant or avatar. After restore it is validated
against the frozen cohort, restored generation, participant state, and terminal
policy before its existing participant is assigned Input Authority and becomes
its `PlayerObject`. No recovery fallback executes fresh bootstrap.

## Recovery eligibility

Eligible survivors are frozen-cohort profiles whose restored participant is
non-terminal `Raiding` or `Defeated`, plus `Extracted` participants whose extraction
commit is still pending (`ExtractionExperiencePhase` is not `Complete`, FIX-51). The historical
Host (it has left the session; see [Voluntary Host exit](#voluntary-host-exit-handoff) for how a
resolved exit is released), Controlled Return, `Extracted` with a completed commit, `Aborted`,
Return-authorized, and known terminal profiles are never eligible. A recovered `Extracted` participant gets its avatar
Input Authority back so `RPC_CommitExtractionOnInputAuthority` and the ACK complete on the
replacement Host; the republish is idempotent through the `(raidGenerationId, profileId,
resultSequence)` receipt (backend `alreadyPublished`/`alreadySecured`, local `AlreadySecured`). The republish is rebuilt by the
replacement Host from the restored avatar, and the admitted loot provenance of FIX-104 is Host-side, non-networked data that a Host
Migration does not restore (`ExtractionArchitecture.md`, "Loot provenance in the extraction commit"): a republished result may
therefore carry **weaker provenance** than the first publication (carried-in units resolve to `town`; never stronger, so it is fail
closed). Because the republish comparison ignores provenance (stackables are compared by total per `lootId`, equipment and gems
exactly), **the backend keeps the first stored result** and answers `alreadyPublished`: the first publication, made by the Host that
still had the admitted provenance, wins, and a republish with different provenance never replaces it. Only a difference in `lootId`,
amount or modifiers is `RESULT_CONFLICT` (`LocalPlayerPersistenceArchitecture.md`, "Republish after Host Migration (FIX-51)").
Once complete it follows the normal terminal path. If it does not rebind before sealing, its
participant and avatar are kept (authority cleared, terminal/no-rejoin, never despawned), the same
as a non-migration disconnect with a pending commit. The promoted Host's own local profile uses the same rebind path as any
other survivor.

During `Open`, an unexpected `PlayerLeft` invalidates the recovered mapping,
clears participant/avatar authority, and returns that profile to unresolved. It
may rebind the same restored objects again only within this recovery window.

## Atomic roster sealing

Sealing is one synchronous runner-thread boundary with no `await` between its
authoritative operations:

1. transition `Open -> Sealing` and reject new arrivals;
2. reconcile recovered mappings against current `Runner.ActivePlayers` and
   current `PlayerObject` mappings;
3. invalidate absent mappings and terminalize every unresolved participant;
4. validate the final active roster and gameplay authorities;
5. clear early/pending state, transition to `Closed`, and publish completion.

A callback observed during `Sealing` may still invalidate a recovered mapping.
The final validation queries current runner state rather than trusting a roster
copy created before sealing.

## Unrecovered finalization

An unrecovered `Raiding` participant takes the Host-Migration-specific
`Raiding -> Aborted` route. It does not set `IsReturnAuthorized`, does not invoke
Return or persistence, clears authority/routing, records terminal/no-rejoin, completes the
material closure already owned by Networking, resolves Progression explicitly as
`DefinitivelyDisconnected`, and despawns its avatar and participant. TASK-110 does not define a
new Loot policy for that material closure.

An unrecovered `Defeated` profile loses its participant, `PlayerObject`, routing,
and Input Authority and becomes terminal/no-rejoin. The independent defeated
avatar/corpse NetworkObject and its `NetworkLootContainer` remain authoritative;
only the separate `NetworkRaidParticipant` is despawned. The same holds for an `Aborted` profile whose body already became
a lootable corpse (a confirmed Abandon): the corpse belongs to the room and is never despawned at seal (TASK-403). After an abrupt loss the historical
Host is unresolved and finalized by the same state-dependent rules (`Aborted` when its exit was
not resolved), and never blocks sealing. A Host whose exit was already resolved is instead
released as departed-terminal and is not finalized again
(`HostMigrationRosterPolicy.ClassifyHistoricHost`).

Temporary departures while recovery is `Open` or `Sealing` never resolve Progression. A recovered
profile keeps the same participant, baseline, ledger, extraction candidate/phase and committed
resolution/application. A restored `Defeated` participant remains `Defeated`; sealing never replaces
that result with disconnection.

After completion, every remaining `Raiding` participant has an active peer,
correct `PlayerObject`, and avatar Input Authority. No unrecovered participant is
operational or spectator-eligible.

## Match closure and restore protection

Natural completion is suspended while recovery is `Open` or `Sealing`. Sealing
restores the non-networked participant-observation latch from the snapshot and
then reenables normal evaluation. A Raid with recovered `Raiding` participants
continues `InProgress`. A sealed roster with none may legitimately transition to
`Closing`/`Finished` only with `NaturalCompletion`; that post-recovery phase is
not treated as migration failure.

Quick Slots are not part of the snapshot: they are `LootId` bindings in the local profile and resolve against the restored
inventory. Utility cooldown deadlines are copied with each holder (player, pickup, container, goblin bag). The goblin
dislodge immunity (`GoblinDislodgeCooldownRegistry`) is Host-local and restarts after a migration.

`SessionStartupContext.HostMigrationResume` remains the no-bootstrap boundary.
Restored objects use `CopyStateFrom`, reference fixups, and restore guards in
state-writing `Spawned()` paths, including extraction sanctuary/zone and traps.

The replacement runner gets its own `PooledNetworkObjectProvider` (TASK-410). The pool of the closed runner is destroyed
in its shutdown, so no instance crosses a migration. Fusion destroys the temporary snapshot copies itself, without the
provider, so they never enter the pool.

The player avatar's `PlayerStaminaNetworkController` participates in the same snapshot copy.
`CurrentStamina`, `IsExhausted`, its initialization marker and regeneration-delay `TickTimer` are
networked state and are restored by `NetworkObject.CopyStateFrom`. The restore-spawn guard prevents
fresh initialization, but is not the restoration mechanism itself.

Maximum Stamina is not replicated. Until `RaidAvatarParticipantLink.ParticipantId` is remapped and
the restored participant exposes its frozen attributes, the Stamina controller does not initialize,
clamp, regenerate or consume the copied resource. After fixup it derives
`75 + (Resistance * 5)` again and resumes from the copied current value, Exhaustion state and delay.

`PlayerManaNetworkController` copies `CurrentMana` and its initialization marker with the same avatar snapshot. Restore spawns never refill Mana, including an uninitialized copied snapshot. While participant/avatar fixups or effective statistics are unavailable, the copied balance is frozen. Once the bidirectional binding resolves, the new Host derives Maximum Mana from current attributes/equipment and clamps only excess. No regeneration, restoration or accepted ability payment is replayed by resource rebind. Terminal participation and Raid closure dispose temporary Mana; it is not persisted to Town. State-copy tests are not proof of actual multi-process Host Migration.
`PlayerDownedStateNetworkController` follows the same pattern. `IsDowned`, `DownedHealth` and
`DownedCycle` are networked and restored by `CopyStateFrom`; its `Spawned()` skips the fresh reset on
restore spawns (`HostMigrationRestoreUtility.IsRestoreSpawn`), so a Downed avatar resumes draining from
the copied reserve on the new Host.

`PlayerMovementNetworkController` follows the same pattern for its aim state. `AimDirection`,
`IsAimStance` and `AimStanceStartTick` are networked and restored by `CopyStateFrom`; its `Spawned()`
initializes them only when `!IsRestoreSpawn`, so a restored avatar keeps its aim and its drawn stance.

### Weapon instance modifiers

Packed weapon modifiers are networked state restored by `CopyStateFrom`, never rebuilt by `Spawned()`:
`PlayerLootReceiver.LootModifiers` (one word per Inventory slot), the four hand modifier words of
`PlayerWeaponEquipmentNetworkController`, `NetworkLootContainer.WeaponUnits` (catalog index, origin and
modifiers per unit) and `NetworkLootPickup.Modifiers`. (TASK-344 T6a-2 and T6a-3 widened every one of these to the two-word
unit record and renamed the container array `EquipmentUnits`; see the next subsection. The restore rule below is unchanged.)
The equipment, container and pickup `Spawned()` paths
skip their fresh initialization on restore spawns (`HostMigrationRestoreUtility.IsRestoreSpawn`), and the
receiver's `Spawned()` never repacks slots. Focused PlayMode tests copy each behaviour and read the modifiers
back; they are state-copy tests and do not prove a real multi-process Host Migration (a separate Host plus
two Clients), which remains a manual check.

### Equipment unit records and gem sockets (TASK-344 T6a, as built)

**Status: as built — TASK-344 T6a + US-95 (nine slots, 39 container units); the `PlayerLootReceiver` and nine-slot rows are built (T6a-2 / US-95 T3), the container and pickup rows are built (T6a-3 / US-95 T3), and the state-copy tests are in place (T6a-6 / US-95 T3, see the blocks below); the real multi-process check stays manual and is not claimed.** The paragraph above is the older one-word contract that these rows supersede. The record, its
layout and every transport point are defined in [Item Instances, section 6.4](ItemInstanceArchitecture.md#64-raid-transport-of-gem-sockets-on-every-piece-task-344-t6a-as-built).
Gem sockets of every piece, and the armor `upgradeLevel` (word 1 bits 24-25 of the record, decided 2026-12-02), travel inside the
same networked unit record as the weapon scaling, so they are restored by the same mechanism and the restore rule is
unchanged: `CopyStateFrom` restores them, `Spawned()` never rebuilds them.

Networked state that must round-trip through `CopyStateFrom` with sockets intact:

| Owner | Networked field | Restore requirement |
| --- | --- | --- |
| `PlayerLootReceiver` | `LootModifiers`, 30 records (two words each) | **Built (T6a-2).** `CopyStateFrom` restores the 30 `EquipmentUnitNetworkData` records; `Spawned()` never repacks or re-derives a record from the slots; slot and record stay in lockstep after the copy (`ReceiverCopyStateFrom_PreservesTheRecordOfEveryKindAcrossSpawnedReplay`). Non-networked Raid sort in-flight fields and active Altar ritual tracking are reset in `Spawned()` / `Despawned()` and never persist across migration |
| `PlayerWeaponEquipmentNetworkController` | nine slot records (four hand fields plus helmet, armor, gloves, boots, necklace) | **Built (T6a-2, widened to nine slots in US-95 T3).** The restore-spawn guard skips every fresh initialization, including the four armor-slot fields and `Necklace`; `CopyStateFrom` restores all nine records (`EquipmentCopyStateFrom_PreservesTheRecordOfAllNineSlots` / `AllEightSlots`); `EquipmentRevision` and the active weapon set restore with them |
| `NetworkLootContainer` | `EquipmentUnits`, 39 units (catalog index, origin, 4-bit `EquippedSlot` packed in bits `14..17` with 0 extra words, and two-word record; `30 + 9` under US-95 T3) for every equipment piece, plain ones included, plus the derived per-template counters (aggregate dictionaries) and origin state | **Built (T6a-3, widened from 38 to 39 in US-95 T3; `EquippedSlot` packed in word 0).** Written together; the restore spawn does not re-roll, reload initial content or rebuild units from the counters, which are never the source (no equipment stacks, so a unit cannot be reconstructed from a count); `ContainerCopyStateFrom_PreservesEveryUnitOfEveryKind_PlainOnesToo` and `CorpseContainer_AllThirtyNineUnits_KeepTemplateOriginAndRecord_AfterTheCopy` read every unit and `EquippedSlot` back from the receiver |
| `NetworkLootPickup` | `Modifiers`, one record | **Built (T6a-3).** `Spawned()` leaves the restored record alone (its fresh initialization is skipped on a restore spawn) and `CopyStateFrom` restores it; `PickupCopyStateFrom_PreservesTheRecordOfEveryKind` reads it back. The record is validated against its template when it is next used (a transfer, a pickup interaction), where a record that does not decode is rejected, never truncated |

Requirements:

- Under the no-stacking rule (user decision 2026-12-02) every equipment piece is a unit with a record in these fields, plain ones
  included, so the restore checks include a plain armor or shield unit: it must come back as the same unit, never as a count.
- Every new `[Networked]` field is restored by `CopyStateFrom` and never initialized by `Spawned()` on a restore spawn
  (`HostMigrationRestoreUtility.IsRestoreSpawn`); a restore guard alone is not the restoration mechanism.
- After the restore, a socketed unit in any of the four places above decodes against its template to the same sockets,
  count, gem catalog indices and armor level as before the migration. A record that no longer decodes after the copy is a restore failure and
  is reported, never truncated or replaced by a plain unit.
- An `Extracted` participant whose commit is unconfirmed keeps its records in Fusion state; the new State Authority recaptures
  the pending projection from them and dispatches the unit-staging and commit RPCs again
  ([Extraction, socketed units in the commit](ExtractionArchitecture.md#socketed-units-in-the-extraction-commit-task-344-t6a-as-built)). The
  Input Authority staging buffer is local and is rebuilt; no socket data lives only there.
- The bandwidth and word counts of these fields are in Item Instances section 6.4.

**T6a-4 as built (admission).** Admission adds no `[Networked]` field and nothing to restore: it writes the records of the player's
inventory and the nine slots (already built and restored by the state copy, T6a-2 / US-95) through `TryInitializeRaidAdmission`, once, on a
fresh spawn. The admission token and ticket are not part of the migrated state, and a restore spawn never runs the admission
initialization. A restored player keeps the records admission wrote; the state-copy tests of T6a-6 read back the same records (see "T6a-6 as built" below).

**T6a-3 as built (container and pickup).** `NetworkLootContainer.EquipmentUnits` (`NetworkArray<ContainerWeaponUnit>`, originally 38 units, now 39 units under US-95 T3, of
three words) and `NetworkLootPickup.Modifiers` (`EquipmentUnitNetworkData`, two words) are the new `[Networked]` state; the
container's `LootInventory` and `FirstAcquisitionEligibleInventory` stay as derived per-template counters and the origin state is
unchanged. Neither `Spawned()` writes them on a restore spawn (the container's natural-content commit and the pickup's
`InitializeAuthoritativeState` sit behind `HostMigrationRestoreUtility.IsRestoreSpawn`), and neither owner overrides
`CopyStateFrom`: the engine copy restores the arrays and the record. The corpse load, the transfer guard and the entry accounting
do not touch the state copy: the guard compares the observed two-word record with the unit at the address, so a migration that kept
the unit keeps the guard valid. Measured words (T6a-3 -> US-95 T3): container 1482 -> 1508, enemy 1584 -> 1611, pickup 28 (unchanged), player 2085 -> 2130 (the player prefab carries a
container of its own). Tests: `LootContainerSocketedUnitsPlayModeTests` (state copy of the container and of the pickup with a
socketed or leveled unit of every kind and a plain unit); `RaidLootOriginWordCountTests` (the pins). The extraction result of an
`Extracted` participant is carried by the two-RPC transport of T6a-5 (below).

**T6a-5 as built (extraction).** The extraction transport adds no `[Networked]` field and nothing to restore. The unit stage, the
commit half and the staged arrays of `PlayerExtractionLootSaver` are plain C# state: State Authority rebuilds them in `Spawned()`
through `PreparePendingTransaction` from the records of the receiver and the nine slots restored with `CopyStateFrom`
(the snapshot lists every equipment unit, plain ones included), and dispatches both RPCs again; Input Authority keeps its two
incoming buffers locally and discards them on despawn, so a half that was in flight during the migration is simply sent again. A
migration cannot leave a stage without its commit: pairing never commits a lone half. The real Host plus two Clients check of an
extraction with socketed pieces stays manual (T7).

**T6a-6 as built (state-copy tests, limits, manual check).** `EquipmentUnitStateCopyPlayModeTests` copies a second object from the
first and reads it back, in the pattern of `PlayerLootReceiverWeaponModifiersPlayModeTests`: the 30 backpack units, each with
template, origin and exact record (sockets of every kind, armor level, plain units), across the copy and two `Spawned()` replays
of the receiver; the nine slots with template, origin and record of a weapon with 4 and 3 sockets, two shields, Helmet, Armor,
Gloves, Boots and Necklace (plus imbue states); and a corpse container of 30 plus 9 units (`CorpseContainer_ThirtyDistinctBackpackTemplatesPlusNineDistinctEquipped_GeneratesTheCorpse`). Each test first asserts that its comparison fails on the object that
was not copied, so it cannot pass by reading the source. They add to the tests named in the table above, which were written with
T6a-2 and T6a-3 and stay the coverage of the six-unit container, the pickup and the slot records alone.

What these tests do not prove, and what remains manual (T7, tracker of TASK-344 / US-95):

- A single-peer runner is never `IsResume`, so `HostMigrationRestoreUtility.IsRestoreSpawn` is false in every test. The receiver's
  `Spawned()` has no fresh initialization of slots and is replayed for real. The `Spawned()` of the equipment controller, the
  container and the pickup run their fresh initialization when that guard is false (the controller clears the nine slots, the
  container commits natural content, the pickup initializes its state), so a replay in a single-runner test would test the fresh
  spawn, not the restore; those three are covered by the copy tests (state present before `Spawned()`) and by the guard, and the
  guard is exercised only by the real migration.
- The real multi-process migration: a Host plus two Clients, socketed and leveled pieces of every kind equipped, in the backpack, in
  a container, in a corpse and on the ground, the Host killed or leaving after its own result, and every socket and level compared
  on the new Host and on both Clients; an extraction in flight (an `Extracted` participant) during the migration.
- The transfer and extraction RPCs over the wire between two peers, and the delta replication cost of the added words, are not
  measured (see Item Instances section 6.4, "Not verified").

### Accepted ranged release restoration

`PlayerCombatNetworkController` also copies TASK-222's four `WeaponHandAttackState` values and
`WeaponExecutionEndTick` with the avatar. Every hand retains its independent absolute interval,
source slot, release payload and presentation sequence. Restoring or selecting Equipment cannot
restart these clocks. A due melee release uses its original hand identity and accepted statistics;
an opposite-hand attack cannot substitute its executor parameters. The legacy single-strategy
snapshot remains for avatars without an active Equipment set.

`PlayerCombatNetworkController` copies each `RangedAttackRelease` network value with the avatar:
pending flag, absolute release tick (already carrying the aimed release delay when the stance was fully drawn), locked direction and committed projectile prefab/mask/offset,
speed/lifetime, damage/type, range and knockback. Cooldown, original weapon catalog identity,
acceptance/release/cancellation ticks and sequence are networked too. The restore-spawn guard
skips fresh initialization; `CopyStateFrom` is the restoration mechanism, not local executor state.
Equipment may rebuild or clear its strategy before participant reference fixups finish, but that
cannot overwrite the pending shot. The first forward authoritative tick revalidates death, Downed,
combat enablement and the restored gameplay phase, then consumes a due shot independently of input.
The combat boundary retries resolving the match controller because dynamic restoration order may
spawn the avatar first. Restore and reference fixups are synchronous before normal simulation.

The pending shot belongs structurally to its containing avatar. It stores no old EntityId or
NetworkObject reference to remap: release uses that avatar's current `CharacterBase.Id` and current
AttackOrigin after restoration. It does not resolve the currently equipped weapon to rebuild payload.
The deadline is preserved exactly in Fusion's resumed tick domain, not restarted by wall time.
Consumption commits the network pending flag before attempting spawn; a snapshot with a consumed
flag cannot replay it, including on spawn failure. Existing projectile restoration/remapping remains
unchanged. This guarantee is relative to the received migration snapshot: Fusion's periodic snapshot
cannot preserve attacks/projectiles committed after that snapshot, and this change adds no durable
history beyond Fusion recovery state.

Trap entities are restored as dynamic objects. `NetworkTrap` keeps its caster, running lifetime timer,
trigger parameters and the immobilize effect parameters as [Networked] state, so a restored trap still
triggers and applies its effect without any C# subscription. Its caster EntityId is remapped like a
projectile owner; a caster avatar that is not in the snapshot (extracted, defeated or disconnected, since a trap outlives
its cast) keeps the trap working when its committed caster participant is valid: the stale caster id is replaced
by an id no entity can own and rivalry and credit run on the participant. Only legacy state without a committed
participant expires the restored trap on its next tick without triggering, instead of aborting the whole
restore. `ImmobilizeEffect` on an enemy keeps both
timers and its damage values as [Networked] state and only its source EntityId is remapped; a source that is
not in the snapshot cancels the restored effect (immobilization and damage end together) instead of crediting
a stale id. The same applies to the periodic damage of a rival player held by a trap: the avatar's
`PlayerImmobilizationNetworkEffect` keeps its deadline, tick timer and damage values as [Networked] state,
and `HostMigrationSnapshotRestorer` remaps its source EntityId by the old NetworkId. When the source avatar is
not part of the snapshot, the effect keeps running if its committed source participant is valid (the stale id is
replaced by an id no entity can own and damage contributions use the participant); legacy state without a
committed participant cancels the restored immobilization and damage together (with a warning). Projectile
shooter affiliation needs no such remap: `NetworkProjectile` commits `SourceWasPlayer` and the shooter's
`RaidParticipantId` value as [Networked] state, and participant ids are stable for the whole Raid, so rival and
orb-interception decisions survive restore and the shooter's removal (only the owner EntityId is remapped, as
above). The damage resolver is a local reference, not copied state: when the shooter is in the snapshot, the same
fixup that remaps the owner EntityId gives the restored avatar's `DamageResolver` to the projectile (except unbounded
flight, which always uses its own), so arrows and bolts in flight keep doing damage. A `DartTrap`
dart has no owner EntityId (zero): its hazard id, the trap's NetworkId, is remapped through the restored scene objects
(or dynamic ones) and the trap supplies the resolver; if the trap is not in the snapshot, the dart expires. A projectile whose shooter is not in the snapshot never
aborts the restore: one whose
prefab composes a `DamageResolver` (Proyectil Arcano, magic weapons) resolves damage by itself, so it keeps flying
with an owner id no entity can own and credits its committed participant; one without it (arrows) resolves damage
through its shooter's avatar, so it expires on its next tick with a warning. The casting execution itself restores through the ability runtime snapshot and never spawns a
second trap (see [Ability System Architecture](AbilitySystemArchitecture.md), Trampa).

Presentation baselines completed sequences and reconstructs only a saved pending wind-up at its
confirmed elapsed phase, through a presentation-only resume event without repeating attack-start
audio. Animator state and mutable shared executor config are neither copied nor required for release.
Real multi-process migration during wind-up and immediately after consumption remains unvalidated.

Disconnected retained participants (FIX-51): a `Raiding` participant (Active or Downed) that is
`IsDisconnected` with `RemainingBudgetTicks > 0` and no confirmed absence is re-registered in the
replacement Host's disconnected registry from the replicated `RaidParticipantConnectivity` state
(`HostMigrationRetentionPolicy.Classify`). It is not part of the eligible/unresolved set, so it is
neither awaited by the recovery window nor finalized at sealing. The reconnect budget is paused
while the recovery window is unsealed (`IsReconnectBudgetPaused`) and resumes after sealing. At
sealing the room stays joinable while a retained participant exists: `NetworkSpawnManager.UpdateMatchSessionGate`
applies `RaidSessionGatePolicy.Evaluate` through `NetworkMatchController.SetSessionReopenState`,
and `RaidSessionGateTracker` re-applies a decision deferred because State Authority or
`InProgress` was not ready yet, writing from the last value it requested rather than from the
observed `SessionInfo.IsOpen`. Sealing no longer closes the room unconditionally. The participant
can rebind during the window through the recovery rebind, or after sealing through the normal
reconnect path; both clear `IsDisconnected`. A reconnect ticket presented from Town while the
window is still open is refused (`TryValidateEarlyHostMigrationToken` accepts only migration
admission tickets), so that Client reconnects after sealing. `RaidReconnectPolicy` keeps the reservation proof in the in-app reconnect
ticket and ends a refused admission as `ConnectionRefused` instead of retrying until the window
expires. An exhausted budget or confirmed absence keeps the existing finalization.

Validation status of these rules: the retained-disconnected reconnect (Host plus two Clients,
budget paused across the window and consumed afterwards) has recorded multi-process evidence
(FIX-51). Recoverability of an `Extracted` participant with a pending commit is covered by
EditMode tests only; its live multi-process run is still pending.

### Elemental damage component state (TASK-348)

The elemental component of an imbued weapon hit ([Player Combat](PlayerCombatArchitecture.md), "Elemental damage component") adds
**primitives only** to networked state; no reference or EntityId needs remapping.

| Owner | New state | Restore rule |
| --- | --- | --- |
| `PlayerCombatNetworkController` | the element (no level since TASK-363) inside `MeleeAttackRelease` and `RangedAttackRelease` (held by `PendingMeleeRelease`, `PendingRangedRelease` and `HandAttacks`) | restored by the state copy with the avatar; reset only on a fresh spawn, never by `Spawned()` on a restore spawn |
| `NetworkProjectile` | one networked int (the element), written only in `InitializeNetworkState` | restored with the projectile; fixed at fire time, so a projectile in flight keeps the elemental component of the shot that fired it |

- A pending shot or melee release consumed after the migration uses the element stored in its release, not the currently equipped
  weapon (the same rule as the rest of the payload in "Accepted ranged release restoration").
- Equipment unit records carry the imbuing in word 1 bits 26 to 31 (Item Instances section 6.4; since TASK-363 bit 26 is the imbued flag, 27-28 reserved, 29-30 the element): unchanged in size and already restored by
  `CopyStateFrom`. The player's elemental resistance is derived from those records and cached by equipment revision and active set, so it
  is rebuilt after a restore and is not state.
- Validation status: the state-copy tests cover the fields; they do not claim a real multi-process migration. A Host plus two Clients check
  with an imbued unit and a projectile in flight is manual (tracker `odd/tasks/task-348-elemental-imbuing.md`).

### Dungeon socket Altar (TASK-349)

`NetworkSocketAltar` ([Player Interaction, TASK-349](PlayerInteractionArchitecture.md#task-349-dungeon-socket-altar)) keeps all of its
state in `[Networked]` properties and follows the pattern of the other world objects: the state is restored by `CopyStateFrom`, never
rebuilt by `Spawned()`.

| State | Restore rule |
| --- | --- |
| Spent flag | Restored by the state copy. `Spawned()` clears it only when `HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn`, so a spent Altar stays spent on the new Host and an available one stays available. The restore-spawn guard prevents the fresh reset; it is not the restoration mechanism |
| Last outcome (sequence, kind, reason, rule failure, player, tick) | Restored by the state copy. `Spawned()` takes the observed sequence from the restored value, so no peer replays an old outcome after the migration |
| Reservation, timer, damage baseline and pending request of a ritual in flight | Copied with the rest, then **released without cost**: a ritual that State Authority finds active while this instance never started it (a plain non-networked flag) is cancelled on its first forward tick, with no outcome published, because the occupant avatar id of the previous Host has not been remapped. Nothing is consumed, the Altar stays available and the player can start again. This is the rule the restored lockpick channel follows (assumption A4). It works for the copy made before `Spawned()` and for a copy applied later |
| Local rejection queue and the command queue | Plain C# state, rebuilt empty in `Spawned()`: a rejection or a request in the previous Host's queue is lost with it, and the player asks again |

**The spawn roll never runs again on a resumed runner.** The Altar roll (15%, [Raid Generation Lifecycle](RaidGenerationLifecycleArchitecture.md#dungeon-socket-altar-spawn-task-349))
runs only inside `NetworkSpawnManager.TryExecuteInitialRaidBootstrap`, which refuses any startup other than a fresh session
(`SessionStartupContext.HostMigrationResume` is the no-bootstrap boundary) and any state other than `NotStarted`. A resumed manager therefore
neither rolls nor spawns, whether or not the first roll produced an Altar, and the Altar that exists comes back as one more restored
`NetworkObject`. The roll record (`SocketAltarSpawnState`) and the loot session seed it derives from are plain server fields, not replicated, so
even a call on a resumed runner could not reproduce the first roll: the guard is the bootstrap itself, not a flag that survives.

**Validation status.** The state-copy PlayMode tests (`SocketAltarPlayModeTests`: a spent Altar, an available Altar and a ritual in flight,
each copied onto a second Altar) and the EditMode pins of the spawn rule cover the fields and the guard. They are **state-copy tests only** and do
not claim a real multi-process Host Migration: no single-runner test is a restore spawn, so the `!IsRestoreSpawn` branch of `Spawned()` is
covered by the guard and by reading, not by execution. A Host plus two Clients migration in the middle of a Raid, with a spent Altar, an
available one and a ritual in flight, remains a **manual check** (tracker `odd/tasks/task-349-socket-altar.md`). The automated coverage was
observed RED then GREEN on 2026-12-05; what remains manual is a real multi-process Host Migration, a real disconnect, the in-game appearance
rate and a real backend extraction round trip.

*Note: For Dungeon Pressure (PvE timers, phases, and active population) recovery rules, see `DungeonPressureArchitecture.md`. For Elevation, Verticality, breakable floors and deployable connection restore/EntityId fixup rules (US-94 / Doc 24), see [ElevationArchitecture.md](ElevationArchitecture.md).*

*Note: For room Encounter state recovery (restore adoption, deferred deaths, reconcile, cooldown freeze and the pending multi-process checklist), see [`EncounterLifecycleArchitecture.md`](EncounterLifecycleArchitecture.md#4-host-migration).*

## Validation boundary

EditMode tests cover role routing, startup suppression, completion semantics,
eligibility policy, and the voluntary-exit rules (`HostHandoffPolicyTests`,
`HostHandoffServiceTests`, `HostMigrationRosterPolicyTests`, `HostMigrationRetentionPolicyTests`,
`RaidSessionGatePolicyTests`, `HostHandoffAnnouncementTests`). PlayMode must cover
defeated-participant despawn while corpse and loot remain registered and interactable.
`HostMigrationLootSuspensionPlayModeTests` and `HostMigrationRosterSealPlayModeTests` (TASK-403) cover the loot suspension,
the seal of unrecovered participants and the chained roster on a single runner. The
decisive acceptance test is a fresh multi-process Host plus at least two Clients, with one
Client promoted to Host and the other adopting as Client. Single Runner validation is not
evidence of real Host Migration behavior.

Recorded multi-process evidence for the voluntary exit: a Host that died, saw Results and
pressed `Volver` handed off to a remaining participant and returned to Town while the Raid
continued; abrupt Host loss with two Clients kept the existing recovery path and finalized
the historical Host as `Aborted`; the handoff notice was seen on the remaining peer. A Host
Abandon followed by `Volver` was reported working by the user (FIX-49 run; logs not reviewed).
The handoff after a completed Host extraction has no recorded multi-process run yet. Evidence is
summarized in the FIX-48 report
(`docs/fix-48_reporte_traspaso_host_salida_voluntaria.md`).
