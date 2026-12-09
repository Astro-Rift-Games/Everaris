# Gem UI communication audit (2026-12-09)

Branch `New-Testing` working tree (includes uncommitted TASK-362). Read-only audit of how the UI communicates the gem system: text hierarchy, warnings and rejections, and explanation of situations. Goal requested by the owner: "solo lo básico, conviene hacer una auditoría, revisar jerarquía de textos, avisos, explicar situaciones" — copy and small presentation fixes, not a UI redesign.

Method: static reading of presenters, view models and text classes (paths below are relative to `Project Grimhold/Assets/Scripts/`). Nothing was rendered in Unity; layout, font sizes and truncation are **not verified**.

References:
- Live Game Design: *25 - Gemas, Engarce e Imbución* §6, §7, §10–§12 ("Toda operación de NPC que consume recursos, modifica o destruye ítems requiere vista previa y confirmación explícita, incluso si es gratuita. Cancelar no altera estado."); *23 - Comercio* §11 ("Mensajes claros ante Oro insuficiente, materiales faltantes en inventario, falta de espacio, stock agotado, límites de mejora y cambio de oferta"; "mostrar stock personal y tiempo hasta rotación"); *UI - Auditoría* §5.5 (tooltip: Nombre, Valor, Tipo, Propiedades, Requisitos, Descripción).
- Architecture: `RaidInventoryUIArchitecture.md` (tooltip structure 541-554, gem install modal 300-312), `CommerceArchitecture.md` (gem operations 182-189, result messages 421-425), `TownPlayerMenuArchitecture.md` 78-84 (neutral Spanish, Game Design terms), `UiDesignSystemArchitecture.md` (type and colour roles, still *Proposed*).

Gap in the standard: no approved notice taxonomy (inline vs toast vs modal), error-message format or voice rule beyond "neutral Spanish". This audit proposes one in C1–C3.

## Summary

The flows are structurally sound: every NPC gem operation has preview plus two-step confirmation and "Cancelar no cambia nada" (`Player/Presentation/TownGemOperationsPresentation.cs:292`), the install modal says "Es permanente", and the sacrifice and destruction previews warn. The problems are in the words:

1. **Loose gems have almost no tooltip.** A gem shows "Sin estadísticas de equipamiento" (`Player/Presentation/EquipmentTooltipPresentationBuilder.cs:16,111`): no family, size, effect, category or whether it can be socketed.
2. **Many rejections give no reason or no next step**, and several codes fall into generic or misleading texts ("El servidor rechazó la operación", "La gema ya no está disponible" for an elemental gem that exists).
3. **Inconsistent vocabulary and voice**: Incrustar vs Engarzar, Quitar vs Extraer vs Destruir, tú vs vos, Coste vs Costo, Maná vs Mana, gold amounts without "Oro".
4. **Key rules are never explained**: which categories fit which piece, why elementals cannot be socketed or fused, the weekly reset, the Altar's 5 s ritual and its interruption causes, imbue replacement persistence.

## Cross-cutting findings

**C1 — Voice and vocabulary (P3, consistency).** `TownPlayerMenuArchitecture.md` asks for neutral Spanish. Today:
- Voice: tú ("Selecciona", "Vuelve", "Puedes" — `TownGemInstallSession.cs:88,271`, `MerchantGemOperationText.cs:13`) vs voseo ("No podés engarzar", "Esperá", "Volvé" — `RaidGemSocketSession.cs:144-152`; "No tenés Oro" — `TownRespecMessages.cs:20,43`). Proposal: neutral tú everywhere.
- Install verb: "Incrustar" in Town (`GemInstallViewModel.cs:20`, `TownGemInstallSession.cs:113`) vs "Engarzar" in Raid (`RaidGemSocketSession.cs:75`). Doc 25 uses *engarce/engarzar*. Proposal: **Engarzar** everywhere.
- Gem removal: Arcanist "Extraer gemas" recovers gems; Blacksmith "Quitar gemas" **destroys** them (`MerchantGemOperationText.cs:52-53`, tab `MerchantGemTabPolicy.cs:27`). Proposal: Blacksmith action and tab **"Destruir gemas"**.
- "Coste" (`MerchantGemOperationText.cs:134,187`) vs "Costo" (`TownRespecMessages.cs:17`, Doc 25). Proposal: **Costo**.
- "Maná" (`GemEffectText.cs:41,47`) vs "Mana" (`TownCharacterStatisticsLines.cs:17,44`). Proposal: pick one project-wide (the Game Design term).
- English inside copy: "desplazamiento de knockback" (`GemEffectText.cs:29`); "Ready" in "Cancela Ready…" (`TownUpgradeSession.cs:21`) vs "Estoy Listo" (`TownRaidPreparationFooterRules.cs:72`).
- Ambiguous nouns: size "Fragmento" vs material "Fragmentos Rúnicos"; size "Gema" vs generic "gema"; "Gemas x1" in the Altar cost means Gemas de Afinación (`SocketAltarText.cs:19,42-44`). Proposal: always write the full material name in costs ("Gema de Afinación x1").
- Ellipsis "…" vs "..." (`MerchantGemOperationText.cs:33`, `MerchantTradeFeedback.cs:67`); missing final period (`MerchantGemOperationText.cs:13`).

