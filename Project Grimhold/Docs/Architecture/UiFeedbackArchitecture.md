# UI Animated Feedback Architecture

## Scope

Local, presentation-only animation for uGUI screens (TASK-158): hover and press feedback on
controls, show/hide transitions on panels, success/rejection pulses on confirmed results, and a
full-screen fade between scenes. Nothing here is networked, persisted or allowed to advance
gameplay or session state. No tween library is used; the components share a few pure C# states.

All timing uses `Time.unscaledDeltaTime`. No component changes `Time.timeScale`, so screens used
during active gameplay never imply a pause (UI audit, general principles).

## Components

Code lives in `Assets/Scripts/UI/Animation/`.

| Piece | Kind | Responsibility |
|---|---|---|
| `UiEasing` | pure | Symmetric smoothstep, so reversing a transition never jumps. |
| `UiPanelTransitionState` | pure | Show/hide progress with immediate logical visibility. |
| `UiPointerResponse` | pure | Target scale for hover/press and frame-rate independent approach. |
| `UiPulseState` | pure | Success scale punch and rejection shake, resting at neutral. |
| `SceneTransitionFadePolicy` | pure | Which session states keep the screen covered. |
| `UiButtonFeedback` | component | Hover/press/selection scale on a Button or Toggle. |
| `UiPanelTransition` | component | Fade (and optional scale) of a panel root through its `CanvasGroup`. |
| `UiPanelVisibility` | static helper | Drop-in for `root.SetActive(v)` / `root.activeSelf` in views. |
| `UiFeedbackPulse` | component | Plays a `UiPulseState` on its target when asked. |
| `SceneTransitionFader` | component | Full-screen fade between scenes. |

Pure pieces have EditMode tests (`UiAnimationStateTests`); panel transition runtime behavior has
PlayMode tests (`UiPanelTransitionPlayModeTests`). Both use the `TASK158` category.

## Panel transitions

A view keeps owning its visibility. It calls `UiPanelVisibility.SetVisible(root, visible)` and
derives `IsOpen` from `UiPanelVisibility.IsVisible(root)`. A root without `UiPanelTransition`
toggles immediately, exactly like before; adding the component to the root is what enables
animation.

Contract:

- Logical visibility changes immediately. `IsShown` turns false as soon as a hide starts, and the
  `CanvasGroup` stops blocking raycasts and interaction at that moment. Callers that ask whether a
  panel is open, and input-suppression tokens, never wait for the animation.
