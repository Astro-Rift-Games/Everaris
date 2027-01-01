# Town Player Menu Architecture

## Scope

The Town player menu is one framed window with a tab bar that hosts the local player's personal screens
in Town. It currently hosts **Inventory**, **Attributes**, **Abilities** and **Options**. Options replaces the former standalone Town pause menu and is where sound, graphics and other
settings live; it offers Settings, Controls, Log out and Exit game. Controls opens the shared read-only `ControlsPanel.prefab`
(see `RaidMainHudArchitecture.md`, "Raid Pause & Defeat Overlay"). Raid keeps
the standalone personal inventory and does not use this menu. Stash, Merchant, Ability Vendor, Mission Board and Raid
Preparation stay NPC-opened panels: they depend on a confirmed interaction and are not tabs yet.

## Ownership

`TownPlayerMenuPresenter` (plain `MonoBehaviour` on `SocialPlayer`, no networking) is the single owner of:

- the Tab (inventory) and C (attributes) hotkeys, as `PlayerInputReader.InventoryToggleRequested` and
  `AttributesToggleRequested`;
- the Escape close, as a `PlayerInputReader.InventoryCloseRequested` handler that returns true only while
  the menu is open, and the Escape open of the Options tab (see Escape ownership);
- the one `AcquireGameplayInputSuppression()` token held while the menu is open;
- tab switching, through the pure `TownMenuTabState`.

`TownMenuTabState` is plain C# with EditMode tests. Opening the tab that is already showing closes the
menu (hotkey toggle); opening another tab while open switches; clicking a tab switches; opening is refused
while another panel already holds a suppression token, so two overlays cannot stack.

`TownPlayerMenuView` is passive: window, tab bar, tab button template, content root, title and close
button. `TownPlayerMenu.prefab` is instantiated by the presenter as the first sibling of the Town inventory
canvas content, so the inventory tooltip and drag preview, which live under that canvas, render above it.
The SocialPlayer prefab keeps that canvas inactive for remote avatars. A successful local menu `Bind`
activates its supplied UI parent after validating the reader and view, so opening any tab is visible in
the hierarchy. Closing the menu hides its window, not this shared canvas; remote avatars never bind it.

## Tab registry

A feature plugs in with a `TownMenuTabRegistration` (id, label, content `RectTransform`, shown and hidden
callbacks). The menu reparents the content under its content root, stretches it, and calls `Shown` and
`Hidden`. It also resets the content's local scale to one: a prefab whose root is a Canvas can be saved with a
zero scale that Unity only drives while it is a root canvas, which left the Attributes tab invisible once it was
hosted. It never moves content back: hosted content belongs to the same hierarchy as the window and is
destroyed with it, and reparenting during teardown would target a parent that is already being destroyed.
A feature that owns its content instance (Attributes, Options) destroys it when it unregisters; the
inventory screen stays hosted, hidden, until it is registered again. The feature keeps ownership of its own
state and visibility. A tab whose registration is
absent is not listed and its hotkey is ignored. Tab ids and their order live in `TownMenuTabIds`; adding a
tab means adding an id there and a registration from the feature.

| Tab | Registered by | Content | Hosted behavior |
|---|---|---|---|
| Inventory | `TownInventoryBinder` | `RaidInventoryView.ScreenRootRect` | `RaidInventoryPresenter.BindTown(..., externallyHosted: true)`, `ShowHosted`, `HideHosted` |
| Attributes | `TownAttributeAssignmentPresenter` | the instantiated `TownAttributeAssignmentView` root | `Open` / `Close`; the panel's own close button is hidden |
| Abilities | `TownAbilitiesPresenter`, registered by `TownInventoryBinder` | the instantiated `TownAbilitiesView` root (`TownAbilities.prefab`) | `Open` / `Close`; refreshes every time it is shown |
| Options | `TownOptionsPresenter`, registered by `TownInventoryBinder` | the instantiated `TownOptionsView` root (`TownOptions.prefab`) | `Open` / `Close`; Settings, Controls, Log out and Exit game buttons |

## Attributes tab: character sheet

The Attributes tab is a three-column character sheet: attributes with their assignment buttons (left), the
eight prepared equipment slots (center, read-only; equipping stays in the Inventory tab) and the derived
statistics (right). Everything is projected from the confirmed profile and refreshes on the single
`ApplicationStashContext.ProfileCommitted` signal, so attribute assignment and equipment changes both update it.

`TownCharacterStatisticsBuilder` (pure, EditMode-tested) builds `TownCharacterStatisticsPresentation` from
`CharacterAttributeState`, `PreparedEquipmentLoadout` and the loot catalog. It reuses the calculators the Raid
player uses (`CharacterDerivedStatisticsCalculator`, `EquipmentStatisticsCalculator`,
`PlayerRuntimeStatisticsCalculator`, `WeaponScalingContributionsResolver`, `WeaponDamageCalculator`) with
`ProgressionBalanceDefaults`, so Town and Raid numbers match. `TownAttributeAssignmentBinding` optionally
rebuilds it together with the attributes and clears it when they or the builder are unavailable;
`TownCharacterStatisticsLines` turns it into culture-independent rows.

