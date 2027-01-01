# ODD Execution Tracker — TASK-401 (#1078): QoL de Inventario, Equipo y HUD: transferencia, tooltip y recarga

- **HacknPlan:** TASK-401 (#1078), no parent story. Related: FIX-151 (#960), point 3 (validation of a zero utility cooldown).
- **Task size:** substantial.
- **Out of scope:** visual redesign; new sprites, icons, animations, VFX or audio (existing controls and texts are reused).
- **State:** S1 to S4 are in `Assets/`, uncommitted. The full suites ran; no failure is attributed to this task, but
  the full PlayMode run was not clean (see Evidence). A real play test is pending.

## Acceptance criteria (quoted from HacknPlan)

- [ ] La transferencia rápida respeta exactamente las mismas reglas de rechazo y concurrencia que el arrastre manual sin duplicar ni
      perder unidades.
- [ ] El tooltip comparativo muestra variaciones claras contra la pieza equipada (y maneja correctamente slots vacíos o armas de dos
      manos).
- [ ] El estado y progreso de recarga de la Ballesta se actualizan con precisión ante disparo, recarga completa y cancelación.
- [ ] Mover, soltar o transferir una Utilidad en cooldown conserva su tiempo restante en esa instancia y bloquea llevar más de una
      unidad idéntica por jugador.

## Sources

- Doc 09 §13 (load state), Doc 14 §13 (utilities), Doc 16 (quick transfer, equip from Stash, MaxTransportable), UI audit §5.5 and §7.3.
- `PlayerCombatArchitecture.md` (Load state), `RaidMainHudArchitecture.md`, `RaidInventoryUIArchitecture.md`.

## Design

### S1 — Crossbow reload in the HUD (done)

- No new `[Networked]` state. `WeaponReloadPresentation` projects the replicated `WeaponReloadState` of the active main hand onto
  `AttackRenderTime`. Loaded comes only from the replicated state, never from an expired deadline.
- `AttackText` shows "Cargada", "Descargada" or "Recargando"; other weapons keep it empty. While reloading, the existing radial and seconds
  show the reload instead of the Shot Interval. This covers a reload that starts after a Sprint, when the interval has already expired and
  the HUD looks ready today.
- Uninterrupted cycle: about 0.3 s of "Cargada" with the interval radial (the release is still pending), then the 1.3 s reload, which ends
  at about the same time as the 1.6 s interval. The radial jumps from about 81% back to 100% when the reload starts: judge it in Game View.
- Prefab: `AttackText` is 14 px, centered at the foot of the weapon icon, clear of the key label and the set letter (rendered and checked).
- Tested: shot, cancellation and completed reload on one runner. Not tested: Sprint, set switch, Downed, a client without State Authority.

### S2 — Comparative tooltip (done)

- Rules and data flow: `RaidInventoryUIArchitecture.md`, "Equipment comparison (TASK-401)".
- `RaidInventorySlotData.WithEnhancementOf` was replaced by `CreateEquipped`, which also gives the equipped Raid piece its instance tooltip.
- Merchant, Blacksmith and Raid preparation tooltips do not compare.
- Effective damage follows the authoritative hit (`TryResolveWeaponHitDamage`): a unit without scaling of its own takes its template's. The first
  version skipped plain Raid weapons and could call a weaker one better; the tests now compare against the hit itself.
- Known limits: the tooltip body shows base defense while the comparison counts the armor upgrade level; with Set B active, Ctrl + click still
  fills the first free slot in the order A, B, which may not be the slot named in the comparison.

### S3 — Input scheme and quick transfer (done)

- The owner replaced the first plan (Shift equips when there is no panel) with one scheme for every item screen:
  `docs/proposal_ui_input_scheme.md` holds the survey, the matrix gesture x cell x screen and the rules.
- Shift + click moves, Ctrl + click equips / unequips / uses, Alt + click splits, right click always opens the menu, a drag released outside
  every panel drops the full stack, and 1-4 assign the hovered item to a Quick Slot. A gesture that does not apply only shows a message.
- `ItemGestures` resolves the click once in `RaidInventorySlotView`. Every gesture ends in the same request as the drag or the menu entry; there
  is no new mutation path and no new `[Networked]` state.
- Existing limit kept: equipping from a container does not send the unit address (`TryRequestContainerEquip`).
- The context menu button shows the shortcut in a second text, right aligned.

### S4 — Utility cooldown (already implemented; tests added)

- Characterization tests added: inventory sort, corpse and its looter, goblin dislodge -> bag -> corpse. They passed without production
  changes. Quick Slot assignment is local UI state and never touches the timer, so it has no test here.
- Reviewed and discarded: a goblin dislodge completing a Detector channel. It needs applied damage, and applied damage cancels the channel.

## Open decisions

1. `NetworkLootContainer.ValidateReceive` applies MaxTransportable to containers, but Doc 16 §2 excludes external containers. That limit also
   keeps the single cooldown per LootId of a container safe. Not changed.
2. Unconfirmed: utility cooldowns do not seem to carry from Raid to Town or to the next Raid (they are session timers). Doc 14 §13 says the
   cooldown persists across location and owner changes. Inferred from the code, not tested.
3. Comparison set: active in Raid, Set A in Town. Chosen as a default; the owner has not confirmed it.
4. Game Design points raised by the input scheme (UI audit §5.5, Doc 16 on Quick Slot duplicates): listed in the proposal, not changed.

## Evidence

RED was observed with stubs in place, GREEN with the real code, in Unity.

| Part | RED (failing) | GREEN |
| --- | --- | --- |
| S1 | `WeaponReloadPresentationTests` 13/13, `RaidHudPresenterTests` 3 | 13/13, 57/57, PlayMode reload 1/1, `RaidMainHud` 9/9 |
| S2 | `EquipmentComparisonTextTests` 9/10, hover tests 2/2 | 10/10, 2/2 |
| S2, damage | `EquipmentStatSheetSourceTests` 5/7 | 7/7 |
| S3 | `ItemGesturesTests` 8/16, `ItemShortcutActionsTests` 7/8, `UiPanelBoundsTests` 3/7, view 12, Stash UI 6, gestures 6/7 | all pass |
| S4 | none: characterization | `UtilityCooldown_` 5/5 |

- `EquipmentComparisonTests` (12/12) never had a RED in Unity: it came from the draft, where seeded faults were detected outside the Editor.
- After S2: view 32/32, Stash UI 11/11, Stash presenter 46/46, inventory gestures 90/90, corpse 6/6, defeated player 18/18, tooltips 107/107
  and layout 58/58.
- Rendered from the prefabs and checked: context menus, weapon slot of the HUD, comparison in the Raid and Stash tooltips.
- Baseline at 886ede73: EditMode 9 failures, PlayMode 46 (45 of sound).
- Final EditMode: 14805/14819, 14 failures. 9 are in the baseline. 4 were Wwise "Voice Starvation" and pass when rerun. 1 was ours:
  `CharcoalUiMigrationTests` records reviewed sizes and the context menus were widened; its manifest was updated (3 widths) and the class
  passes 6/6. The full EditMode suite was not repeated after that data change.
- Final PlayMode, after an Editor restart: 1518/1735, 217 failures, 172 not in the baseline. 170 are Wwise errors (169 "Event ID not found",
  cause not established). The 38 classes with new failures were rerun one by one: 170 of the 172 tests pass.
  - `FreshPlayer_InitializesNeutralAndEquipmentAssignsAuthoritativeAttackPresence`: fails in its class with a Wwise "No default Switch value"
    error, passes alone 2/2. In the baseline the same error hit `EquippedMelee_ConfirmationKeepsMainAndOffHandIdentity`.
  - `PartyMembership_MatchesTheSnapshotAndNeverAllocates`: still fails alone. Its heap probe measures 0 bytes for a call that must allocate,
    so the test cannot measure. It passed in the baseline run. This task does not change that code; cause not established.
- Not run: Game View play test, Host + Client.

## Next steps

1. Play test with Host and Client, then the acceptance criteria can be marked.
