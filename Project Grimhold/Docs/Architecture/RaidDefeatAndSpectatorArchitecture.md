# Raid Defeat and Spectator Architecture

## Context and decision

Defeat must remove avatar gameplay control without confusing character death with peer
departure. `RaidParticipantState` remains the authoritative result state and is not extended
with `Spectating`; spectator mode is local presentation owned by `RaidMenuPresenter` and
`LocalRaidSpectatorController`. `NetworkMatchController` remains the only owner of global
raid closure.

The durable participant identity is `ProfileId`. `PlayerRef` and Input Authority are
runner-local routing and never decide the Host role. The frozen
`RaidLaunchContext.HostProfileId` identifies the historical Host of the original runner; the
operational Host is whoever holds State Authority in the current runner and can change through
Host Migration (see `HostMigrationRecoveryArchitecture.md`).

## PlayerObject invariant

`NetworkRaidParticipant` is registered as the Fusion PlayerObject for the whole connected
raid lifecycle. The temporary avatar is never registered as PlayerObject. Defeat clears
`CurrentAvatarId` and avatar Input Authority, while retaining the participant mapping and
participant Input Authority. This lets terminal local presentation remain bound without
making the corpse controllable.

## Return authorization

While an RPC requester is still connected, State Authority resolves:

```text
RpcInfo.Source
  -> Runner.GetPlayerObject(Source)
  -> exact receiving NetworkRaidParticipant
  -> ProfileId
  -> RaidLaunchContext.HostProfileId
```

Every ambiguous or inconsistent step rejects the request. A defeated Client may Return. A defeated
operational Host may also Return once its Defeat result is accepted: the request travels through the
same participant RPC (`RpcHostMode.SourceIsHostPlayer`), and while connected `Raiding` participants
remain the Host role is handed off to one of them instead of waiting for them
(`HostMigrationRecoveryArchitecture.md#voluntary-host-exit-handoff`); with none left the Raid closes
normally and the Host uses the Results Return of `LobbyAndSessionTransitionArchitecture.md`. Immediately before publishing
`IsReturnAuthorized`, State Authority registers a one-shot
`ControlledReturnKey(ProfileId, RaidGenerationId)` in the runner-owned
`ControlledReturnRegistry`. `Extracted` return and living abandonment keep their separate
existing contracts.

All supported terminal Results share the same separation: resolver commitment makes an immutable
summary available; durable persistence ACK confirms persistence only; and an explicit
`RequestReturn` asks State Authority to revalidate outcome, extraction and role restrictions.
The ACK alone never publishes `IsReturnAuthorized`, including for confirmed voluntary
abandonment. A locally rejected or premature click does not latch the request, so it may be
issued later when observable conditions become valid. Only after State Authority publishes
`IsReturnAuthorized` does presentation delegate the transition to
`SessionConnectionCoordinator`.

## Results headline and lost loot

Results headline the terminal outcome before any statistic: extraction, defeat or confirmed
voluntary abandonment (`RaidResultsOutcomeResolver`). The three headlines are serialized on
`RaidMenuView`, so they are editable without code changes.

Defeat and voluntary abandonment both go through `PlayerCorpseGenerationController`. Immediately
before the exact clear, State Authority publishes a `ResultsLootKind.Lost` summary of everything the
participant carried, Town-origin items and both weapon sets included, because that is what moves to
the corpse. The summary is a snapshot taken once: later looting of the corpse never changes what
the player is shown. A level gained by the committed progression result triggers a distinct banner
exactly once per captured snapshot; the one-shot latch lives in `RaidMenuPresenter` and is reset by
`Unbind`.

## Defeated reconnection (TASK-327)

A participant defeated while disconnected is readmitted by the Host without an avatar
(`RaidConnectivityContinuityArchitecture.md`, Defeated Readmission). It keeps its `Defeated` state, the corpse is not
controllable and `CurrentAvatarId` stays cleared. On the reconnecting Client:

* Local admission is decided by `RaidReconnectLocalAdmissionRules`: matching `ProfileId` plus `Raiding` with a current
  avatar, or `Defeated` with no avatar requirement.
* Result delivery. State Authority writes `NetworkRaidParticipant.PublishedDefeatSequence` once the authoritative
  defeat result of the current `ResultSequence` is published, where it previously sent a one-shot RPC. The owner's local
  defeat commit (`ShouldCommitDefeatLocally`) runs when the replicated sequence equals `ResultSequence` and it has not
  completed, so a Client that was offline when the Host published still commits it exactly once. XP and loot come from
  the replicated resolver and ledger state; the commit stays idempotent by progression receipt.