**C2 — Rejection message format (P1/P2).** Proposal for every rejection: *what happened + why + what to do*, one sentence each at most, e.g. "No puedes engarzar ahora: estás en combate. Espera 5 s sin recibir ni causar daño." Findings that break it:
- Generic fallbacks: "El servidor rechazó la operación" (`MerchantGemOperationText.cs:95`, catches UNAUTHORIZED, TOKEN_EXPIRED, TOO_MANY_REQUESTS, VALIDATION_FAILED, CHARACTER_NOT_FOUND); "No se pudo incrustar/engarzar la gema" (`TownGemInstallSession.cs:157,274`, `RaidGemSocketSession.cs:134,153`); "Transacción no disponible" / "Transacción rechazada: revisa Oro, objetos y espacio" (`MerchantTradeFeedback.cs:78,87`); "No se pudo iniciar el ritual", "Altar no disponible" (`SocketAltarText.cs:31,68`).
- Misleading: TRANSACTION_ID_REUSED, INVALID_INVENTORY and TRANSACTION_RETENTION_EXCEEDED say "No se pudo confirmar la operación; el inventario se sincronizó" (`MerchantGemOperationText.cs:92-94`) although they are definitive rejections; REVISION_CONFLICT says "Vuelve a intentarlo" (`:89`) but the preview must be redone (`:103-113`).
- Technical jargon: "reserva de Raid pendiente" (`:90`, `TownGemInstallSession.cs:272`), "El inventario debe sincronizarse" (`:91`, `:273`), "gemas con identidad" (`MerchantGemOperationText.cs:17`).
- Same situation, different texts: full inventory "No hay espacio en el Inventario para recibir las gemas" (`MerchantGemOperationText.cs:80`) vs "Inventario lleno: libera un espacio para recibir la gema fusionada" (`:125`) vs "Inventario lleno" (`MerchantTradeFeedback.cs:71`). Max sockets: "Máximo de ranuras alcanzado" / "Pieza en su máximo de ranuras" (`SocketAltarText.cs:12,88`) vs "Esta pieza no tiene ranuras libres" (`TownGemInstallSession.cs:270`).

**C3 — Numbers and units (P2).** Gold amounts without unit: "Oro insuficiente: faltan N" (`MerchantTradeFeedback.cs:70`), "te faltan {n}" (`MerchantGemOperationText.cs:126,172`), "se requieren 100 y tienes 40." (`Commerce/Upgrades/NpcUpgradeMessages.cs:31`), shop unit price as a bare number (`MerchantShopUI.cs:411`). "Valor" (ObjectValue, `EquipmentTooltipView.cs:23`) and "Venta:" (`MerchantShopUI.cs:345`) sit side by side with no distinction. Proposal: always "N Oro"; label ObjectValue as "Valor de objeto".

**C4 — Lock messages borrowed from equipment upgrades (P2).** Gem operations reuse "Cancela Ready para mejorar equipamiento" and "Espera a que termine el intercambio en curso" (`TownUpgradeSession.cs:21-22` via `MerchantGemOperationFlow.cs:64,129`). Proposal: generic "No puedes operar con el NPC mientras estás Listo para la Raid. Cancela Listo para continuar."

**C5 — Hierarchy of warnings (P2).** Warnings are plain lines inside the preview list with no severity (e.g. imbue replacement warning mid-list, `MerchantGemOperationText.cs:181-194`). Proposal, within the existing components: irreversible-consequence lines go last, right above the confirm button, prefixed "Advertencia:" and using the Caution/Negative text colour of `UiDesignSystemArchitecture.md` (paired with the word, never colour alone).

