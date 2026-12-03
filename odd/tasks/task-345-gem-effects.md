# ODD Task Tracker: TASK-345 — Efectos de las 9 gemas convencionales (Doc 25)

Objective: conventional gems socketed in equipped pieces apply their Doc 25 sección 8 effect by size, with caps, only while the piece is active. HacknPlan #971 (TASK-345), parent US-93 (#966). Branch `feat/task-345-gem-effects` (from New-Testing 765b08232).
Runners: Unity EditMode/PlayMode via Unity CLI. Commits per work unit authorized by the user (L3); push and merge are the user's. Run `git fetch` before every commit.

## Specs

**S1 — Effect per gem and size.** HacknPlan acceptance criterion, verbatim: "Cada gema convencional engarzada modifica su estadística en el valor de su tamaño."
Doc 25 sección 8 table (modified 2026-12-02), verbatim:

| Gema | Categoría | Fragmento | Esquirla | Gema | Perfecta |
| :---- | :---- | :---- | :---- | :---- | :---- |
| Rapidez | Ofensiva | +4% | +7% | +9% | +10% |
| Fortaleza | Defensiva | +10 HP | +18 HP | +25 HP | +30 HP |
| Protección Física | Defensiva | 2% | 3,5% | 4,5% | 5% |
| Protección Mágica | Defensiva | 2% | 3,5% | 4,5% | 5% |
| Guardián | Defensiva | 3% | 5% | 6,5% | 8% |
| Energía | Utilidad | +10 Stamina | +18 | +25 | +30 |
| Maná | Utilidad | +20 Maná | +36 | +48 | +60 |
| Agilidad | Utilidad | +2% | +3,5% | +4,5% | +5% |
| Concentración | Utilidad | 3% | 5% | 6,5% | 8% |

Doc 25 sección 14, verbatim: "Precios, costos y bonificaciones numéricas aquí indicadas | Baselines ajustables por playtest; no alteran reglas estructurales" (values must be configurable, not scattered literals).

**S2 — Stat targets.** Doc 25 sección 8, verbatim:
- "Rapidez modifica únicamente la velocidad de ataque normal: T_final = T_base / (1 + Rapidez total); no reduce cooldowns de habilidades."
- "Agilidad modifica solo la velocidad de sprint; mantiene la lógica de sonido durante sprint."
- "Guardián reduce el costo de Stamina de bloqueo; Concentración reduce el costo de Maná de habilidades."
- "Fortaleza, Energía y Maná suman máximos de recursos; al cambiar el máximo se conserva el valor actual absoluto, limitado al nuevo máximo, sin recarga gratuita."
- "Protecciones física y mágica aplican de manera independiente y multiplicativa tras la defensa de equipo; la resistencia elemental es una capa distinta."

**S3 — Stacking and caps.** HacknPlan acceptance criterion, verbatim: "La acumulación nunca supera el tope de la sección 8."
Doc 25 sección 8, verbatim: "Los incrementos planos y porcentuales se suman entre gemas; las reducciones se componen multiplicativamente. Para máximos de recursos se aplica el orden de 08 §5–§7: base derivada más bonos planos, multiplicación por 1 + suma de bonos porcentuales y redondeo hacia abajo al final. Las fórmulas especializadas conservan sus reglas. No se otorgan puntos de atributos base."
"Topes por gemas: Rapidez +40%, Agilidad +20%, Guardián 40% y Concentración 40%."

**S4 — Activation.** HacknPlan acceptance criterion, verbatim: "Al desequipar la pieza o cambiar de set el efecto deja de aplicar."
HacknPlan scope item 3, verbatim: "Activación y desactivación del efecto cuando la pieza se equipa, se desequipa o cambia el set activo."
Doc 09 sección 11 (Weapon Sets): "Set activo | Sólo uno a la vez"; shields are "mano secundaria del Weapon Set activo". Armor pieces (helmet, chest, gloves, boots) are always active while equipped; weapon and shield sockets count only for the active Weapon Set.

**S5 — Unsocketed weapon damage unchanged.** HacknPlan acceptance criterion, verbatim: "El daño de las armas sin gemas no cambia."

**S6 — Presentation.** HacknPlan scope item 4, verbatim: "Presentación del efecto en la descripción del equipo y del personaje."

