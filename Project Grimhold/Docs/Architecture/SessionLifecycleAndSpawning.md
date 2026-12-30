# Session Lifecycle & Spawning Architecture

> **Elevation & Verticality Contract (US-94 / Doc 24):** Spatial identity (`Floor`, `XY`, `Band`),
> multi-cota spawn rules and Host Migration vertical state restoration are specified in
> [ElevationArchitecture.md](ElevationArchitecture.md).

This document specifies the Raid runner lifecycle, the authoritative transition from frozen
admission to active gameplay, late-join prevention, player participation/avatar spawning, and the
fresh-session boundary preserved by Host Migration.

Raid preparation and cohort freeze are specified in
`Docs/Architecture/TownRaidQueueArchitecture.md`. Participant ownership is specified in
`Docs/Architecture/RaidParticipantArchitecture.md`. Raid-generation closure, persistence barriers
and repeatable cleanup are specified in
`Docs/Architecture/RaidGenerationLifecycleArchitecture.md`. Host Migration recovery and roster
sealing are specified in `Docs/Architecture/HostMigrationRecoveryArchitecture.md`.

---

## 1. Match phases

`NetworkMatchController` owns the single replicated `MatchPhase` for one Raid generation.

```mermaid
stateDiagram-v2
    [*] --> WaitingForPlayers : Raid runner and CatacombsMap scene started
    WaitingForPlayers --> Starting : Frozen cohort admitted
    Starting --> InProgress : Deferred PvPvE bootstrap succeeds
    Starting --> Closing : Bootstrap failure
    InProgress --> Closing : Natural completion
    Closing --> Finished : Persistence barrier and cleanup complete
```

- **`WaitingForPlayers`** is a technical Raid admission phase. The selected Raid scene (`CatacombsMap`) is already
  loaded, only profiles frozen in the Town launch context may join, and there is no second
  player-facing Start action in this runner.
- **`Starting`** closes and hides the session and executes the one-time initial PvPvE bootstrap.
- **`InProgress`** is active Raid simulation.
- **`Closing`** waits for required persistence acknowledgements and performs authoritative cleanup.
- **`Finished`** retains the result-bearing objects needed by the individual Results flow.

Only State Authority changes the phase. `NetworkMatchController.Spawned()` initializes a fresh
session to `WaitingForPlayers`; Host Migration restoration preserves the copied phase instead.

## 2. Runner-scoped composition

`FusionSessionLauncher` owns the active Raid runner. `NetworkRunnerFactory` creates its
runner-scoped composition before `StartGame`, including `NetworkSpawnManager`. The launcher passes
the productive `NetworkPlayer` avatar prefab, the separate `NetworkRaidParticipant` prefab, enemy
prefabs and the immutable `SessionStartupContext` into that composition.

`NetworkMatchController` is spawned by the fresh Host from the registered coordinator prefab with
`NetworkSpawnFlags.DontDestroyOnLoad`; Fusion, rather than a local
`UnityEngine.Object.DontDestroyOnLoad` call, owns its scene persistence. It binds itself to the
runner's `NetworkSpawnManager` in `Spawned()`.

The spawn manager is initialized explicitly for one runner and uses only that runner's scene and
callbacks. `OnShutdown` clears admission, spawn, configuration and recovery registries, unbinds the
coordinator and drops the runner reference so no later runner can inherit state.

## 3. Frozen admission and character state

Town freezes the participant profile cohort in `RaidLaunchContext`. Immediately before the Raid
transition, each local application creates its Loadout reservation. `FusionSessionLauncher` then
reads the confirmed profile from `LocalProfileStore` and encodes a versioned `RaidAdmissionData`
token containing:

- the Raid code and remote `CharacterId` represented locally as `ProfileId`;
- the reservation id, reserved Loadout, eight prepared Equipment references and active Weapon Set;
- the confirmed Level, current Experience and progression-result watermark;
- the complete confirmed `CharacterAttributeState`, including available attribute points.

Raid admission validates the token against the frozen launch context and prepared Loadout rules;
it does not accept an open late-join roster.

