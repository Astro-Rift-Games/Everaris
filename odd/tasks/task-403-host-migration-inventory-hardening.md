# ODD Execution Tracker — TASK-403 (#1080): Host Migration hardening for inventory and containers

- **HacknPlan:** TASK-403 (#1080), board Sprint 23, no parent, no dependencies.
- **Task size:** substantial.
- **Branch:** `New-Testing`. Nothing committed; commits need explicit authorization.

## Acceptance criteria (summarized from HacknPlan)

- [ ] **AC1:** no concurrent operation on containers or pickups during a migration duplicates items, loses items or permanently blocks a container.
- [ ] **AC2:** a player past the reconnect timeout, or a migrated Host that drops again, resolves participation closure and inventory cleanup per
      contract without corrupting the rest of the room.
- [ ] **AC3:** after migrating, Equipment, Quick Slots, instance properties and containers match the last valid authoritative state.
- [ ] **Manual:** Host + 2 Clients; kill the Host during an active container transfer, then kill the migrated Host.

Out of scope: visual UI, loading screens, sound, Dedicated Server (#400).

## Findings (source reading; a finding is confirmed only when its slice records a RED test)

1. No loot operation checks the recovery window. Requests are processed while the roster is not sealed.
2. Sealing despawns the lootable corpse of a non-historic participant that is already `Aborted`, with its loot.
3. The roster only knows the original Host (`RaidLaunchContext.HostProfileId`). In a second migration the intermediate Host is awaited for
   up to 30 s and the departed name shown is wrong.
4. A replacement Host that drops soon after sealing may leave no snapshot of its own; automatic snapshots run every 10 s.
5. A Client that came back through the in-app reconnect runs with `launchContext: null`. `HostMigrationLifecycleController.OnHostMigration`
   rejects it, so it can neither follow a migration nor be promoted.
6. Discarded: the 600 s lifetime of the backend ticket does not affect migration. Clients connect with `RaidAdmissionTicket`, which has no expiry.

## Slices

- [x] **S1 — Suspend loot mutations.** Pure policy plus one gate read by every entry point. Server only: a replacement Client never leaves
      `Inactive`, so a Client-side check would block loot forever. Every request is still answered.
- [x] **S2 — Keep existing corpses at seal.** The `Raiding` contract does not change.
- [x] **S3 — Operational Host.** Replicate the current Host's `RaidParticipantId`, use it to classify the departed Host, and push a non-fatal
      snapshot after sealing.
- [x] **S4 — Limits.** Pin 30 s window / 30 s restore / 65 s lifecycle. Photon selects the new Host; there is no custom election.
- [x] **S5 — Preservation tests** only where coverage is missing; update the architecture documents.

## Open decisions (owner)

- **Traceability:** the task asks for exact restoration. Approved decision D4 (US-102) and `LootInteractionArchitecture.md` say the ledger fails
  closed on migration. The approved contract stays until the owner decides otherwise.
- **Finding 5:** not decided whether it belongs to this task.

## Evidence

All runs are single-runner automated tests in the Editor. None of them exercises a real Photon migration.

| Slice | RED observed | GREEN |
| --- | --- | --- |
| S1 | policy 5 of 9; PlayMode suspension, lockpick and Downed handoff failed; 3 handoff tests | policy 9/9; suspension 10/10 (9 in one run, Drop after its fixture was fixed); lockpick and Downed handoff 2/2; `HostHandoffServiceTests` 12/12 |
| S2 | `AbortedParticipantWithACorpse_LeavesItsLootInTheRoom`: the corpse was despawned | passes |
| S3 | `OperationalHost_IsTheRecordedReplacementHost` and both chained roster tests: the intermediate Host was awaited; the sealed-snapshot push let an exception out | pass |
| S4 | no RED: pins the existing limits (the 30 s window is now a named constant) | passes |
| S5 | no RED: `UtilityCooldown_IsCopiedExactly_...` and the timeout closure pin behavior that was already correct | pass |

- Finding 2 and finding 3 are confirmed by their RED tests. Finding 1 too.
- **Found while doing S2:** `PlayerExtractionLootSaver` kept a cached participant after it was despawned and threw on every tick of a
  surviving corpse. The earlier departed-Host path has the same shape, by source reading. Fixed by validating the cached reference.
- **Found in review (finding 7):** the restorer threw when a corpse linked to a participant missing from the snapshot, which failed the
  whole migration. It needed no chained migration: a Client that abandoned and left was enough. RED
  `NextMigration_RestoresAnOrphanCorpse_ThatASurvivorCanLoot`; a living avatar without participant still fails (pinned).
- Re-admission of a profile closed by an earlier migration, by source reading: refused (no retained participant).
- Finding 4 is mitigated, not proven: whether Photon uses the new snapshot needs the multi-process check.
- Quick Slots live in the local profile (source reading); no migration test was added.

### Full suites (final code, one valid run each)

- PlayMode: 1713 of 1758. The 45 failures are audio: 30 native audio presenter tests, the crossbow sound and
  `LootPickupFeedbackTests` (`m_DisableAudio: 1`, recorded in FIX-45), and 13 Wwise errors (`Us103SkeletonWarrior` 7,
  `Us104BoneGolem` 5, `EquippedMelee_ConfirmationKeepsMainAndOffHandIdentity` 1).
- EditMode: 14858 of 14867. The nine failures are the ones TASK-400 recorded: `EnemySpawnIntegrationTests` (1),
  `AudioConfigKeyValidationTests` (1), `RaidParticipant_WordCount` (576 -> 580), `ProjectileVisualAssignmentTests` (5),
  `ConsumableUseAnimatorTests` (1).
- None is attributed to this task: they match the earlier records or are Wwise event errors. They were not compared with a clean checkout.
- An earlier attempt gave no result: EditMode was cut by a 25 min limit of the run script.

### Pending

- Manual Host + 2 Clients check. AC1 to AC3 stay open until it passes.
