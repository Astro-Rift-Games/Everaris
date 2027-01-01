# Raid Inventory UI Architecture

## Shared personal-inventory screen

The personal-inventory screen is one prefab asset shared by Town and Raid, with one independent
runtime instance under each local player presentation. `NetworkPlayer` and `SocialPlayer` never
share a runtime presenter, view, input-suppression token, source, or open/closed state. Destroying
or unbinding one context therefore cannot retain presentation state into the next runner.

`IInventoryReadSource` is the neutral read boundary used by the shared presenter. It exposes only
a `LootEntry` snapshot, slot capacity, a revision and a local change notification. It
does not expose mutations, transfer endpoints, Town/Raid knowledge, catalog metadata or economic
value. `LootInventoryValueCalculator` derives the displayed total from the snapshot and
`LootDefinitionCatalog` outside the source.

The bindings remain context-specific:

```text
Raid: PlayerLootReceiver.TryGetInventorySlot(0..29) + Revision -> RaidInventoryPresenter
      PlayerLootReceiver.TryGetLootContent -> aggregate value and legacy readers
Town: IPlayerLoadoutService -> LocalLoadoutInventoryReadSource -> RaidInventoryPresenter
      IPlayerLoadoutService -> TownEquipmentMutationEndpoint -> RaidInventoryPresenter
```

Raid retains its replicated `PlayerLootReceiver`, container flows, Equipment, context actions and
authoritative gameplay controllers. Town projects the confirmed application Loadout and the nine
assignments in `PreparedEquipmentLoadout`. Its binding enables the personal panel, Equipment,
Town-only Equip/Unequip intentions, Tab toggle, Escape close and local gameplay-input suppression.
Container, Take All, drop, consume and every other Raid mutation remain absent from the Town
capabilities and listeners.

`LocalLoadoutInventoryReadSource` implements both inventory and prepared-Equipment read contracts,
owns the single matching `ProfileCommitted` subscription, and triggers one rebuild of both panels
after a confirmed commit. `TownEquipmentMutationEndpoint` forwards intentions only through
`IPlayerLoadoutService`; it does not update either projection optimistically. Context actions name
the exact destination slot. Armor uses its fixed destination; weapons expose compatible Main Hand
and Off Hand destinations in Set A and Set B.

## Context and decision

Chest-only first-opening presentation reuses the replicated `FirstOpenResolved` flag.
After a confirmed local interaction, `RaidInventoryPresenter` binds the container and
suppresses gameplay input while its configured `ChestOpeningPresenter` finishes the
brief opening animation. It then displays the existing inventory screen, including
empty chests. Sound duration never gates the screen. Missing or unavailable chest
presentation falls back to immediate display; corpse endpoints remain immediate.
Close, local E/Escape, inventory toggle, defeat, disable/unbind, target loss and range
loss cancel the pending screen and release its input token without reverting the
authoritative chest opening. Restored/already-open snapshots show the final sprite
without replaying animation or sound. Confirmed results and replicated observation
converge on one local playback latch, so their arrival order cannot restart opening.
The chest presenter is a presentation-only `NetworkBehaviour` with no replicated
fields or RPCs. Its baked position follows the interactable, allowing `Spawned()`
to capture fresh/restored state before presentation observations. Missing/looping
audio configuration skips only sound, never the animation or inventory flow.