The backend signs an ID-free admission projection: items are `{ lootId, amount, modifiers? }`
(one entry per equipment unit) and prepared slots are `null | { lootId, modifiers? }`.
Durable `pendingReservation` retains its full instances and Town slot addresses unchanged.
The opaque signed ticket travels in reliable RPC chunks of at most **384 bytes**. Reassembly is
bounded to **16,384 bytes (16 KiB)** and the derived **43 chunks**; the measured 30-inventory +
4-hand dual-scaling/two-gem ticket is 10,423 bytes. Empty, malformed, duplicate, inconsistent and
oversized streams are rejected; a legal chunk count cannot bypass the total-byte limit.
Reassembly does not authenticate or rewrite the ticket: backend signature verification remains
required before State Authority admits the verified snapshot.

For a fresh player spawn, State Authority creates `NetworkRaidParticipant` first and initializes it
from the admitted identity, progression baseline and attributes. The participant copies all six
attributes plus available points into its replicated state and publishes its initialization marker
only after the full snapshot is written. That snapshot is frozen for the participation;
redistribution and profile persistence remain outside the Raid runtime.

State Authority then creates exactly one productive `NetworkPlayer` avatar, links
`RaidAvatarParticipantLink.ParticipantId` to the participant, initializes the admitted Loadout and
Equipment on the avatar, records `CurrentAvatarId` on the participant, and finally calls
`runner.SetPlayerObject(player, participantObject)`. The participant—not the avatar—is therefore
the stable Fusion `PlayerObject`.

If participant creation, avatar composition, Loadout/Equipment initialization or bidirectional
linking fails, State Authority despawns the partial objects and retains no partially admitted
participation.

## 4. Participant and avatar lifecycle

`NetworkRaidParticipant` owns the participation's stable `ProfileId`, Raid generation,
`RaidParticipantId`, frozen attributes, progression ledger/resolver, terminal state and current
avatar reference. The avatar owns the temporary physical and gameplay composition: health,
movement, combat, interaction, Raid inventory, Equipment, extraction and local presentation.

On definitive defeat, `PlayerCorpseGenerationController` atomically converts the avatar's
inventory and Equipment into its co-located `NetworkLootContainer`. Only after that material
handoff succeeds does `RaidAvatarParticipantLink` mark the participant `Defeated`, clear
`CurrentAvatarId` and remove avatar Input Authority. The same avatar NetworkObject remains spawned
as the authoritative lootable corpse; the separate participant remains the `PlayerObject` while
the connected player is eligible for terminal Results/spectator flow.

The defeated corpse is not the player identity and never becomes `PlayerObject`. Conversely, the
participant does not own physical loot or colliders. Shutdown and controlled lifecycle cleanup
remove their respective objects and registrations according to the participant result and Raid
closure contracts.

## 5. Scene-load generation and configuration

`NetworkSpawnManager` uses an incremental scene-load generation rather than a scene-path identity.
Its states are:

- `None`: no load is being processed;
- `Pending`: scene loading started and spawning is locked;
- `Processing`: the runner scene is being resolved and initial admitted players are spawned;
- `Failed`: lookup, validation or spawning failed and spawning remains locked;
- `Completed`: the fresh generation finished and permitted spawning is unblocked;
- Host Migration barrier states described in section 9.

`OnSceneLoadStart` increments the generation, clears spatial lookups and blocks spawns.
`OnSceneLoadDone` resolves configuration strictly inside
`runner.SceneManager.MainRunnerScene`; it never falls back to Unity's active scene. Multiple or
invalid required configurations fail closed. Configuration is applied before pending player
spawns, which occur before initial world-entity bootstrap.

`SceneSpawnPointPolicy.NotRequired` completes without scene-point spawning.
`SceneSpawnPointPolicy.Required` requires one valid `NetworkSpawnSceneConfiguration` and produces
`SpawnPointsReady`. Scene-point spawning requires a completed generation and that status;
explicit-transform spawning uses its separate authority check and does not consume configured
points.