* Presentation. `LocalPlayerHudBinder` keeps the HUD of a `Defeated` participant (`ShouldRetainTerminalHud`) and polls in
  `Render`, so the corpse binds it without a new trigger. `RaidMenuPresenter.Bind` against an already `Defeated`
  participant enters the defeated presentation once through `ApplyInitialPresentation`: automatic spectator for the
  operational Host, Results for a Client, as for a connected defeated player.
* Camera. A connected player's avatar loses Input Authority at defeat, so `LocalPlayerCameraBinder` clears the camera
  target and the camera stays where the defeat happened. The corpse of a readmitted player was never the local target, so
  `LocalPlayerCameraBinder` focuses it once (`ShouldFocusDefeatedCorpse`) and releases it when the corpse despawns; a
  spectator target replaces it as usual.

## Player departure

`OnPlayerLeft` cannot assume Fusion still exposes `GetPlayerObject(player)`. State Authority
therefore reads `_spawnedPlayers[player]`, captures the participant's `ProfileId` and
`RaidGenerationId`, and consumes the pending marker before removing PlayerRef routing.

A consumed marker makes only that profile and generation terminal/no-rejoin and preserves
the participant, corpse, loot and authoritative world state. A defeated departure without a
marker is unexpected: it is not added to terminal profiles, its NetworkObjects and stable
state are preserved, and only invalid PlayerRef routing is removed. Pending and terminal markers
are cleared with runner/generation cleanup. A `Defeated` player who disconnects while connected stays outside the retained set and its reconnection remains deferred. A participant defeated **while disconnected** (retained as `Raiding`, then defeated) stays retained as `Defeated` and is readmitted without an avatar if it reconnects while the expedition continues (TASK-327; see `RaidConnectivityContinuityArchitecture.md`, Defeated Readmission).

A `Raiding` participant (both Active and Downed) who disconnects is retained according to the
policies defined in `Docs/Architecture/RaidConnectivityContinuityArchitecture.md`. The Host removes
the PlayerRef routing and input authority, and tracks the participant for potential reconnection,
without marking the profile as terminal. The participant remains in the Dungeon and counts in
`HasRaidingParticipants` while their reconnect budget lasts. Reconnect and continuity mechanics
are governed by `RaidConnectivityContinuityArchitecture.md`.

## Local spectator selection

Candidates come from `Runner.ActivePlayers`, their PlayerObjects and
`NetworkRaidParticipant`. A bounded, diagnostic replicated-object enumeration is used only
when PlayerObject enumeration has no valid target; the server-only `_spawnedPlayers` map is
not a Client spectator registry. A target must be another valid `Raiding` participant in the
same `RaidGenerationId`, with a valid `ProfileId` and current avatar.

Candidates are ordered with ordinal `ProfileId` comparison. Previous and Next wrap. When
target `X` becomes invalid, selection chooses the first remaining `ProfileId > X`, wrapping
to the first when none exists. With no target, the camera is cleared, navigation is disabled
and the serialized HUD bar reports `No hay jugadores para observar`.

`LocalCameraController` observes the target transform only. Spectator selection never changes
authority, PlayerObject, participant state or `LocalPlayerHudBinder` ownership.

## Input, inventory and cleanup

`Defeated`, rather than spectator mode, owns the local gameplay and inventory lock. Results,
active spectator and no-target spectator all retain gameplay suppression. Inventory opening,
transfer, take-all, drop and consumable intentions are rejected and any open inventory is
closed.

Cleanup is idempotent on authorized Return, match finish, shutdown, despawn, disable, scene
unload and destruction: it clears camera/target buffers, the participant and progression resolver,
the captured Results snapshot, observed states and request latches; hides terminal/spectator UI;
removes listeners; releases suppression; and restores the local inventory block as the composition
leaves the raid. Hiding and reopening only the menu root does not tear down the active binding or
replace its captured snapshot.

## Scope and validation boundary

This stage does not define reconnect/recovery or Host Migration; the Host exit, handoff and
recovery rules (including a Host that is Defeated, Extracted or has abandoned) are specified in
`HostMigrationRecoveryArchitecture.md`. Automated tests cover generation-key isolation, one-shot
consumption, deterministic selection, serialized prefab controls and Single Runner
PlayerObject/authority preservation. A real Host/Client session is still required to prove
that after the Host's avatar is Defeated and the Host spectates, the Client continues moving,
attacking, damaging enemies, interacting and collecting loot while the Host remains in the session;
the Host's own exit is the handoff specified in `HostMigrationRecoveryArchitecture.md`.
