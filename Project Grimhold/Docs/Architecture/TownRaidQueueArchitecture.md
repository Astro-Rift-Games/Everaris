# Town Party and Raid Preparation Architecture

## Decision

Town Party and Raid Preparation are independent replicated domains inside the Town Shared runner.

```text
SocialPlayer interaction -> TownPartyDirectory -> Solo/Duo Party (max 2)
TownRaidNpc interaction -> TownRaidPreparationDirectory -> Raid preparation (max 16)
Ready/Start -> frozen RaidLaunchContext -> SessionConnectionCoordinator -> Raid runner
```

`TownPartyDirectory` is the sole authoritative source for the social roster. Every registered Town
profile receives a Solo Party. A direct invitation references the inviter and recipient Parties plus
their revisions. Acceptance revalidates both Solo rosters and merges them with the inviter as Party
Host. Leaving a Duo splits it into two Solo Parties. Invitation expiry and pair cooldown remain
State-Authority `TickTimer` state. Party entries, invitations and continuation contain no RaidCode,
Ready state, preparation identity or launch revision.

`TownRaidPreparationDirectory` owns only concrete expeditions. Explicit Create generates the
six-digit `RaidCode` and admits only the creator, as Raid Host and Not Ready. Party membership never
grants automatic Raid admission: every additional participant, including the creator's Party
companion, must explicitly Join with the code. The preparation thereafter owns an independent roster
of one through `RaidSessionRules.MaxParticipants` (16) profiles.

Join by code adds only the requesting profile to that preparation. It neither imports the requester's
Party nor mutates any Party. Party merge/split never changes, cancels or populates an existing
preparation; preparation Join/Leave/Cancel never changes Party. Pending social invitations do not
block Join, Ready or Start.

## Launch and runner transition

### Equipped weapon requirement

TASK-278 L20/L22 supersedes the recovery-weapon and consent contract (GD Doc 04 §13 / Doc 09 §15).
Ready requires at least one valid equipped weapon in the Weapon Sets. Training weapons count;
the Trainer supplies the player's chosen training weapon through the authoritative request path.
There is no automatic weapon grant or auto-equip from Stash/Loadout, including owned `arming_sword`.

Town Ready checks the same read-only preparation gate used at launch, before any reservation.
With no equipped weapon, the notice is: "Necesitás un arma equipada para salir de expedición.
Pedile una al Entrenador." Invalid persisted definitions retain `InvalidPreparedWeapon` rejection.
A normal equipped weapon also satisfies the gate. Cancelling Ready remains possible without a weapon.

Start freezes the existing roster directly: there is no consent modal, consent RPC or networked
consent state. Launch revalidates equipment, then uses the normal reservation path. Each peer waits
for its reservation save before acknowledging; `409 PREPARED_WEAPON_REQUIRED` is not retried and
shows the same Trainer notice. The reservation and admission retain the selected weapon rather
than substituting `arming_sword` or any other template.

Each preparation member controls only its own Ready flag. Only the Raid Host may Start, and only
when every current member is Ready. Start freezes the full preparation snapshot and the current ACK,
release and deadline workflow operates exclusively on that frozen roster. `RaidLaunchContext`
contains the code, Raid Host and up to 16 frozen profiles.

Ready locks the member's Town build (Game Design 02 §7.2). `TownRaidPreparationRules.CanMutateTownBuild`
is the single rule: a Waiting member who is not Ready may change attributes, abilities, Equipment and
Stash selection, and may buy or sell with the merchant; Ready, a frozen launch, a non-member or an
invalid observation is locked. `TownEquipmentMutationGate` applies it to every Town screen (Attributes,
Abilities, Inventory Equipment, Stash transfers/splits/gem installs and merchant purchases, sales and
buybacks); Stash Sort, Quick Slot bindings and planning a merchant draft stay available. Town
inventory is written through `LocalProfileStore` and the backend HTTP clients, not Fusion RPCs, so the
lock is enforced at those client mutation endpoints; the backend does not observe Ready.
`TownRaidPreparationSnapshot.FriendlyFireEnabled` is also frozen into immutable `RaidLaunchContext.FriendlyFireEnabled` (Host default: `false`). `SessionConnectionCoordinator` remains
the only owner of Town/Raid runner replacement and local loadout reservation.

