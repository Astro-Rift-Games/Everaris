# TASK-385 — Desbloqueo de ranuras y destrucción de gemas del Herrero en armas mágicas (Docs 23 y 25)

HacknPlan #1043 (parent US-93 #966), Sprint 21. Branch `New-Testing` (base e546fbee4, ahead of origin, not pushed). Delivery: commits need explicit user authorization.
Test commands: backend `npm test` and `npm run test:integration` from `backend/`; Unity EditMode/PlayMode through unity-pipeline. Per the user's 2026-12-03 instruction, full suites run once at the end by the verifier; per-unit runs cover only new/changed test files.

## Specs (HacknPlan acceptance criteria, verbatim)

- S1 "Un arma mágica con ranuras por desbloquear puede desbloquear su primera ranura en el Herrero por 100 Oro y la segunda por 250 Oro. Las armas físicas y el resto de las piezas conservan su comportamiento."
- S2 "El Herrero destruye todas las gemas instaladas de un arma mágica sin costo y conserva el arma con sus ranuras, escalados e imbución."
- S3 "Sin Oro suficiente, con el arma no disponible o sin ranuras por desbloquear, la operación se rechaza sin cambiar Oro, inventario ni arma. Repetir una operación ya confirmada no la ejecuta de nuevo."
- S4 "La decisión sobre la oferta del Arcanista queda registrada y aplicada sin que un mismo desbloqueo pueda cobrarse dos veces."
- S5 "No queda ningún texto que diga que el Herrero no trabaja con armas mágicas para estas operaciones."

Design sources (read live 2026-12-10):
- Doc 25 §6 (2026-12-06): "Herrero: primera ranura 100 Oro, segunda 250 Oro, sin materiales adicionales, solo para los tipos indicados, independientemente de su naturaleza física o mágica. Las restantes se desbloquean en el Altar de Dungeon".
- Doc 25 §11: "Herrero: destruye TODAS las gemas instaladas en cualquier equipamiento compatible, físico o mágico, y conserva el equipamiento con ranuras desbloqueadas, escalados e imbución; gratuito."
- Doc 23 §3 (2026-12-06), fila Arcanista: "Escalado de armas mágicas, fusión, incorporación de efectos secundarios y recuperación de gemas mediante sacrificio del equipamiento según 25" (no socket unlock).
- Doc 23 §9: "El Herrero mejora el escalado de armas físicas y la defensa de armaduras. El Arcanista mejora el escalado de armas mágicas. Los servicios del Herrero de desbloqueo de ranuras, imbución elemental y destrucción de gemas instaladas se aplican a cualquier equipamiento compatible, físico o mágico".

Out of scope (HacknPlan): magic weapon imbuing (TASK-363, done), magic weapon scaling (stays at the Arcanist), Arcanist gem extraction, Dungeon Altar unlock, cost balance.

## Decisions

- D1 (owner, 2026-12-10, verbatim): "ok, seguimos los docs, solo el herrero" — the Arcanist no longer offers socket unlock on magic weapons; the Blacksmith unlocks sockets 1 and 2 on every compatible piece, physical or magic. The unlock merchant stays single-valued, so one unlock can never be charged at two NPCs (S4).
- D2 (orchestrator): magic weapon scaling ownership is unchanged (Arcanist). The listing becomes per operation: the Blacksmith lists magic weapons for UnlockSocket only; the Arcanist lists them for PrimaryScaling only.
- D3 (orchestrator): S2 was delivered by e546fbee4 (TASK-366): backend `planGemRemoval` and Unity `GemPieceOperationRules.PreviewRemoval` no longer reject magic weapons. This task only re-verifies it.
- D4 (orchestrator, S5): the quoted string "El Herrero no trabaja con armas mágicas" does not exist in the repo. The real magic-weapon routing texts are `NpcUpgradeMessages.SocketWrongMerchant` and `GemSocketGuidance` "El Arcanista desbloquea las dos primeras"; `UPGRADE_WRONG_MERCHANT` stays known to the client for an older deployed backend, with copy that states the real reason.

## Tasks

