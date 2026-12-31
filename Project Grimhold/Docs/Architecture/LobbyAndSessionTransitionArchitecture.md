# Town and Raid Session Transition Architecture

## Context

The current lobby and session transition architecture replaces the previous transition design. The normal application flow is:

```text
MainMenu -> Town -> Raid -> Town
```

The Town uses Fusion Shared Mode and a raid uses Fusion Host/Client Mode. A `NetworkRunner`
cannot change topology in place, so every transition shuts down and destroys the current
runner composition before creating the next one. Exactly one runner may exist in an
application at any time.

The selected `PlayerClassId` is retained only as the temporary build identifier required by
the existing join contracts. It does not establish permanent character classes.

## Decision

`SessionConnectionCoordinator` is created with the MainMenu systems composition, detached
from any scene parent, and preserved with `DontDestroyOnLoad`. It is the only owner of Town
and raid starts, shutdowns, recovery, and the direct development route. The launchers do not
reference one another.

The coordinator exposes:

- `ConnectToTownAsync(selectedBuild)`
- `EnterRaidAsync(request)`
- `ReturnToTownAsync()`
- `RequestHostResultsReturn()` for the operational Host's explicit Results decision
- `StartDirectRaidForDevelopmentAsync(...)`, which is explicitly outside the player flow

`SessionConnectionStateMachine` contains the transition rules without Unity or Fusion
dependencies. The coordinator serializes operations and rejects a second request while one
is active.

## States

The local connection lifecycle uses these states:

```text
MainMenu
  -> ConnectingTown -> Town
  -> ConnectingRaid -> Raid                 (development route only)

Town -> PreparingRaid -> ConnectingRaid -> Raid
Raid -> ReturningTown -> Town

Any active path -> Failed
Failed -> ConnectingTown | ConnectingRaid | ReturningTown
```

`Failed` means there is no usable active runner. A caller may retry Town connection or use
the explicit development entry point. Invalid transitions do not mutate state. There is no
`Failed -> Town` edge: `Failed` exits to Town only through `ReturningTown` or `ConnectingTown`
(see "Stale launch ticket and reservation recovery").

## Sources of truth and data ownership

| Concern | Source of truth | Owner |
| --- | --- | --- |
| Current local connection state | `SessionConnectionStateMachine.State` | Coordinator |
| Transition concurrency | Coordinator operation flag | Coordinator |
| Selected build | Coordinator field | Coordinator |
| Active raid request, reservation and progress | `RaidTransitionTicket` | Coordinator |
| Pending Party continuity across runner replacement | `TownPartyContinuationContext` claim | Coordinator |
| Authoritative Town Solo/Duo Party roster | `TownPartyDirectory` replicated entry | Town Shared runner / State Authority |
| Authoritative Raid preparation roster and Ready state | `TownRaidPreparationNetworkController` snapshot | Town Shared runner / State Authority |
| Active Town runner identity | `HubSessionLauncher.Runner` | Hub launcher |
| Active raid runner identity | `FusionSessionLauncher.Runner` | Raid launcher |
| Town spawn positions | `HubSpawnSceneConfiguration` in `Lobby-Town` | Town scene |
| Spawned local social avatar | Fusion player object mapping | `HubPlayerSpawner` / runner |
| Gameplay simulation state | Existing raid network behaviours | Raid runner and State Authority |
| Pending Host Results return | Coordinator request/start latches | Coordinator |
| Remote peer connectivity blocking Host shutdown | Existing player routing OR `NetworkRunner.ActivePlayers` | `NetworkSpawnManager` / runner |

The coordinator never stores references to objects owned by a unloadable gameplay scene.
The transition ticket is local lifecycle data; it is not replicated state and does not add a
second gameplay source of truth.

The Party continuation context follows the same runner-independent restriction. It is a local
claim containing only Party Host and the ordered Solo/Duo roster, not an authoritative roster and
not a Raid descriptor. `TownPartyDirectory` confirms an existing matching Party or reconstructs only
the Party after matching member claims. If the local profile already belongs to a changed Party, the
current authoritative roster wins and the stale claim is discarded. Return never recreates a Raid
preparation or generates a RaidCode.

## Requests and results

`RaidConnectionRequest` contains the canonical `RaidCode` and
`RaidConnectionRole` (`Host` or `Client`). `SessionName` and `RaidId` are derived from
the code and are not independently supplied by the coded access path.

`RaidTransitionTicket` captures the validated request, selected build, immutable
`PendingLoadoutReservation` snapshot (reserved items plus the eight prepared Equipment references)
and current transition state. The admission token encodes those slots as compact one-based
references into `ReservedLoadout`, in `EquipmentSlotRules.AllSlots` order. Its 1024-byte bound
supports the 30-slot Inventory and eight Equipment references with the current catalog identifiers.
State Authority initializes the receiver, rechecks slot compatibility against the
catalog, moves exactly the referenced units into the eight replicated Equipment slots, and restores
the admitted active Weapon Set. A reference that no longer resolves to a piece compatible with its
slot rejects the admission instead of silently dropping the piece. Admission is complete only when participant, avatar, `CurrentAvatarId` and
exact aggregate `Inventory + Equipment` ownership are present. Before that boundary a failed launch rolls back; after it
confirmation is retried without rollback. `SessionTransitionResult` distinguishes
reservation, rollback and confirmation failures from connection failures. The
direct development route uses the same manifest, reservation, codec and admission
path as the Town queue. The coded token carries `RaidCode`; the previous
`RaidId`/`AccessSecret` token format remains only for legacy frozen manifests.

### Authoritative Identity and Raid Admission (US-59)

To prevent peer identity spoofing in Town and client-declared attribute/inventory fabrication during Raid admission:

1. **Town Identity Protection (SEC-59.2):**
   - RPC senders in Town (`TownPartyDirectory`, `TownMerchantNetworkController`, `TownRaidPreparationDirectory`) do not blindly trust declared `SocialPlayerIdentity.ProfileId`.
   - `TownSenderIdentityValidator` validates the sender's authenticated `TownSessionTicket` (`SessionTicketCodec`), checking cryptographic claims, profile ownership, expiration, and session scope (`Lobby-Town`).
   - Forged, mismatched, or absent tickets result in immediate rejection before any mutation occurs.
   - Accepting a registration starts the Town authority term of `TownSenderIdentityContext`. A sender can register before `StateAuthorityChanged` runs on the new authority; its delivery is already confirmed and never retried, so that callback must not discard it (FIX-17).