Player positions are configured separately from generic initial world groups. The scene
configuration owns an ordered collection of player spawn areas, each containing an ordered
collection of transforms. `SpawnGroupType.Players` is invalid inside the generic spawn groups;
Enemies, Loot, Breakables and the remaining world categories retain `SpawnGroupDefinition`.
These areas are spatial configuration only: the spawning code consumes transforms, not extraction
entities, sanctuaries or their identifiers. Scene authoring does couple their placement: in both
`Gameplay` and `CatacombsMap`, each area references one `ExtractionSanctuary` prefab instance's
`Spawnpoint 1–4` children. This is a shared-location authoring convention, not a code dependency.

### Catacombs map status

The selected Raid scene is `Assets/Scenes/CatacombsMap.unity`, controlled by
`SessionConnectionCoordinator._gameplaySceneName` serialized in `Assets/Prefabs/Systems.prefab`
(the serialized value overrides the C# default; both currently name `CatacombsMap`).
`Gameplay` remains a reference scene for tests/tools, not the normal Raid destination.

Catacombs has one Required `NetworkSpawnSceneConfiguration`: eight ordered player areas from
`ExtractionSanctuary_1..8` at `MapMarkers/PlayerSanctuaryPoints/Point_1..8`, with four spawn children
each (32 positions, exceeding the 16-participant cap). Area/team capacity is still validated by
the fresh-spawn preflight; position count alone does not prove every possible team roster fits.
The four world groups reference `MapMarkers` children `EnemySpawnMarkers` (4), `LootSpawnMarkers`
(11), `BreakableSpawnMarkers` (9) and `ReinforcementSpawnMarkers` (4), retaining Gameplay's
Amount 4 and ThreatBudget 0 per group.

The scene also contains PathfindingGrid, VisionFog, VisibilityManager, the Gameplay Camera prefab,
Global Light 2D, EventSystem, input objects and a declared minimap. Walls and Obstacles collide on
`WorldCollision`. Doors, traps, patrol routes, torches/braziers, ambient particles, music and a
mission zone are out of scope; Gameplay has no mission zone (`RaidZoneTrigger`) to copy.

Manual acceptance remains pending: a real Host/Client Raid, spawn separation per GD
“10 - Reglas de Sesión de Dungeon” §4 (Duo together, no direct spawn-to-spawn sightline,
~15 s before first PvP contact), Sanctuary assignment/privacy, and minimap performance with the
~22.6 MB generated Catacombs layout. Composition tests do not establish these runtime checks.

## 6. Initial world spawning

Generic initial scene groups use explicit dispatch:

```text
Enemies    -> SpawnEnemy
Loot       -> SpawnLootContainer
Breakables -> SpawnBreakable
Players / NPCs / Bosses / Misc -> unsupported
```

Unsupported groups never fall back to an enemy prefab. Missing or invalid Loot configuration skips
only Loot; it does not replace the player or enemy policy.

Initial Loot and Breakables use runner-local, generation-idempotent point records. State Authority
derives a deterministic per-point seed from the session seed, scene generation, group and point
index, and combines it with the effective Luck probability of the frozen initial Raid cohort.
Clients receive the replicated pending descriptor; the actual roll is deferred to the chest's
first valid opening or the breakable's fatal hit. A point is recorded only after `Runner.Spawn`,
pre-spawn descriptor initialization and production availability all succeed; a failed spawn is
despawned and the point remains retryable with the same descriptor. Once spawned, terminal
`Resolved` and `Failed` state prevents rerolls, including across Host Migration. The next
generation and shutdown clear only the runner-local point records.

## 7. Fail-closed player spawning

`CanSpawnPlayer` rejects a fresh spawn unless all current conditions hold:

- the callback runner is the manager's initialized server runner;
- scene loading is `Processing`, or is `Completed` with `SpawnPointsReady`;
- the coordinator exists on the same runner;
- the `PlayerRef` is non-empty and has completed admission;
- neither the spawn registry nor `runner.GetPlayerObject(player)` already contains a participant;
- both the productive Raid avatar and participant prefab references are valid;
- the match phase is `WaitingForPlayers`, `Starting` or `InProgress`.

Admission additionally requires a valid token and frozen-cohort membership. The spawn index and
stable `RaidParticipantId` are derived from the frozen profile ordering. Before any pending fresh
player spawn is processed, the complete `RaidLaunchContext` is validated atomically against the
configured player areas: every participant and team must be valid, there must be enough areas and
capacity, all transforms and positions must be non-null and unique, and every roster member must
resolve to one unique assignment. A failed preflight blocks the generation before any participant
or avatar is created.

For an individual fresh spawn, `ProfileId` must belong to `RaidLaunchContext.Participants`. Distinct
teams select areas by order of first appearance in that participant sequence; members of a team
select positions by their order inside that team. `RaidTeamId.Value` is used only for equality and
is never interpreted as an array index, priority or ordering. `PlayerRef` is reusable by Fusion and
is never treated as durable identity; `ProfileId` owns logical identity across the Raid and Host
Migration.

## 8. Admission closure and Raid start

The fresh Host configures the expected frozen-cohort count and a bounded technical admission
deadline. When every expected profile has completed participant/avatar bootstrap,
`NetworkMatchController.TryStartRaid()` moves to `Starting`, closes and hides the session, and asks
the spawn manager to execute the deferred initial PvPvE bootstrap exactly once. Success publishes
`InProgress`. Failure enters the explicit `BootstrapFailure` closure path; it never silently starts
with a partial cohort.

The admission is aborted through that same path by two triggers: the expired deadline, and the loss of a
required cohort member that already joined the session (it left or was rejected before admission completed).
The spawn manager records the loss from its admission bookkeeping before the player routing is removed, the
match controller aborts on the next tick, and `TryStartRaid` refuses to start while a loss is recorded, so a
reduced cohort never starts. Clients stop waiting for admission as soon as the replicated closure shows a
`BootstrapFailure`, or after a 0.5 s grace when the phase moved on without a replicated local participant. Details and limits: [Lobby and Session Transition](LobbyAndSessionTransitionArchitecture.md),
"Admission abort (FIX-03)".

The phase transition does not load CatacombsMap: the Raid runner started with that scene already
selected. Town Create/Join/Ready and the player-facing Host Start remain owned by
`TownRaidQueueArchitecture.md`.

## Area of interest

Interest management is on in `NetworkProjectConfig` (cell of 16 units) and only affects prefabs whose `ObjectInterest` is
`AreaOfInterest`: enemies, projectiles, pickups, containers, breakables and trap prefabs. Everything else is `Global`: players,
participants, the match controller, sanctuaries, doors, breakable floors, altars, bombs and smoke, and all of the Town.
A new spatial Raid prefab with a `NetworkTransform` must choose `AreaOfInterest`; one that a Client reads from far must stay `Global`.

`RaidInterestController`, on every Raid runner including the Host Migration replacement, owns both sides:

- **Host:** every 8 ticks, one area of 32 units around the avatar of each remote player. A participant that no longer raids also gets
  one around each raiding avatar, because the spectated player is a local choice that the Host does not know.
- **Client:** an object that leaves the area keeps its last state, so its GameObject is switched off until it returns. Fusion applies the
  new state before it reports the return. A presenter that compares with the last observed value must therefore take its baseline in
  `OnEnable`, or it plays what happened far away.
- **Host Migration:** the snapshot comes from the Host state, so it includes what no Client could see.

An RPC of an object in area mode does not reach Clients that are outside the area.

## 9. Host Migration resume

The Host role is not tied to a person. When the Host leaves an `InProgress` Raid, abruptly or by a
voluntary exit that resolved its own participation first, a connected `Raiding` participant becomes
the replacement Host through Host Migration and the Raid continues; only when none remains does the
Raid close through `NaturalCompletion`. There is no Host cancellation of a Raid (FIX-49). The exit
rule and handoff are specified in
`Docs/Architecture/HostMigrationRecoveryArchitecture.md`; this section covers the resume boundary
shared by both triggers.

`SessionStartupContext` has two modes:

- `FreshSession` permits Host coordinator creation, fresh phase initialization, participant/avatar
  admission and initial scene-entity bootstrap.
- `HostMigrationResume` suppresses every fresh bootstrap path. Scene loading reaches
  `AwaitingHostMigrationRestore`, spawning stays blocked and no new session seed is generated.

Player spawn-area resolution belongs exclusively to `FreshSession`. During
`HostMigrationResume`, recovered objects retain the `NetworkTRSP` restored from their snapshots;
the replacement Host never resolves an initial area or repositions them from scene configuration.

Only the replacement `GameMode.Host && IsServer` executes snapshot restoration. Dynamic objects are
recreated from the Fusion snapshot, use snapshot `NetworkTRSP` for their initial transform, receive
`CopyStateFrom` during `onBeforeSpawned`, and suppress fresh state initialization through the
restore-spawn guard. Scene objects are hydrated separately. The restorer remaps dynamic
`NetworkId` references before the roster is rebound.

The copied participant state includes its terminal state, progression ledger/resolver and frozen
`CharacterAttributeState` plus initialization marker. The copied avatar state includes current
Health and Stamina state. Reference fixup reconnects the avatar and participant; effective maxima
are derived again from the restored frozen attributes, while copied current resources are not
reinitialized or healed.

Recovery admission is disjoint from fresh admission. Early arrivals are queued by `ProfileId`
without spawning new participants or avatars. After restore, an eligible arrival is rebound to its
existing participant, which becomes its `PlayerObject`; a `Raiding` avatar receives the new Input
Authority. A restored `Defeated` participant has no current avatar, while its independent lootable
corpse remains without Input Authority.

Snapshot restore reaches `SnapshotRestoredAwaitingRuntimeRebind`; it is not completion. The Host
opens a bounded recovery roster, rebinds eligible profiles, atomically seals it, terminalizes
unrecovered participants under `HostMigrationRecoveryArchitecture.md`, validates all remaining
PlayerObject/avatar authorities, and only then publishes recovery completion. A replacement Client
never runs restore or sealing; it waits for its replicated local participant mapping before the
launcher adopts the runner.

## 10. Launcher shutdown and replacement

`FusionSessionLauncher` guards startup with `_isStarting` and resets it through `try/finally`.
Failures after `StartGame` use the controlled asynchronous shutdown path and destroy the failed
runner object. The launcher remains the sole long-lived owner; a Host Migration replacement is not
adopted merely because `StartGame` returned successfully.

`SessionConnectionCoordinator` owns Town-to-Raid and Raid-to-Town runner replacement. UI,
participants and avatars expose state or typed intentions but never shut down a runner or load the
Town scene directly. `LocalInputContext` and local presentation binders clear reader, targets,
suppression tokens and listeners so a later runner cannot inherit local state.

## 11. Build/content segregation

**Rule:** builds whose loot, ability or mission catalogs differ never share a Photon session, in Town or in
a Raid, and a Host Migration never crosses builds. Loot and mission network indices are derived on every peer
by ordinal-sorting the catalog ids (`LootDefinitionCatalog`, `MissionDefinitionCatalog`), so two peers only
agree on what an index means when they hold the same ids. The session start enforces that agreement instead
of assuming it.

**Mechanism.** `SessionAppSettings` copies the global `PhotonAppSettings.Global.AppSettings` (AppId, region,
protocol and every other value unchanged; the global asset is never mutated) and sets `AppVersion` to
`<base AppVersion>-<fingerprint>`, or to the fingerprint alone when the base is empty, which is the case in
`PhotonAppSettings.asset`. The copy is passed as `StartGameArgs.CustomPhotonAppSettings`. In the Photon Cloud
the AppId plus the AppVersion define one virtual application, and only clients of the same virtual application
(and region) are matched together, so builds with different fingerprints live in different Photon worlds. The
vendored source states it: `Assets/Photon/PhotonRealtime/Code/AppSettings.cs:52` documents `AppVersion` as
identifying builds and splitting the AppId into distinct "Virtual AppIds" (important for matchmaking).

**Fingerprint inputs.** `ContentFingerprint` is the first 16 lowercase hex characters of a SHA-256 over a UTF-8
text stream: a format line, then the `loot`, `abilities` and `missions` sections, each as `name:count` followed by
`utf8ByteLength:id` per id. The ids come from each catalog's own sorted, deduplicated enumeration (the same
filtering as its cache rebuild), so the result follows the index-to-id mapping, ignores the serialized list
order and is culture-invariant. Section markers make moving an id from one catalog to another change the
fingerprint, and adding, removing or renaming any id does too. The fingerprint covers ids only: changing a
definition's data (stats, prices, art) without changing an id does not change it, so it is a guard for index
agreement, not a general build hash. The catalogs are read from `Resources/LocalProfilePersistenceConfiguration`,
the same configuration the stash bootstrapper uses.

