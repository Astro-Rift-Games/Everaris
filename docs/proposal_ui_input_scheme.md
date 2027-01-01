# Proposal: one input scheme for every inventory screen

Date: 2026-12-31. Branch: `New-Testing`. Work item: TASK-401 (HacknPlan 1078).

Status: the scheme was approved by the owner in chat. The rules marked **[detail]** were chosen while writing this document and can still be changed. Nothing here has been checked on screen yet. Game Design has not been edited (see "Game Design points to update").

## Problem

The same input does different things depending on the screen. The clearest case is the right click: it opens a menu in the personal Inventory, moves the whole stack when a container is open, clears a Quick Slot, and appears to do nothing on the Equipment of the Stash screen.

## Survey of the current inputs

Read from source. All item interaction goes through `RaidInventorySlotView`; no modifier key is read anywhere.

| Screen and cell | Left click | Right click | Drag | Keys |
| --- | --- | --- | --- | --- |
| Raid, personal: Inventory | Nothing | Menu: drop, split, use, equip, Quick Slot | To Equipment or a Quick Slot | 1–4 do nothing while open |
| Raid, personal: Equipment | Nothing | Menu: unequip | To Inventory | – |
| Raid, container open: Inventory | Nothing | **Deposits the stack** | To the container, Equipment or a Quick Slot | – |
| Raid, container open: container and corpse | Nothing | **Takes the stack or unit** | To Inventory or Equipment | – |
| Raid, container open: Equipment | Nothing | **Nothing** (read-only) | Target only | – |
| Town, Inventory tab: Inventory | Picks the target while installing a gem | Menu: equip, install gem, Quick Slot | To Equipment, a Quick Slot or another cell | – |
| Town, Inventory tab: Equipment | Nothing | Menu: unequip | To Inventory | – |
| Quick Slot cell, Raid and Town | Nothing | **Clears the slot** | Target only | – |
| Town, Stash screen: Stash and Inventory | Picks the target while installing a gem | Menu: move all, split, equip, install gem | Between both lists, or to Equipment | – |
| Town, Stash screen: Equipment | Nothing | **Appears to do nothing** (the menu event has no subscriber) | To Inventory | – |
| Merchant, Blacksmith, Abilities, Trainer, Guild, Raid preparation | Standard buttons | Nothing | – | – |

`Escape` closes the open screen, and closes a gem dialog first. The screens in the last row have no item cells with gestures, so this proposal does not change them.

## Scheme

One gesture always means one action. If the action does not apply to an interactive cell, a short message says why and nothing else happens.

| Gesture | Action |
| --- | --- |
| Click | Select. Picks the target while installing a gem |
| Right click | Open the menu with every action for that item |
| Drag | Move to an exact place. Released outside the panels: drop the full stack on the ground |
| Shift + click | Move to the other open panel |
| Ctrl + click | Equip, unequip or use |
| Alt + click | Split, with the existing quantity selector |
| Cursor over the item + 1–4 | Assign it to that Quick Slot. It never uses the item |

Menu entries show the matching shortcut, so the menu teaches the scheme.

## Result per screen

"Message" means that nothing happens except the notice.

| Cell | Right click | Shift | Ctrl | Alt | Drag outside | 1–4 |
| --- | --- | --- | --- | --- | --- | --- |
| Raid Inventory, no container | Menu | Message | Equip or use | Split | Drop | Assign |
| Raid Inventory, container open | Menu, plus "Depositar" | Deposit | Equip or use | Split | Drop | Assign |
| Raid container and corpse | Menu: take, equip | Take | Equip from the container | Message | Cancel | Message |
| Raid Equipment | Menu: unequip | Message | Unequip | Message | Message | Message |
| Town Inventory tab | Menu | Message | Equip | Message | Message | Assign |
| Town Equipment | Menu: unequip | Message | Unequip | Message | Message | Message |
| Quick Slot | Menu: clear | Message | Message | Message | – | – |
| Stash screen: Stash and Inventory | Menu | Move to the other list | Equip | Split | Message | Not available |
| Stash screen: Equipment | Menu: unequip | Message | Unequip | Message | Message | Not available |

Town has no Split in its Inventory tab, no ground and no item use today. The Stash screen has no Quick Slots. This proposal does not add them.

## Rules

- **No new way to change items.** Every gesture ends in the request that the menu or the drag already sends, with the same rejections, address and revision checks. State Authority still decides.
- **Two or more modifiers do nothing.** A drag released over its own cell is not a click. **[detail]**
- **Read-only cells stay silent**, as today: a Downed player, a request in flight, or "Tomar todo" running. **[detail]**
- **Ctrl on a weapon or shield** uses the first compatible free slot: Set A main hand, Set A off hand, Set B main hand, Set B off hand. A shield tries the off hands first. If all are taken it uses the first one the menu allows, which replaces that piece. In Raid, an occupied armor slot already rejects a new piece, so the player must unequip first. **[detail]**
- **Ctrl on an item that is equippable** equips it; otherwise it uses it. **[detail]**
- **Ctrl on a container item** sends the same request as dragging it to Equipment. That request carries the item type and not the exact unit, so with two units of the same type the server chooses. This limit exists today.
- **Outside** means away from every visible panel plus a small margin, so releasing on a border or in the gap between two panels cancels the drag. It is measured from the panel rectangles and not from what the cursor hits.
- **Dropping part of a stack**: split it first, or use "Soltar cantidad..." in the menu.
- **An item already in a Quick Slot** must be removed from it first; the current message is kept.
- **1–4 use the existing key bindings**, and are ignored while the quantity selector is open.

## Cost for the player

Taking or depositing changes from right click to Shift + click. It is the only habit that breaks. "Tomar todo" does not change, and the container menu offers "Tomar" and "Depositar" with their shortcut.

## Game Design points to update

These need the owner's decision; no document was edited.

1. *UI – Auditoría Funcional* §5.5 defines drag as the direct interaction and a contextual quick action as the alternative. It does not name keys. The scheme fits it and could be written there.
2. *16* says that assigning an item that already has a Quick Slot moves it to the new one. The code does the opposite and requires removing it first, citing Doc 14 §12.1 (TASK-230). This proposal keeps the code as it is.

## Out of scope

New sprites, icons or layouts; gamepad and touch; key rebinding; Split in the Town Inventory tab; Quick Slots on the Stash screen; reordering cells in Raid; and an exact unit address for equipping from a container.
