# TASK-346 — Efectos de las 3 gemas especiales: Estabilidad, Sanación y Recuperación (Doc 25)
HacknPlan #972 (parent US-93 #966). Branch `feat/task-346-special-gem-effects` from New-Testing (contains TASK-344 and TASK-345).
Rule (user, TASK-345): writers write tests first and code but do not run Unity tests; one independent verifier runs RED (new tests without production code) and GREEN at the end.

## Specs
- S1 Estabilidad (Doc 25 §9): "Defensiva | -25% desplazamiento de knockback por gema; reducción total = min(75%, 1 − 0,75^n). Se aplica al desplazamiento resultante tras resolver PE efectiva = max(0, PE original − RE), según 18 §6; no modifica PE ni RE."
- S2 Sanación (Doc 25 §9): "Defensiva | +25% curación recibida por gema; suma aditiva con tope +50%."
- S3 Recuperación (Doc 25 §9): "Utilidad | +25% Stamina restaurada por consumibles por gema; suma aditiva con tope +50%; no modifica regeneración pasiva." Decision L3: rule, totals and tooltip only; application waits for a stamina consumable (none exists in code or Doc 14).
- S4 Presentation (HacknPlan scope 4): "Presentación del efecto en la descripción del equipo."
- S5 HacknPlan AC: "Cada gema especial engarzada modifica su efecto en el valor de la sección 9." and "Sin la gema, el knockback, la curación y los consumibles no cambian."
- S6 HacknPlan AC: "Una gema especial no puede fusionarse a Perfecta." Doc 25 §2: "Gemas especiales (3): Estabilidad, Sanación y Recuperación. Únicamente tamaño Gema; no se fusionan a Perfecta." Doc 25 §5: "Perfecta: efecto primario al 100%; secundario convencional al 75% de su magnitud o especial al 100%. Máximo dos efectos distintos; una gema especial nunca es efecto primario de una Perfecta."

## Tasks
| ID | Specs | Route | Status | Commit |
| --- | --- | --- | --- | --- |
| T1 | S1-S3, S5, S6 (model) | gentle-ai-worker | done (RED+GREEN observed) | pending authorization |
| T2 | S1, S5 (Estabilidad on the player knockback motor) | gentle-ai-worker | done (RED+GREEN observed) | pending authorization |
| T3 | S2, S5 (Sanación on received healing) | gentle-ai-worker | done (RED+GREEN observed) | pending authorization |
| T4 | S4 (tooltip lines) | gentle-ai-worker | done (RED+GREEN observed) | pending authorization |
| T5 | S6 + Architecture docs | gentle-ai-worker | done (PRESERVE 54/54; docs) | pending authorization |
| T6 | All (RED/GREEN + regression) | gentle-ai-verify | done | pending authorization |

## Log
- L1 (user, 2026-12-03): "revisa la tarea con titulo TASK-346 — Efectos de las 3 gemas especiales: Estabilidad, Sanación y Recuperación (Doc 25) y empeza la implementacion usando ODD"
- L2 (user): "habia pedido que los test se corran al final por el verificador y no en cada vuelta porque sino cada tarea se hace interminable" / "el red si lo hacemos"
- L3 (user decisions): Recuperación = "Regla + tooltip, enganche pendiente"; Sanación and revive from Abatido = "No, solo curación" (TryRestoreFromDowned keeps its value; Sanación applies to everything through ApplyHealing).
- L4 (exploration): specials already exist (GemType Stability=30, Healing=31, Recovery=32), are valid only as size Gema (GemCatalogRules), have socket categories (GemSocketCompatibilityRules). GemEffectTotals/GemEffectTable/GemEffectAggregator ignore them. A Perfect conventional gem may carry a special secondary (GemInstance), which Doc 25 §5 allows at 100%.
- L5 (T2): climbing branch not scaled (KnockbackFallRules.ShouldDetachFromClimb only compares post-RE PE against a threshold and falls to a fixed anchor; no horizontal distance). Estabilidad keeps knockback duration, shortens distance.
- L6: Follow-up outside TASK-346: TASK-345 aggregator ignores conventional secondary effects (Doc 25 §5: 75%).
- L7 (verifier T6, 2026-12-03): RED phase A (behavior files at HEAD via parent git stash): Estabilidad distance tests failed (expected 1.5/1.125/0.5/1.125/1.18125, was 2.0/2.1); Sanación 4 failed (expected 25/30/30/15, was 20/20/20/10); GemEffectText 4 and EquipmentTooltip 3 failed on missing special lines; PRESERVE tests passed. RED phase B (GemEffectAggregator.cs at HEAD): GemSpecial 116/148 with 32 aggregator failures; GemStability 1/7 (inactive-set test fails on its assertion 0.4375 vs 0); GemHealing 6/10. GREEN: GemStabilityKnockback 7/7, GemHealing 10/10, GemSpecial 148/148, GemEffectTextTests 23/23, EquipmentTooltip 51/51. Regression: GemEffect 168, GemSocket 180, GemCatalog 58, GemDefinition 25, EquippedGemEffectProjection 11, TownCharacterStatistics 54, Knockback EditMode 75, GemProtectionMitigation 9, DownedHealthRules 30, DownedRecovery 48; PlayMode KnockbackResolution 9/9, GemCombatEffects 5/5, GemMovementAbilityEffects 3/3, Restoration 6/6, VitalDrain 8/8, Consumable 21/21. Verdict S1-S6 PASS (S6 PRESERVE, S3 rule only per L3).
- L8: Pre-existing failures outside TASK-346: EnemyAudioPresenterHealthPlayModeTests 3/3 fail also with CharacterBase/PlayerCharacter at HEAD (Wwise "Event ID not found"). Test fixture fixes during T6: Estabilidad inactive-set test needed a weapon in both sets and a linked participant.
- L9: PlayMode runs re-save Assets/Data/Minimap/DungeonGrayboxMinimapLayout.asset (sub-asset reorder / fileID change); restored to HEAD by the parent each time; never commit it.

## Manual validation checklist
- Dungeon: player with 0/1/2/3 Estabilidad gems receives the same knockback; displacement shrinks 0% / 25% / 43.75% / 57.8125%, capped 75%; logs recorded.
- Dungeon: health potion and Restoration heal with 0/1/2/3 Sanación gems: +0% / +25% / +50% / +50%.
- Tooltip shows each special gem's effect line.