**Session starts.** Every start builds its `StartGameArgs` through one `internal static` builder that requires
the settings, and the settings are created before any runner, backend reservation or ticket work:

| Start path | Builder |
| --- | --- |
| Town (Shared Mode `Lobby-Town`) | `HubSessionLauncher.BuildStartGameArgs` |
| Raid Host and Client, including the direct development raid (`DirectRaidDevelopmentStarter` goes through `SessionConnectionCoordinator` to `StartCoordinatedSessionAsync`) | `FusionSessionLauncher.BuildSessionStartGameArgs` |
| Raid reconnect Client | `FusionSessionLauncher.BuildReconnectStartGameArgs` |
| Host Migration replacement Host or Client | `HostMigrationLifecycleController.BuildReplacementStartGameArgs` |

`NetworkRunnerFactory` hands the exact settings the session started with to `HostMigrationLifecycleController`,
so the replacement runner rejoins the same Photon world instead of the unversioned default one; a controller
without them fails the migration through its existing failure path. If the settings cannot be created (a missing
catalog reference, configuration or global Photon asset), the launcher logs an error on its Unity object, reports
`ShutdownReason.Error` and does not start; there is no fallback to unversioned settings. Each start logs one Info
line, `[SessionAppSettings] Session content fingerprint=... appVersion=...`, for diagnosis.