**C6 — Rejections are shown inside the panel and are easy to miss (P1, owner feedback 2026-12-09).** Owner: "algunas cosas como los rechazos, deberían comunicarse con pop ups para que sean realmente visibles, si está todo dentro del mismo panel a veces no lo miras." Today every gem rejection is a feedback text line inside the operating panel (fusion/imbue/extraction block line, `MerchantTradeFeedback` result line, Altar verdict line, Raid socket outcome), at best with a result pulse (`UiFeedbackArchitecture.md:105-118`). There is no shared popup/toast component: the existing modals are feature-specific (`UI/MainMenu/MainMenuDialogView.cs`, `Player/Presentation/TownRaidLossNoticeView.cs`, `Player/Presentation/GemInstallConfirmationView.cs`, `Player/Presentation/QuantitySelectorDialogView.cs`). Proposed notice taxonomy:
- **Rejection popup (Town):** a confirmed rejection of an NPC operation (fusion, extraction, gem destruction, imbuing, socket unlock, shop/buyback transaction, Town socketing) opens a small modal over the panel: title (what failed), body in the C2 format (why + what to do), one "Entendido" button; Escape/close dismisses; nothing else changes. The inline line stays as the persistent state.
- **Rejection toast (Raid):** in the Dungeon the game never pauses and a modal would capture input mid-combat (UI Auditoría §3: no "falsa sensación de pausa"), so Raid socketing and Altar rejections use a non-blocking toast in a fixed screen position, Negative colour role plus icon, auto-dismiss after a few seconds, no input capture.
- **Inline only:** pre-confirmation guidance (why a row is disabled, cost not affordable yet, empty states) and successes stay in the panel; a disabled confirm button with its reason is not a rejection.
- **Irreversible warnings:** stay in the preview, last line above the confirm (C5), not a popup — the explicit confirm step already makes them visible.
- Decision (owner, 2026-12-09): "Sí, toast en Dungeon" — Town uses the rejection popup, the Dungeon uses the non-blocking toast.
- Existing Raid channel (found 2026-12-09, preferred): `RaidHudPresenter.ShowNotice` → `RaidStatusFeedbackView.ShowNotice` (`Player/Presentation/RaidHudPresenter.cs:293`, `RaidStatusFeedbackView.cs:69-73`) is already a non-blocking HUD notice with unscaled time and a 3 s duration, used for quick-slot rejections ("No puedes usar este objeto ahora."). The Dungeon rejection toast routes to it instead of adding a new component.
- Other precedent: the Raid HUD also has a pickup toast (`Player/Presentation/LootHudPresenter.cs:11-18,93-117`: root + text, 1.5 s, hides itself). It is bound to `PlayerLootReceiver.LootGranted` and counts down with scaled `Time.deltaTime` (`:66`), while `UiFeedbackArchitecture.md:9-11` asks for unscaled time. Reuse its HUD slot and look, but do not overload the loot presenter: the rejection toast is its own small presenter (or the pickup toast is generalized into a shared HUD toast fed by both), with unscaled time and a Negative style distinct from the pickup toast.
- Architecture: this is a new shared feedback channel; it belongs in `UiFeedbackArchitecture.md` (owner approval needed) and should be one reusable component, not one modal per feature.

## Findings by surface

### Inventory: loose gem tooltip (P1)
- Gems fall into `Composed.NoStatistics` → "Sin estadísticas de equipamiento" (`EquipmentTooltipPresentationBuilder.cs:16,111`). Shown today: type line, designer description, "Valor".
- Missing (UI Auditoría §5.5 "Tipo, Propiedades"): family and size ("Gema convencional · Esquirla"), primary effect and its category (`GemEffectText.TryDescribe` exists but is only used for installed gems, `:394`), secondary effect of a Perfecta, sell value, and for elementals "No se engarza: el Herrero la consume para imbuir".
- Proposal: a gem branch in the builder reusing `GemEffectText` and the category label already used in the install preview (`GemInstallPreview.cs:58-62`).

### Inventory: equipment tooltip (P2)
- Sockets show only a count: "1 (vacía)", "N (Nombre, vacía)" (`EquipmentTooltipPresentationBuilder.cs:335-366`); max sockets and locked sockets are not shown. Proposal: "Ranuras: 2/4 (1 libre)".
- Installed gems show only the primary effect; the secondary of a Perfecta is never shown (`AddGemEffects`, `:383-401`).
- Effect caps (Rapidez +40%, Agilidad +20%, Guardián 40%, Concentración 40%; `GemEffectConfig.cs:19-47`) are never shown, so stacking past the cap looks like it works.
- Known gap: Raid tooltips of equipped slots pass no instance, so gem effects are missing (`ItemInstanceArchitecture.md:1639`).

