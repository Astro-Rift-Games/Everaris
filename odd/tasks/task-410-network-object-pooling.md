# ODD Execution Tracker — TASK-410 (#1090): Pooling de objetos de red efímeros en Fusion

- **HacknPlan:** TASK-410 (#1090), parent US-108 (#1088). Moved to In progress on 2026-12-29.
- **Baseline:** `Project Grimhold/Docs/Performance/` (TASK-409).
- **Task size:** substantial.

## Acceptance criteria (quoted from HacknPlan)

- [x] Disparar ráfagas continuas de proyectiles o soltar/recoger múltiples pickups reutiliza instancias del pool en lugar de instanciar y destruir GameObjects por cada spawn/despawn.
- [x] Ningún proyectil o pickup reciclado hereda posición, etiqueta, propietario, origen de loot, visual o visibilidad de un uso anterior.
- [x] Host Migration con proyectiles en vuelo y pickups en suelo sigue funcionando sin errores ni duplicaciones.

## Design

- `PooledNetworkObjectProvider` extends Fusion's default provider and overrides only instance creation and destruction. One per Raid runner; the Town (Hub) runner keeps the default.
- Only prefabs whose root has `NetworkProjectile` or `NetworkLootPickup` are pooled.
- Each component restores its own local state through `IPooledNetworkObjectState`; replicated state is initialized by the spawn.
- Nothing is recycled while a runner shuts down. Host Migration needs no special case: Fusion destroys its snapshot copies without the provider (verified with both providers).

## Steps

- [x] S1 Provider: reuse, destroyed entries, shutdown without orphans.
- [x] S2 Clean recycling of every poolable prefab (recycled instance equals a fresh one).
- [x] S3 Wiring in the session, reconnect and Host Migration replacement paths.
- [x] S4 Recycled proxies on a real Client.
- [x] S5 Host Migration with projectiles and pickups.
- [x] S6 Benchmark comparison and architecture notes.

## Evidence

- **RED:** with a provider without cleanup, recycled instances kept scale, tint, alpha, the damage resolver and the last
  audio visibility, and parked instances outlived the runner.
- **GREEN:** `PooledNetworkObjectProviderPlayModeTests` 6/6; `SessionAppSettingsTests` 21 and
  `SessionConnectionStateMachineTests` 50.
- **Affected classes:** 10 EditMode classes, 220 tests passed. 13 PlayMode classes (pickups, projectiles, throwables, combat,
  imbued units, raid inventory, vision, elevation) pass except one test that already failed:
  `WeaponAudio_EquippedCrossbowReleasesOnClockAndReloadsFromReplicatedState`. It fails the same with the modified components
  at `HEAD`, it uses Fusion's default provider, and the owner confirmed that it is older. Probable cause:
  `AudioManager.asset` has `m_DisableAudio: 1`.
- **Wiring** is verified on the `StartGameArgs` that each production builder returns, not on a running production session.
- **Holders of pooled objects** (review): `EntityRegistry` is keyed by entity id and unregisters in `Despawned`; the local
  interaction source was fixed; stuck projectiles need an active anchor; `InitialLootSpawnState` records only containers.
- **Two real peers (Photon, `[Explicit]`):** `PooledNetworkObjectPeersPlayModeTests`. The Client reuses its proxies and shows
  only their current content. A Host Migration with 3 projectiles in flight and 3 pickups on the ground, restored by the
  production `HostMigrationSnapshotRestorer`, gives exactly 3 + 3 objects with their amount, position and remapped owner.
  Restored instances that the pool
  uses again start as new spawns. It passed in every run that connected; three runs failed in `SetUp` (`PhotonCloudTimeout`,
  `GameNotFound`, room start) while the Internet connection was unstable.
  This is one process with two peers: a migration between two computers was not tested.

Benchmark, mean of two passes against the baseline:

| Metric (mean) | Dense: before | Dense: pool | Multilayer: before | Multilayer: pool |
| --- | --- | --- | --- | --- |
| Burst of 8 projectiles, ms | 18.63 | 4.07 (-78%) | 13.96 | 3.88 (-72%) |
| Burst of 8 projectiles, bytes | 140007 | 83538 (-40%) | 85711 | 29390 (-66%) |
| Pickup spawn, ms | 1.77 | 0.17 (-90%) | 1.22 | 0.16 (-87%) |
| Pickup spawn, bytes | 6053 | 2307 (-62%) | 6062 | 2255 (-63%) |
| Objects created per tick | 2.51 | 1.65 (-34%) | 2.49 | 1.60 (-36%) |
| Objects destroyed per tick | 3.81 | 2.89 (-24%) | 3.83 | 2.95 (-23%) |

Tick time, managed bytes per tick and repath peak did not change beyond the noise. The remaining churn comes from local
effects (TASK-414).

Traffic: the first pool runs sent 34% more bytes from the Client because the scenario ran at 48 FPS instead of 30, and
peers send more packets per second at a higher frame rate. Bytes per packet did not change. With both variants capped at
20 FPS the default provider held 18.1 FPS and 24415 B/s from the Host (1349 B per frame), and the pool 20.0 FPS and
26037 B/s (1302 B per frame), so the pool adds no traffic. The baseline was measured again with that cap.