**Outdated client.** Nothing new is shown to the player; what happens follows from the separate Photon worlds:

- Town: Shared Mode creates or joins `Lobby-Town` inside the client's own virtual application, so there is no
  error. The player lands in a Town without the players of other builds, and Party invitations, Raid
  preparation and Ready state never reach them, so a mixed-build Party or cohort cannot form.
- Raid join: the Host's session does not exist in the client's world, so `StartGame` ends with
  `ShutdownReason.GameNotFound` ("game not found"). A coordinated Client treats it as session availability
  pending, retries for the bounded availability window (40 s, see `LobbyAndSessionTransitionArchitecture.md`),
  then follows the terminal recovery to Town with loadout reservation rollback and the existing
  `ConnectionFailed` text, "No se pudo completar la conexión. Volvé a intentar.".
- Reconnect: the Client start returns `GameNotFound` and the reconnect fails.

A dedicated "update your game" message is outside this contract.

**Host Migration.** Every peer of a Raid started with the same fingerprint, so the replacement Host and the
remaining Clients keep using the settings captured at session start and migrate inside one Photon world. A
Client of another build was never in that session and cannot join the replacement.

**Operational note.** Every change to the set of loot, ability or mission ids creates a new AppVersion, hence a
new Photon virtual application, and Photon limits how many AppVersions an AppId can run in parallel. Players of
different builds do not meet while their populations are split. A non-empty `AppVersion` in `PhotonAppSettings`
only prefixes the fingerprint.

## Validation boundary

EditMode and Single Runner PlayMode tests can verify phase policy, admission validation, prefab
composition, frozen attribute roundtrip, spawn idempotency, participant/avatar ownership, defeat
conversion and restore guards, plus the fingerprint, the content-versioned app settings and the `StartGameArgs`
of every start path (section 11). They do not prove real Host Migration, Host/Client isolation or that two
builds with different fingerprints cannot find each other in the Photon Cloud.

Manual/integration validation must cover two builds with different catalogs failing to see each other in Town
and to join a Raid, a fresh Solo Raid, frozen multi-client admission, rejected
late join, partial-admission timeout, bootstrap failure, definitive defeat with a lootable corpse,
complete runner replacement, and a multi-process Host Migration that restores participant/avatar
links, frozen attributes, copied current resources and final PlayerObject authorities.