The staged release keeps the profile that owns State Authority for the Town preparation as the final
Town departure. If that profile is not the Raid Host, the Raid Host is released **alone** first so it
can start creating the Raid session; every other non-authority participant is released only after the
authority observes the Raid Host's Town departure (`AuthorityHandlePlayerLeft`), and the Town authority
leaves only after all of those departures are observed. If both roles coincide, the Clients are the
only initial departures and are released together, and the Host/authority leaves last. Party Host is
unrelated to both choices and never controls the release order. The decision is the pure
`TownRaidPreparationRules.SelectReleaseBatch` / `IsExpectedReleaseDeparture` /
`CanReleaseTerminalAuthority`; `TownRaidPreparationNetworkController` only dispatches the RPCs and
reacts to `PlayerLeft`. A member that leaves before it was released is a premature departure and
cancels the launch; a released member leaving is expected progress. The Host's departure from Town
does not prove its Raid session already exists (its Hub runner shuts down before the Raid runner is
created), so a released Client may still meet `GameNotFound`/`GameClosed`: those are expected,
bounded and logged availability probes, not a violation of the order (see
[Lobby and Session Transition](LobbyAndSessionTransitionArchitecture.md), "Raid admission windows").
Each stage is logged (`Release revision N stage S (Raid Host|members|Town authority, last)` with the
released profiles, and each observed departure) so the order can be verified from the logs.
Every stage re-arms the release deadline with `_coordinatedReleaseTimeoutSeconds` (15 s), so the staged
release (Host stage, members stage) is bounded by two stage budgets (30 s worst case); the Town
authority's own release disarms it.

Cancelling a launch reaches every member through `TownRaidPreparationDirectory.NotifyMemberLaunchCancelled`,
which releases the acknowledged ticket (returning the reserved loadout) and reports the reason. The
preparation cannot carry that RPC: it is despawned in the same tick, so remote members never received it and
kept their loadout reserved until the next launch (FIX-17).

At local launch materialization, each application separately captures its current Party as a
`TownPartyContinuationContext` containing only Party Host and ordered Solo/Duo roster. Party members
do not need to belong to the Raid. The context is runner-independent and has no RaidCode,
preparation or launch revision.

The captured context is not restorable while that launch is still in progress from Town
(`Town`, `PreparingRaid` or `ConnectingRaid` with a live ticket): the Party it describes is still the live
one. It becomes visible from `ReturningTown`, before the new Town assigns Solo Parties (FIX-17).

## Return continuity

On Town return, `TownPartyDirectory` first treats an already-existing matching Party as authoritative.
If the local profile already belongs to a changed Party, that current roster wins and the stale local
context is discarded. Otherwise matching claims from every Solo/Duo member may reconstruct only the
Party. Restoration never creates a preparation or a RaidCode. A player consequently returns without
a preparation and the next NPC interaction presents Create/Join again.

Continuation claims are emitted only at lifecycle/replicated-state observation boundaries. A continuation counts as restored only when the live Party has the same roster **and** every member is
present in this Town (`TownPartyRules.IsContinuationRestored`): a Town that stayed alive keeps the Duo entry
of a launched expedition, so a matching roster alone does not prove that the partner came back (FIX-17). Explicit
abandonment tombstones the local claim. This is application-session continuity; backend Party
persistence and global presence remain out of scope.