- T1 (S1, S3, S4, S5) Blacksmith unlocks magic weapon sockets: backend rule, Unity rules/listing/copy, tests, parity, docs — implemented, targeted tests green (L4-L6); pending verifier.
- T2 (S2) Re-verify magic weapon gem destruction at the Blacksmith — pending (verifier).

## Log

- L1 (2026-12-10, user request verbatim): "Revisa las tareas con los titulos TASK-367 — Daño elemental de la imbución como multiplicador del golpe (Doc 25) y TASK-385 — Desbloqueo de ranuras y destrucción de gemas del Herrero en armas mágicas (Docs 23 y 25) que ya estan in progress en el hack n plan y empeza la implementacion"
- L2 (2026-12-10, user, verbatim): "supongo que, como las armas magicas las vende el arcanista, para las armas magicas tiene que hacerlo el arcanista, y no el herrero" — answered with Doc 25 §6 and Doc 23 §9, which name the Blacksmith for physical or magic pieces.
- L3 (2026-12-10, user, verbatim): "ok, seguimos los docs, solo el herrero" → D1.
- L4 (T1 backend): `resolveUnlockMerchant(kind)` is now single-arg (Blacksmith, null for the helmet); `ItemUpgrades.socketTarget` no longer reads the scaling merchant and `first_socket` checks the unlock merchant, so only the Blacksmith unlocks (Arcanist → 422 UPGRADE_WRONG_MERCHANT). RED: 13 unit + 4 integration failures; GREEN: gem.sockets*.test, item.upgrades*.test (unit + integration, real Mongo), item.value.imbue, economy.telemetry.services, inventory.gems all pass. S3 for a magic weapon covered in integration (INSUFFICIENT_FUNDS at 99/249, INSTANCE_MISMATCH, UPGRADE_SOCKET_LIMIT, replay = one debit, document unchanged).
- L5 (T1 Unity): `GemSocketRules.TryResolveUnlockMerchant(kind, out)` (no magic flag); `NpcUpgradeRules.OperationsFor(merchant, definition)` is per operation (Blacksmith: magic weapon → UnlockSocket only; Arcanist: PrimaryScaling only; `UpgradingMerchant` stays the scaling owner); `TownUpgradeSession.Operations(target)`; copy `SocketWrongMerchant` = "Este mercader no desbloquea ranuras: las desbloquea el Herrero."; `GemSocketGuidance.NoUnlockedSockets` always "El Herrero" (the `isMagicalWeapon` parameter is kept unused because the Town/Raid session callers are outside this unit's surface). RED: compile failure on the new API, then GREEN on NpcSocketUnlockTests, GemSocketRulesTests, GemSocketGuidanceTests, NpcUpgradePreviewTests, TownUpgradeSessionTests (the last two fixtures pinned the old Blacksmith listing and were updated).
- L6 (T1 docs): backend/README.md socket table and ItemInstanceArchitecture.md section 5.1/6.7 now name the Blacksmith for magic weapons and document the per-operation listing.
- L7 (T1 cleanup, coordinator request): removed the dead `isMagicalWeapon` parameter from `GemSocketGuidance.NoUnlockedSockets(kind)` and `GemInstallFailureContext.IsMagicalWeapon` (no other reader) with its constructor argument; callers `TownGemInstallSession`, `RaidGemSocketSession` and the fixtures `GemSocketGuidanceTests`, `RaidGemSocketTextTests`, `TownGemInstallSessionTests` updated. GemSocketGuidanceTests (9), TownGemInstallSessionTests (51), RaidGemSocketTextTests (12), SocketAltarSessionTests (58), TownGemInstallPiecesTests (32), NpcSocketUnlockTests (72) pass after recompile.
- L8 (2026-12-10, verifier): S1-S5 PASS (S2 by e546fbee4). Backend `npm test` 1929/1929, `npm run test:integration` 307/307 (TASK-385 S1/S3/S4 subtests ran against the DB). Touched EditMode fixtures green alone; full PlayMode NOT RUN (Editor modal, shared Editor). Deploy note: backend must ship with or before the client (old backend answers 422 UPGRADE_WRONG_MERCHANT to a Blacksmith magic-weapon unlock, no charge). Manual Town check with Blacksmith and Arcanist pending.
