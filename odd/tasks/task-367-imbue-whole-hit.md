# TASK-367 — Daño elemental de la imbución como multiplicador del golpe (Doc 25)

HacknPlan #1038 (parent US-93 #966), Sprint 21. Branch `New-Testing` (base e546fbee4, ahead of origin by 3, not pushed). Delivery: commits need explicit user authorization.
Test commands: backend `npm test` from `backend/`; Unity EditMode/PlayMode through unity-pipeline. Per the user's 2026-12-03 instruction, full suites run once at the end by the verifier; per-unit runs cover only new/changed test fixtures.

## Specs (HacknPlan acceptance criteria, verbatim)

- S1 "Un golpe con arma imbuida contra un objetivo de afinidad Normal sin resistencia inflige el mismo daño que sin imbuir."
- S2 "Con afinidad Vulnerable el daño final es el doble, con Resistente la mitad y con Inmune cero, antes de las demás mitigaciones; en PvP la afinidad no modifica el daño."
- S3 "La resistencia elemental del objetivo reduce el daño según (1 − resistencia), con tope de 75%, y la defensa física o mágica sigue aplicándose una sola vez."
- S4 "El tipo de daño (físico o mágico) del golpe imbuido no cambia."
- S5 "Los golpes de armas sin imbuir no cambian."
- S6 "Los enemigos sin afinidad registrada usan el valor por defecto decidido en FIX-162."

Design sources (read live 2026-12-10):
- Doc 25 §10 (2026-12-06): "En armas, la imbución asigna una propiedad elemental a todo el daño del golpe sin aumentar su daño base ni modificar su tipo físico o mágico. D_ajustado = D_hit_base × afinidad_PvE × (1 − resistencia_elemental), sujeto a las demás mitigaciones del sistema de combate. En PvP la afinidad es 1."
- Doc 18 §4.2 (2026-12-06): "Se conservan las mitigaciones físicas o mágicas y las reglas de bloqueo, sin duplicar la resistencia elemental."
- Doc 18 §4.4: "Daño restante = Daño entrante × (1 − Absorción del tipo físico o mágico). El daño restante pasa por la mitigación habitual de armadura."
- Esqueleto Guerrero de Catacumbas §3 (2026-12-10): "afinidades normales ×1 para Fuego, Hielo, Electricidad y Tóxico, resistencia elemental adicional 0%".

Out of scope (HacknPlan): imbue levels/costs (TASK-363, done e354652f5), defensive/necklace resistance (TASK-363, TASK-369), enemy affinity values (FIX-162, GD-28), weapon-bound abilities (FIX-163).

## Decisions

- D1 (orchestrator, from S2 "antes de las demás mitigaciones" and Doc 18 §4.4): the affinity × (1 − resistance) multiplier scales the hit amount first; the existing mitigation chain (defense, gem protection, shield block, passive multiplier, Specter state rules) then runs once on the adjusted amount.
- D2 (orchestrator, from S1): the adjustment does not floor. A ×1 multiplier passes the amount through unchanged, fractional hits included; rounding stays where the mitigation chain already does it.
- D3 (orchestrator): an adjusted amount of zero (Immune) is an accepted, fully mitigated hit (IsApplied true, 0 damage, FailureReason None), without running the mitigation chain.
- D4 (orchestrator): the separate elemental component is removed (12% `WeaponImbueDamagePercent`, its backend mirror, the additive part in `CharacterBase`, the Specter special case that only guarded the component). The Specter state immunity now holds because the whole hit keeps its damage type.
- D5 (orchestrator, interim until FIX-162): the default affinity stays Normal ×1 (consistent with the Esqueleto Guerrero doc and with `NetworkEnemy.prefab`, all Normal). No prefab edits. FIX-162 and GD-28 remain pending; S6 closes only when FIX-162 confirms the default.
- D6 (orchestrator, FIX-163 pending): the element stays on weapon hits only (melee and projectile); no ability receives it.

## Tasks

- T1 (S1-S5) Whole-hit elemental multiplier in Unity damage resolution, removal of the additive component, tests and player copy — implemented (L3-L4); three out-of-surface presentation fixtures need their literals updated (L5).
- T2 (S1-S5) Backend mirror/parity and architecture docs aligned with the new model — implemented (L3-L4).
- T3 (S6) Default affinity confirmed by FIX-162 — blocked (design).

## Log