A member may return while the Duo partner is still in the Dungeon (Game Design 01 §6.3/§10, 02 §18):
only one expedition may be active per shared session. Town cannot observe the Raid runner, so the
unresolved Duo continuation is the signal: `TownPartyRules.IsAwaitingPartyCompletion` holds while the
local `TownPartyContinuationContext` has two members and has not been restored, which happens only
when the partner returns. `SessionConnectionCoordinator.IsAwaitingPartyCompletion` exposes it,
`SocialPlayerIdentity.IsAwaitingPartyCompletion` replicates it and `TownPartyDirectory` reads it per
player. `TownRaidPreparationDirectory` rejects Create, Join, Ready (cancelling Ready stays allowed) and
Start from such a player, and the panel locks Ready, Start, Create and Join with the notice
"Tu compañero sigue en la Dungeon. Esperá a que termine su expedición.". The lock lifts automatically
when the restored Party clears the continuation. A claim whose other member already belongs to a Town
Party (`TownPartyRules.IsContinuationSuperseded`, for example a partner who went through the main menu)
is withdrawn and invalidated so the claimant abandons it and is unlocked. A partner who never reaches
Town again (application quit or Host loss) keeps the continuation pending until its 45 s reconciliation
expires or the player returns to the main menu. In the Editor, `SessionConnectionCoordinator` "Simulate Party Member In Dungeon" forces
the lock for single-client validation.

**Unverified sender.** The Town authority answers a Party request with an identity error when it cannot verify the
sender. Returning players can race their own ticket registration or the replication of their player object, so the
client treats the error as transient (FIX-17): `TownPartyIdentityRetryPolicy` retries with backoff for 30 s, longer
than all the ticket delivery attempts together, and starts over on a new ticket, a new authority, an accepted
continuation claim or a Party. Only then is the failure terminal: the Town message is shown once, the raid board keeps
showing the reason (`TownPartyDirectory.LocalIdentityErrorMessage`), and a pending continuation still reaches its own
expiration. The authority keeps failing closed.

## Presentation

`TownRaidPreparationPresenter` projects only the local profile's preparation. Without one it shows the
"Tablón de la expedición" create / join-by-code state with the local "Tu Party" block (`LocalPartySummary`); a pending
Duo continuity only locks it with the awaiting-partner notice described above. With one it shows the Waiting-state panel:
the 1-16 roster grouped into teams, the "PARA INICIAR LA EXPEDICIÓN" checklist and a footer, all derived by pure rules from
`TownRaidPreparationPresentation`.

Teams are provisional while the roster is mutable and fixed once the State Authority froze the cohort. While
Waiting, a team is the members that share a Town party (`TownPartyDirectory.TryGetPartyMembership` per member, a lookup
that reads the networked entries in place without allocating and gives the structural verdict of `TownPartyRules.IsValid`);
a Duo whose partner did not join the preparation keeps its "Dúo" label but counts only the members present. Once the
launch froze the roster, a team is exactly the members that share a `TeamOrdinal`: two make a Duo, one a Solo, whatever the
Town parties look like afterwards, and the panel then shows the fixed teams ("Tu equipo · fijado") under a dimmed, locked
panel; the input-driven close (Escape) is swallowed while the launch locks it.

The checklist item "Tu arma equipada" is judged before Ready from the local profile's prepared equipment:
`TownRaidPreparationWeaponReadinessSource` reads `PreparedEquipmentLoadout.HasUsableWeapon` through the
`ApplicationStashContext` and reports Unknown, without reading the loadout, while that context or the loot catalog is
unavailable. Equipment is inspected by hovering an icon of a member card, which shows the shared inventory tooltip
(see `RaidInventoryUIArchitecture.md`, Tooltip hierarchy); there is no separate inspection panel.

`TownPartyHudPresenter` projects the authoritative Party only for `HasInputAuthority`. The preauthored
`TownPartyHudView` always shows the local display name, shows the companion and `Abandonar Party`
only for Duo, and resolves names from `SocialPlayerIdentity` with `ProfileId` as a temporary fallback.
Presentation does not mutate Party or preparation state directly.

## Validation boundaries

Pure/EditMode coverage owns Party validity/merge/creator-only admission rules, invitation contract separation,
16-member preparation capacity, Ready/Start/freeze, State-Authority-terminal release ordering,
continuation matching and HUD projection.
Serialized composition tests own the single Party directory and local HUD wiring. PlayMode must cover
Solo initialization and Input-Authority-only HUD activation. Manual multi-application validation must
cover independent Party/preparation mutations, cross-Party join by code, 16-member capacity, launch,
staggered return and a fresh Create state after return.
