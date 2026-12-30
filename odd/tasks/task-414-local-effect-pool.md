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

## Follow-ups (out of scope)

- Profile trails are still created per projectile (`ProjectileVisualProfilePresenter.BeginFlight`) and destroyed by `ProjectileTrailDetacher`.
  Without them a burst of 8 projectiles goes from about 83,800 to 10,600 bytes and from 3.9 to 1.9 ms, so this is the largest cost left.
- `LootPickupFeedbackTests.ConfirmedPickupSound_IsDeduplicatedWithItsVisual` fails also without the pickup particle. Probable cause:
  `m_DisableAudio: 1`, as with the crossbow audio test.
