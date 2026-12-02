# ODD Task Tracker: TASK-344 — Ranuras en todo el equipamiento, compatibilidad, desbloqueo y engarce en Pueblo y Dungeon (Doc 25)

Objective: TASK-344 gem sockets on all equipment, compatibility, NPC unlock and socketing in Town and Dungeon. HacknPlan #970 (TASK-344), parent US-93 (#966). FIX-157 (#968) is still Planned in HacknPlan, but live Doc 25 sección 6 and Doc 23 sección 9.1 (modified 2026-11-29) already agree on the unlock cost, so the live docs are taken as authority.
Branch `feat/task-344-gem-sockets`. Delivery strategy: `ask-on-risk`. Runners: backend `npm test` (from `backend/`); Unity EditMode/PlayMode via Unity CLI.
Commits only with explicit user authorization (repository AGENTS.md).

## Specs

**S1 — Max sockets per piece.** HacknPlan acceptance criterion, verbatim: "Ninguna pieza supera su máximo de ranuras y sólo las ranuras indicadas se desbloquean en el NPC."
Doc 25 sección 6 table, verbatim: Arma 4 (Herrero 1.ª y 2.ª); Escudo 4 (1.ª y 2.ª); Pechera 5 (1.ª y 2.ª); Guantes 2 (1.ª); Casco 1 (No); Botas 2 (1.ª); Collar 1 (No).
Note: no Necklace/Collar equipment exists in code (`EquipmentSlot` has no such slot); Collar sockets are out of current reach and recorded as follow-up.

**S2 — Compatibility.** HacknPlan acceptance criterion, verbatim: "Una gema incompatible con la pieza se rechaza sin cambiar el equipo ni el inventario."
Doc 25 sección 6, verbatim: Ofensivo → "Armas, escudos, guantes, collares"; Defensivo → "Escudos, pecheras, guantes, cascos, botas, collares"; Utilidad → "Todas las piezas"; "No existen formas o colores de ranura que restrinjan el engarce; solo la compatibilidad por tipo de efecto."
Doc 25 sección 9: Estabilidad "Defensiva", Sanación "Defensiva", Recuperación "Utilidad".
Doc 25 does not classify the 9 conventional gems. PROVISIONAL classification approved by the user on 2026-12-01 (L3), pending Game Design in Doc 25; each side keeps it in one table of one line per gem type (`EffectCategoryByGemType` in `GemSocketCompatibilityRules.cs`, `GEM_EFFECT_CATEGORY` in `backend/src/config/gemSockets.js`), apart from the piece table (`PiecesByCategory` / `CATEGORY_PIECES`):

| Category | Gem types |
| --- | --- |
| Ofensivo | Rapidez, Concentración |
| Defensivo | Fortaleza, Protección Física, Protección Mágica, Guardián; specials Estabilidad, Sanación (Doc 25 sección 9) |
| Utilidad | Energía, Maná, Agilidad; special Recuperación (Doc 25 sección 9) |

Elemental gems (Fuego, Hielo, Electricidad, Tóxico) are not socketable and have no category. Pieces per Doc 25 sección 6: Ofensivo on Weapon, Shield, Gloves (Collar has no code); Defensivo on Shield, Chest, Gloves, Helmet, Boots; Utilidad on every piece.

**S3 — NPC unlock.** Doc 25 sección 6, verbatim: "Herrero para equipo físico y Arcanista para armas mágicas: primera ranura 100 Oro, segunda 250 Oro, sin materiales adicionales y solo para los tipos indicados. Las restantes se desbloquean en el Altar de Dungeon hasta el máximo por pieza."
Replaces the current `first_socket` (180 Oro + 1 RES_ATTUNEMENT_GEM + 2 RES_RUNE_FRAGMENT).

**S4 — Socketing conditions in Dungeon.** HacknPlan acceptance criterion, verbatim: "En Dungeon, engarzar en movimiento o dentro de los 5 s de combate se rechaza; recibir daño cancela la acción pendiente."
Doc 25 sección 6, verbatim: "El engarce se realiza desde Inventario, tanto en Pueblo como en Dungeon, sin costo adicional y de forma inmediata una vez validada la acción. El jugador debe estar inmóvil y fuera de combate (al menos 5 s desde daño recibido o acción ofensiva); el daño cancela una acción pendiente."

**S5 — Town weapon regression.** HacknPlan acceptance criterion, verbatim: "El engarce del arma en Pueblo sigue funcionando."

