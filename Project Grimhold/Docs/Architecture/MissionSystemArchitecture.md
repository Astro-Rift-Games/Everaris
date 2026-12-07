# Mission System Architecture

## 1. Purpose

This document outlines the architecture for the Mission System in Project Grimhold. It follows the technical design laid out in the Mission System Implementation Plan and fulfills TASK-160. The architecture is designed to integrate seamlessly with existing systems (like `ProgressionArchitecture.md` and `LocalPlayerPersistenceArchitecture.md`) without introducing a parallel gameplay framework or a global event bus.

## 2. Separation of Layers

Following the pattern used in `Progression/` and `Scenario/Extraction/`, the system is strictly divided into three layers:

- **Pure C# Domain:** Defines the concept of a Mission, its static catalog, the lifecycle state machine, and the progress engine for objectives/phases. This layer has no dependencies on `UnityEngine` or Fusion and is 100% testable in EditMode.
- **Persistence Boundary:** Extension of `LocalProfileStore` / `ILocalProfileRepository`. Mission state is added to the local profile, sharing the same transactional pattern as Stash, Loadout, and Progression.
- **Network Boundary (Host/Client in Raid):** Thin `NetworkBehaviour` adapters that translate authoritative facts (e.g., a confirmed kill or chest interaction) into Mission contribution events. These adapters contain no mission rules themselves.
- **Network Boundary (Shared Mode in Town):** An interactable NPC (following the `TownStashNpcInteractable` pattern). The `NetworkBehaviour` validates interaction, while accepting or claiming a Mission is a transaction against the `LocalProfileStore`.

## 3. Mission State Ownership

Consistent with `LocalPlayerPersistenceArchitecture.md`, mission progress and daily rotation state reside in the local profile (`LocalProfileSnapshot`), while **monetary Gold reward claims are authoritative in the backend** (TASK-310):

- **Static Definitions:** The static catalog of Missions (definitions) resides in ScriptableObjects (`MissionDefinitionCatalog`), mirrored for monetary rewards in `backend/src/config/missionCatalog.js` (verified by `backend/tests/mission.catalog.parity.test.js`). Clients never declare Gold reward amounts.
- **Mutable Progress & Rotation State:** Active missions, current phase, objective progress, and global daily rotation state (`DailyRotation`) reside in `LocalProfileSnapshot` (`SchemaVersion = 15`).
- **Authoritative Gold Claim Boundary (TASK-310):** Claiming a mission in Town goes remote-first through `RemoteMissionClaimService` -> `POST /character/me/missions/claim` (`MissionClaimService.claim`):
  1. Local pre-validation (`LocalProfileStore.CanClaimMission`) verifies `PendienteDeReclamar`, delivery items, and Stash capacity.
  2. The backend resolves `goldReward` exclusively from `missionCatalog.js`, validates `expectedRevision`, `pendingReservation == null`, receipt idempotency (`appliedShopReceipts`, `type: 'mission_claim'`), and durable instance uniqueness (`Character.appliedMissionClaims` keyed by `claimKey`, never evicted).
  3. One atomic `Character.findOneAndUpdate` credits `inventory.currency`, records `claimKey` and receipt, and increments `revision`. Post-commit only, `EconomyTelemetry.recordMissionReward` emits `mission_reward`.
  4. On acknowledgement, Unity commits the local mission claim via `LocalProfileStore.TryClaimMissionWithAuthority`, adopting the exact backend `currency` and `revision`. Rejections or network failures trigger `ProfileReconciliationService.ReconcileAsync` and leave the mission unclaimed locally.

## 4. Flow of Progress (Raid to Local Profile)

To report progress from a Host/Client Raid to the process of the owning client, the system reuses the established pattern for Kill XP (`ProgressionArchitecture.md`):

1. **State Authority Resolves Fact:** A fact (e.g., fatal elimination, valid chest opening) occurs under State Authority.
2. **Network Replication:** The State Authority delivers this fact synchronously to a `[Networked]` component (e.g., `PlayerMissionContributionLedger`) co-located on the owning player's `NetworkRaidParticipant`.
3. **Input Authority Evaluation:** The Input Authority (the process of the owning player) reads this replicated event, evaluates it locally against its active missions using the pure domain engine, and commits the result to its own `LocalProfileStore`.
4. **Co-op Contribution:** When objective rules allow (e.g., shared kill progress in a Duo), the producer delivers the event to the ledgers of all eligible participants present in the same Zone.

This approach guarantees that the engine does not decide if the event happened (it receives it already resolved) and prevents the need for a global authoritative mission service in Fusion.

## 5. Zone Identifiers

Currently, Project Grimhold only possesses specific zone identifiers for Extraction (`ExtractionZone`), and lacks a generic Zone ID for combat or exploration.

- The objective engine supports a Zone condition in its data contract (an optional string ID).
- Until an authoritative source for generic Zones exists, families like PvE Elimination or Interaction will not require a Zone condition.
- Joint presence evaluation in Duo will use the most specific available identifier (e.g., `RaidGenerationId` / current instance) as an approximation for "same Dungeon", with this limitation explicitly documented.
- **Duo PvP partner credit (implemented):** a valid PvP kill also records a companion `PvP` contribution for each initial teammate of the killer (`DuoPartnerCredit`) who is `Raiding`, is not the victim, and shares the killer's non-empty `RaidGenerationId`. This is the documented approximation of Doc 12 §8.3 "misma Zona de Dungeon relevante"; no distance is used. Known limitation: two partners in the same Raid but far apart still share credit. Partner credit is emitted at the same point as the killer's (`PlayerPvpCombatCreditNetworkController`, after confirmed defeat and ledger acceptance), so recovered kills never credit the partner. Exploration, collection and extraction stay individual.

## 6. Duplication Prevention and Claim Idempotence

- **Contribution Deduplication:** A mechanism (such as sequence numbers or specific event IDs) ensures that the same authoritative event cannot be applied twice by the Input Authority to its local progress.
- **Claim Idempotence:** The Claim operation utilizes the same watermark/receipt pattern as consolidated XP in `LocalPlayerPersistenceArchitecture.md`. A repeated claim request with the same parameters will not duplicate rewards.

## 7. Integration Contracts

Other systems are responsible for confirming actions, not the Mission system:
- **Combat:** Confirms death -> Missions evaluates target.
- **Interaction:** Confirms chest open -> Missions evaluates objective.
- **Extraction:** Confirms extraction -> Missions evaluates objective.

Systems providing events (e.g., `DamageResolver`, `NetworkLootContainerInteractable`) are responsible for identifying the player, the target, and providing necessary context via a `MissionContributionEvent`.