- L1 (2026-12-10, user request verbatim): "Revisa las tareas con los titulos TASK-367 — Daño elemental de la imbución como multiplicador del golpe (Doc 25) y TASK-385 — Desbloqueo de ranuras y destrucción de gemas del Herrero en armas mágicas (Docs 23 y 25) que ya estan in progress en el hack n plan y empeza la implementacion"
- L2 (2026-12-10): exploration done (damage pipeline, live Docs 18/23/25). T1+T2 delegated to worker.
- L3 (2026-12-10, worker, T1+T2 implemented): `DamageRequest.WithAmount` + `ElementalDamageRules.GetMultiplier/Adjust` (no floor, invalid affinity reads Normal) + `CharacterBase.ResolveElementalMultiplier` hook replace the additive component. `ApplyDamage` adjusts an imbued hit once (affinity x (1 - capped resistance), D1), runs `CalculateMitigatedDamage` once on the adjusted copy, and treats an adjusted 0 (Immune) as an accepted, fully mitigated hit that skips the chain (D3). Hooks (`OnDamageFullyMitigated`, `OnDamageApplied`, alternate/fatal) keep the original request. Removed: `GetElementalBase`, `Resolve`, `AppliedElementalPart`, `DamageRequest.ElementalBase`, `DamageResult.ElementalDamage/WithElementalDamage`, `ElementalAffinityProfile.ResolveDamage`, `EnemyCharacter.IsImmuneToHitByState`, `DummyDamageLog` elemental fields, `GemImbuingRules.WeaponImbueDamagePercent`, backend `WEAPON_IMBUE_DAMAGE_PERCENT`. Weapon copy (`ImbueText`): "el elemento se aplica a todo el daño del golpe, sin daño adicional". Docs: PlayerCombatArchitecture (elemental section rewritten), ItemInstanceArchitecture:417, backend README:987.
- L4 (evidence): RED before implementation: EditMode ElementalDamageRulesTests 23/40 failed, ElementalAffinityProfileTests 5/6, ElementalDamageRequestTests 1/13, ElementalWeaponHitDamageTests 1/11, GemImbuingRulesTests 1/89, ImbueTextTests 8/32; PlayMode ElementalDamagePipelinePlayModeTests 9/13 (old model gave 38.5 / 50 / 55 where the new gives 34.5 / 38 / 42.5); backend parity + imbue tests 3/118. GREEN after: same fixtures all pass (40/6/13/11/32 wiring/89/32), pipeline PlayMode 13/13, weapon-hit PlayMode 9/9 (one earlier run had an unrelated Wwise unhandled-log flake on the first test; the rerun was clean), backend 118/118.
- L5 (blocker for the verifier): the copy change breaks three presentation fixtures outside the worker surface (10 tests): `EquipmentTooltipImbueLineTests.cs:39,63`, `MerchantGemOperationCopyTests.cs:180`, `TownGemImbuePresentationTests.cs:95,123,243,358`. Their literals "+12% de daño de X" must become "el elemento se aplica a todo el daño del golpe, sin daño adicional" (`Efecto: ...`, `Imbución: Fuego (...)`).
- L6 (worker, closing evidence): backend GREEN through the package harness `node --require ./tests/setup.js --test tests/gem.imbuing.parity.test.js tests/item.instances.imbue.test.js`: 118/118 (RED before the removal: 3 failures, the intended cases). The enemy-path fractional S1 case (34.5 plain vs imbued on the default-Normal slime) was added to `AnEnemy_TakesTheWholeHitByItsAffinity_AndNormalByDefault` after the implementation; under the old model it fails the same way the player case did (34.5 -> 38.5). The zero-amount skip in `CharacterBase.ApplyDamage` is gated on `request.HasElementalComponent`, so the plain path is the exact old call. Final PlayMode: ElementalDamagePipelinePlayModeTests 13/13, ElementalWeaponHitPlayModeTests 9/9. Other fixtures that build imbued requests (ElementalResistanceProjection, EquipmentImbuingModel, SocketAltarRules, TownGemImbueSession) pass; no other old-model blocker besides L5.
- L7 (worker, coordinator-authorized surface widening): the three presentation fixtures now assert the real new weapon copy "el elemento se aplica a todo el daño del golpe, sin daño adicional" (EquipmentTooltipImbueLineTests:39,63, MerchantGemOperationCopyTests:180, TownGemImbuePresentationTests:95,123,243,358; one test renamed). L5 is closed: after a recompile the three fixtures pass 24/24, 37/37, 22/22. Final grep over Assets and backend for "de daño de", WeaponImbueDamagePercent, WEAPON_IMBUE_DAMAGE_PERCENT, ElementalDamage, ElementalBase, AppliedElementalPart, WithElementalDamage, CalculateElementalDamage: only the four intentional absence assertions (GemImbuingRulesTests:22, gem.imbuing.parity.test.js:30,48,49, item.instances.imbue.test.js:146). Minimap assets and the LiberationSans font left untouched.
- L8 (2026-12-10, verifier): S1-S5 PASS, S6 NOT VERIFIABLE (FIX-162; default Normal ×1, no prefab edits). Backend `npm test` 1929/1929, `npm run test:integration` 307/307. Full EditMode 13227/13480: failures attributed to cross-fixture Light2D MissingReferenceException (every touched fixture green alone), dirty open scene, StashTransferCoordinator Sort_* and 18 unrelated contracts outside the diff (not proven on base). Full PlayMode NOT RUN: Editor blocked by the "Scene(s) Have Been Modified" modal and shared with another session. Next: user closes the modal; run ElementalDamagePipelinePlayModeTests, ElementalWeaponHitPlayModeTests and the full PlayMode suite with no concurrent Editor user. Manual multi-peer/Dungeon checks pending.