### Socketing (Town and Raid)
- **P1** An elemental gem gets "La gema ya no está disponible" (`TownGemInstallSession.cs:79-80,203`) — false; or nothing at all: the Town context action is hidden (`TownLootGemInstallContextActionProvider.cs:14`) and a Raid drop is ignored (`RaidGemSocketSession.cs:65`). "Esta gema no se puede incrustar/engarzar" exists but is unreachable (`TownGemInstallSession.cs:268`, `RaidGemSocketSession.cs:150`). Proposal: route the elemental case to "Las gemas elementales no se engarzan: el Herrero las usa para imbuir equipamiento."
- **P2** "Esta gema no es compatible con esta pieza" (`TownGemInstallSession.cs:269`) never says why. Proposal: "Una gema Ofensiva solo se engarza en armas, escudos y guantes." (matrix `GemSocketCompatibilityRules.cs:38-40`, Doc 25 §6).
- **P2** Zero sockets and full sockets share "no tiene ranuras libres" (`:270`); no pointer to unlocking. Proposal: "Esta pieza no tiene ranuras desbloqueadas. El Herrero desbloquea las dos primeras; el Altar de la Dungeon, las demás."
- **P2** Raid: "Esperá 5 s fuera de combate" (`RaidGemSocketSession.cs:145`) does not say that dealing damage also counts; "No podés engarzar ahora" (Unavailable) has no reason (dead, downed, stunned, extracting); "El daño canceló el engarce" does not say it can be retried. State is checked only after confirming (`PlayerLootReceiver.cs:897`), so the player confirms first and is rejected later.
- **P3** Town picking: "Selecciona una pieza de equipo para incrustar la gema" (`TownGemInstallSession.cs:88`) has no cancel hint; an invalid pick ends selection (`:222-232`). Raid socketing is drag-only and nothing tells the player (`RaidInventoryPresenter.cs:2026-2032`).

### Arcanist: fusion
- **P2** Elemental and special gems are offered as candidates (`TownGemFusionSession.cs:281-282`) and only rejected after selecting, with "Las gemas Perfectas, elementales y especiales no se pueden fusionar" (`MerchantGemOperationText.cs:84,124`). Proposal: exclude them from the list, or show them disabled with the reason ("Las gemas elementales no se fusionan; se usan para imbuir").
- **P2** Gem rows show name and location only (`TownGemOperationsPresentation.cs:307`); the preview does not name the three gems consumed nor say the result is Origin Pueblo and gives no XP on extraction (Doc 25 §5). "N% de efecto secundario" (`MerchantGemOperationText.cs:135`) is unexplained; proposal: "15% de probabilidad de obtener un efecto secundario".
- **P3** "No tienes gemas con identidad para fusionar" (`:17`) — internal jargon. Proposal: "No tienes 3 gemas iguales para fusionar."

### Arcanist: extraction
- **P1** Extraction destroys the equipment, but its preview lacks the irreversibility line that removal has (`ExtractionPreviewLines` vs `:161`). Proposal: add "El equipo destruido no se puede recuperar." and, when equipped, "La pieza se desequipa." (Doc 25 §11).
- **P3** "mejoras e imbución" (`:14`) vs Doc "escalados e imbución". A row shows "No disponible" without the reason until selected (`TownGemOperationsPresentation.cs:314-321`).

### Arcanist: gem shop and buyback
- **P2** Weekly stock is never explained: tags " [Semanal]" and none for permanent (`MerchantShopUI.cs:392`); no reset time (Doc 23 §11 asks for "tiempo hasta rotación"; reset Monday 00:00 UTC). "Stock insuficiente: <item>" and "Se agotó el stock semanal de una gema" (`MerchantTradeFeedback.cs:72,92`, the latter without the gem name although `FindItemName` exists).
- **P2** "No se pudieron cargar las gemas del Arcanista" (`TownMerchantTradeSession.cs:407`) has no retry hint. "Objeto no disponible para compra" is also used on the sell path (`MerchantTradeFeedback.cs:75`).
- **P3** Buyback price rule (`ceil(1,5 × Oro recibido)`) is not explained.

### Blacksmith: gem destruction ("Quitar gemas")
- **P1** Verb mismatch (see C1): "Quitar gemas" destroys them. The preview gives a count, not the names of the gems lost (`MerchantGemOperationText.cs:158-163`).
- **Contract conflict** "El Herrero no trabaja con armas mágicas" (`:86,147`) vs Doc 25 §11 (physical or magical). Not a copy issue; see "Out of UI scope".

