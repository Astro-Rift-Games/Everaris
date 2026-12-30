# ODD Execution Tracker — TASK-411 (#1091): Pipeline de SpriteAtlas por dominio

- **HacknPlan:** TASK-411 (#1091), parent US-108 (#1088). Moved to In progress on 2026-12-29.
- **Baseline:** `Project Grimhold/Docs/Performance/` (TASK-409) and the TASK-410 passes.
- **Task size:** substantial.

## Acceptance criteria (quoted from HacknPlan)

- [x] Los dominios principales de sprites quedan empaquetados en SpriteAtlas con carga correcta en Editor y build sin artefactos de bleeding ni pérdida de nitidez.
- [ ] Se observa reducción medible de draw calls / batches en el harness de TASK-409 respecto a la línea base.
- [x] Existe verificación automatizada que valida la configuración sin errores de atlas o referencias rotas.

## Findings before the design

- The six equipment sets are 1980 sheets: 471 MB of colour and 471 MB of normals uncompressed. One atlas for all characters
  would load sets that nobody wears, so each set has its own atlas.
- An atlas gives every sprite a page region in each secondary texture. A sprite without `_NormalMap` would get an empty one,
  so an atlas never mixes sprites with and without normals.
- These cannot be packed: equipment icons (`ItemEnhancementFxRules.IsWholeUnpackedSprite`, 43 icons, 18 of them the weapon
  sprites), the Collapse rift kit (`GetPixels`), and `ScreenDamage` (shader that samples by texel).

## Steps

- [x] S1 Audit that reports loose sprites, wrong settings and mixed normals (RED without atlases).
- [x] S2 Domain atlases generated from one definition.
- [x] S3 Regressions: stuck projectiles, enhancement effects, tests that read sprite textures.
- [x] S4 Benchmark, texture memory, visual check and player build.

## Evidence

- **Configuration:** `SpriteAtlasPipelineTests` 9/9. The audit checks missing, foreign and loose textures and the settings; another
  test packs every atlas and compares its sprite count with the import settings of its textures.
- **Pixels:** 16714 packed sprites, none differs from its source. Every opaque pixel beside a sprite border repeats the sprite's own
  edge (6562 of 6562, corners excluded), so there is no bleeding.
- **Enhancement glow:** 36 sprites of the six sets drawn with `EquipmentEnhancementSprite`, packed and loose: 17472 rim pixels, 0 differ.
- **Regressions:** tests and two Editor tools (`AttackPreviewChecks`, `DirectionalAnimationGenerator`) read `sprite.texture` as the
  source sheet; they now ask for it with `SpriteUtility.GetSpriteTexture(sprite, false)`. The affected EditMode classes pass.
  `BreakableObjectPlayModeTests`: 28 pass; one case failed once on a Wwise "Voice Starvation" log and passed when repeated.
- **Build:** Windows development player with the 13 atlases included; the main menu starts and draws them with no atlas error in the log.
  Only the main menu was seen in the player. Its two build errors are missing Wwise banks.
- **Visual check:** Catacombs combat (Editor capture) is sharp and has no fringes. Inventory screens: not inspected by eye.
- **Draw calls: NOT met.** Dense scenario, atlases off/on/off in one session: draw calls 392/398/401, SetPass 169/169/173. The SRP
  Batcher already groups the sprites, and 91 of the 151 events of a captured frame are Light2D meshes, which atlases cannot change.
  With the SRP Batcher off (one run each): draw calls 356 loose, 284 packed, but SetPass rises to 212, so it stays on.
- **Texture memory:** dense scenario, 11 atlas pages use 91 MB; the 363 sheets with the same sprites would use 99 MB. The
  `texture_memory_bytes` counter includes whatever the Editor has loaded (383-618 MB for the same content), so it proves nothing here.
- **Editor crash:** one native crash (`SpriteUtility::DecrementSpriteUsage`) right after a diagnostic script had switched the atlases off
  and unloaded assets in Play Mode. Unloading with the atlases on (two runs) did not crash.

## Decision (2026-12-29)

The owner accepted the atlases knowing that the draw call criterion is not met. TASK-411 moved to Testing with that criterion open.