2. **Authoritative Raid Admission (SEC-59.3):**
   - Participants entering a Raid submit an `AuthoritativeRaidAdmissionTicket` issued by the backend (`POST /character/me/raid/admission-ticket`), binding the active `pendingReservation`.
   - The State Authority / Host validates the ticket via `IRaidAdmissionVerifier` (`BackendRaidAdmissionVerifier` or deterministic test verifier).
   - Character attributes, level, XP, prepared abilities, items, and equipment are hydrated **exclusively from the backend verified snapshot**, rejecting or overwriting client-fabricated values.

3. **Reconnection and Host Migration Continuity Proof (SEC-59.4):**
   - Reconnection requests (`RaidReconnectPayload`) must supply the matching `ReservationId` proof corresponding to the retained participant's reservation.
   - Host Migration resumes preserved snapshots without fresh spawns, preventing avatar hijacking and double reservation consumption.

## Coded Raid preparation and technical waiting

Create and Join remain in the Town Shared runner. Explicit Create admits only the creator into a new,
independent preparation and makes that profile Raid Host. Every other profile, including a Party
companion, enters through Join by code; joining never changes Party. The replicated Town preparation owns the
six-digit code, one through sixteen ProfileId members, Ready flags and Host Start boundary.
Start freezes the cohort and the coordinator copies a runner-independent launch
context before Town shutdown. Its canonical members are immutable
`RaidLaunchParticipant(ProfileId, RaidTeamId)` values. Teams follow Town Party membership
captured at Start: the State Authority reads each member's Party once while freezing, members
sharing a Party form one team and a member without a Party is its own team. Team ordinals are
numbered 1..N by first appearance in the frozen cohort order and replicated per member; peers
never derive teams from their local Party state. Freeze and launch-context creation fail closed
for a Party grouping larger than a Duo or for missing, gapped or out-of-range ordinals, so every
team satisfies the Solo (1) / Duo (2) roster rule. Team identity supports equality only and
defines no order or priority. `ParticipantProfileIds` is a derived compatibility
projection, not a second roster. Raid `WaitingForPlayers` is only the technical
connecting phase; it has no Ready or player-facing Start UI. The existing bootstrap
must wait for every frozen profile and then advance automatically to `InProgress`.

### Launch acknowledgement and rejection

Each peer materializes the frozen launch context locally and only then acknowledges the launch
revision. `TryStoreRaidLaunchContext` returns `RaidLaunchPreparationResult` so the preparation can
tell a transient `NotReady` retry apart from a permanent local rejection. A peer that cannot
prepare never sends a false ACK and never waits silently: it reports the rejection exactly once
per launch revision and the State Authority — still the only canceller — aborts that revision for
the whole cohort. The rejection reason reaches the Town view through the coordinator's
consume-once channel, so a rejected Start is visible to the player instead of appearing inert.

A transient `NotReady` is retried locally on a spaced schedule (`_localLaunchRetryIntervalSeconds`,
0.25 s by default, never every rendered frame), or at once when a new snapshot replicates, until the
revision acknowledges, rejects, or its local ACK window closes. The local window spans
`_coordinatedReleaseTimeoutSeconds` from the peer's first observation of the launch revision; an
expired local wait only stops retrying, since the State Authority's ACK deadline still owns the
cancellation. Each `NotReady` carries a `RaidLaunchNotReadyReason` (`OperationActive`,
`ParticipationOutcomePending`, `ReservationSavePending`, `TicketMismatch`,
`PartyContinuationMissing`, `LaunchProfileMismatch`, `CoordinatorUnavailable`), exposed through
`SessionConnectionCoordinator.LastLaunchNotReadyReason` and kept per revision by the preparation's
`LocalLaunchWaitReason` / `IsLocalLaunchWaitExpired`. A change of cause is logged once, and so is
the local expiry, so a deadline cancellation always has an observable local cause.

The coordinated preparation owns two deadlines within the same lifecycle: the ACK phase deadline
armed when the cohort freezes, and the existing release deadline armed by
`PrepareCoordinatedRelease`. A launch revision therefore cannot wait for a missing ACK
indefinitely, and a cancelled revision leaves Town usable for a new preparation. When the local
reservation rollback of a cancelled revision fails, Town stays usable through the recovery in
"Stale launch ticket and reservation recovery".

Release order is based on Town network ownership, not social ownership. The profile holding State
Authority for the `TownRaidPreparation` Master Client object is the terminal Town departure, so the
frozen preparation remains authoritative while every other participant replaces its runner. When
the Raid Host is a different profile, it is released **alone** first to create the Host/Client session;
the remaining non-authority participants are released only after the authority observes the Raid Host
leave Town, and the Town authority leaves last. When both roles coincide, Clients leave first and that
same profile creates the Raid after their departures. Party Host never participates in this decision,
and `SessionConnectionCoordinator` remains the only owner of each local runner replacement. The
sequencing rules and per-stage logs are described in [Town Raid Queue](TownRaidQueueArchitecture.md).

### Raid admission windows

`RaidAdmissionWindows` is the single source of the launch time budgets:

| Budget | Value | Owner |
| --- | --- | --- |
| Client session availability (`GameNotFound`/`GameClosed` retries, from the Client's own launch) | 40 s | `SessionConnectionCoordinator._clientSessionAvailabilityTimeoutSeconds` (serialized, default from `RaidAdmissionWindows`) |
| Client admission wait after connecting | 30 s | `FusionSessionLauncher` |
| Host margin | 5 s | `RaidAdmissionWindows` |
| Host admission window (expected cohort admitted) | 75 s = 40 + 30 + 5 | `NetworkMatchController` |
| Initial Fusion scene wait of a created runner | 30 s (precedes the Host window) | `LauncherShutdownListener` |
| Release stage (Host stage, members stage) | 15 s each | `TownRaidPreparationNetworkController._coordinatedReleaseTimeoutSeconds` (serialized) |

A Client of a Party launch is released after the Raid Host left Town (or, when the Raid Host is the Town
authority, before it leaves), retries availability for at most 40 s and, once connected, waits at most
30 s for admission. Nothing forces the Client to start joining before the Host session opens: the bound
assumes the Host opens its session within the Client's availability budget, and the 5 s margin absorbs
the release-to-open latency. The Host window is armed by `ConfigurePreloadedRaidAdmission` once its session bootstrap
runs (after the scene wait, hence never earlier than the session opening) and must cover that whole path
plus the margin, so a member that completes the connection inside its own budget is never rejected by a
`BootstrapFailure` caused by misalignment. `RaidAdmissionWindowsTests` pins
`HostAdmissionSeconds >= ClientSessionAvailabilitySeconds + ClientAdmissionSeconds + HostAdmissionMarginSeconds`.

### FIX-06 diagnostics and FIX-55 backend-confirmed launch

The Client sends its admission payload once (`NetworkMatchController.TrySubmitClientAdmissionPayload`, from
`Spawned` or the first tick the admission data exists) and never resends it. The Host rejects and disconnects a
sender that is not yet registered in `NetworkSpawnManager.TryHandleRemoteAdmissionPayload`. Whether a payload can
reach the Host before `OnPlayerJoined` registers the sender remains a code-reading suspicion awaiting a
Host + Client reproduction. Arrival-order diagnostics change no resend or payload accept/reject behavior.

FIX-55 replaces the ticket-fallback path: with an authenticated backend session (authenticated auth context,
backend configuration and non-empty token), every role requires a successful reservation save and an obtained,
decoded authoritative admission ticket before creating its fresh Raid runner. A rejection, Unauthorized,
transport failure or unusable ticket aborts instead of continuing with the local snapshot. Town preparation
also rejects a missing remote inventory service before ACK. Offline/Editor without that backend session
keeps the local snapshot and `TicketSkipped`. The Host's own seat admission data is unchanged; symmetry is
in the launch gate, not a new ticket-hydration policy. FIX-06 S22's explicit ticket-failure half is implemented
by this gate; arrival-order reproduction/resend is separate.

Every line shares the greppable prefix `[RaidAdmissionTrace]` (`RaidAdmissionDiagnostics.FormatTrace`):
`event=<E> player=<PlayerRef> profile=<id|n/a> tick=<Runner.Tick|n/a> t=<Time.realtimeSinceStartup> detail=<...>`.
Only presence, lengths, outcome codes, profile ids, `PlayerRef`, tick and realtime are logged; ticket contents,
tokens and payload bytes never are.

| Instance | Events |
| --- | --- |
| Host (`NetworkSpawnManager`) | `PlayerJoined` (with `registered=` at that moment), `AdmissionRegistered`, `AdmissionRejected` (`reason=`), `AwaitingPayload`, `PayloadReceived` (`senderRegistered=`), `PayloadRejected` (`reason=sender_not_registered` / `ticket_evaluation_failed` / `finalize_failed`), `PayloadDeferred`, `DeferredVerificationCompleted`, `PayloadAccepted`, `PayloadIgnored`, `DisconnectIssued` (`reason=`) |
| Host (`NetworkMatchController`) | `ChunkReceived`, `DisconnectIssued` (`payload_rejected_no_resend`, `malformed_chunk_stream`) |
| Client (`NetworkMatchController`) | `ClientPayloadNotReady` (once), `ClientPayloadSent` (`sentOnce=true`), `ClientPayloadSkipped` (`already_sent_no_resend`) |
| Host/Client (`FusionSessionLauncher`) | `TicketObtained`, `TicketFailed` (unauthorized), `TicketRequiredAbort` (stage and failure category; no runner start), `TicketSkipped` (no authenticated session), `TicketVerificationCompleted` / `TicketVerificationFaulted` (outcome of the fire-and-forget verification) |

The early-payload suspicion is confirmed when the Host log shows `PayloadReceived ... senderRegistered=False`
followed by `PayloadRejected reason=sender_not_registered` and `DisconnectIssued`, with a later `PlayerJoined` /
`AdmissionRegistered` for the same `PlayerRef` (read the order within the Host log by line order, `tick=` and `t=`; `t=` is
per-process and is not comparable between the Host and Client logs).
`TicketRequiredAbort` now identifies reservation-save, ticket-request and ticket-decode aborts without
logging credentials or ticket contents. No authenticated `TicketFallbackToLocalSnapshot` is emitted.

No new Duo cancellation channel is introduced (FIX-55 owner decision). If a member aborts before creating
its Raid runner, the Host never observes that member's `OnPlayerLeft`; the existing 75 s Host admission
window (from bootstrap) ends in `BootstrapFailure`. If the Host aborts before creating its session, the
Client exhausts its approximately 40 s availability window from its own launch. A connected member lost
before admission still triggers FIX-03 at the next Host tick. Once a Client observes `BootstrapFailure`,
it exits on the next admission poll (~50 ms); a non-bootstrap admission closure uses the existing 0.5 s
grace. Immediate notice for the never-connected case is a follow-up; these are static timing bounds,
not recorded multi-process runtime evidence.

### Raid runner lifecycle

For the Raid runner, the Host creates the runner with `SessionInfo.IsOpen=false`
and `IsVisible=false`. After CatacombsMap has loaded and `NetworkMatchController` is
available, `NetworkSpawnManager` resolves the scene configuration and admits only
the frozen cohort's profiles. The session then enters technical
`WaitingForPlayers`; no player-facing preparation UI exists in the Raid scene.
No initial enemies, loot containers or breakables are generated in this phase.

Because the Host runner is created closed and hidden while loading CatacombsMap and executing
its local bootstrap (including `NetworkSpawnManager.BuildPathfindingGrid`), incoming Client peers from a frozen cohort encounter `ShutdownReason.GameNotFound`
(prior to room creation) or `ShutdownReason.GameClosed` (during scene loading and host bootstrap).
Clients in a coordinated launch treat both reasons as pending session availability subject to a bounded
timeout (`_clientSessionAvailabilityTimeoutSeconds`). Definitive connection failures or timeout expiration
trigger terminal recovery to Town with loadout reservation rollback. Manual code joins and Host instances
never poll.

The Host builds the pathfinding grid before opening the session because it blocks the main thread for
seconds: with a Client already connected, that plus the initial spawn could exceed Fusion's connection
timeout (FIX-17). `TryExecuteInitialRaidBootstrap` builds it only as a fallback.

After the complete frozen cohort is prepared, State Authority changes the phase to
`Starting`, closes the session, invokes the existing spawn manager's one-time
initial bootstrap and enters `InProgress` only after that bootstrap succeeds. A
bootstrap failure starts normal closure with `BootstrapFailure`; it never reloads
the Raid scene or represents failure as `InProgress`. A `BootstrapFailure` closure (including the
expected-admission deadline) aborts every participant without a result, so there is no Results screen
to Return from. The Host therefore returns to Town automatically
(`RaidLossNoticePolicy.ShouldReturnHostAfterTechnicalClosure`, observed by
`SessionConnectionCoordinator.ObserveTechnicalClosure` while the phase is `Closing` or `Finished`),
through the ordinary Host Return that still waits for remote peers, and Town shows the loss notice
captured before the reservation clear (FIX-53; see [Local Player Persistence](LocalPlayerPersistenceArchitecture.md)).
When nothing was lost (refunded or training-only loadout) there is no loss notice, so the coordinator reports
the closure as a `ConnectionFailed` transition failure instead. `TownRaidLossNoticePresenter` shows any
pending transition failure that no open preparation panel consumed, so the player never lands in Town
without a reason. While the cohort is incomplete the teammate HUD reads "Compañero: conectando…" (FIX-17).

**Admission abort (FIX-03).** The Host aborts a `WaitingForPlayers` admission in one routine (`NetworkMatchController.AbortAdmission`:
`Starting`, session closed and hidden, participants aborted, `BootstrapFailure` closure) for two causes,
chosen by `RaidAdmissionAbortPolicy`:

- **Deadline:** the Host admission window (75 s) expired with the frozen cohort incomplete.
- **Required member lost:** a required remote member of the frozen cohort joined the Raid session and was
  registered in the admission bookkeeping (`_admittedProfiles`) but has no spawned participant yet, and then
  left (`OnPlayerLeft` for a player without a participant) or was definitively rejected (malformed or rejected
  admission payload, failed verification, failed spawn; `RemoveAdmissionRecord`) before the Raid started.
  `NetworkSpawnManager` reads the profile from that bookkeeping before `RemovePlayerRouting`/`RemoveAdmissionRecord`
  drop the mapping, and the match controller aborts on its next `FixedUpdateNetwork`, without waiting for the
  window. A lost member takes precedence over a complete-looking remaining cohort and `TryStartRaid` refuses to
  start while a loss is recorded, so a Duo expedition never starts as Solo.

The immediate trigger does **not** cover these cases, which end by the 75 s Host window instead (the Raid still
never starts with a reduced cohort, because `ReadyRaidProfileCount` must reach the frozen count):

- a member that spawned and then left before the Raid started (the spawned branch of `OnPlayerLeft`);
- a member that never joined the Raid session: it is still inside its availability budget, and this includes one
  that drops in Town after the Raid Host already left (the Host cannot observe it);
- a player rejected before it reached the admission bookkeeping (refused at connect, duplicate profile, closed
  phase, no join data), which has no reliable profile mapping and is not classified as a member loss.

Clients leave the admission wait in under 1 s after observing the closure. `FusionSessionLauncher.WaitForLocalRaidAdmissionAsync`
reads the replicated `Phase`/`ClosureReason` through `NetworkSpawnManager.MatchController` (the Host-only
`_matchController` is not available on Clients) and applies `RaidAdmissionWaitPolicy`:

- local admission wins first (`Starting` -> `InProgress` can occur within one tick);
- a `BootstrapFailure` closure aborts immediately;
- a lost connection to the Host, outside a Host Migration, aborts immediately (FIX-17);
- a `Phase` other than `WaitingForPlayers` without a replicated local participant aborts only after that
  condition held continuously for `RaidAdmissionWindows.ClientAdmissionClosedGraceSeconds` (0.5 s), because Fusion
  does not order the phase against the Client's own participant; the clock resets whenever a participant appears
  or the phase is `WaitingForPlayers` again, and a participant already replicated keeps waiting inside the 30 s
  client window. The exit is therefore under 1 s after the closure is observed.

The wait then fails through the normal launch failure path (runner shutdown, FIX-05 recovery to Town); connection
retries of the failing member stay out of scope.

Normal code admission is accepted only in `WaitingForPlayers`. However, during `InProgress`, the session may be temporarily reopened (`IsOpen = true`) if there is at least one retained, disconnected participant who is eligible for reconnection (as defined in `RaidConnectivityContinuityArchitecture.md`). This reopening path validates by `ProfileId` + `RaidGenerationId` and strictly rejects unauthorized fresh joiners. Host Migration reconnect/rebind remains a separate path; after the recovery roster is sealed, the same gate (`RaidSessionGatePolicy`, applied by `NetworkSpawnManager.UpdateMatchSessionGate`) keeps the room open while a participant retained across the migration may still reconnect (FIX-51).

The serialized `Gameplay` scene audit found configuration/input/visibility
behaviours (`NetworkSpawnSceneConfiguration`, `FusionInputProvider`,
`PlayerInputReader` and `EntityVisibilitySystem`) that
do not advance raid simulation during the waiting phase. Dynamic initial content
is owned by `NetworkSpawnManager` and is now enabled only by the Starting
bootstrap. No preplaced trap, hazard, extraction, sanctuary, timer or AI behaviour
was changed without evidence that it mutates state before `InProgress`; nested
prefabs remain subject to the same phase audit when their behaviour is introduced.

### Retained Results and explicit return

`MatchPhase.Finished` ends gameplay but is not a Town transition request. State Authority
blocks further spawns and performs a one-shot cleanup of enemies, loot, breakables and other
dynamic world objects while retaining each `NetworkRaidParticipant`, its current Results
avatar, player routing and the minimum Controlled Return state. Results, progression, loot
and persistence are not resolved again during this retained phase; final runner shutdown is
still the definitive cleanup boundary.

A Client remains on the existing participant route: its explicit `RequestReturn()` is
authorized only for an accepted terminal participant with a captured progression result,
confirmed persistence and a compatible raid phase. The resulting
`ReturnParticipantToTownAsync()` removes only that Client through the existing lifecycle.

The operational Host has three Results return routes, chosen by whether the Raid can continue
without it (`HostHandoffPolicy.ShouldRouteHostReturnThroughParticipant`):

- **Handoff route (Raid `InProgress` and at least one connected `Raiding` remote participant,
  `NetworkSpawnManager.CountConnectedRaidingRemoteParticipants`).** The Host's Results button
  sends the participant `RequestReturn()` like a Client (`RaidResultsReturnPolicy.CanRequestHostHandoffReturn`);
  the Return RPC uses `RpcHostMode.SourceIsHostPlayer` so the Host's own call is accepted. State
  Authority publishes `IsReturnAuthorized`, `SessionConnectionCoordinator.ObserveHostHandoff`
  starts `HostHandoffService.TryHandOffAsync`, and the Host role moves to a remaining participant
  through Host Migration. The outgoing Host returns to Town immediately and does not wait for
  Clients or for `Finished`; the Raid continues. The full rule is in
  [Host Migration Recovery](HostMigrationRecoveryArchitecture.md#voluntary-host-exit-handoff).
- **Closure route (no connected `Raiding` participant remains).** There is nobody to hand the role
  to, so the Raid closes normally (`NaturalCompletion`). The Results button calls
  `RequestHostResultsReturn()`, which records one local intent only after the local participant
  is terminal, its result and persistence are confirmed, the match is `Finished`, and no
  participant remains `Raiding`. `Update()` reevaluates that pending intent; it starts the
  existing `ReturnToTownAsync()` exactly once only when no remote peer remains connected.
  Removing a Client's terminal objects does not satisfy this condition: routing is retained
  until `OnPlayerLeft`, and the query is additionally guarded by `NetworkRunner.ActivePlayers`.
  Therefore `Finished` alone can remain in Results indefinitely, and a pending Host return
  cannot shut down the runner while a remote Client still belongs to it.

- **Absent-raider route (Raid `InProgress`, only disconnected participants still `Raiding`).** Nobody can
  receive the role and the Raid cannot finish by itself. The Host waits while any absent participant still
  has reconnection time, and the raid menu shows the countdown. Once it runs out, returning defeats them
  (`NetworkSpawnManager.DefeatAbsentRaidersForHostClosure`), natural completion follows and the closure
  route runs (`RaidResultsReturnPolicy.CanRequestHostReturnClosingAbsentRaiders`, FIX-17).

`IsHostResultsReturnPending` exposes the request latch read-only for presentation; reading it
never starts or consumes a return. While that request waits on
`NetworkSpawnManager.HasConnectedRemoteParticipants`, the raid menu explains the wait in Spanish.
Its remaining count reads the runner's connected remote `ActivePlayers`, including terminal peers,
not only Raiding participants. If retained routing still blocks shutdown but no active count is
available, the notice keeps the reason without inventing a count. None of this changes the return gate.

A Client remains on the participant route in both cases.

The Host has no exit of its own. There is no Host-initiated cancellation of the Raid (FIX-49): while
living the Host abandons like any participant (same two-step confirmation, corpse and loss Results),
and it leaves with `Volver` after an accepted terminal result (Defeat, completed extraction or
Abandon). If the Host's exit is not resolved (for example an abrupt loss) the existing Host Migration
recovery applies instead. The only return that needs no explicit Results decision is the automatic
technical-closure return described above (FIX-53). An abandon never starts the handoff by itself;
the Host returns when it presses `Volver`, after its progression result is durably committed
(`HostHandoffPolicy.CanAuthorizeReturn`).

#### MVP topology constraint

The Host-specific Results return routes exist only because the MVP Raid topology is
Host/Client: the operational Host owns the authoritative `NetworkRunner` lifecycle, so its
departure is a role handoff (or a closure when nobody remains) rather than an individual Client
departure. This is a temporary technical constraint, not a Game Design rule or intended permanent
product behaviour.

The post-MVP target is Dedicated Server. With that topology no player owns the authoritative
Raid lifecycle, the Host/Client distinction for leaving Results must disappear, and every
player should use the same semantic individual Results departure flow. The current special
handling therefore remains localized to Networking and session lifecycle. Progression, the
Results domain, Extraction and other gameplay systems must not acquire Host-specific
dependencies. This decision documents the migration boundary only; it does not introduce
Dedicated Server support or speculative abstractions in the MVP implementation.

## Runner lifecycle

Both launchers implement `ISessionRunnerOwner`. Each runner composition contains its own
`NetworkSceneManagerDefault` and a shutdown listener bound to the exact runner identity.

All explicit shutdowns converge on one operation:

1. Capture the runner and runner GameObject identities.
2. Await `runner.Shutdown(destroyGameObject: false)` when the runner is active.
3. Destroy the captured GameObject.
4. Wait until Unity has completed deferred destruction.
5. Clear launcher references only if they still point to the captured runner.

Callbacks whose runner identity no longer matches the launcher's active runner are ignored.
This prevents a late callback from an earlier connection from clearing a replacement runner.

## Scene loading

Normal launches always pass an explicit Fusion scene and scene manager:

- Town: `Lobby-Town`, `GameMode.Shared`, `LoadSceneMode.Single`.
- Raid: `CatacombsMap`, `GameMode.Host` or `GameMode.Client`, `LoadSceneMode.Single`.

The Raid scene source of truth is `SessionConnectionCoordinator._gameplaySceneName`, serialized
as `CatacombsMap` in `Assets/Prefabs/Systems.prefab`; its C# default also names `CatacombsMap`.
The launcher and build-index resolver consume the selected name rather than choosing a map.
Enabled Build Settings (`ProjectSettings/EditorBuildSettings.asset`) retain `MainMenu` at index 0,
`Gameplay` at 1 for existing tests/tools, and `Lobby-Town` at 2; `CatacombsMap` is appended at 3.
Host Migration preserves the source runner's scene index rather than selecting a new Raid map.

Town and the selected Raid scene must be enabled in Build Settings. Scene and request configuration are validated
before the current runner is shut down. The direct MainMenu raid development route retains
the existing no-initial-scene behavior so its lobby tooling can control the next step.

## Town composition and spawning

`HubRunnerFactory` creates the minimal Shared Mode boundary needed by current reusable
movement and interaction contracts: the runner, scene manager, entity registry, local input
context, local join context, and `HubPlayerSpawner`. It does not create raid match,
extraction, host migration, loot, or raid spawning services.

`Lobby-Town` owns one `HubSpawnSceneConfiguration`. The spawner resolves it from
`runner.SceneManager.MainRunnerScene`, never with a cross-scene reference retained by the
coordinator. `OnPlayerJoined` and `OnSceneLoadDone` may arrive in either order: the local
player remains pending until both the player and scene configuration are ready. Before
spawning, the spawner checks the current player-object mapping; after spawning, it calls
`runner.SetPlayerObject` to make that mapping authoritative for the local runner.

## SocialPlayer boundary

`SocialPlayer` is a dedicated Fusion prefab. It retains movement, local input, visual
animation, local camera binding, and social interaction. `SocialPlayerCharacter` supplies
only entity identity and the always-available `ICharacter` contract required by interaction.
`SocialPlayer` reuses the modular character presentation hierarchy (`VisualRoot`), the shared
Animator Controller, shared locomotion clips, and the same `PlayerArmorPresenter` used by the Raid
avatar. The presenter consumes `IEquipmentVisualSource`: Raid supplies its authoritative Equipment
controller, while Town supplies `SocialPlayerArmorEquipmentNetworkSource`, a narrow replicated
projection of the full prepared Equipment (eight slots) from the confirmed persistent Loadout.
`PlayerArmorPresenter` still consumes only Helmet, Armor, Gloves and Boots. This adapter contains no
appearance rules; weapon slots are exposed solely for read-only Preparation inspection (TASK-219).

The prefab intentionally excludes combat, attacks, health and damage, death and corpse
generation, extraction, raid loot and inventory, raid HUD, visibility/minimap, and raid-only
feedback (including weapon/combat presentation). Persistent Town weapon assignments remain visible
in the shared inventory Equipment slots and travel through the normal reservation/admission path,
but `SocialPlayer` replicates them only for read-only inspection, does not render them, and has no
weapon presenter, attack strategy, selection input or cooldown state. Town presentation may observe
local state but may not mutate raid gameplay state.

`Lobby-Town` contains the social spawn configuration and a `LocalCameraController`. It does
not contain a launcher or automatic debug starter; lifecycle ownership remains in the
persistent coordinator.

## MainMenu and development route

The existing Create button is relabeled `Enter Town` and calls `ConnectToTownAsync` after a
build is selected. Join Room and direct raid creation are hidden from the normal UI.

`DirectRaidDevelopmentStarter` exposes Inspector context-menu commands for direct Host and
Client startup. It still delegates to the coordinator, preserving the single-runner
invariant. `MainMenuController.JoinRoom` remains callable for development automation but its
controls are hidden in the player flow.

### Offline development profile (Editor / Development builds only)

`DirectRaidDevelopmentStarter` normally still fails offline: `LocalProfileProvider` only
receives a `ProfileId` from `LoginFlowController` after a successful backend login, and
`ApplicationStashServiceBootstrapper.InitializeWithProfile` is only called from that same
login step. Without both, `RaidLaunchContext.TryCreate` rejects the invalid local `ProfileId`
and the loadout reservation fails before a raid can start.

`DevelopmentProfileBootstrap` is a `[DisallowMultipleComponent]` `MonoBehaviour` placed next to
`DirectRaidDevelopmentStarter` on the `FusionSessionLauncher` GameObject in `Systems.prefab`. It
closes both gates for local Animation/VFX/gameplay testing without a backend:

- **Lazy invocation, no Awake side effects**: `DevelopmentProfileBootstrap` has no Unity
  lifecycle methods at all (no `Awake`/`OnEnable`/`Start`). `DirectRaidDevelopmentStarter`
  (`[RequireComponent(typeof(DevelopmentProfileBootstrap))]`) calls
  `TryPrepareForDirectRaid()` immediately before every `StartDirectRaidForDevelopmentAsync`
  attempt, for both `StartDirectHostRaid` and `JoinDirectClientRaid`. A disabled bypass never
  touches MainMenu state at all; there is no domain contamination to avoid on scene load. This
  also means preparation runs fresh on every direct raid attempt rather than only once per Play
  session, matching the direct route's per-raid loadout reservation.
- **Components**: `DevelopmentProfileIdentity` (pure, static) derives a deterministic
  `ProfileId("dev-local-" + key)` from a validated key (1-32 lowercase letters, digits or
  hyphens) and exposes `IsDevelopmentProfile`. `DirectRaidDevelopmentPreparation.Prepare` is the
  pure orchestration rule (result `DirectRaidDevelopmentPreparationResult`: `NotRequested`,
  `UnavailableInBuild`, `InvalidKey`, `StashUnavailable`, `LoadoutNotLaunchable`, `Prepared`) that
  `TryPrepareForDirectRaid()` evaluates through the narrow `IDevelopmentProfileEnvironment` seam
  (`CurrentProfile`, `AssignProfile`, `ClearProfile`, `TryInitializeLocalStash`,
  `LoadoutService`), backed in Play Mode by a private adapter over `LocalProfileProvider` and
  `ApplicationStashServiceBootstrapper`. When no valid profile exists yet, the rule assigns the
  deterministic dev `ProfileId` and initializes the local stash; when a profile (real or
  already-assigned dev) is present, neither is ever touched again. Every attempt — new profile or
  reused one — then always runs `IPlayerLoadoutService.TryPrepareExpeditionLoadout`, the same
  read-only equipped-weapon gate the Town launch path runs before reserving. TASK-278 L20/L22
  supersedes the recovery fallback: no automatic weapon is granted or equipped (GD Doc 04 §13 /
  Doc 09 §15). Ready requires a valid equipped weapon; the Trainer supplies training weapons,
  which count. After a consumed reservation, a new attempt needs another explicitly equipped
  weapon. A failed preparation blocks the Fusion start entirely: the starter logs a clear error
  and returns without calling the coordinator.
- **Gating**: serialized fields (`_enabled`, default `false`; `_profileKey`, default `"host"`)
  are always compiled, so the release player keeps the same serialization layout as the
  Editor/Development component. The entire `TryPrepareForDirectRaid()` bootstrap body is compiled
  only under `UNITY_EDITOR || DEVELOPMENT_BUILD`; a release build has no bootstrap code path at
  all (a disabled bypass still returns successfully there so the legacy route is unaffected). An
  already-valid profile (a real, logged-in identity) is always preserved and never overwritten.
- **What it does not do**: it never calls `ApplicationAuthContext.Initialize` and never creates
  or requires an `ApplicationAuthContext`; it performs no backend HTTP request and no write to
  the backend; `DirectRaidDevelopmentStarter`, Photon Fusion, `RaidLaunchContext`, and
  `ProfileId` validation are unchanged.
- **Local state**: the local profile persists to the same per-profile JSON file as any other
  profile, `grimhold-profile-dev-local-<key>.json` under `Application.persistentDataPath`, so a
  development profile's loadout survives between Editor sessions.
- **Enabling it**: in the Editor, enable `_enabled` on `Systems.prefab`'s
  `DevelopmentProfileBootstrap` (or an instance override), keep or change `_profileKey`, then
  use `DirectRaidDevelopmentStarter`'s `Start Direct Host Raid` context menu. `_profileKey`
  defaults to `"host"`, matching `DirectRaidDevelopmentStarter`'s Host-only default flow; a
  second local participant is not supported by this bootstrap.
- **Known limitation**: when the coordinator confirms or rolls back the loadout reservation
  (`SessionConnectionCoordinator.TryConfirmActiveReservation` / `TryRollbackActiveReservation`),
  it calls `RemoteInventoryService.ClearPendingReservationAsync`, which logs a
  `Not authenticated` `LogError` because there is no backend token. The token guard returns
  before any HTTP request; the log is pre-existing behavior, not introduced by this bootstrap,
  and it does not block the raid.

## Failure and recovery

Reservation-save and authoritative-ticket aborts publish `LoadoutReservationFailed` for backend rejection,
Unauthorized or invalid/undecodable ticket data. Transport errors identified by the existing
`BackendErrorUtility.IsTransportFailure` publish `ServiceUnavailable`. These typed launcher failures never
enter the `GameNotFound`/`GameClosed` session-availability retry loop. Ordinary aborts use the existing
FIX-02 rollback and Town recovery; the original failure survives a successful Town recovery and reaches
the continuously bound FIX-14 presenter and Spanish catalog (never enum names).

Unauthorized keeps authentication invalidation order unchanged. Since the response can arrive after
identity/stash reset, Networking leaves a defined `Failed` state with a consumable `LoadoutReservationFailed`
and a disarmed pending ticket; it does not start Town using cleared dependencies. The reservation is
resolved by existing login orphan recovery. Under Unauthorized or backend-unreachable conditions, S4
consistency is deferred until the next login/backend access; no immediate remote consistency is claimed.

Fusion start failures are classified by `SessionStartFailurePolicy`: `PhotonCloudTimeout` and
`MaxCcuReached` publish `ServiceUnavailable`; all other or unknown start reasons remain
`ConnectionFailed`. Both launchers retain their last start reason. This classification does not
change availability retries, reconnect terminal reasons, timing, or recovery attempts. If Town
recovery itself fails, its distinguishable service failure is published as `ServiceUnavailable`;
otherwise the existing `RecoveryFailed` outcome takes precedence. The main-menu Town entry label
also uses the shared Spanish `SessionTransitionFailureText` catalog, never result enum names.

If shutdown fails, the coordinator reports the appropriate shutdown or recovery result and
enters `Failed`. If raid startup fails after Town was left, the coordinator performs exactly
one recovery attempt: it cleans any partial runner and starts a fresh Shared Town runner. A
successful recovery returns the original raid failure while leaving the application in
`Town`; a failed recovery leaves no usable runner and enters `Failed`.

Recovery is exception-tolerant (FIX-05). Runner shutdown, the wait for an in-flight
reservation-loss clear and Town runner startup are guarded: an exception is logged and
classified as a failed recovery instead of escaping the caller's `catch` block. A failed
recovery always ends in `Failed` with `RecoveryFailed` (or a distinguishable
`ServiceUnavailable` start failure) published through the consume-once transition failure channel (`TryConsumeLastTransitionFailure`), never in `ReturningTown`. The
coordinated launch task started from a launch release is fire-and-forget, so it publishes any
non-successful result through the same channel for the Town UI and observes any fault itself.

The Town preparation presenter consumes that channel both at binding and continuously while bound.
The bound raid menu also observes `TryConsumeLastTransitionFailure`, including failures already
published by the pending Host Results return. Consumption is once-only, not a second failure store
or a new transition trigger. Participant return failures, rejected Host Results requests and return
exceptions show Spanish text from `SessionTransitionFailureText` in the existing raid status label.
The menu releases its local request/start latches after a failure, so eligible Return actions are
available again; their authoritative eligibility rules remain unchanged. Corpse-generation abandon
failure feedback remains on its existing participant failure-sequence path.

### Stale launch ticket and reservation recovery

The local launch ticket is the only handle to a pre-admission `PendingReservation`, so it is never
dropped while that reservation could still be pending (FIX-02).

- **Bounded retry.** `TryRollbackActiveReservation` retries a rollback whose profile save failed up
  to three times (`ReservationRollbackAttempts`); any other result is deterministic and not
  retried. A rollback of an already absent reservation counts as success (idempotent).
- **Release on a new launch.** `TryStoreRaidLaunchContext` releases only a stale ticket by rolling
  its reservation back before reserving again: a disarmed ticket, or one of an older revision,
  another Raid code or another profile. A ticket whose release was already received or whose
  launch is being dispatched belongs to the live party launch and is never released (the whole
  party launches or nobody does); a ticket of a newer revision is kept too. In both cases the
  late launch reports `NotReady(TicketMismatch)`.
- **Backend rollback.** The local rollback also requests the backend rollback with the id of the
  reservation it rolled back (`expectedReservationId`), so a delayed retry cannot undo the
  reservation of a newer revision. The reservation contract itself is unchanged.
- **Unconfirmed backend rollback (FIX-17).** If the backend was unreachable it still holds that
  reservation, and the next profile sync brings it back. The coordinator therefore remembers the exact id it
  released in this session. `TrySettleReleasedReservation` repeats the local and backend rollback of that id
  when it reappears: once per second at most while in `Town` (a pending reservation locks the inventory) and
  before every new reservation, where the launch reports `NotReady(ReservationRollbackPending)` until the
  backend answers. Only transient failures are retried; a definitive answer never blocks. No other pending
  reservation is ever touched, because it may be admitted to a raid.
- **Failed rollback.** When the bounded rollback still fails, the ticket is retained but disarmed
  (`_ticketReleasePending`): it never ACKs, `BeginAcknowledgedRaidLaunch` ignores it, and a
  same-revision launch cannot report `Success` for it. The reservation and its items stay intact in
  `LocalProfileStore` (`LocalProfileStore.TryCreateLoadoutReservation` rejects a different reservation id while
  one is pending, so releasing only the ticket would never unblock a relaunch). The next
  launch preparation, cancel or exit to the main menu repeats the release; once the rollback
  succeeds the new revision reserves, so items are never lost or duplicated. Exiting to the main
  menu is the exception: the player is never stuck, so `ReturnToMainMenuAsync` still leaves
  (shutdown, ticket dropped, `MainMenu`) after a failed bounded rollback and the reservation stays in
  `LocalProfileStore.PendingReservation`; the login orphan resolution
  (`ApplicationStashServiceBootstrapper.TryResolveOrphanedReservation`) rolls it back. This relies
  on every caller of `ReturnToMainMenuAsync` logging out right after it (today `TownOptionsPresenter`
  and `LogoutButtonPresenter`); a caller that returns to the main menu without logout would keep
  the stale reservation and block the next launch until the next login.
- **Recovery to Town.** A pre-admission rollback failure during raid-failure recovery no longer
  stops in `Failed`: recovery continues through `ReturningTown -> Town` (or
  `ConnectingTown -> Town`). If the reservation is still stale on arrival, Town is entered with the
  disarmed ticket and `LoadoutRollbackFailed` is published through the consume-once channel.
  A failed confirmation after admission is not rolled back and keeps its existing `Failed` outcome
  (published as `LoadoutRollbackFailed`).
- **Left in `Failed`.** A ticket and reservation left behind by a `Failed` outcome (including
  `RecoveryFailed`) are resolved by the existing exits: `ReturnToTownAsync` and Town connection
  re-run the rollback on arrival, and `ReturnToMainMenuAsync` rolls the non-admitted reservation
  back before dropping the ticket (and leaves with the reservation pending when it cannot, as above).
- **Player exit from `Failed` (FIX-17).** `Failed` without a runner in either launcher would leave the player in
  a gameplay scene without UI. Outside an active operation the coordinator loads `MainMenu` once and stays in
  `Failed`, keeping the ticket and the Party continuation: this is not `ReturnToMainMenuAsync` and does not log
  out. `MainMenuController` consumes the pending transition failure (`RecoveryFailed` when none is left), shows
  its text and offers "Reintentar", which is the existing Town connection.

An unexpected shutdown of the current Town or raid runner uses the same recovery boundary.
Shutdown notifications produced during an intentional transition are ignored because the
operation already owns recovery. Application quit never starts another connection.

## Event boundaries

No event advances network simulation. Launcher shutdown notifications report infrastructure
lifecycle only, and `StateChanged` is local presentation feedback. Movement, combat, health,
extraction, and other gameplay state continue to advance through Fusion simulation and their
existing authority rules. No RPC, `[Networked]` property, event bus, or parallel coordinator
is introduced by this transition flow.

`SceneTransitionFader` (nested under the coordinator in `Systems.prefab`) is a presentation
consumer of `StateChanged`: it covers the screen while connecting or returning and fades in on
any other state. It never delays or drives a transition (see `UiFeedbackArchitecture.md`).

## Alternatives considered

- Reusing one runner across topology changes was rejected because Fusion sessions require a
  new runner lifecycle for the new topology.
- Allowing launchers to command each other was rejected because it creates competing
  lifecycle owners and makes recovery ordering ambiguous.
- Keeping the old scene-local Town starter was rejected because scene loading could create
  runners outside coordinator ownership.
- Deriving Town spawn data from MainMenu objects was rejected because spawn configuration
  belongs to the Fusion-loaded Town scene.
- Reusing the raid player prefab with disabled components was rejected because serialized
  raid dependencies could remain active or be re-enabled accidentally.

## Validation strategy

- EditMode: pure state transitions, request and ticket validation, busy behavior, lifecycle
  result mapping, recovery decisions, and stale runner identity handling.
- PlayMode: MainMenu entry, unique runner creation, destruction ordering, Fusion scene
  loading, one social spawn and player-object registration, camera/input rebinding, prefab
  exclusions, and a second complete cycle without stale listeners.
- Manual two-application validation: Shared Town, Host raid round trip, Client raid round
  trip, nonexistent client session recovery, unexpected shutdown recovery, second cycle, and
  observation that two runners never coexist.

Compilation, EditMode, PlayMode, and two-application Host/Client runs are separate evidence
and must be reported independently.

## Scope limits

The Town Party directory owns only the social Solo/Duo roster. The Town preparation owns the
independent temporary 1-16 Raid cohort, Ready state and launch boundary. Neither mutates the other
after explicit creation, and neither replaces persistent inventory, extraction receipts, backend, stores or saving. The
coordinator remains the single runner-transition owner, and Host Migration consumes the
same frozen context without introducing a second membership source.