Only statistics the Game Design defines are shown (docs 08 and 09):

| Section | Rows |
|---|---|
| Recursos | Vida máxima, Stamina máxima, Mana máximo, each with its equipment contribution ("+20 por equipamiento") |
| Defensa | Defensa física and mágica from armor, with the mitigation `Defense / (Defense + K)`, K = 100, plus the gem rows (Protección física, Protección mágica, Reducción de costo de bloqueo) |
| Armas | One row per equipped weapon with its effective damage (base x attribute scaling), slot (`Set A / Mano principal`) and damage type (Físico, Mágico, Verdadero), plus Velocidad de ataque from gems |
| Utilidad | Bonus de Loot (additional loot chance from Luck), Velocidad de sprint and Reducción de costo de Mana from gems |

### Copy language and headers (inventory-ui-polish U3, L2 "Spanish")

All player menu copy is neutral Spanish with the Game Design terms: tab labels come from `TownPlayerMenuLabels` (Inventario, Atributos,
Habilidades, Opciones; ids stay in `TownMenuTabIds`), attributes follow doc 08 (Vitalidad, Resistencia, Fuerza, Destreza, Inteligencia,
Suerte; codes VIT, RES, FUE, DES, INT, SUE), resources are `Vida máxima`, `Stamina máxima` and `Mana máximo`, and gem rows follow doc 25.
Established design terms stay as the documents write them: `Quick Slot`, `Set A / Mano principal`, `Set A / Mano secundaria`, `Stamina`, `Mana`,
`Cooldown` and `Slot 1/2`. Section headers of the Attributes, Abilities and Inventory screens share one style: Alagard 26, upper case.
The Attributes equipment grid and the Inventory equipment panel draw icons only (see `RaidInventoryUIArchitecture.md`, "Cell tooltips").
The three Attributes columns use `panel_main`, like the Inventory screen panels.

The Inventory tab hosts the shared inventory screen root (`RaidInventoryScreen`), whose `PanelsRow` is a 1520 x 700 horizontal row sized for
Raid. With the container hidden (always in Town) the panels used only 1305 of the 1410 px of the tab frame, which read as an empty strip beside
the Equipamiento panel. The `SocialPlayer.prefab` instance of `RaidInventoryUI` therefore overrides the width of its Equipment panel (470 to 515)
and Inventory panel (700 to 745) so the three visible panels span the frame with equal 7.5 px margins; the Raid hosting
(`LocalGameplayHud.prefab`) keeps the shared prefab values.

The Inventory tab's equipment panel (`EquipmentPanel.prefab`, shared with Raid) uses exactly the same grid as the
sheet's center column: three columns, 130 px cells, 12 px spacing, the same slot distribution with its empty cells
(Helmet; Set A Main Hand / Set A Off Hand; Gloves, Armor, Boots; Set B Main Hand / Set B Off Hand), the same slot
frame sprite and the same icon placement. `EquipmentLayoutParityTests` compares both prefabs, so the Attributes
sheet is the reference and a change to either layout must be mirrored. The grid and slots live in the nested
`EquipmentPanel.prefab`: children of a nested prefab instance cannot be reordered as overrides, only the panel
width is overridden in `RaidInventoryUI.prefab`.

There is deliberately no Melee/Ranged/Magic Power or Move Speed row, and no ring or amulet slot: the Game Design
defines no global damage stat (FUE, DES and INT only feed weapon scaling and requirements), no attribute or
equipment influence on move speed, and only four armor slots plus two Weapon Sets. `K` is read from
`TownCharacterStatisticsBuilder.DefaultDefenseMitigationConstant`, which mirrors the serialized
`PlayerCharacter._defenseMitigationConstant`. All authored weapons currently have a zero scaling coefficient, so
effective damage equals base damage today.

## Abilities tab

Three columns: the unlocked abilities (resource filter All / Stamina / Mana, 3-column card grid), the selected
ability's details (description, requirement, resource and cost, cooldown, Equip to Slot 1 / 2) and the right
column with the two universal slots (key label, ability, Clear), the requirement check for the selected ability,
the preparation rules and a combat bar preview. Only data the model defines is shown: `AbilityDefinition` has no
cast time, targeting or effect fields, so none of those rows exist.

Ownership follows `AbilitySystemArchitecture.md`: the view never touches the profile. `TownAbilitiesBuilder` (pure)
projects the unlocked repertoire, the prepared slots and the confirmed attributes into entries
(Available / Equipped / RequirementsNotMet); an unlocked ability whose requirements are not met is still listed,
because unlocking is independent of attributes. `TownAbilitiesPresenter` owns the filter and the selection,
refreshes on `ApplicationStashContext.ProfileCommitted` while the tab is shown and always when it is shown (the
Ready state changes without a commit), and routes equip and clear through `TownAbilityMutationEndpoint`. The
endpoint is the only writer: it applies the same Town Ready gate as equipment (`TownInventoryBinder.CanMutateEquipment`),
never reaches the store while blocked, and returns its own outcome (Success / BlockedByReadyState / Rejected) so the
Raid-consumed `AbilityPreparationResult` is untouched; the presenter decides from `Outcome`, never from
`Preparation` when blocked. While Ready, the buttons are disabled and a locked note is shown. The store still
validates unlock, requirements and duplicates, so the view's `CanEquip` hint is advisory. A refused equip or
clear shows one feedback line (`TownAbilityText.Rejection`) in the locked note's place; the last confirmed
preparation is unchanged, and only profile or persistence failures are also logged.

