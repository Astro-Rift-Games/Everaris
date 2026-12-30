# ODD Execution Tracker — TASK-413 (#1093): Interest Management y presupuesto de replicación

- **HacknPlan:** TASK-413 (#1093), parent US-108 (#1088).
- **Task size:** substantial.

## Acceptance criteria (summarized from HacknPlan)

- [x] Entities outside the interest radius stop replicating to remote Clients and return without false effects.
- [ ] Host bandwidth **and** serialization CPU drop measurably in the TASK-409 harness. Bandwidth does; the Host packing time does not
      show a measurable change (see below).
- [x] Fog of War, spectator, extraction, global Collapse and Host Migration keep working (automated evidence below; the full suites run
      at the end of the story).

## Design

- `RaidInterestController` + `RaidInterestTicker` on the runner; prefabs opt in with `ObjectInterest`. See
  `SessionLifecycleAndSpawning.md`, "Area of interest".
- Only the `Flags` line of 23 prefabs changed. Saving them through the Editor also rewrote unrelated fields, so that was reverted.
- Reset of the baseline on re-entry was missing in: `EnemyCombatAIController`, `SpecterVisualPresenter`, `EntityVerticalVisualPresenter`,
  `CatacombsBatVisualPresenter`, `BreakableDestructionPresenter`, `ChestOpeningPresenter`. The other presenters already did it.
- Audit: a moving enemy changed about 7 words per send and only 2 were its position. Facing (2), velocity (2) and floor wear (1) are now
  throttled by `ReplicationThrottle`; the simulation keeps exact values.

## Evidence

- **RED:** the first three peer tests failed with interest management off. **GREEN:** `RaidInterestPeersPlayModeTests` 4,
  `ReplicationThrottleTests` 3.
- **Objects placed in the scene** (`SceneObjects_ThatStartFarAway_AreHiddenUntilTheirStateArrives`): Fusion keeps them inactive on the
  Client until their state arrives. The test exposed presenters that read `[Networked]` values in `OnEnable` before `Spawned`; they
  now check `StateBufferIsValid`.
- **Outside the Raid:** the Town uses Shared mode and spawns none of the marked prefabs.
- `PooledNetworkObjectPeersPlayModeTests` turns the feature off in its own config, because its room has no avatars.
- **Benchmark `host-client-traffic`** (mean; 20 frames/s and 64 ticks/s in every run):

| Metric | Before the task | Area off, audit on (2 runs) | After (2 runs) |
| --- | --- | --- | --- |
| Host out (B/s) | 26,448 | 24,233 / 24,098 | 14,008 / 14,219 (-47%) |
| Host words written per second | 6,307 | 6,000 / 5,969 | 3,232 / 3,285 (-48%) |
| Host object updates per second | 786 | 828 (1 run) | 448 (1 run) (-43%) |
| Receive time, both peers (ms/s) | not measured | 12.2 / 11.8 | 7.5 / 7.5 (-37%) |
| Rest of the runner update, includes Host packing (ms/s) | not measured | 11.1 / 10.6 | 10.5 / 10.9 (no change) |

- Fusion has no profiler marker for packing alone. `Simulation.NetworkSend` is only the socket (0.04 ms/s).
- The harness check on the packet rate was replaced by one on the frame rate: Fusion skips a send when nothing changed for that Client,
  which a probe confirmed (one packet per frame in an idle room).
- **Not covered:** two real machines, and more than two peers.

## Final suites of US-108 (2026-12-30)

- **EditMode:** 14,656 tests, 22 failed.
  - 8 read the size or path of the atlas instead of the source image (TASK-411): fixed, pass.
  - 3 budget checks required the old baseline to meet the lowered budgets: fixed, pass.
  - 7 compared sprite references that no longer matched the loaded asset. A script reload cleared it (0 of 132 loot sprites matched before,
    132 after) and the three classes pass. Cause not confirmed; `SpriteAtlasPipelineTests` does not reproduce it.
  - 4 are not from US-108: `blood_golem` id, missing `BoneGolemAudioConfig` keys, `RaidParticipant` word count (580, expected 576), and
    a Wwise log error in `FailedReconnectRecovery` (passes alone).
- **PlayMode:** 1,675 tests, 46 failed.
  - 30 in `Tests.PlayMode.Audio`, the crossbow audio test and the pickup sound test need an `AudioSource` that plays, and the project has
    `m_DisableAudio: 1` since the Wwise integration. With the audio presenters of this task at `HEAD`, the same 22 `*AudioPresenter*`
    tests fail.
    That shows the failures are older, not that the new guards are right: the evidence for those is the peer tests and the EditMode classes.
  - 13 stop on Wwise errors: events not found (SkeletonWarrior, BoneGolem) or a switch without default value. Run once with those logs
    ignored, 12 pass. `BoneGolem_SeismicSlam_DeterioratesBreakableFloorsThreePerSlam_AndRespectsWalls` fails at line 223: its wall has no
    elevation, so it counts as Base and does not block a golem on Upper. No file on that path was changed by US-108.
  - `PartyMembership_MatchesTheSnapshotAndNeverAllocates` failed in the full run and passes alone.
- **Host + Client (Photon):** `RaidInterestPeers` 4, `PooledNetworkObjectPeers` 2, `SocketAltarReplication` 5, `RaidDefeatedReconnect` 3
  (one failed first with `GameNotFound` and passed when repeated).
- Neither suite was run again in full after the test fixes; only the affected classes.

## Integration with US-106 (merged on 2026-12-30)

- `GoblinCorpseLootContainer` was `Global`; containers belong to the area, so it is now `AreaOfInterest`. `GoblinRaider` inherits it.
- `GoblinRaiderVisualPresenter.OnEnable` read a networked property before the state existed, which threw on a Client when a Goblin entered
  its area. It now checks `StateBufferIsValid`, like the other enemies.
- `RaidInterestPeersPlayModeTests`: traps killed the Bat and the Goblin took the pickup of the shared pile, so both stand apart. The hit
  reaction (0.2 s) was invisible at 8 frames per second, so the test makes it longer.
- After the fixes: `RaidInterestPeers` 4/4, the scene objects test twice in a row, and both US-106 classes pass. The full suites were not
  repeated after the merge.
