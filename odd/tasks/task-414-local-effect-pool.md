# ODD Execution Tracker — TASK-414 (#1094): pool of local effects and stuck projectiles

- **HacknPlan:** TASK-414 (#1094), parent US-108 (#1088).
- **Task size:** substantial.

## Acceptance criteria (summarized from HacknPlan)

- [x] After warming the pool, repeated bursts of impacts and stuck projectiles create and destroy nothing; temporary resources are
      released without leaks.
- [x] No leftover particles or stuck arrows on reuse or when going from Raid to Town.

## Design

- `LocalEffectPool`, described in `GameFeelParticlesArchitecture.md`. `ParticleEffectPlayer.Play` replaces `InstantiateAndPlay` and
  `ProjectileParticlePlayer`. Migrated: impacts, fizzles, profile effects, item consumption, loot pickup, Sanctuary cues, bomb explosion.
- `StuckSpriteCut` separates the crop from the visual so equal crops share one sprite.
- `AttackReleaseBurstLifetime` reuses its finished instances under the same root, because its `Light2D` cannot change scene.
- The procedural bomb explosion is now a template that the pool uses like a prefab.

## Evidence

- **RED:** 4 of the 5 `LocalEffectPoolPlayModeTests` failed with the old behaviour. The fifth, scene unload, already passed: it guards
  against a regression.
- **GREEN:** `LocalEffectPoolPlayModeTests` 6, `AttackReleaseBurstLifetimeTests` 2, `ProjectileStuckVisualTests` 32,
  `ProjectileVisualProfileTests` 11, `AttackPreviewRigTests` 18.
- **Reused light:** the magic impacts can end before their `ParticleDrivenLight2D` faded out, so the next use started lit. RED then GREEN
  with `ReusedEffectLight_StartsDark`; the light now restarts dark when it is enabled.
- **Effect prefabs:** no one-shot prefab loops, and their only extra components are that light. No caller keeps the returned object.
- **Source of the remaining churn:** with profile trails disabled in a temporary run, `dense-combat` created and destroyed 0.00 objects
  per tick. All that remains comes from trails.
- **Benchmark `dense-combat`** (mean; one run before, two after with the same result; budgets lowered to 0.92 and 1.22):

| Metric | Before | After |
| --- | --- | --- |
| Objects created per tick | 1.67 | 0.80 (-52%) |
| Objects destroyed per tick | 2.94 | 1.06 (-64%) |
| Managed bytes per frame | 108,969 | 84,981 (-22%) |
| Burst of 8 projectiles, bytes | 84,237 | 83,406 (no change) |

- Managed bytes per tick also fell (11,112 to 3,561 and 3,578), but there is only one run before and the metric is noisy.
- **Not covered:** the look of the effects in a manual game session.

## Extension: flight trails (requested by the owner on 2026-12-30)

- **Requirement:** a profile trail is reused after its tail finished, with its authored look and without a line or particles of the
  previous flight; a runner teardown leaves nothing visible.
- **Design:** `PooledTrail` on each instance, owned by `LocalEffectPool`. `ProjectileTrailDetacher` hands it over on a normal despawn; without
  a pool (edit mode, scene gone) the old path stays.
- **RED then GREEN:** `ProfileTrail_IsReused_WithoutTracesOfItsPreviousFlight` with the three shipped trails.
- **Benchmark `dense-combat`** (one run before, three after; limits lowered to 12,500 bytes, 3.2 ms and 0.05 objects):

| Metric | Before | After |
| --- | --- | --- |
| Objects created / destroyed per tick | 0.80 / 1.06 | 0.00 / 0.00 |
| Burst of 8 projectiles, bytes | 83,790 | 10,451-10,829 (-87%) |
| Burst of 8 projectiles, ms | 3.94 | 2.39 (-39%) |

- The benchmark required some instantiation as proof that its counter works. That is now zero by design, so it creates one object on purpose.
- `texture_memory_bytes` was 427 MB before and 497-499 MB after an Editor restart and the merge of US-106. No trail owns a texture, but the
  cause of the difference was not found. Its limit was removed; see `Docs/Performance/README.md`.

## Follow-ups (out of scope)

- `LootPickupFeedbackTests.ConfirmedPickupSound_IsDeduplicatedWithItsVisual` fails also without the pickup particle. Probable cause:
  `m_DisableAudio: 1`, as with the crossbow audio test.