**S6 — Preview, confirmation, atomicity.** Doc 25 sección 12, verbatim: "Toda operación de NPC que consume recursos, modifica o destruye ítems requiere vista previa y confirmación explícita, incluso si es gratuita. Cancelar no altera estado." and "Validar recursos, Oro, capacidad, ubicación, identidad, estado de combate y condiciones de la operación antes del commit. Las operaciones son atómicas y no permiten resultados parciales ni duplicaciones."

## Tasks

| ID | Specs | Route | Status | Commit |
| --- | --- | --- | --- | --- |
| T1 | S1, S3 (rules only) | Delegated worker: pure socket rules (max per piece, NPC-unlockable count, unlock gold cost, unlock merchant), Unity + backend mirror with parity test. Risk: none | done. Evidence: backend RED "Cannot find module" then 10/10 GREEN; Unity RED CS0246 then 39/39 GREEN; parity mutation check (chest 5 to 6 fails the parity test); `npm test` 1214/1216 (2 catalog-parity failures, not from this change, no baseline run) | |
| T2 | S2 | Compatibility rules by effect type (Unity `GemEffectCategory`, `GemSocketCompatibilityRules`; backend `gemSockets.js`; parity test). Provisional classification (L3). Risk: none | done. Evidence: backend RED 9 failing, then 20/20 GREEN; Unity RED CS0246, then `GemSocketCompatibilityRulesTests` 10/10 and `GemSocketRulesTests` 39/39 GREEN; parity mutations (classification and piece table) fail the parity test; `npm test` 1228/1230 (same 2 catalog-parity failures) | |
| T3 | S1 | Persisted sockets on all equipment pieces (backend validators + Unity codec/schema). Risk: item 1 (persisted format) | pending | |
| T4 | S3, S6 | NPC unlock service at Blacksmith/Arcanist replacing `first_socket`, backend + Town UI preview/confirm | pending | |
| T5 | S2, S5, S6 | Town socketing into any piece with compatibility, preview and confirmation | pending | |
| T6 | S4, S6 | Dungeon socketing (raid network data for all pieces, RPC, immobile and out-of-combat 5 s, damage cancels pending action, extraction persistence). Risk: items 1 and 4 | pending | |
| T7 | docs | `ItemInstanceArchitecture.md` update and manual validation log (Town and Dungeon, Solo and Dúo) | pending | |

## Log

- **L1 (2026-12-01, user request, verbatim):** "ok revisa la tarea con el titulo TASK-344 — Ranuras en todo el equipamiento, compatibilidad, desbloqueo y engarce en Pueblo y Dungeon (Doc 25) y empeza la implementacion usando ODD"
- **L2 (2026-12-01, exploration evidence):** sockets exist only on weapons today (`backend/src/services/InventoryService.js:528` `Category === 'Weapon'`; `WeaponInstanceModifiers.cs` caps at 2); `first_socket` costs 180 Oro + materials in `backend/src/services/ItemUpgrades.js:25` and `NpcUpgradeRules.cs:55-59`; `EquipmentSlot.cs` has no Necklace; the gem catalog has family but no Ofensivo/Defensivo/Utilidad category (`backend/src/config/shopCatalog.js:94-122`); raid network data packs only 2 gem indices (`WeaponInstanceModifiersNetworkData.cs:10-17`); no out-of-combat or immobility tracking exists.
- **L3 (2026-12-01, user approval, verbatim):** "Sí, usala" and "ok sigamos con eso hasta que game design lo ajuste, hagamos que sea facil de editar" — approves the provisional classification of the 9 conventional gems: Ofensivo (Rapidez, Concentración), Defensivo (Fortaleza, Protección Física, Protección Mágica, Guardián), Utilidad (Energía, Maná, Agilidad); specials per Doc 25 sección 9. Kept in one editable table per side, with the backend mirror and a parity test.
- **L4 (2026-12-01, full EditMode run):** 9352 total, 9316 passed, 36 failed, none in `GemSocket*`; no baseline run, so it is unknown whether the 36 fail on the base. The run modified 24 tracked `.anim` files under `Assets/Animations/Weapons/Directional` (ArmingSword, MagicSword, Zweihander); the change removes the `Audio_SwingMain` and `Audio_SwingOff` animation events. Mtimes 19:36-19:45 fall inside the run. The user authorized restoring them (verbatim: "Sí, restaurá"); the 24 modified tracked `.anim` files were restored with `git restore` on those exact paths and nothing else (no `.meta` touched). `git status --short -- "Project Grimhold/Assets/Animations/"` is empty, and it was still empty after ~35 s with the Editor idle (state ready), so the Editor did not rewrite them on reimport.
- **L5 (2026-12-01):** Collar sockets are a follow-up: no Necklace equipment exists in code, so the Collar entries of Doc 25 sección 6 (max 1, Ofensivo and Defensivo compatibility) are not modelled.