### Blacksmith: imbuing
- **P2** The replacement warning exists ("se pierden su elemento y nivel sin devolución", `:191`) but sits mid-list (C5). Missing: the imbuement stays until replaced or the piece is destroyed (Doc 25 §10). "Éxito 100%." reads like a chance; proposal: drop it or say "La imbución se aplica siempre."
- **P2** Magic and training weapons are silently absent from the list (`TownGemImbueSession.cs:277-279`).
- **Contract conflict** levels, "+12% de daño" (`ImbueText.cs:45`, `GemImbuingRules.cs:22,94-101`) vs Doc 25 §10 (no levels, 15% resistance per defensive piece, no extra damage portion). Owned by TASK-363; do not fix in copy.

### Blacksmith: socket unlock
- **P2** The preview shows "Ranuras: 1 → 2" and the confirm "Desbloquear ranura · 100 Oro" (`Commerce/Upgrades/TownUpgradeViewModel.cs:67,101`) but not which slot or the next price. Good: "Las demás ranuras se desbloquean en el Altar de la Dungeon." (`NpcUpgradeMessages.cs:6`). Magic weapons get "Este mercader no mejora este objeto" (`:9`) with no pointer; backend sends them to the Arcanist (`backend/src/config/gemSockets.js:113-116`) while Doc 25 §6 says Herrero — contract conflict.

### Dungeon: socket Altar
- **P1** "Cerrar" cancels a running ritual with no warning (`SocketAltarSession.cs:131-137`, `SocketAltarPanelView.cs:93`); "Cancelar ritual" has no confirmation (`SocketAltarText.cs:24`).
- **P1** Interruption texts are cause-specific (`SocketAltarText.cs:106-121`; correction 2026-12-09: the "Solicitud inválida" lines at `:130-135` are a defensive mapping of the Rejected branch, not what an interruption shows), but none says that nothing was consumed (Doc 25 §7). Proposal: append "No se consumió nada." to every interruption.
- **P2** The 5 s duration and the interruption causes (damage, leaving range, cancel, downed, disconnect) are never stated; progress is only "Ritual en curso…" (`:15`). "Altar agotado" (`:57`) does not say it is single-use per run; "Altar en uso" has no wait hint.
- **P2** Sacrifice rows show "Valor 350" without the threshold for the next slot (`:50`); equipped pieces are excluded without explanation (`SocketAltarSession.cs:419-448`); the sacrifice warning (`:14`) does not say it is irreversible.
- **P3** "No se puede usar el Altar abatido o muerto" (`:128-129`) → "No puedes usar el Altar mientras estás abatido o muerto."

## Out of UI scope (owner decisions, already tracked)

These are behaviour/contract conflicts found while reading copy; changing the text would hide them:
- Imbue levels and "+12% de daño" vs Doc 25 §10 — TASK-363.
- Herrero and magic weapons (imbue, gem destruction, socket unlock) vs Doc 25 §6, §10, §11 and Doc 23 §9 — TASK-363 records the FIX-164 conflict; socket unlock and destruction are not covered there.
- Whether equipped pieces can be sacrificed at the Altar (Doc 25 §7 is silent).

## Proposed "basic" fix pass

Copy and small presentation only, no layout redesign:
1. P1: shared rejection popup (Town) and toast (Raid) per C6, wired to the gem operations first; gem tooltip branch; elemental socketing message; extraction irreversibility; Blacksmith "Destruir gemas"; Altar interruption reasons and "Cerrar" during a ritual.
2. P2: rejection format (C2) for the listed generic/misleading texts; units (C3); NPC lock copy (C4); warning placement (C5); compatibility, sockets and weekly-stock explanations.
3. P3: glossary and voice pass (C1).

Most changes live in `MerchantGemOperationText.cs`, `TownGemInstallSession.cs`, `RaidGemSocketSession.cs`, `SocketAltarText.cs`, `MerchantTradeFeedback.cs`, `NpcUpgradeMessages.cs`, `GemEffectText.cs` and `EquipmentTooltipPresentationBuilder.cs`; their EditMode tests assert literal strings and must change with them.

## Not verified

Rendered layout, font roles and truncation in Unity; whether the extraction capacity check counts the slot freed by destroying an Inventory piece; the shop's weekly countdown text (`MerchantShopViewModel`); whether Raid has a gem context action.