The Raid inventory UI replaces the provisional textual loot summary with a local uGUI slot screen and composes the player inventory with an inspected `NetworkLootContainer` in that screen. Every item cell uses the gestures of [Item gestures](#item-gestures-task-401): in container mode Shift + click and drag/drop request a full-stack transfer. A plain click does not transfer. A local “Tomar todo” sequence reuses full-stack container withdrawals one at a time. A provider-driven contextual menu exposes the authoritative world-drop transaction documented in `Docs/Architecture/InventoryWorldDropArchitecture.md`. Each network endpoint remains the source of truth for its own snapshot and State Authority remains the only writer.

The personal Raid inventory projects all nine replicated Equipment slots: Main Hand and Off Hand
for Set A and Set B plus `Helmet`, `Armor`, `Gloves`, `Boots` and `Necklace`. All nine views reuse the same serialized
slot prefab inside the existing screen and emit only a typed `EquipmentSlot` unequip intention. Only
the two Main Hand views carry an active state and participate in Set selection; Off Hand views derive
a non-interactable blocked state while their Set's Main Hand contains a two-handed weapon. Armor views
show nothing but empty/occupied, the piece's icon and metadata, and the unequip intention. They do
not form a separate Equipment screen or a second inventory. Quick Slot assignment supports the
Inventory drag documented below; this does not define an Equipment drag operation.

The nine Equipment views are **authored in the prefab and never created at runtime**.
`RaidInventoryView` exposes one named serialized field per slot (Set A/B Main Hand and Off Hand,
plus `_helmetView`, `_armorView`, `_glovesView`, `_bootsView`, and `_necklaceView`) and only binds and
drives them; it owns no root transform, no slot prefab and no layout maths. Named fields rather than
an array keep the Inspector mapping impossible to mis-order, and leaving placement entirely to the
authored hierarchy keeps the panel's design free to change without touching code. An unassigned view
is reported once and skipped rather than throwing. An authoritative unequip validates receiver
capacity before
moving one unit back to `PlayerLootReceiver`; the UI waits for the confirmed replicated revision and
never predicts either side of the transfer.

The local presentation flow is:

```text
PlayerLootReceiver
    -> thirty physical slots, LootChangeSequence and local metadata
    -> RaidInventoryPresenter
    -> RaidLootPanelPresenter.RefreshInventory / RaidInventoryView
    -> RaidLootPanelView / nine Equipment slot views
    -> RaidInventorySlotView
```

The presentation layer calls only read APIs, revision queries and local catalog projection. It never calls extractors, authoritative validators or commits. Right click opens the contextual menu in every mode; Shift + click and drag/drop express full-stack intentions. Physical player-cell events carry the captured `RaidInventorySlotData`, not just `LootId`. Deposit, drop and equip forward its source address and observed revision unchanged to the existing addressed public controller overloads. State Authority resolves quantity and validates the complete operation. Container withdrawal, Take All, container equip and unequip keep their existing unaddressed routes. No destination cell address, editable amount or placement intention is supplied.

Every context request carries the exact originating slot `RectTransform`. The shared context menu
positions itself from that anchor in Canvas-local space, prefers the slot's right side, falls back
to its left side, and finally clamps its rendered bounds inside the Canvas. Inventory and Equipment
slots use the same rule in Town and Raid; mouse screen coordinates are not retained as layout state.

Weapon eligibility consumes the admitted `CharacterAttributeState` through the avatar's
`RaidAvatarParticipantLink`. Local `CanEquip` may suppress an impossible intention, but State
Authority reuses the same `WeaponAttributeRequirements` rule before extracting Inventory,
changing Equipment or configuring Combat. Prepared admission validates all weapon references
before mutating any Inventory or Equipment state. Selection and restoration preserve the single
invariant that an ineligible weapon never becomes active; they do not define a second eligibility
policy. Missing admitted attributes fail as an unavailable dependency, while insufficient values
return `AttributeRequirementsNotMet` through the existing Equipment feedback path. Armor remains
outside attribute requirements during the MVP.

## Slot projection and metadata

`RaidInventorySlotView` optionally binds authored charcoal empty, occupied, hover, selected,
invalid-drop and reserved sprites. The slot view, not Button SpriteSwap, owns this background.
Its existing selection/drop/reservation inputs determine the sprite; inactive-set alpha and the
unscaled confirmed-transfer pulse remain independent and restore the current semantic resting
appearance. Icons, tooltip data, gestures and gameplay capability rules are unchanged.
Without authored sprite references, existing color-only presentation is retained for callers and
test fixtures. The charcoal skin does not create new locked or pending gameplay states.

No cell shows a name (L8 of `odd/tasks/inventory-ui-polish.md`: "solo debe verse el icono y la cantidad"). Personal-grid, Stash
and container cells show the icon and the stack count, except that a single unit of an item that cannot stack (a resolved
definition with `StackMax` 1) shows no count (user, 2026-12-11: "los objetos que no son stackeables no deberían mostrar la
cantidad"; `RaidInventorySlotData.ShowsAmount`): a stackable item shows its count also for one unit, a count above one always
shows, and an unresolved definition keeps showing it. Quick Slots show the icon and the amount; Equipment cells show the icon
only (no slot name, state text, item name or quantity). The serialized `_nameText` reference stays on every
`RaidInventorySlotView` because `SessionCompositionConfigurationTests` requires it, but the view never writes it and the authored
name label GameObject is inactive in every slot prefab. The base slot, personal-grid and Stash cell prefabs author the count at
Alagard 16 without auto-sizing. What the labels used to carry now comes from the hover tooltip, through the existing
`TooltipRequested` path of `RaidInventorySlotView` and the `EquipmentTooltipView` each screen already authors (see "Cell tooltips").
The `slot_empty` sprite shares its interior color with `panel_secondary`, so a panel
that hosts a grid of cells uses `panel_main`: an empty cell then reads as a lighter framed well (frame ring
contrast about 3:1, interior about 1.3:1) while empty and occupied cells keep the same frame shape.
`InventorySlotLegibilityTests` pins these contrasts and font sizes.

Enhancement effects of a cell (`odd/tasks/equipment-enhancement-visuals.md`) are presentation only. An `ItemEnhancementBadgeView`
draws the instance state of the item over and around the icon of its cell (element recolor, grade shine, gem twinkles, frame corners,
aura). The layers are NOT authored in the cell prefabs: each `RaidInventorySlotView` references the one `ItemEnhancementEffects`
prefab and instantiates it on demand, once, the first time the cell has something to draw (an enhanced item or a socketing
ceremony); a cell that only shows plain items or stays empty never creates them, and a created set is hidden and reused, never
destroyed per refresh. On creation the layers become siblings of the icon in the draw order (aura and orbit back behind it; orbit
front, item layer, frame corners and ring in front of the cell's other children), so the icon keeps no children. The state comes from `RaidInventorySlotData.Enhancement`, decoded once when the cell is built from the Town
instance or the replicated unit record; the colors come from `EquipmentEnhancementProfile`, and one shared material draws every layer.
Hover or a selection the player makes adds a cream outline and the gem orbit; the active weapon set alone does not. A confirmed socket
(`RaidGemSocketSession.Socketed`, `TownGemInstallSession.Installed`) plays a one-shot ring tinted with the gem color on the cell of
the piece; a drop, a cancel or a rejection never does. The layers sample the item icon by texel, so an icon must be a whole, unpacked
texture (`ItemEnhancementFxRules.IsWholeUnpackedSprite`, pinned over the loot catalog by `ItemEnhancementIconRulesTests`): any other
icon gets no item-layer effects and is reported once per sprite.

Equipment cells retain exactly one non-raycast `Icon` Image. Its optional serialized
`EquipmentSlotIconPresentation` swaps between the category sprite and actual item sprite;
no `EmptyCategoryGlyph` GameObject or second icon Image is used.
Every glyph is 16x16 source pixels, with the PNG and editable Aseprite importers configured at 16 PPU.
The six neutral pixel glyphs (main hand, off hand, helmet, armor, gloves and boots) identify only
genuinely empty equipment positions; A/B sets reuse their role glyphs. Main hand uses two crossed
swords based on the ArmingSword silhouette, and off hand uses a single shield. Boots use a paired
cuffed-boot silhouette with distinct toe boxes and soles. These are
category cues, not equipment-eligibility rules. Generic inventory and
Quick Slot presentation explicitly hides this layer. Occupied entries hide it even when item art
is missing, and two-handed off-hand reservation retains the existing weapon icon/alpha rather
than an empty-category indicator. Town character-sheet and the member-card summary cells of the
Raid preparation panel (whose icons open the shared hover tooltip described under Tooltip hierarchy) follow the same emptiness
rule; portrait layers are unaffected.
Both empty and item styles (anchors, position, size, pivot and color) are authored with the
single Image. This preserves manually adjusted empty-category size/opacity independently
from item geometry and restores normal item alpha when equipping; reserved items retain
their existing reduced alpha. Generic inventory and Quick Slot paths clear the category
sprite rather than reusing it as an occupied fallback. Unconfigured views retain legacy behavior.
The single Icon and its category configuration are authored in source prefabs, not created or
discovered at runtime. The original
charcoal frame atlas, slot state sprites and equipment compatibility rules remain unchanged.

#### Icon pixel density (L11) and icon box (L23, L24, L27 to L30, L32)

Rule in force (S11 of `odd/tasks/inventory-ui-polish.md`, user messages L23 "los iconos podrian ser de 64x64" and L24, where
"64x64" was confirmed to mean "el icono dentro del slot"): every item icon is shown inside a 64x64 box centred in the cell's
icon area. Each sprite is drawn at its own largest whole factor of its native pixel size that fits the box,
k = max(1, floor(min(64 / w, 64 / h))), so it is an integer per item and never a stretch: pixels stay square and crisp. It
supersedes the uniform density of S7/L11 (one factor per slot type, x2 grid and x3 equipment), which the user replaced knowing
that the current art, drawn on different canvases, gives items of different pixel sizes. Examples: Coins 8x8 at x8 is 64x64,
Arming Sword 11x27 at x2 is 22x54, gloves 6x6 at x10 is 60x60, Great Hammer 17x33 stays at x1, every 16x16 icon (potions,
gems, shield, category placeholders) is x4 = 64x64.

The box is the authored Icon rect, 64x64 (S12 of the tracker; user messages L27 "puede ser que los iconos midan 60 x 60?", L28
"el componente image de icon dentro del prefab mide 60x60 ahora mismo", L29 "el arte no tiene que condicionar el layout" and L30
"la caja tiene que medir 64x64"). The layout owns the box and the art adapts to it: there is no separate box number in code, and
the earlier serialized `_iconBoxSize` is removed so the Inspector and the code cannot disagree. Every slot prefab Icon is 64x64
(personal grid, container, Stash grids, Quick Slots through the base slot prefab, and the Inventory, Stash and Attributes equipment
cells), and so are the `_emptyStyle` and `_itemStyle` sizeDelta of every equipment cell. Changing an Icon to 56 or 72 in the
Inspector changes the box with no code change.

Before L11 the Icon Image had a fixed rect with `preserveAspect`, which scaled each sprite until its longest side filled the
rect (an 8x8 coin at 7.5x and an 11x27 sword at 2.2x). `RaidInventorySlotView.FitIconToBox` is the one shared implementation,
called after every sprite assignment (items, reserved glyph, empty-category placeholder, Quick Slots) and by `TownEquipmentSlotView`.
It never writes the Icon's rect: the rect is the box, as the prefab authored it or, on styled equipment states, as the active
`EquipmentSlotIconPresentation` style reapplies it on every present, so it is always readable live and a cloned slot
(`RaidLootPanelView.EnsureSlotCount` clones a live slot), a pooled view or a style switch can never inherit a fitted size. The
per-item fit is a uniform `localScale` on the Icon: the Simple, preserveAspect Image draws the sprite fitted into the rect at
min(box.x / w, box.y / h) and the scale lowers that to exactly k = max(1, floor(min(box.x / w, box.y / h))), so the sprite is an
integer multiple of its native size, point-filtered, centred on the rect pivot and never stretched. The slot Icons have no
children and are not raycast targets, so the scale distorts nothing. A box with a non-positive side (a stretched or unauthored
rect) or no sprite keeps the legacy full-rect drawing at scale 1; no shipped slot type is in that case. The Icon and both styles
are anchored to a point at the box centre. There are no per-item overrides and the uniform `_iconPixelScale` no longer exists.

The box centre keeps the 64x64 box inside the cell interior (frame ring of 3 units excluded) and clear of the 24 unit stack count
band: centre 63 units above the bottom in the 100 unit cells of the personal grid, container and Stash grid, 65 in the 110 unit
Stash cells and the 130 unit Inventory/Attributes equipment cells, 63 in the 125 unit Stash equipment cells and 80 in the 125 unit
Quick Slots. Equipment cells draw no count. `SlotIconBoxSizingTests` pins that every authored rect and style is 64x64, that a differently authored rect (72x72, 56x40) drives a different box, the per-item factor, the fit and that one more
factor would not fit, the box clearance, the placeholder and reserved-glyph rule and the Inventory/Attributes parity against the
real `LootDefinition` icons; `EmptyEquipmentCategoryTests` pins the same size rule for the category swap. The 139 shipped icons
range from 13x33 (Zweihander, x1) to 64x64: two icons at x1, eight at x2, six at x3, 110 at x4, six at x5 (12x7 trousers), one at
x8 (Coins) and six at x10 (6x6 gloves). Items drawn on smaller canvases therefore look larger than items drawn on 16x16 or
taller ones; evening that out is an art task, not a scaling one.

Raid player projection reads exactly addresses `0..29` through `TryGetInventorySlot`, independent
of the lower configurable occupancy limit. It emits thirty entries, including interior holes;
repeated `LootId`s remain separate even when their origins match. Each occupied entry retains its
physical quantity and exact `Dungeon` or `Player(RaidParticipantId)` origin. Origin is nullable
only for an empty or unaddressed presentation entry; the holder is never inferred as origin.

| Presentation value | Snapshot identity |
| --- | --- |
| Physical slot data, including holes | Source address and captured Inventory revision |
| Inventory context and drag payload | The same captured address/revision, copied unchanged |
| Legacy/default Town, container or Equipment values | Unaddressed `-1/-1` |

Revisions are opaque integers except reserved `-1`, matching `LootTransferRequest` validation.
`WithDisplayName` preserves all metadata. These disposable values never own inventory state.
Aggregate `TryGetLootContent` remains the read contract for total value, Quick Slot quantities,
backend/persistence and legacy feedback. It is not used to reconstruct Raid cell positions.
Town's `TownInventoryProjection` retains confirmed instances/attributes and projects each stored
`StashItem.Slot` to its exact Loadout cell, including interior holes. These Town addresses remain
separate from Raid address/revision/origin metadata. Out-of-range Town addresses make the panel
unavailable without changing stored data. Container panels preserve aggregate snapshot order and
retain `RaidInventoryProjection`, including capacity checks and appended empties.

Every occupied slot whose `LootDefinition` resolves carries an immutable equipment-tooltip
presentation built from definition-owned data. Weapons expose base damage/type, interval, range,
Stamina cost, handedness, requirements and the currently consumed legacy scaling; armor exposes
Physical Defense, Magical Defense and its direct maximum-resource bonus. The tooltip never combines
those values with character attributes, runtime statistics or equipped totals. Canonical legacy
coefficients are displayed with their matching grade, while any other valid coefficient remains a
numeric multiplier. A resolved non-equipment definition reports that it has no Equipment statistics;
an invalid weapon/armor configuration reports unavailable statistics without masquerading as a
non-equipment item. An unresolved catalog definition shows no tooltip and retains the existing slot
fallback behavior.

`RaidInventoryUI.prefab` and `StashInventory.prefab` each author exactly one non-raycast tooltip
view. Panel slots forward hover intentions through `RaidLootPanelView`; the direct Equipment slots
bind to the same screen-local view. The tooltip prefers the anchor's right side (or left side first when `_preferCenterSide` is enabled on a right-half anchor such as the Raid column, keeping tooltips opening into open center space), then the opposite horizontal side, then below and above it,
so it never covers the cell it describes, and clamps to the Canvas. Pointer exit, content replacement, screen close/disable and opening a
context menu clear it. A physical cell also dismisses its tooltip when its captured revision changes,
even if its `LootId` stays the same. This local presentation has no networking, mutation or simulation role and is
shared by Town/Raid Inventory, Equipment, Stash, Loadout and an open container panel.

The view binds an authored stable slot pool and never creates inventory cells at runtime. Normal content refreshes reuse those views. The shared personal Inventory prefab authors 30 slots, matching `LocalProfileSnapshot.MaxLoadoutSlots` in Town and the fixed physical storage length in Raid, even when Raid's occupancy limit is lower. Container projections request their source's gameplay capacity and hide the unused remainder of their authored pool. An insufficient authored pool remains an explicit error; `ContainerLootPanel.prefab` authors 38 base slots (its Raid host instance `LocalGameplayHud.prefab` overrides it with 39 authored slots covering the 30 + 9 corpse container capacity, and `EnsureSlotCount` keeps capacity safe at runtime). The personal header also displays the `SlotCount` indicator (`"{occupied} / {capacity}"` in `RaidLootPanelView.PresentSlotCount` / `ClearSlotCount`). A missing icon uses the serialized project placeholder. Legacy aggregate projections can degrade an unresolved definition to raw `LootId`, placeholder and quantity, reporting the integration error once per ID. A physical slot requires a catalog-index-to-ID mapping; an invalid physical snapshot makes that panel unavailable rather than inventing an item identity.

`PanelsRow` contains reusable sibling panels. In the shared prefab / Town tab (`SocialPlayer.prefab`), `PanelsRow` keeps its centered spread row layout; in the Raid host (`LocalGameplayHud.prefab` overrides on nested `RaidInventoryUI`), `PanelsRow` is arranged as a right-docked 592px column (3-column `EquipmentPanel` with `Necklace` at Spacer4, horizontal `QuickSlots`, and `PlayerInventoryPanel` with `RaidInventoryTitle`, `SlotCount`, `"Ordenar"`, and 6×5 grid), while `ContainerLootPanel` (39 slots) docks on the left edge when looting and `TransferFeedback` sits centered. Personal mode shows the player panel and the Equipment
panel appropriate to the bound context; Town Equipment is mutable only through its explicit local
capability. Loot mode makes occupied slots in both the player and container panels selectable at
full capacity, including empty slots and `Contenedor vacío`; empty content does not close the
screen. Shift + click on a container slot withdraws to the player, while Shift + click on a physical player slot
deposits into the open container. Drag/drop preserves those directions. While the Inventory is in
Transfer mode, cells whose definition has `CanBeTransferred == false` are dimmed but remain
draggable toward Equipment and Quick Slots. A deposit gesture with such an item sends no request and
shows `Este objeto no se puede transferir a contenedores`, the same text used when State Authority
returns `NotTransferable`. `FullStack` from a player
cell means only that selected physical slot's quantity, not the item's aggregate; from a container
it keeps the existing aggregate-stack meaning. A plain click does not transfer. These gestures do not
define authoritative sorting, moving, splitting, swapping, multiple selection or destination-hover
placement. Quick Slot assignment remains definition-based as documented below.

The container panel's “Tomar todo” button is enabled only for a valid open container with at least one visible occupied stack and no active request or batch. `RaidLootTakeAllState` copies the visible `LootId` values in order and tracks only the current local request. The presenter disables both panels and the button until that request finalizes, refreshes the replicated projections, and continues after success or rejection. It retains the last rejection feedback during the batch. New stacks are not appended, quantities remain authoritative, and close or target loss cancels unsent identities without affecting completed transfers.

Each panel owns a `RaidLootSelectionState`. Raid player selection contains its `LootId`, physical address and captured revision, so only one duplicate cell is highlighted. A new revision, missing/changed source identity or empty selected address clears it without selecting another matching item. Legacy Town/container selection remains item-based and unaddressed. Selecting one panel clears the other; close, target change and rebind clear local interactions. Selection state has no pending flag or controller reference. Slot interactivity is derived each time from loot mode, a valid current container, an occupied slot, and `!PlayerLootTransferNetworkController.HasRequestInFlight`.

## Confirmed opening, refresh and close

`LootTransferFailureReason.PlayerUnavailable` maps to the visible `Jugador no disponible` feedback and follows the same authoritative confirmation and pending-release path as every other transfer rejection.

`RaidInventoryPresenter` remains the sole owner of mode, target, subscriptions, transfer intent, watchdog and the input-suppression token. It opens loot mode only for a strictly new successful `InteractionPresentationEvent` belonging to the bound Input Authority player. The sequence baseline is captured before subscription and replaced on enable or player-object rebind, so replicated initial state and an old session cannot reopen the UI.

Opening reconstructs the target `NetworkId`, resolves the exact instance through the bound runner, requires a same-root `NetworkLootContainer` and registered `NetworkLootContainerInteractable` sharing that `NetworkObject`, and requires initialized/available state. The presenter then caches object, components and colliders. The watchdog only rechecks that instance, state and distance through cached colliders; it performs no component or global searches per frame.

Player and container `LootChangeSequence` values are the definitive Raid refresh signals, including remote transfers. Before refreshing or dispatching an Inventory action, the presenter checks the captured source address, revision, item and quantity. A stale menu is dismissed and an active drag is canceled; hidden stale buttons cannot dispatch. Refresh never updates an existing action's revision or retargets by `LootId`, and rejection never triggers automatic retry. `PlayerLootReceiver.Render` publishes one local `IInventoryReadSource.Changed` notification when it observes a new player revision; it does not modify network state. `RequestInFlightChanged` only recalculates interactivity. `TransferConfirmed` always refreshes the player; it reconciles the current container and selections only when either endpoint matches the open container. Therefore a late confirmation from A cannot alter B.

Transfer feedback is local presentation state inside the inventory screen. An Input Authority peer considers a request in flight only when Fusion reports that the RPC was sent to State Authority; local invocation alone is sufficient only on the State Authority peer. The request RPC uses `RpcHostMode.SourceIsHostPlayer`, so a local Host invocation reports the Host player as `RpcInfo.Source` and passes the same Input Authority validation as a remote Client. A failed local send shows a generic request message, while an authoritative confirmation maps its typed `LootTransferFailureReason` to a player-facing reason. Authority-side transport rejections also finalize the matching request before publishing their local feedback, so an unavailable dependency or rejected envelope cannot leave slots permanently blocked. A confirmed withdrawal into physical player Inventory retains textual success feedback: a confirmation containing only `LootId` cannot identify a destination cell, so it never pulses an arbitrary first matching physical stack. Legacy container pulses remain unchanged. New requests, close, disable and unbind clear feedback; during take-all, later successes preserve the most recent rejection until the sequence finishes. Feedback never predicts or mutates content; replicated endpoint snapshots and their `LootChangeSequence` values remain the only sources of truth.

The request identity contains source, destination, catalog index, quantity mode and sequence, plus source Inventory address/revision for a player-cell action. State Authority accepts only open-container-to-owning-player withdrawals or owning-player-to-exact-open-container deposits. It resolves the exact `NetworkLootContainer` from the supplied `NetworkId`, verifies that the other endpoint is the controller's co-located `PlayerLootReceiver`, rechecks range and reads the source amount during the simulation tick. `SingleUnit` resolves to one when the validated source still contains loot; addressed `FullStack` resolves only the selected slot after revision and identity validation. Unaddressed container `FullStack` retains its aggregate meaning. Containers are not registered as generic receivers because defeated players colocate their inventory and container under one `NetworkId`; direct component resolution prevents a deposit from targeting the defeated player's inventory.

Close is idempotent, releases one suppression token, clears mode, target, colliders, selection and any unsent take-all identities, and never rolls back gameplay. Distance, target replacement/despawn, unavailable/uninitialized state, local close (via local Tab toggle, Escape, or a new local interaction press edge `InteractPressedLocally`), session end, player despawn and HUD disable all close the screen. Closing and reopening while a request remains in flight observes the controller directly and keeps slots blocked.

## Local input boundary

`PlayerInputReader` owns one `PlayerInputActions` instance with the normal `Gameplay` map and local-only `LocalUI.ToggleInventory` and `LocalUI.CloseInventory` actions bound to Tab and Escape respectively. Tab toggles the personal or container screen; Escape only requests a close, so it never opens a closed inventory. These intentions and the local `InteractPressedLocally` edge notification are not part of `PlayerNetworkInput` or `PlayerInputButton`.

Opening the screen acquires a small owner-specific suppression token. While any token exists, `ConsumeNetworkInput` returns `default(PlayerNetworkInput)` and discrete attack/interaction buffers are discarded. Gameplay and LocalUI action maps remain under their normal component lifecycle and are not toggled by suppression.

`RaidInventoryPresenter` also owns a reversible local mutation block derived from the local
participant's authoritative `Defeated` state. Entering `Defeated` cancels take-all, closes
personal/container UI and rejects open, transfer, take-all, drop and consumable intentions.
This starts on the Results presentation, before the player chooses spectator or Return;
spectator state is not an inventory source of truth. Unbind and raid cleanup clear the block.

When `RaidInventoryPresenter` is in container looting mode (`ScreenMode.ContainerLoot`), a new local interaction press (`InteractPressedLocally`) immediately calls `Close()`. `PlayerInputReader` evaluates `wasSuppressed` before publishing `InteractPressedLocally`, preventing the closing press from being added to pending network input even if suppression is released synchronously inside the callback.

On final suppression release (transition from 1 to 0 active tokens), movement and aim are read directly from current continuous controls. Any discrete action (attack or interaction) held at the moment of release sets a rearm requirement (`_interactRequiresRelease`). Physical release of the key clears the requirement regardless of suppression state, and only a subsequent physical press edge can be transported to Fusion. The same press that closes the container cannot reopen or execute a new interaction. Chests and defeated persistent players and enemies share this exact local presentation logic through their common `NetworkLootContainer` and `NetworkLootContainerInteractable` composition.

## Town hosted mode

In Town the personal-inventory screen is a tab of the Town player menu (`TownPlayerMenuArchitecture.md`).
`TownInventoryBinder` binds with `BindTown(..., externallyHosted: true)` when a menu is wired. In that
mode the presenter does not subscribe to Tab or Escape and does not acquire the input-suppression token;
the menu owns both and drives the screen through `ShowHosted` and `HideHosted`. Raid binding and
unwired Town binding are unchanged.

## Town gem installation (TASK-283 / F4)

Only Town bindings compose `TownGemInstallSession` and the gem `ILootContextActionProvider`.
Dragging a gem onto a weapon in Inventory (Loadout) or Stash opens the screen-local confirmation;
other targets keep their normal move/merge/swap route. Equipped weapons and all Raid bindings
are excluded. Right-clicking a gem offers **Engarzar**; choosing it highlights stored weapons
with at least one free socket, including targets on subsequent Stash pages. Picking a highlighted
weapon opens `¿Engarzar {gema} en {arma}? Es permanente.` While the player is picking, the hint reads `Selecciona una pieza de equipo para engarzar la gema. Pulsa Esc para cancelar.` Cancel, Escape or screen close abandons
an unsent intention without touching ownership. A gem dropped onto a weapon with no sockets or
with all sockets full opens no confirmation and briefly shows the matching refusal of the table below (`GEM_NO_SOCKETS` or `GEM_NO_EMPTY_SOCKET`); neither item
moves or changes.

`Assets/Prefabs/UI/GemInstallConfirmation.prefab` is authored once and nested independently in
`RaidInventoryUI.prefab` and `StashInventory.prefab`. Its gem-specific view references `Modal`,
`Modal/Message`, `Modal/Confirm` and `Modal/Cancel`. Opening selects Cancel. It borrowed the visual structure of the former recovery
consent modal (removed by TASK-278), not its coordinator or behavior. The existing screen feedback channels show selection,
pending, success and refusal messages; no cells or modal hierarchy are generated at runtime.

Confirmation captures both list/slot addresses, backend weapon instance ID, gem LootId, the gem
instance ID of the exact selected unit (schema 4; a gem entry is one unit, so two gems of one
LootId stay distinguishable; [Item Instances §5](ItemInstanceArchitecture.md#5-town-gem-incrustation)),
expected revision and a new transaction ID. A confirmed install shows the socket with that same
instance ID, Origin and secondary effect. `StashTransferCoordinator.InstallGemAsync` shares the existing
application-owned exclusive queue and calls `InventoryClient.InstallGemAsync` through
`IRemoteGemInstallService` / `RemoteInventoryService`. No local `TryInstallGem` result is committed:
it is only an eligibility preview. After remote success, `LocalProfileStore.ApplyConfirmedGemInstall`
passes the returned Stash/Loadout/revision through the existing `ReconcileRemoteState` hydration
transaction, preserving unrelated aggregate fields and publishing one confirmed commit. Inventory,
weapon instance and tooltip refresh from that commit. A backend rejection leaves the local lists
and revision untouched. An unknown remote result or a failed local apply follows existing queue
reconciliation, never an automatic mutation retry.

Selection/confirmation blocks other item intentions. Pending installation blocks item inputs across
both screens and close/reopen through the shared coordinator; disposal only detaches presentation,
never cancels an already-sent irreversible request. A profile commit invalidates any unsent selection
or confirmation. Installation requires schema 3 or 4 (`ApplicationStashServiceBootstrapper.IsInstanceSchema`),
hydrated equipment, no pending Raid reservation and the captured revision; the request carries
`gemInstanceId` on schema 4. The move/order/transfer queue supports schemas 2, 3 and 4.

| Refusal | Spanish screen feedback |
| --- | --- |
| `INSTANCE_MISMATCH` | El arma ya no está disponible |
| `GEM_NOT_AVAILABLE` | La gema ya no está disponible |
| `GEM_NOT_SOCKETABLE` (a gem that is not socketable) | Esta gema no se puede engarzar. |
| `GEM_INCOMPATIBLE` | `GemSocketGuidance.Incompatible`: the pieces the gem category fits (matrix `GemSocketCompatibilityRules`), e.g. Una gema Ofensiva solo se engarza en armas, escudos y guantes. |
| `GEM_NO_SOCKETS` | `GemSocketGuidance.NoUnlockedSockets`: no unlocked sockets, who unlocks the first ones (the NPC of `GemSocketRules.TryResolveUnlockMerchant`) and that the Altar unlocks the rest |
| `GEM_NO_EMPTY_SOCKET` | `GemSocketGuidance.AllSocketsOccupied`: every unlocked socket is occupied, how to free one and whether another can be unlocked |
| `REVISION_CONFLICT` | El inventario cambió. Prepara la operación de nuevo. |
| `RESERVATION_PENDING` | Tu inventario está reservado para una Raid y no se puede modificar. Espera a que termine la Raid. |
| `INVENTORY_MIGRATION_REQUIRED` / hydration guard | Tu inventario usa una versión antigua y no admite esta operación. Avisa al equipo. (Logging in again does not migrate the inventory: the migration runs from server scripts, so the text says what happened and does not promise a fix.) |
| Other / unavailable endpoint | No se pudo engarzar la gema. Vuelve a intentarlo; si se repite, cierra y abre el inventario. |

EditMode session/request tests cover exact addresses, confirmation, free/full/absent sockets,
remote-first application, rejection invariance, shared pending locks, authoritative tooltip data
and preservation of unrelated aggregate fields. Coordinator cases preserve schema-2 behavior while
enabling schema-3 move, swap, order and transfer. PlayMode exercises the authored dialogs, drag,
context selection/cancel, Stash page addresses and Town personal-inventory lifecycle alongside the
existing Raid and inventory interaction suites. Visual scaling, actual pointer raycasts, keyboard/
controller navigation and an authenticated backend session still require manual checks.

## Runner-scoped binding and lifecycle

`LocalInputContext` is a local-only component created on the runner. It stores at most one active `PlayerInputReader`, notifies changes, and clears on shutdown. It contains no networked state, inventory knowledge, or general service registry. `FusionInputProvider` registers its serialized reader through the runner reference obtained by its existing lookup flow. Replacing that lookup is separate technical debt.

`LocalPlayerHudBinder` binds only the Input Authority player's receiver and the reader exposed by its runner context. The inventory presenter remains outside the visual screen root.

`TownInventoryBinder` is the equivalent local lifecycle owner on `SocialPlayer`. It binds only
after a valid Input Authority spawn, requires the runner join profile to match the available
`ApplicationStashContext`, observes `LocalInputContext.ReaderChanged`, creates one
`LocalLoadoutInventoryReadSource`, and symmetrically unbinds and disposes it on reader replacement,
disable, despawn or destruction. The source itself is the sole subscriber to matching
`ProfileCommitted` events; the binder never observes profile commits or refreshes the view.
The binder also creates the Town mutation endpoint and injects a narrow readiness query.
When the replicated local preparation reports `Ready`, the endpoint rejects Equip/Unequip before
calling `IPlayerLoadoutService`; Equipment remains visible. Returning to `Not Ready` restores the
capability. This presentation-composition gate is temporary and does not add Town networking
knowledge to `IPlayerLoadoutService` or `LocalProfileStore`.

- `Close` hides the screen and releases suppression while retaining binding and slot pools.
- `OnDisable` closes and unsubscribes but retains bound dependencies for a safe re-enable.
- `OnEnable` establishes a fresh interaction-sequence baseline, resubscribes and rebuilds from current snapshots without replaying old results.
- `Unbind` removes listeners before releasing suppression and clearing references, sequence state, target, selection, diagnostics and visual content.
- `OnDestroy` performs the same cleanup idempotently.

Player despawn, runner shutdown, scene unload, or reader replacement therefore cannot leave local gameplay input suppressed. A later session creates a new runner context and receives a fresh player inventory.

## Stash screen composition

The Town and Lobby Stash screen (`Assets/Prefabs/UI/StashInventory.prefab`) reuses these same
views instead of owning a parallel inventory implementation. `LobbyStashUI` drives two
`RaidLootPanelView` panels — the stash and the loadout — plus the nine Equipment
`RaidInventorySlotView`s of its nine-slot equipment panel (3-column `372×700` `EquipmentPanel` with the rectangular `114×80` `Necklace` cell at Spacer4), and it creates nothing at runtime. The panels,
their slot pools, the equipment panel, the screen's `TownStashView` and its Canvas sorting are
authored in the prefab itself.

Both screens were seeded once by a temporary Editor tool that has been removed. The prefabs are
now the only source of truth for layout and are maintained by hand in the Inspector, so a
regenerating tool can no longer overwrite manual layout work or renumber the authored slots.
Adding a slot to a pool means adding the slot instance in the prefab and appending it to the
panel's `_authoredSlots`; the code only shows, hides and drives what the prefab already contains.

`ApplicationStashContext` owns the profile services and the single `StashTransferCoordinator` for
its bound profile/service instances. `LobbyStashPresenter` borrows it through `GetTransferCoordinator`;
`TownInventoryBinder` injects that same coordinator into the personal inventory presenter. Transfers,
Take All / Leave All, equip, unequip and Town Sort share its serialized queue across screen close/reopen
and simultaneous screens. The context rebuilds only when the profile or a service instance changes.
Catalog metadata and the caller's Equipment capability are supplied per operation, so changing a
screen catalog cannot create a second queue and the context retains no UI dependencies. A transfer is first checked with the Store's dry-run
evaluators (`IPlayerLoadoutService.EvaluateTransfer*`), so one the Store would refuse, such as a move
into a full Inventory (`StashOperationResult.InventoryFull`), never reaches the backend; it then keeps
the remote-first order and reconciles the profile with the backend when a remote call fails or the
local profile cannot apply a transfer the backend accepted. Take All / Leave All are not one indivisible
batch (GD 07, section 16) but are one request and at most one write: the coordinator issues a single
`POST /character/me/inventory/transfer-all` (`IRemoteBulkTransferService`) and the backend applies the
single-transfer rules to every source stack in ascending physical-slot order, including duplicate IDs
and stacks outside the visible pool. A refused stack is skipped and later stacks are still evaluated;
the accepted ones persist in one revision-guarded write that a stale revision, a pending reservation
or a missing character rejects entirely. On success the local profile takes the returned `stash`,
`loadout` and `revision` in one commit (`LocalProfileStore.ApplyConfirmedTransferAll`), so the screen
refreshes once; when nothing moved nothing is written or committed. Bulk summaries count the per-stack
results: `Completed` are moved stacks and `Failed` are refused ones, returning `Success`, `Partial`
(some moved, some refused) or `Rejected` (none moved, with the first refusal's rule). A remote error or
undetermined result leaves the local profile unchanged and reconciles once without retry, returning
`RemoteFailed`; failed reconciliation or an unappliable backend result returns `RecoveryFailed` /
`Diverged`, preserving the original remote code/message or local rule separately from
`RECONCILIATION_FAILED`, with every source stack counted in `Failed`. Equipment changes use the same Ready gate
as the Town Inventory screen (`TownEquipmentMutationGate`, supplied by `TownStashPresenter` through
`LobbyStashPresenter.SetEquipmentGate`). Stash alone paginates over its 16 authored slots;
no slots are instantiated. Serialized previous/next buttons and a TMP page label belong to the
actual Stash prefab. D1 physical-slot persistence supersedes the TASK-218 compact exception:
`LobbyStashPresenter.MapToPresentation` indexes entries by `StashItem.Slot` and emits empty cells
for holes, never a compact occupied-item projection. Both panels retain duplicate `lootId` stacks.
Each panel's Sort button changes only its own persistent list through the transaction below;
there is no automatic Sort on open or refresh. The personal Town Inventory also exposes Sort for
that same Loadout list. `RaidInventorySlotData.WithDisplayName` preserves metadata for blank-name
fallback; Town cell addresses are tracked separately from Raid address/revision/origin metadata.

Stash pages cover physical ranges `0..15`, `16..31`, etc., not batches of occupied entries.
The extent is `max(configured capacity, highest occupied slot + 1)`, so holes and accepted overflow
remain reachable. The last page hides authored cells beyond that extent rather than inventing
capacity. Occupied cells at `slot >= capacity` use the invalid-drop highlight as an overflow marker;
this is presentation, not a capacity exemption. Refresh preserves/clamps the page; reopen resets to
page one. Page rebind/refresh dismisses tooltip/context and cancels drag. Context transfers capture
`(sourceSlot, lootId)`; cell-to-cell drag/drop captures both list/slot addresses and calls
`StashTransferCoordinator.MoveAsync` for move, total merge or swap, including within a list.
Empty targets keep their real addresses. Town split UI is the Stash screen's "Dividir" action ([Loot Interaction](LootInteractionArchitecture.md#physical-stack-split-task-281)).
In Raid, "Soltar cantidad..." and "Dividir" open the shared quantity dialog with range
`[1, selected slot quantity - 1]`. Confirming sends an addressed, revision-bound intention;
"Dividir" chooses the lowest empty physical slot and is disabled without spare occupied-slot
capacity or an empty slot. State Authority validates and commits, then confirmation refreshes
the panel with operation-specific feedback. Closing, Downed or a changed revision cancels the dialog.
Take All / Leave All still traverse the complete source inside the shared queue, never just a page.
Capacity comes from the context's Store, not a global lookup.

Owner decision: Town Inventory (Loadout) has **exactly 30 slots (`0..29`), all visible, with no
pagination and no prefab change**. Normal operations must never exceed those 30 slots. Loadout
addresses >= 30 are legacy over-capacity data, not additional gameplay slots or a UI requirement.
All accounts are test accounts: after the migration dry run, correct affected test data by moving
excess to Stash or resetting the character, not by adding overflow UI. The existing view reports
out-of-range physical extent without discarding stored entries; this defensive behavior is not an
overflow-management flow. Stash keeps its existing slot-range paging described above.

The Stash equipment panel authors the same nine slots as the Raid screen and drives them with the
same `RaidInventorySlotView.PresentEquipmentSlot`. Both panels are `TransferWithContextMenu`, so a
right click on an owned stack opens the contextual menu. Transfers preserve the captured source
slot. Equip still emits LootId, EquipmentSlot and the Stash-source flag rather than a selected stack
address; the coordinator resolves the lowest-slot matching source. `LobbyStashPresenter` preserves
that list source into the coordinator. Stash-only units can be equipped directly: the Store projects
final ownership without mutation, the coordinator moves one unit remotely then submits projected nine-slot Equipment,
and only after both successes applies one atomic local Stash-to-Equipment transaction. Displaced
units return to Loadout, including both hands and same-ID replacements. Capacity is checked against
the final occupied-slot Loadout, not the intermediate remote move. The remote pair is nontransactional:
failure or an unknown result reconciles once and stops without compensation/retry; the first move
may remain committed. Copied preflight Stash/Loadout/Equipment ownership is checked after each
successful await; drift reconciles once and stops before the next endpoint or local equip. Metadata
revision changes are allowed: production responses each save/publish `SetRemoteRevision`, separate
from the one final ownership transaction (the fake does not do this by default). The final ownership
guard and Store apply have no intervening await. Local apply failure after remote success reports
divergence or failed recovery.
Loadout-source Equip retains its existing local-first path. The menu
offers only the slots `EquipmentSlotRules` reports as compatible with that unit's category. The
view resolves the category from the `RaidInventorySlotData` already projected into the panels, so
it needs no catalog of its own. A left click on an occupied Equipment slot emits the release
intention for that exact slot. The view emits typed equip intentions with their source;
`LobbyStashPresenter` forwards them to `IPlayerLoadoutService`, which owns every rule about
ownership, compatibility and the exclusive Inventory/Stash-to-Equipment moves described in
`Docs/Architecture/LocalPlayerPersistenceArchitecture.md`.
`TownStashPresenter` instantiates the authored prefab, resolves its `TownStashView` and only shows
or hides it; it never adds components or configures the Canvas at runtime.

## Player-controlled order and Sort (TASK-218)

D1 replaces TASK-218's compact one-entry-per-ID representation, retaining its explicit-only Sort
policy. Stash and Town Loadout persist physical slots with holes and duplicate IDs. Removal leaves
a hole; reception fills the lowest matching in-capacity stack or lowest free in-capacity slot under
the [persistence rules](LocalPlayerPersistenceArchitecture.md#stash-capacity-admission). Addressed
cell moves/merges/swaps may change positions without compacting other entries. Only Sort compacts.
US-95 T11 enables authoritative Raid backpack Sort in Personal and ContainerLoot modes while keeping Raid addresses physical.
`StashDisplayOrder` is the shared Sort comparer, not a display projection: category rank Valuable, Material, Quest, Miscellaneous, Weapon,
Helmet, Armor, Gloves, Boots, Shield, Necklace, then None/unresolved/unrecognized at one last rank; display
name ordinal-ignore-case next, then raw `LootId` ordinal and original slot as the final tie-breaker.
Blank names fall back to `LootId`; missing icons do not alter a resolved category. Sort preserves
identity and amount, never merges stacks and never reorders fixed Equipment slots. Town entries
carry no Origin. The slot permutation assigns selected entries to contiguous slots `0..n-1`.

Town Sort persists through the Store, cache and backend, using the order
transaction and authenticated backend write in `LocalPlayerPersistenceArchitecture.md`, through the
same application-owned `StashTransferCoordinator` serialized queue as transfers. The Town binder
injects it with a reservation-only Sort capability (Ready remains allowed); the shared view exposes
one optional `_sortButton` and `SortRequested`. Backend write precedes local apply;
remote failure or local divergence reconciles once and stops without retry. The v2 DTO is
`{ list, slotOrder, expectedRevision }`, an exact permutation of occupied source slots, not LootIds.
Backend Sort refuses occupied count above capacity rather than compacting into overflow. A pending
Loadout reservation rejects Sort with `ReservationPending`; Ready does not block it because ownership
is unchanged. The Unity coordinator makes mutations unavailable on v1 inventories until migration;
Stash and Loadout buttons affect only their own lists.

Raid no longer seeds, reconciles or sorts a personal `LootId` display permutation. Its player panel
reads the receiver's thirty physical slots directly, preserving duplicate IDs, origins and holes.
The shared Sort control is visible and enabled in Raid (`Personal` and `ContainerLoot` modes) when the player can act and no backpack/equipment/Altar/gem operation is pending; it is disabled while Downed, extracted, or busy. Input Authority sends `(sequence, expectedRevision)` through `PlayerLootReceiver.TryRequestSort` without client prediction; State Authority validates the revision, actor state, and absence of in-flight gem-socket or active Socket Altar rituals, sorts occupied entries with `StashDisplayOrder` without merging stacks, compacts them to `0..n-1` with unit records and Raid origins in lockstep, and applies one `WriteSlots` commit only if positions changed. Socket Altar (`SocketAltarRitualRequest`) and Raid gem-socket (`RaidGemSocketRequest`) requests carry `ExpectedInventoryRevision` so a concurrent Raid Sort invalidates stale indices safely. Town's comparer, persistent Sort queue and Ready/
reservation gates remain unchanged. Container panels have no Sort button. Admission/extraction
stay aggregate at the Raid boundary; extraction placement uses fresh physical Town Loadout slots,
not Raid positions or an append to a compact Town list.

## Equipment presentation and Downed read-only (TASK-218)

Implemented (TASK-218; Host/Client validation pending): the shared Equipment slot view in Raid, Town and Stash presents the Off Hand
of a Set with a two-handed Main Hand as reserved by that same weapon: a dimmed weapon icon inside the reserved frame, never a
second copy. Its tooltip names the slot and says `Reservado por el mismo equipamiento: <name>` (the wording of Game Design
section 5.2; L8 replaces the earlier "no tooltip" rule and the cell label). It has no context action, drag source or
drop target. Local `DropPolicy` refuses drops there; State Authority continues rejecting them with
`IncompatibleHandConfiguration`. Both slots of the active Weapon Set are highlighted and both
slots of the inactive Set are dimmed, superseding the Main-Hand-only active visual described above.
The active Set's cells use the `slot_active` frame (bright interior, wired as the slot view's optional `_activeSprite`;
without it the view falls back to `slot_selected`) because the selected frame's interior equals an empty cell's and only its
1 px ring told the Sets apart. A reserved Off Hand keeps the reserved frame. Equipment cells draw no label (L8; the slot name
lives in the tooltip), and the Equipment, Stash and Attributes equipment host panels use `panel_main` like every other grid panel.
Code drives existing slot visuals and refreshes through the existing `EquipmentRevision` observation
on Set swap; no prefab rework or #335 work is included.

### Cell tooltips (L8)

User-facing weapon slot names read `Mano principal` and `Mano secundaria` everywhere a player sees them (tooltips, context
actions `Equipar en Set A / Mano principal`, the Stash, the Town statistics): `Set A` and `Set B` stay, and the `Main Hand` and `Off Hand`
identifiers, enum members and developer messages are not user copy.

Tooltip hierarchy (U5, U6): `EquipmentTooltipView` lays out an authored tooltip with a positive `_maxWidth` (380 in the Inventory and
Stash screens) as separate text elements, top to bottom, following the section order of Game Design "UI - Auditoría Funcional de
Interfaces MVP" 5.5: Title (the item name, alagard 32, Text primary `F0DEB0`), Subtitle (type, and the slot name for a Quick Slot, alagard 16,
Text secondary `CDA160`), a divider (Charcoal `divider_horizontal`, 2 units, only when sections follow), Properties (alagard 16, labels
secondary and values primary; gem effect lines are properties), Requisitos (header secondary, value primary; hidden when `Ninguno`),
Descripción (secondary) and a Valor footer (gold `FFD933`, the colour of the `Valor:` labels). 32 is twice the native size of 16, so every
size is an integer multiple of it; a long Spanish title wraps inside the cap instead of widening the box. Spacing uses the 4-unit grid:
12 units of padding, 4 between title and subtitle, 8 between sections. The view measures each element at the final inner width and
stacks them, so the box is exactly as tall as its text. The frame is the Charcoal `panel_main` (darkest interior, thin edge), never
raycast. A tooltip authored without `_maxWidth` (Merchant upgrade) keeps its fixed size and one bold text
block, and `EquipmentTooltipPresentationBuilder.Build` keeps returning the unchanged flat text for it. The Town Raid preparation panel
has no separate inspection view: hovering an equipment icon of a member card shows this same structured tooltip (a clone of the Stash
tooltip, `_maxWidth` 380, authored by `TownRaidPreparationPanelComposition`), built by `EquipmentTooltipPresentationBuilder.Build` from the
prepared `LootDefinition` alone, because prepared snapshots carry templates, not instances or confirmed attributes.

The hierarchy reads explicit structure, never the flat text: `EquipmentTooltipPresentation` carries `Details` (`EquipmentTooltipDetails`:
subtitle, ordered `EquipmentTooltipProperty(label, value)` entries with gem effect lines included, requirements, description and value) next to
the unchanged flat `Body`. `EquipmentTooltipPresentationBuilder.Build` fills both from one statistics sheet, so they cannot drift apart, and
`Body` stays the text that single-block hosts show. `RaidInventorySlotData.Create` calls it, so grid, Stash, container, equipment and Town cells
all carry the structure; the Quick Slot presenter calls it too. State tooltips (empty slot, reserved off-hand, quick slot) are built structured by
`RaidInventorySlotView`: the state text is the subtitle and a Quick Slot prefixes its name to the item type. A presentation without `Details`
(a flat-only producer) shows its flat text as the one properties block. A tooltip authored with `_maxWidth` never covers its cell: at its full width it takes the first of
right, left, below and above that holds it; when none does, it re-fits to the free width beside the cell (the roomier side first, never narrower than
200 units), wrapping narrower and growing taller; only if that fits nowhere either does it sit on the side with the most free area at the minimum
width and clamp to the canvas across that side only, so it may leave the canvas along the side it sits on. A tooltip without `_maxWidth` keeps the
legacy rule (right side, flipped left, clamped).

Equipment comparison (TASK-401): hovering an equipment piece that is not equipped (Inventory, container, corpse or Stash cell) adds a
block to the properties that names the equipped piece and its slot, or `slot vacío`, and lists only the statistics that change. Each line
carries the difference and the word `mejor` or `peor`, so colour is never the only signal; a different damage type is neither. Equipped
cells show no comparison. A weapon compares with the main hand and a shield with the off hand, of the active set in the Raid and of Set A
in Town or when no set is active; helmet, armor, gloves, boots and necklace compare with their slot. A two-handed weapon also names the
off-hand piece it would remove, and a shield names the two-handed weapon that holds its hand. An empty slot counts as zero for defenses,
maximum resources and sockets; a weapon or a shield against an empty hand lists no difference in its own values.

Each cell carries an `EquipmentStatSheet` of typed values (`EquipmentStatSheetFactory`: effective damage when the instance and confirmed
attributes are known, defenses after the upgrade level, sockets). `EquipmentComparison` compares two sheets, `EquipmentComparisonText`
writes the lines, and the screen view builds the block on hover from the equipped cells it is showing. It never parses the tooltip text,
the flat `Body` does not change, and requirements, scaling, gem effects and imbuing are shown but not compared. The equipped Raid piece is
decoded from its replicated slot record (`RaidInventorySlotData.CreateEquipped`), so its tooltip matches the same unit in the Inventory.

Equipment tooltip sockets and caps (gem UI P2): the `Ranuras` property reads `N/M (K libres)` with M the piece maximum (`GemSocketRules.MaxSockets`),
followed by `: <names>` when a gem is installed (`2/5 (1 libre: Gema de Fortaleza, vacía)`), and `0/M` for a piece without sockets. An installed gem line
shows its effect with the cap of the combined total read from the table (`+4% velocidad de ataque (máx. 40% en total)`, `GemEffectText.TryDescribeWithCap`;
only Rapidez, Agilidad, Guardián, Concentración, Estabilidad, Sanación and Recuperación have a cap), and an installed Perfecta whose socket carries a
`GemInstance` with a secondary effect adds `<gema> (secundario): <tipo>` (Town only: the Raid knows the gem LootId alone, as for the loose gem).

Loose gem tooltip (gem audit P1): a gem is no longer a "no statistics" item. `EquipmentTooltipPresentationBuilder` gives a gem definition the
subtitle `Gema convencional · <tamaño>` (Fragmento, Esquirla, Gema, Perfecta), `Gema elemental` or `Gema especial` (these two exist in one
size only), and the same properties structure as equipment: `Categoría` (Ofensiva, Defensiva or Utilidad, the label of the install preview),
`Efecto` (`GemEffectText`, values from the configured `GemEffectTable`), and, for a Perfecta whose `GemInstance` carries one, `Efecto
secundario` (the name of the secondary type, without a magnitude). An elemental gem has one property, `No se engarza: el Herrero la usa para
imbuir equipamiento.` The value footer is unchanged. `Efecto` and `Efecto secundario` appear only when the caller supplies the table or the gem
identity (`Build(definition, GemInstance, GemEffectTable)`, or the `gemEffects` argument of the instance overload with a null instance); the
builder never substitutes the baseline table.

Loose gem wiring (S4): `GemEffectTableCache.ResolveFor(definition, instance, config, logContext)` resolves the configured table for a loose
socketable gem (conventional or special, from its `GemDefinition`) as well as for equipment with an installed gem; an elemental gem or a plain
item needs no configuration, and a missing `GemEffectConfig` is still reported once, never replaced by the baseline. `RaidInventorySlotData.Create`
takes the `GemInstance` of the cell and builds a loose gem (no equipment instance) with `Build(definition, gem, gemEffects)`.
- **Town:** `LobbyStashPresenter` (Stash and Loadout panels) and the Town Inventory screen (`RaidInventoryPresenter` through
  `RaidLootPanelPresenter.Refresh` over a `TownInventoryProjection`) pass `StashItem.GemInstance` and the table, so a loose gem shows `Efecto` and, on a
  Perfecta with one, `Efecto secundario`. The panel presenter takes a `Func<LootDefinition, EquipmentInstance, GemEffectTable>` resolver.
- **Raid:** `RaidLootPanelPresenter.RefreshInventory` (backpack) and `RefreshContainer` (non-equipment cells) pass the resolver with the definition and
  no instance, so a loose gem shows `Efecto` (its type and size from the catalog index plus the configured table). It never shows `Efecto secundario`:
  the secondary effect lives in the gem's `GemInstance`, and the Raid carries gem catalog indices, never instance IDs (ItemInstanceArchitecture,
  Gem identity across the Raid). Showing it would need the instance identity on the Raid transport (a follow-up recorded there), which this change
  does not add, so a Raid Perfecta is presented like one without a secondary effect. Equipment tooltips in the Raid are unchanged (no gem effect lines).

Information removed from the cells is carried by `EquipmentTooltipPresentation` values requested on pointer enter through
`RaidInventorySlotView.TooltipRequested`; `RaidInventoryView` and `LobbyStashUI` already forward them to their `EquipmentTooltipView`.
No new tooltip system exists. A cell requests a tooltip when it is occupied or when it holds a state tooltip (`_hasStateTooltip`):

| Cell | Tooltip title | Tooltip body |
|---|---|---|
| Occupied grid or equipment cell | item name (the normal item tooltip) | item statistics; an unresolved catalog definition shows no name on the cell and no tooltip |
| Empty Equipment slot | slot name (`Casco`, `Armadura`, `Guantes`, `Botas`, `Collar`, `Set A / Mano principal`, `Set A / Mano secundaria`, `Set B / Mano principal`, `Set B / Mano secundaria`) | `Vacío` |
| Reserved Off Hand | slot name | `Reservado por el mismo equipamiento: <item name>` |
| Bound Quick Slot | item name | `Quick Slot N`, then the item tooltip body |
| Empty Quick Slot | `Quick Slot N` | `Vacío` |

`RaidInventoryView` binds the four Quick Slot views to the same tooltip handlers as the Equipment views, and the presenter passes the
item tooltip built by `EquipmentTooltipPresentationBuilder` into `PresentQuickSlot`. The Town Attributes tab equipment grid
(`TownEquipmentSlotView`) shows the icon only and has no pointer handlers or tooltip host, so it carries no tooltip yet; adding one
needs a pointer component on `TownEquipmentSlotView` and a tooltip view in `TownAttributeAssignmentView.prefab` (follow-up).

Implemented (TASK-218; Host/Client validation pending): `RaidInventoryPresenter` derives a reversible local read-only block from the
local avatar's `PlayerDownedGate.IsDowned`, distinct from the participant's `Defeated` mutation
block. Personal or container screens may stay open and visible while Downed, but entering Downed
cancels an active drag and rejects drag, drop, context menu, unequip, transfer, take-all, world drop,
Quick Slot assignment and Sort intentions. A visible reason explains that inventory is read-only
while Downed; Spanish UI wording is an implementation choice. Leaving Downed restores interactivity
without reopening. Raid binding caches the avatar's `PlayerCharacter` and compares the Downed
predicate each frame, like Equipment revision observation. A private predicate seam supports
non-networked presentation tests. Close clears local read-only presentation; reopening observes
Downed again. The existing feedback channel keeps the persistent reason ahead of late transfer
feedback until recovery or close. This is UX only: authoritative gates in `DownedAndReviveArchitecture.md` section 9
remain unchanged.

## Validation strategy

Physical-slot UI (TASK-227/#613) has parent-observed Unity compilation and focused automated passes:

| Check | Observed result |
| --- | --- |
| Fresh compilation | 0 C# errors |
| EditMode: `RaidInventorySlotDataTests`, `RaidLootSelectionStateTests` | 19 passed, 0 failed, 0 skipped; job `92d06125b0fc45ccbdecf043a3082849` |
| Full UI PlayMode: `RaidInventoryPresenterInteractionTests`, `RaidInventoryViewPlayModeTests` | 79 passed, 0 failed, 0 skipped in 13.8495613 seconds; terminal job `4a255f03db3c4fefb3c42dd57c9565c1` |

The Console had 0 errors and 0 warnings after the full UI run. Coverage includes thirty addresses,
holes and exact origins; duplicate-stack selection; immutable/default metadata; selected-slot
deposit/drop/equip metadata; stale context/drag dispatch before refresh and cancellation after
refresh; hidden pooled-button rejection; tooltip revision changes; authoritative Raid Sort with Town
persistent Sort retained; ID-only physical-cell pulse suppression with legacy container feedback;
and definition-only PlayerFirst consumption. Repeated bind/disable/enable is exercised with a real
button confirmation; one confirmation does not establish an exact delegate invocation count.
Four earlier failures were resolved by correcting the fixtures' active-Canvas lifecycle, not by a
production fix. The initial missing-metadata compile failure and an earlier initialization failure
that ran zero tests are not behavioral RED evidence.

These results verify the bounded UI unit, not full TASK-227 closure. Manual visual checks,
multi-peer RPC behavior and real Host Migration with a Host plus two Clients remain unexecuted.
Broader suites are not all green: outstanding failures concern damage fixture configuration,
endpoint word budget, a runnerless ritual
authority fixture and an old Take All test with incompatible stack expectations. Strict container
shortage logs remain unsuppressed. Previously recorded core/receiver/gear passes are separate
evidence, not new UI verification. Exact-position persistence was outside that Raid UI work unit;
Town persistence is now implemented under D1 as described above, not proven by those earlier runs.

TASK-218's explicit-Sort policy is retained under D1: current pure tests cover slot permutations,
amount invariance, duplicate stacks, holes and physical-slot receive/remove behavior. PlayMode tests
cover the panel-specific Sort buttons, reserved Off Hand behavior, both-slot active/inactive Set
visuals and the reversible Downed block.
Manual Host/Client checks cover Downed entry/recovery and Set swap on a remote client.

Pure tests cover projection order/capacity, slot fallback and tooltip data, selection reconciliation, quantity resolution, bidirectional request identity and registry composition. Input tests cover continuous restoration, discrete rearming, nested suppression and the local toggle. Play Mode view tests cover both mouse buttons, both panels, stable slot reuse, clearing, empty capacity, tooltip hover/clamping/lifecycle and direction-aware transfer feedback. Focused Single Runner tests activate occupied slots in both panels for generated chests, defeated enemies and defeated players; they also verify in-flight click blocking, authoritative capacity feedback and that a defeated-player deposit reaches its container rather than its co-located inventory. Exact Host/Client interaction confirmation, replication races, competing clients, distance, despawn and local-HUD isolation remain manual multiplayer validation because the project has no automated multi-runner harness.

The defeated-player integration reuses these contracts without adding a new
screen mode or target type. Focused Single Runner tests use the co-located
`NetworkLootContainer` and `NetworkLootContainerInteractable` from the real
player prefab to cover confirmed `ContainerLoot` opening, single-unit and full-stack transfer,
both change-sequence refreshes, the existing empty-container presentation,
distance close, despawn cleanup and shutdown suppression release.

Single Runner coverage does not prove that two peers observed the same
replicated snapshot. Host/Client checks remain manual for real client
interaction, remote refresh, competing clients, disconnect cleanup, session
restart and the defeated body's final visual transition.

## Item gestures (TASK-401)

`RaidInventorySlotView.OnPointerClick` resolves each click once through `ItemGestures.Resolve`, and every item screen reads the same result:

| Gesture | Meaning |
| --- | --- |
| Click | Select. It is also the only click that picks a gem target. |
| Right click | Always opens the contextual menu, whatever modifier is held. |
| Shift + click | Moves the full stack to the other open panel. |
| Ctrl + click | Equips, unequips or uses. |
| Alt + click | Opens the quantity selector to split the stack. |
| Drag released outside every visible panel | Drops the full stack in Raid. In Town it only shows a message; from a container it cancels. |

- Two or more modifiers do nothing, a click that ends a drag is ignored, and a read-only or empty cell emits nothing. A gesture that
  does not apply only shows a message.
- Gestures are not a second mutation path. Ctrl and Alt collect the actions of the same `ILootContextActionProvider` list as the menu
  and run one of them; Shift ends in the same request as a drag. Rejection, revision and concurrency rules are therefore the same.
- Ctrl picks its destination in `ItemShortcutActions.FindEquipOrUse`: the first enabled free slot, then the first enabled one, in the
  order Set A main hand, Set A off hand, Set B main hand, Set B off hand; a shield tries the off hands first. The menu shows the shortcut on that same entry.
- Personal actions stay available while a container is open. They are blocked while Take All runs or a transfer is in flight.
- The container menu offers `Tomar` and the equip destinations. `Tomar` carries the exact unit; equipping from a container keeps the
  existing `TryRequestContainerEquip` route, which names the definition and not the unit.
- `RaidInventorySlotView.DragReleased` is raised before `DragEnded`, so the drag payload is still valid when the view decides with
  `UiPanelBounds` that the release was outside. A margin of 24 canvas units around each panel also cancels.

The scheme, with every combination of gesture, cell and screen, is in `docs/proposal_ui_input_scheme.md`.

## Quick Slots (TASK-214)

The shared personal-inventory screen carries four authored Quick Slot views (`QuickSlot1..4` under `EquipmentPanel` in `RaidInventoryUI.prefab`, assigned to `RaidInventoryView`). They bind a definition, never a stack: dropping an Inventory slot on one (`DragSlotLocation.QuickSlot`, only from `Inventory`) or choosing "Asignar a Quick Slot N" from the context menu (`LootQuickSlotContextActionProvider`, only for Quick Slot compatible definitions) calls `QuickSlotController.TryAssign`, which moves an existing binding of the same definition to the new slot. A right click on an occupied slot opens a menu whose only entry unassigns it (`QuickSlotClearContextActionProvider`). While the screen is open, keys 1-4 assign the hovered Inventory item through the same `TryAssign`; they never use an item, because `PlayerInputReader` raises `QuickSlotPressedWhileSuppressed` instead of `QuickSlotActivated` while gameplay input is suppressed. A bound definition with no available units stays visible with a zero amount. Both Raid and Town bind a `QuickSlotController` for the inventory they show, and assignment is available in Town even while Ready, because it changes no equipment or items; it is blocked for a defeated participant (`SetGameplayMutationsBlocked`) and, Implemented (TASK-218; Host/Client validation pending),
while Downed through the separate reversible read-only block. The slot layout is provisional until the UI assets of #335 land.

## World container sizing and mirrored corpse loot UI (as built)

- **Dynamic container height (`ContainerLootPanel`)**: `RaidLootPanelView._fitHeightToSlotRows` dynamically resizes `ContainerSlotsGrid` and the panel `RectTransform` height to `ceil(slotCount / columns)` rows inside `EnsureSlotCount`, preserving authored vertical header/footer chrome so 6-slot chests and world containers shrink to fit their actual row count without dead empty space at the bottom.
- **Mirrored player-corpse left column (`CorpseEquipmentPanel` + 30-slot `ContainerLootPanel`)**:
  - `LocalGameplayHud.prefab` authors `CorpseEquipmentPanel` (a nested `EquipmentPanel.prefab` instance with the same 3-column 9-slot grid including the wide `Necklace` cell at `Spacer4`, title `"Equipamiento del cadáver"`, inactive by default; omitted from `RaidInventoryUI.prefab` so the Town spread row preserves its four original panels).
  - When opening a container with `SupportsFullPlayerInventory == true`, `RaidInventoryPresenter` activates corpse mode (`RaidInventoryView.SetContainerCorpseMode(true)`), sets `_externalLayoutManaged = true` on `ContainerLootPanel`, stacks `CorpseEquipmentPanel` (`592x414` at `(12, -8)`) above the 30-slot `ContainerLootPanel` (`592x634` at `(12, -430)` with `90x90` cells), and routes units with `EquippedSlot != EquipmentSlot.None` into `CorpseEquipmentPanel` (including two-handed off-hand reservation visuals) while keeping backpack units (`EquippedSlot.None`) and stackables in `ContainerLootPanel`.
  - Corpse equipment slots use `DragSlotLocation.Container` and `RaidLootSlotInteractionMode.Transfer`: Shift + click (or `Tomar` in the right-click menu) withdraws the exact unit to the player's backpack, dragging to `EquipmentPanel` directly equips via `TryRequestContainerEquip`, dragging from player backpack to `ContainerLootPanel` still deposits into the corpse backpack (`EquippedSlot.None`), `"Tomar todo"` drains both `CorpseEquipmentSlots` and backpack slots via `RaidLootPanelPresenter.TakeAllSlots`, and `EquipmentTooltipView._preferCenterSide` opens tooltips toward screen center.
  - Switching back to a chest or closing (`SetContainerCorpseMode(false)`) hides `CorpseEquipmentPanel`, restores the authored `660px` container geometry and `100x100` grid, and re-enables row-height fitting.