The slot key labels are Q and E (`TownAbilitySlotKeyLabels`), matching `Gameplay/AbilitySlot1` and
`Gameplay/AbilitySlot2`; Interact is on F. A test compares the labels with the bindings in
`PlayerInputActions.inputactions`, so they cannot drift. The tab has no hotkey of its own; it is opened from the
tab bar.

## Animated open and close

The window and each tab's content fade through `UiPanelTransition` (see `UiFeedbackArchitecture.md`).
`IsOpen` and the hosted views' `IsOpen` read logical visibility, which changes immediately: closing
releases the suppression token and stops raycasts at once, and only the deactivation waits for the
fade. Tab content uses fade only (`_hiddenScale` 1) so the menu's scale reset is never overwritten.

## Hosted mode contract

When hosted, a feature presenter does not subscribe to its own hotkeys or Escape and does not acquire an
input-suppression token. Without a wired menu (`TownAttributeAssignmentPresenter._menu` null, or
`BindTown` called without `externallyHosted`) the previous standalone behavior is unchanged, and the Raid
inventory binding never uses hosted mode.

## Escape ownership

Escape has one owner, `PlayerInputReader`. It offers the press to every `InventoryCloseRequested` handler
(the Town menu, Stash, standalone panels); only when none consumes it does it raise `MenuToggleRequested`.
`TownPlayerMenuPresenter` opens the Options tab from `MenuToggleRequested`, so Escape opens Options only when
no other panel is open: the press that closes the menu or another panel never also opens Options, and the
open is refused while any panel still holds an input-suppression token. While the menu is open Escape closes
it from any tab. The old standalone pause menu (`TownPauseMenuPresenter`, `TownPauseMenuView` and the
`TownPauseMenu` object in `Lobby-Town`) no longer exists; its logout sequence now lives in
`TownOptionsPresenter`.

Exit game calls `Application.Quit()` (`EditorApplication.ExitPlaymode()` in the Editor). Both actions are
disabled while a logout is running.

## HUD while the menu is open

While the menu is open, the Town HUD is hidden so it never overlaps the window. `TownHudVisibility` (plain C#)
hides each registered HUD root through a `CanvasGroup` (alpha 0, not interactable, no raycasts) and restores
the original group values when the menu closes. It never calls `SetActive`, so each HUD keeps its own
activation logic. `TownPlayerMenuPresenter` serializes the static roots (`TownInteractionHud`, `TownPartyHud`)
and exposes `RegisterHud` / `UnregisterHud` for HUD created at runtime: `TownProgressionPresenter` registers
its instantiated view and unregisters it before destroying it. A HUD registered while the menu is open is
hidden immediately.

## Party HUD visibility

Every local player is given a solo party by `TownPartyDirectory`, so "has a party" is always true. The party
HUD therefore shows only for an **active party**, meaning a party with a companion
(`TownPartyPresentation.HasCompanion`), and only for the Input Authority player. A solo party, a missing
party and a disbanded party all keep it hidden (`TownPartyHudView.ClearParty`).

## Known limits

- Abilities are unlocked by the Town Ability Vendor and by mission rewards (see `AbilitySystemArchitecture.md`,
  Acquisition sources); a fresh profile still shows the empty-repertoire note until one is used. For testing, the
  local player's `TownAbilitiesPresenter` adds the `AbilityPlayModeDebugger` overlay (F8, compiled only in the
  Editor and development builds) that unlocks abilities through `AbilityDebugUnlocker` and the normal store
  transaction ("Relock all" clears the repertoire and both prepared slots in one transaction so the Vendor purchase can be retested); unlocks are saved in the local profile. There is also no ability art: the optional
  `AbilityDefinition._icon` is empty and the tab shows placeholder frames.
- The Abilities tab has no hotkey; opening it needs a new Input Action and a `PlayerInputReader` event.
- The interaction hint texts ("F — Interactuar" and the dialogue continue hint) are hardcoded strings, not derived
  from the Interact binding.
- `MissionBoardUI` still reads Escape (and its toggle key) through the legacy `Input` API, so closing the
  Mission Board with Escape can also open the Options tab.
- Options is only reachable once the local player exists and its menu is bound. Before the player spawns,
  or if the Town lifecycle fails to bind, there is no Escape-to-logout path; the standalone pause menu that
  covered that case was removed.
- The framed window uses placeholder colors; final art is authored in `TownPlayerMenu.prefab`.