- Only `SetActive(false)` is deferred until the hide completes.
- Activating the GameObject by any means plays the show transition from transparent.
- Showing during a hide reverses from the current visibility.
- If a parent is disabled mid-hide, the panel finishes hidden on its next active frame.
- A direct `SetActive(false)` mid-hide simply completes the hide.
- `_hiddenScale = 1` disables the scale effect, and the component then never writes the scale.
  Use it for:
  - root canvases, whose scale Unity drives;
  - Town menu tab content, whose host resets the scale;
  - panels that animate their own scale (the container panel's capacity pulse).

Wired panels:

| Panel | `_hiddenScale` |
|---|---|
| Town menu window | 0.96 |
| Raid menu | 0.96 |
| Progression results | 0.96 |
| Raid preparation code panel | 0.96 |
| Dialogue panel | 0.96 |
| Mission board | 0.96 |
| Main Menu, Login and Character creation | 0.96 |
| Inventory screen | 1 (fade only) |
| Merchant | 1 (fade only) |
| Stash | 1 (fade only) |
| Ability vendor | 1 (fade only) |
| Attributes, Abilities and Options tabs | 1 (fade only) |
| Container loot panel | 1 (fade only) |

## Control feedback

`UiButtonFeedback` scales its target toward 1.05 on hover or keyboard/gamepad selection and 0.95
while pressed. It ignores selection caused by a pointer click, so a clicked button does not stay
enlarged. It returns to 1 while the `Selectable` is not interactable and resets on disable.

It complements the existing color/sprite `Selectable` transition and never changes
interactability, layout or click handling.

### Charcoal appearance bindings

The approved `Assets/Art/UI/Charcoal/grimhold-ui-charcoal.png` is imported unchanged as 42
point-filtered, uncompressed, full-rect sprites at 100 PPU, with exact authored slice borders.
`Assets/Editor/CharcoalUiMigrationManifest.json` records every reviewed source-owned Image and
its migration or exclusion reason, plus inherited consumers. Migration uses per-Image file IDs,
not a legacy-atlas GUID substitution. Existing layout, listeners and component composition remain
unchanged; circular HUD art, icons, masks, semantic fills, state overlays and full-screen dimmers
keep their owners and assets. Rectangular migrated Images use multiplier 1 at canvas reference
PPU 100; the protected circular HUD retains its original density.

Buttons use all five authored native SpriteSwap states. TMP inputs use `input_focused` for
focus/selection and preserve their existing events. `TownPlayerMenuView` owns persistent tab
identity independently of EventSystem selection: optional active/inactive/disabled sprites bypass
Selectable's temporary sprite transitions, while `UiButtonFeedback` still owns pointer scaling.
Unconfigured menu views retain their existing color-only presentation. No global theme service
or runtime asset search is introduced.

`Grimhold/UI/Add Button Feedback To Prefabs And Open Scenes` (`UiButtonFeedbackInstaller`) adds it
to every Button and Toggle under `Assets/Prefabs` and in the open scenes. It is idempotent and
skips objects owned by a nested prefab. Re-run it after adding new buttons.

## Result pulses

Views play `UiFeedbackPulse.Play(target, kind)` after a result has been confirmed. A target
without the component is ignored.

| View | Target | Kind |
|---|---|---|
| `MerchantShopUI.PresentResult` | feedback text | Success for `Success`/`AlreadyApplied`, otherwise Rejection |
| `TownAbilityVendorView.PulseFeedback` | feedback text | Purchase result |
| `TownAbilitiesView.PulseFeedback` | feedback line | Rejected equip/clear |
| `RaidInventoryView.ShowTransferFeedback` | transfer feedback root | Rejection |

Container and inventory slots keep their existing transfer and capacity feedback (TASK-183); it is
not replaced.

## Rejection notices

A rejection is a refusal the player must not miss, so it is told outside the panel it happened in. The inline line of the panel
stays as the persistent state; the notice repeats its text and changes nothing else. No new shared HUD component or event bus was
added: each place reuses a view it already had.

| Where | Channel | Time and input |
|---|---|---|
| Town (merchant shell) | `MerchantRejectionPopupView`: title, body, one "Entendido" button. | Modal over the shell, its full-screen raycast blocker keeps the panel behind unclickable. |
| Dungeon (Raid) | `RaidHudPresenter.ShowNotice` → `RaidStatusFeedbackView` notice. | Unscaled time, 3 s, no input capture. |

### Town popup

- The popup is the last child of `MerchantShopUI.prefab` (above the shared tooltip), assigned to `MerchantShopUI._rejectionPopup`, so
  every operation that runs in the shell shares it: gem fusion, extraction, destruction and imbuing (Gemas tab), the Mejoras tab
  (socket unlock, scaling, armor level), and shop purchases, sales and buybacks. Town socketing is not routed here:
  `GemInstallConfirmationView` already shows its confirmed results in its own modal.
- Trigger rule: **after the player confirmed**. Each flow raises one typed event when a confirmed operation ends without a confirmed
  result: `MerchantGemOperationFlow.ConfirmedRejection` (re-exposed by the fusion, piece-operation and imbue sessions),
  `TownUpgradeSession.ConfirmedRejection` and `MerchantShopUI.RejectionConfirmed` (`PresentResult` of anything but `Success` or
  `AlreadyApplied`). A backend rejection, an unconfirmed outcome (timeout, failed reconciliation) and a refusal at send time all count:
  the `StashTransferCoordinator` can refuse inside its exclusive queue without calling the backend (`REVISION_CONFLICT`,
  `RESERVATION_PENDING`, `INVENTORY_MIGRATION_REQUIRED`, missing remote service), and the shop can fail to submit
  (`SubmissionFailed`); the player already confirmed, so the popup tells them. `TownMerchantPresenter`
  subscribes and presents the popup; the title names the operation (`MerchantRejectionNotice`) and the body is the inline message.
- Never raised before the player confirms: the Ready lock, a trade in flight, a missing inventory migration, a pending Raid reservation,
  a stale preview (a revision conflict observed while the confirmation is still open) and every disabled-confirm reason (see Inline only)
  stay inline.
- Input: the close input (`InventoryCloseRequested`, Escape) and Interact first close an open popup and are consumed, so the panel behind it
  stays open; with no popup they close the panel as before. `PlayerInputReader` invokes every close handler without short-circuit, so
  `TownMerchantPresenter` checks `RejectionPopup.IsOpen` itself. Closing the panel or unbinding the shell hides the popup.

### Dungeon notice

- Raid socketing: `RaidGemSocketSession.Rejected` is raised by every rejection (a drop that cannot socket, damage or a stale preview
  closing the window, a refused or failed request); a plain cancel and a success never raise it. `RaidInventoryPresenter` forwards it to
  the `hudNotice` delegate that `LocalPlayerHudBinder` passes at bind time (`RaidHudPresenter.ShowNotice`), so it reaches the HUD with the
  inventory closed.
- Socket Altar: `SocketAltarSession.Notice` carries a completed ritual and every rejection or interruption of the local player, with the
  panel open or closed. `SocketAltarPresenter` sends it, and the refused Interact of an unavailable Altar, to the same delegate.
  `InteractionHudPresenter.ShowStatusFeedback` was not used: it lasts 1.25 s on scaled time and shares its root with the lockpick bar.
- Tone (gem UI P2): a rejection takes the Negative colour role (`UpgradeUiPalette.Negative`, set on the notice text at runtime, so no HUD
  prefab change) while the words still say what failed. `RaidHudPresenter.ShowRejectionNotice` shows a negative notice and `ShowNotice` a
  neutral one; the tone travels with the message and is never inherited (`RaidStatusFeedbackState.ReadNoticeIsNegative`), so a completed
  ritual or any other success keeps the base colour. Raid socketing passes `ShowRejectionNotice` (every `RaidGemSocketSession.Rejected` is a
  rejection); `SocketAltarSession.Notice` carries a second argument, true for an interruption or a rejection and false for a completed
  ritual, and `SocketAltarPresenter.Bind` takes both delegates. The legibility of the colour on the HUD background is not verified in game.

### Inline only

Pre-confirmation guidance (why a row is disabled, a cost not yet affordable, empty states), successes and the irreversible warnings of a
preview stay in the panel. A disabled confirm with its reason is not a rejection.

## Scene transitions

`SceneTransitionFader` (`SceneTransitionFader.prefab`) is nested under the
`SessionConnectionCoordinator` GameObject in `Systems.prefab`, so it persists with the coordinator.

| Trigger | Fade |
|---|---|
| `StateChanged` to `ConnectingTown`, `ConnectingRaid` or `ReturningTown` | Fades to black, blocks input and shows "Cargando..." once fully covered. |
| `StateChanged` to any other state, including `Failed` | Fades in. |
| `SceneManager.sceneLoaded` (single mode) | Snaps to black, then fades in, unless the current state still covers. This covers loads outside a session transition, such as logout to MainMenu. |

The fader only observes `StateChanged`, which the session architecture defines as local
presentation feedback. It never delays a transition. When MainMenu is reloaded, the duplicate
coordinator destroys itself and its fader stays inert.

## Known limits

- Logout loads MainMenu directly, so it fades in but has no fade-out.
- No per-screen timing comes from Game Design yet. Durations and scales are serialized defaults to
  tune once the UI rework (#335) assets land.