**S7 — Guardián block cost (decided L2).** Doc 18 §4.4, verbatim: "Coste de Stamina = ceil(Daño entrante × 0,5 × (1 − Estabilidad de guardia)); coeficiente global parametrizable." Block stamina cost is not implemented in code today. Decision: Guardián is computed, composed, capped at 40% and presented; it is applied in a pure, tested block-cost function. Charging it in combat is a follow-up for Doc 18 §4.4, out of TASK-345.

Out of scope (HacknPlan, verbatim): "Gemas especiales (TASK-346) e imbución elemental (TASK-348)." "Balance final de los valores (Doc 25 sección 14)."

## Tasks

| ID | Specs | Route | Status | Commit |
| --- | --- | --- | --- | --- |
| T1 | S1, S3, S4, S7 | writer: pure gem effect model (configurable value table, aggregation with sums, multiplicative reductions and caps, active-piece selection, Guardián block-cost function), EditMode tests | done (106/106 GemEffect*, 621/621 Equipment EditMode; spot check 106/106) | 098d03465 |
| T2 | S2 (Fortaleza, Energía, Maná), S3, S4 | writer: runtime gem effect source from equipped networked records (cached by EquipmentRevision and active set) + max HP/Stamina/Mana, current value clamped without refill; flip the "gems add nothing" pins; EditMode + PlayMode | done (see L6; spot check 11/11 + 36/36) | this commit |
| T3 | S2 (Rapidez, Protección Física/Mágica), S5 | writer: normal attack interval and damage mitigation; ability cooldowns and unsocketed damage unchanged; EditMode + PlayMode | done, broad sweep pending verifier (see L10) | this commit |
| T4 | S2 (Agilidad, Concentración) | writer: sprint speed and ability mana cost; EditMode + PlayMode | done (see L7; spot check AbilityCostRulesTests 7/7) | this commit |
| T5 | S6 | writer: equipment tooltip effect lines and Town character sheet with gem effects | done, tests pending verifier (see L9) | this commit |
| T6 | all | architecture docs, independent verifier, manual Dungeon checklist, floor-at-end fix + regression tests | done (L11, L13); manual checklist pending (user) | c062784e9, cd35f4c45, this commit |

## Log

- L1 (user, 2026-12-03): "revisa la tarea con el titulo TASK-345 — Efectos de las 9 gemas convencionales (Doc 25) y empeza la implementacion usando ODD"
- L2 (user decision, 2026-12-03): Guardián — "Modificador listo, consumo en follow-up (Recomendado)": Guardián is computed, composed, capped at 40% and shown; applied in a pure tested block-cost function; real combat charging (Doc 18 §4.4) is a separate follow-up.
- L3 (user decision, 2026-12-03): "Sí, commits por unidad" on `feat/task-345-gem-effects`, no push or merge.
- L4 (exploration, 2026-12-03): no per-gem effect data exists (`GemDefinition` holds type and size only); legacy flat damage resolver was removed in TASK-343; two tests pin zero gem effect (`Tests/PlayMode/PlayerEquipmentPlayModeTests.cs:1251`, `Tests/EditMode/Editor/Presentation/TownCharacterStatisticsBuilderTests.cs:213-214`); max resources are flat only (`Progression/CharacterDerivedStatisticsCalculator.cs:84`); no block stamina cost (`Combat/ShieldDefinition.cs`); no Necklace/Collar piece exists (follow-up, outside TASK-345); equipped sockets replicate via `PlayerWeaponEquipmentNetworkController` `EquipmentUnitNetworkData` records, change signalled by `EquipmentRevision`, active set by `ActiveWeaponSetSlot`.
- L5 (T1 evidence, 2026-12-03): new pure model `GemEffectTable` (Default = S1), `GemEffectConfig` ScriptableObject (`Assets/Scriptable Objects/GemEffectConfig.asset`), `GemEffectAggregator.Aggregate(equipped by EquipmentSlot → GemSocketSet, activeSet, resolveLoot, table)` → `GemEffectTotals` (MaxHealthBonus, MaxStaminaBonus, MaxManaBonus flat; AttackSpeedBonus, SprintSpeedBonus, PhysicalProtection, MagicProtection, GuardianReduction, FocusReduction with caps applied), `GemEffectRules` (IsSlotActive, AttackInterval, ApplyReduction, GuardianBlockCost with Guardián applied before one ceil and a 1e-3 tolerance). RED behavioral via stubs, GREEN 106/106; PRESERVE `Tests.EditMode.Equipment` 621/621.
- L6 (T2 evidence, 2026-12-03): runtime source `PlayerWeaponEquipmentNetworkController.TryGetGemEffects(out GemEffectTotals)` (decodes replicated records of active slots, cached in `EquippedGemEffectProjection` by equipment revision + active set + catalog; `_gemEffectConfig` assigned in `NetworkPlayer.prefab`, resolved lazily too because `PlayerCharacter.Spawned` can run first). Max HP/Stamina/Mana: base + armor flat + gem flat, floor; Chaos Coin multiplier then applied via `ApplyMaximumMultiplier` and floored (behavior change: Chaos Coin max HP is now floored, previously float). Current values already clamp without refill. GREEN EditMode projection 11/11, derived 36/36, config 7/7, prefab 1/1; PlayMode GemmedArmor 2/2, WeaponSetGems 1/1, flipped pin, spawn-order. PRESERVE Equipment 635/635, Player 414/414, Progression 339/341 (2 pre-existing: `KillExperiencePrefabTests` HEAD prefab `_maxAssistsPerTarget: 0`; `RaidLootValueCatalogTests` catalog index 92), PlayerEquipment PlayMode 65/65, Stamina 4/4, RaidGemSocketing 19/19; `PlayerCombatNetworkControllerPlayModeTests` 3 Wwise failures identical with gem path bypassed. Single runner only; proxy/Host Migration rely on derivation from replicated state.
- L7 (T4 evidence, 2026-12-03): sprint multiplier = base 1.5 × treasure passive × (1 + Agilidad) via `PlayerMovementNetworkController.ResolveSprintMultiplier`, read only while sprinting; invalid gem config gives no bonus. Concentración: `AbilityCostRules.ResolveCost` computes the reduced Mana cost once for `CanSpend` and `TrySpend`, no rounding (Mana is float; ceil would void the 3% Fragmento for costs ≤ 33); invalid gem config rejects Mana abilities with `ResourceUnavailable`. RED stubs 4/8, 4/7, PlayMode 3/3 failed; GREEN 8/8, 7/7, PlayMode 3/3. PRESERVE full EditMode 10178/10223: 8 failures from in-flight T3, 37 elsewhere (Buyback, Catacombs scenes, SwordSlash, Merchant, PlayerAnimatorViewTests…) not yet baselined against the base commit (T6 verifier). PlayMode ability/sprint suites all green. Single runner only.
- L8 (user rule, 2026-12-03): "dejamos una regla clara, los test los corre el verificador, si los vamos a estar corriendo en todas las vueltas cada task es interminable." Writers write tests and code but do not run tests; the independent verifier (T6) runs the test sweep once at the end. T5 approved to assign `TownAttributeAssignmentPresenter._gemEffectConfig` in `Assets/Prefabs/SocialPlayer.prefab`.
- L9 (T5 evidence, 2026-12-03): `GemEffectText` effect lines in `EquipmentTooltipPresentationBuilder` (optional `GemEffectTable`); `TownCharacterStatisticsBuilder.TryBuild` takes a required `GemEffectTable`, aggregates the prepared loadout for `PreparedEquipmentLoadout.StartingWeaponSet` (copies the inline rule of `RaidAdmissionData`/`AuthoritativeRaidAdmissionTicket`) and adds non-zero rows (protections, block cost, attack speed, sprint, mana cost). `GemEffectTableCache` is a per-presenter instance resolving a serialized `GemEffectConfig` lazily (one error, no default fallback). Config assigned in `StashInventory.prefab`, `RaidInventoryUI.prefab`, `SocialPlayer.prefab` (one line each; SocialPlayer by direct YAML edit). RED 15/19, 11/42, 5/47, 3/12, 3/3; GREEN 19/19, 42/42, 12/12, 47/47, 6/6, 1/1 before L8; PRESERVE Presentation 1231/1234 (SocialPlayer wiring pending at the time, CharcoalUiMigrationTests, TownEquipmentMutationEndpointTests RESERVATION_PENDING), Stash 299/300 (ReservationAdmissionMarkerTests), Equipment 635/635. Gap: Raid-mode equipment/loot tooltips show no gem lines (Raid passes no instance for equipped slots) — follow-up. An async PlayMode run left the Editor test runner stuck.
- L10 (T3 evidence, 2026-12-03): Rapidez via `CreateExecutionParameters(weapon, damage, attackSpeedBonus)` → executor `CooldownSeconds` (hand interval, HUD cooldown); reload, execution window, release timing, ability cooldowns and item tooltip interval unchanged; `TryPrepareAttack` re-resolves the executor when the bonus changes (`_preparedAttackSpeedBonus`) and refuses attacks when gem effects are unavailable (also fails equip validation on invalid config). Protections: `Combat/GemProtectionMitigation.Apply` in `PlayerCharacter.CalculateMitigatedDamage`; order equipment defense (floored) → gem protection (unrounded) → shield absorption → DamageTakenMultiplier; TrueDamage bypass. RED 5/9, 3/5, PlayMode protection 45 vs 42.75 and 38 vs 36.1; Rapidez PlayMode via mutation check. GREEN 9/9, 5/5, PlayMode 4/4. PRESERVE Combat 667/667, Equipment 635/635, PlayerEquipment PlayMode 65/65, PlayerCombatNetworkController 32/35 (2 Wwise stable + 1 flaky, not baselined). Shield-vs-gem order untested.
- L11 (T6 independent verification, 2026-12-03, verifier on this worktree's Editor): EditMode full 10237/10274, 37 failures classified pre-existing (subjects and test files outside `git diff 765b08232..HEAD`; KillExperiencePrefabTests confirmed on base prefab). PlayMode GemCombatEffects 4/4, GemMovementAbilityEffects 3/3, PlayerEquipment 65/65, RaidGemSocketing 19/19, PlayerCombatNetworkController 32/35 (3 audio-layer failures, pre-existing per L6). Not run: PlayerStamina, PlayerAbilityRuntime, UtilityExpedition, ArcaneProjectile, LobbyStashPresenter PlayMode; multi-process Host/Client, Host Migration. Verdict: S1-S5, S7 pass; S6 uncertain (Raid equipped-piece tooltips show no gem lines). Findings: shield-vs-gem order untested (order shield after equipment defense is pre-existing); max HP floored before the Chaos Coin multiplier (deviates from "redondeo hacia abajo al final" only for fractional flat values); resimulation rebuild allocates when equipment changes inside the prediction window; invalid config fails loud.
- L13 (T6b evidence, 2026-12-03): max HP floored once at the end (`TryCalculateMaximumHealthBeforeRounding` + `ApplyMaximumMultiplier(float, float)`; unfloored value cached beside the runtime statistics in `PlayerCharacter`). Verifier: EditMode `CharacterDerivedStatisticsCalculatorTests` 40/40; PlayMode `PlayerEquipmentPlayModeTests` 66/66 (set-switch clamp, no refill); `GemCombatEffectsPlayModeTests` 5/5 after fixing the shield test setup (wand main hand + raised off-hand shield; 50 → 45 → ×0.95 → ×0.5 = 21.375). S2, S3, S4 met. Advisories: float cast near integer boundaries, unfloored fallback when stats unresolved. PlayMode runs regenerate `DungeonGrayboxMinimapLayout.asset` (restored each time, never committed).

## Manual validation checklist (HacknPlan: "Validación manual en Dungeon con logs registrados")
Solo and Duo (Host + Client), logs saved:
1. Town: socket one Fortaleza Gema in the chest; character sheet shows +25 HP; tooltip shows the effect line.
2. Enter Dungeon: max HP is base + 25; current HP equals max on spawn.
3. Take damage, then swap Weapon Sets with a Rapidez gem on the Set A weapon: attack interval shortens only on Set A; no HP/Mana/Stamina refill on swap.
4. Energía / Maná gems: max Stamina / Mana higher; current value not refilled on equip.
5. Protección Física vs a melee enemy and Protección Mágica vs a magic attack: damage lower only for the matching type; true damage unchanged.
6. Agilidad: sprint speed higher, walking unchanged, sprint noise unchanged.
7. Concentración: ability Mana cost lower; cooldown unchanged.
8. Unequip the gemmed piece in Raid (if allowed) or swap set: effects stop; Client sees the same maxima as Host.
9. Unsocketed weapon damage identical to before (compare hit numbers with and without gems).
- L12 (user decisions, 2026-12-03): S6 Raid equipped-piece tooltips — "Follow-up aparte (Recomendado)". Minor fixes — "Sí, aplicarlos (Recomendado)": single floor at the end for max HP with Chaos Coin + 3 regression tests (shield/gem order, fractional floor, clamp on set switch); writer does not run tests, verifier runs only those classes.
