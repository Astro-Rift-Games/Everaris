# Raid Main HUD Architecture

## Context

The main HUD provides an always-available Raid summary for the local player and connects its quota, Sanctuary and ritual/extraction sections to the existing confirmed extraction queries. The HUD remains presentation-only: it does not own health, combat, loot, equipment, or extraction state, and it introduces no replicated fields.

The HUD is composed in the productive Raid avatar `NetworkPlayer.prefab` under the existing `LocalGameplayHud` Canvas.

## Decision and component flow

```text
Input Authority NetworkPlayer
  -> LocalPlayerHudBinder
      -> RaidHudPresenter
          -> RaidHudView
      -> RaidTeammateHudPresenter
          -> RaidTeammateHudView
      -> DungeonPressureHudPresenter
          -> DungeonPressureHudView
```

- `LocalPlayerHudBinder` remains the only local HUD binding boundary. A player without Input Authority keeps `LocalGameplayHud` inactive.
- `RaidHudPresenter` is a local `MonoBehaviour`. It caches gameplay references, reads them without side effects, performs section-level dirty checking, and owns no clock.
- `RaidHudView` contains only uGUI/TMP references and explicit presentation or clearing operations.
- `RaidTeammateHudPresenter` resolves the one frozen teammate by stable `ProfileId`, observes
  replicated participant/avatar state and performs section-local dirty checking. Its view owns only
  visibility, text and fill rendering.
- `RaidMainHud` is a non-interactive visual root and a sibling of `RaidInventoryScreen`. It now frames only the vitals block (Health, Mana, Stamina; the defeated indicator sits just above the frame). The presenter and view remain on `LocalGameplayHud`, outside the visual root they control; the view's quota, Sanctuary, ritual/extraction and expedition-progress references point into `RaidRightPanel` (see Layout).
- `RaidDuoHud` (the teammate HUD root, shown and hidden by `RaidTeammateHudView`) is authored inactive, so it is never visible before a teammate is presented.
- `RaidCooldownHud` is a bottom-centered visual root on the same Canvas. `RaidHudPresenter` resolves the active weapon's `LootDefinition` from `PlayerWeaponEquipmentNetworkController` and uses its `Icon` (falling back to `WorldSprite`); a dark radial image and a compact decimal-seconds label render replicated cooldown progress. The seconds text is formatted with `CultureInfo.InvariantCulture`, so the machine locale never changes the decimal separator. `RaidHudView` also owns a distinct, empty `AttackText` label instead of sharing the cooldown seconds label.

No additional Canvas, HUD prefab, global manager, service locator, event bus, or per-frame component search is used.

## Active-health screen damage (TASK-253)

`LocalPlayerScreenDamagePresenter` is bound/unbound by `LocalPlayerHudBinder` on the local
HUD only. `PlayerScreenDamageSource` validates the spawned Input Authority object before
reading Health/MaxHealth and suppresses feedback while Downed or dead. It never mutates
simulation, sends RPCs or derives a second health cap. Rebind and temporary source loss
start a silent damage baseline; maximum-health changes are not treated as impacts.

`ScreenDamageFeedbackState` smoothly maps health below 70% to spray severity. Heartbeat
modulation begins below 40% and accelerates toward zero health; confirmed observed health
loss adds a 0.05s attack / 0.2s release flash. Its clock uses unscaled presentation time.
`ScreenDamageConfig` owns the editable thresholds, severity curve, timing and tint.

`ScreenDamageView` crossfades adjacent stages of the translucent pixel spray v05
on two non-raycast Images, at the first sibling of `LocalGameplayHud`, behind all HUD content.
Thirteen 320x180 RGBA stages retain the transparent center and alpha capped at 88/255;
Point sampling, no mipmaps/compression and FullRect sprite meshes preserve their footprint.
The v05 perimeter reaches every viewport edge and corner with faint pigment; only the
inward spray boundary feathers to transparency. The v04 outer alpha feather was removed
because it produced a visible inset gap in gameplay. The source Aseprite file is retained
beside the PNGs. No circular URP Vignette is added and
TASK-254's Downed Volume remains independently owned.

The independent `ScreenDamageOptionsView` adds a local intensity slider to SettingsPanel,
without changing audio control bindings. Zero disables all spray, heartbeat and hit flash;
the scalar is persisted in PlayerPrefs, not replicated or stored in shared configuration.

Below the agony threshold (20% by default), `ScreenDamageFeedbackState.PeripheralWeight`
smoothly introduces scene-sampling blur and chromatic separation, independently of hit flashes.
The same accessibility scalar attenuates these effects; zero clears them immediately.
`ScreenDamageCameraEffect` is authored on `Gameplay Camera` with a serialized material template
that retains the shader in builds. It owns a private runtime material and a lease scoped to
the bound local presenter; stale teardown cannot clear another owner's presentation.

`ScreenDamageRendererFeature` extends URP 17.5's `FullScreenPassRendererFeature` on Renderer2D.
It enqueues only for a Game camera with a live camera-local lease, after postprocessing and
before the Screen Space Overlay HUD. It fetches the completed scene color, including transparent
sprites, through `_BlitTexture`, not `_CameraOpaqueTexture`. It restores the shared feature's
material reference after enqueueing and never changes the scene Volume or Downed effect.
No custom legacy render pass or render-pipeline compatibility mode is required.

The shader uses a rectangular peripheral mask, preserves a central 60% region, and excludes
the bound avatar and mouse viewport positions with aspect-correct clear radii. Exclusions are
updated when the exact camera renders, after camera follow/shake. UVs follow URP's blit convention;
an extra platform Y flip would incorrectly mirror those protection zones. Sample offsets are
bounded in render-target pixels, so Pixel Perfect upscaling requires final visual calibration.
Source loss, death, Downed, disable, unbind and destruction release the runtime material.

GPU EditMode checks cover scene sampling, protected pixels, actual Renderer2D execution,
owner-scoped material isolation and exact baseline restoration after clear. Actual Host/Client,
camera-offset/cursor playtesting, migration and player-facing visual calibration remain manual;
automated rendering/lifecycle checks are not multiplayer or visual acceptance.

## Sources of truth

| HUD section | Source |
| --- | --- |
| Current health | `CharacterBase.Health` |
| Maximum health | `CharacterBase.MaxHealth` |
| Defeat | `!CharacterBase.IsAlive` |
| Teammate identity | immutable `RaidInitialAffiliationSnapshot` from the frozen `RaidLaunchParticipant` roster |
| Teammate current health | current teammate avatar `PlayerCharacter.Health` |
| Teammate maximum health | current teammate avatar `PlayerCharacter.MaxHealth` |
| Teammate defeat | teammate `NetworkRaidParticipant.State == Defeated` |
| Current Stamina and Exhaustion | `PlayerStaminaNetworkController` replicated state |
| Maximum Stamina | `PlayerStaminaNetworkController.TryGetMaximumStamina` from the admitted attributes |
| Current and maximum Mana | `PlayerManaNetworkController.CurrentMana` / `TryGetMaximumMana`, read only while `IsInitialized` |
| Attack availability and cooldown | `PlayerCombatNetworkController.TryGetPrimaryAttackStatus` |
| Crossbow load state and reload progress | `PlayerCombatNetworkController.TryGetPrimaryReloadPresentation` |
| Active weapon icon | `PlayerWeaponEquipmentNetworkController` -> `LootDefinition.Icon` / `WorldSprite` |
| Loot value inside the inventory screen | `LootInventoryValueCalculator.TryCalculate` over the inventory source's loot content, in `RaidInventoryPresenter` |
| Extraction countdown | local `PlayerExtractionController.TryGetProgress` |
| Individual quota and expedition progress | local `PlayerExtractionProgressController.TryGetSnapshot`; bar fraction through `ExpeditionProgressMath` |
| Sanctuary assignment and ritual | runner `ExtractionSanctuaryAssignmentService`, `EntityRegistry`, `IExtractionSanctuary` |
| Dungeon Pressure timer and phase | `DungeonPressureController` on the match controller resolved through `NetworkSpawnManager.MatchController` |

`CharacterBase.MaxHealth` exposes the effective maximum as read-only, locally derived data; it is
not a second networked health value. The base implementation used by NPCs returns the maximum
authored on their prefab. `PlayerCharacter` overrides that projection and derives the value from
the `CharacterAttributeState` frozen on its linked `NetworkRaidParticipant`. A temporarily
unresolved participant link uses the authored player-prefab value only as a non-cached fallback,
so Host Migration reference fixup can later resolve and cache the admitted value. The HUD consumes
this same effective maximum and never derives or stores another health cap.

## Duo teammate projection

`RaidInitialAffiliationSnapshot` remains an immutable projection of the frozen launch roster. It
resolves the local profile's only teammate by `RaidTeamId` equality and a distinct `ProfileId`;
the numeric team value has no ordering or indexing meaning. `ProfileId` is retained as the logical
identity used to re-resolve a runtime participant. `RaidParticipantId` remains Raid-generation
identity and is not promoted to durable identity.

`NetworkSpawnManager.TryGetRaidInitialAffiliations` is the current public boundary for projecting
its private `RaidLaunchContext`. `LocalPlayerHudBinder` obtains a fresh snapshot once per bind and
Raid generation, then passes the snapshot to `RaidTeammateHudPresenter`; the presenter has no
dependency on the spawning service and creates no participant registry.

The presenter resolves the matching `NetworkRaidParticipant` from the runner's existing
PlayerObjects and replicated objects. A reusable buffer is used only while a reference is absent or
invalid. The cached avatar is invalidated whenever `CurrentAvatarId` changes, the object becomes
invalid, or the runner/generation changes. An unresolved known Duo member displays
`Compañero: — / —` and is retried during the normal presentation update; no RPC, scene search,
network polling or event-based state copy is introduced.

While an avatar is current, the presenter reads its replicated `Health` and derived `MaxHealth`
directly. A `Defeated` participant displays zero Health from that terminal participant state; the
lootable corpse is never a Health source. If a participant is `Extracted` after its avatar becomes
unavailable, the last displayed Health pair may remain as a local presentation cache. That cache is
not authoritative or replicated and is cleared by unbind, runner replacement or generation change.
`Aborted` and other unavailable-avatar cases display the placeholder.

## Combat evaluation and authority

`PrimaryAttackStatus` is a small immutable presentation value containing availability, total cooldown duration, and remaining cooldown time.

`PlayerCombatNetworkController` owns one private, side-effect-free evaluation of the stable primary-attack prerequisites: valid runner and dependencies, attack enabled, living character, and expired or unstarted cooldown. Both authoritative execution in `FixedUpdateNetwork` and `TryGetPrimaryAttackStatus` use that evaluation. Input edges and aim direction stay in the execution flow and are not reported as persistent availability.

The State Authority check remains in the execution flow. It is deliberately absent from the read query so the Input Authority player can inspect replicated state. The query neither executes an attack nor changes `TickTimer`, and no new `[Networked]` state exists for the HUD.

The presenter obtains normalized cooldown fill from the reported duration and remaining time. Duration at or below zero, negative inputs, `NaN`, and infinity produce zero; otherwise the ratio is clamped to `[0, 1]`. The presenter never advances a local cooldown clock. The cooldown image uses uGUI radial fill and remains at its authored scale. An authoritative cooldown rejection pulses the local icon once; it does not modify the timer or show global text.

For a weapon with a load state, `WeaponReloadPresentation` projects the replicated `WeaponReloadState` of the active main hand (TASK-401). The attack text at the foot of the weapon icon reads `Cargada`, `Descargada` or `Recargando`, and stays empty for every other weapon. While reloading, the radial fill and the seconds show the reload instead of the Shot Interval. `Cargada` comes only from the replicated state, never from an expired deadline, so a cancelled reload reads `Descargada`. No `[Networked]` state is added.

## Active weapon resolution

The HUD receives the same `PlayerWeaponEquipmentNetworkController` already bound for the
local avatar. It observes the replicated active slot, resolves that slot's catalog identity and
then the local static `LootDefinition`; no RPC or HUD-specific networked value is involved. No
active weapon or an unresolved identity clears the icon. A changed
active slot replaces the icon without changing combat or equipment state.

## Inventory summary and value recovery

The always-visible HUD shows no inventory summary. The former `Inventario: n / m` text was removed by product decision: `RaidHudView` has no inventory label, `RaidHudPresenter` no longer reads `PlayerLootReceiver` (its `Bind` overloads lost that parameter), and neither `RaidMainHud` nor `LocalGameplayHud` contains an `InventoryText` object. Inventory occupancy and the complete loot value belong to the `RaidInventoryScreen`, and the pickup toast (`LootHudPresenter`) keeps its own economic text. Both use `SellValuePerUnit`; `ExtractionValuePerUnit` is never shown as currency.

`RaidInventoryPresenter` computes the complete value with `LootInventoryValueCalculator.TryCalculate` over the inventory source's loot content when it refreshes the player panel. A failed complete-value read displays `Valor: —`, keeps only the value refresh pending, and retries on subsequent presentation updates without rebuilding slots, using a timer, coroutine, or inventory subtotal. One diagnostic is emitted per failed episode. Once a complete read succeeds, the presenter stops recalculating until the inventory source `Revision` changes.

## Dirty checking

Health/defeat, Stamina/Exhaustion, Mana, attack/cooldown, quota, expedition progress, assigned Sanctuary and ritual/extraction status maintain independent observed state. The presenter writes a section only when its visible state changes. The Stamina section reads the networked owner without advancing regeneration or consumption; an unresolved participant source clears only that section. The Mana section follows the same rule through `RefreshManaSection`; an invalid or uninitialized Mana controller clears only Mana. The view additionally avoids assigning identical TMP text, fill, scale, active-state, or root-state values.

The teammate section independently dirty-checks its visible mode, Health and maximum. It follows
the existing presentation `Update` pattern and never advances simulation state.

Attack status may be queried each presentation frame so enablement, defeat, and timer expiry are observed. Loot value is not recalculated each frame after a successful read.

## Lifecycle

`OnEnable` before binding is valid and has no effect. Bind starts from an idempotent unbind, clears placeholders, caches the current sources, and requests initial reads.

`Unbind`, Fusion despawn, destroy, and session replacement remove the `LocalInputContext.ReaderChanged` listener, clear cached dependencies, feedback and late-resolution state, clear the presenter/view, and deactivate `LocalGameplayHud`. Disabling `RaidHudPresenter` itself clears visual observations and baselines but keeps its sources so re-enable can rebuild without a second binder subscription. Re-enable performs a fresh bind only for a valid player with Input Authority. Defeat keeps the persistent HUD visible but immediately clears transient combat feedback.

The teammate presenter participates in the same binder lifecycle. Its `Unbind` clears participant,
avatar, logical identity, generation and extracted-Health cache so no projection can survive into a
second Raid. Host Migration and rebind reuse the existing participant/avatar lifecycle; this HUD
does not implement reconnection or recovery.

## Extraction presentation

The former single extraction label is split into three independent text sections plus one progress indicator, each with its own dirty check and its own clear operation:

| Section | `RaidHudView` member | Content |
| --- | --- | --- |
| Quota | `QuotaText` | `Progreso: n / m`, or the persistent `Cuota completada` |
| Expedition progress | `ProgressRoot`, `ProgressFill`, `ProgressPercentText` | Individual progress bar and whole percentage |
| Sanctuary | `SanctuaryText` | `Santuario asignado` while a valid assignment resolves |
| Ritual/extraction status | `ExtractionText` | Terminal, countdown, cancellation and ritual status (priority below) |

A missing or invalid source clears only its own section. `Cuota completada` is persistent: it is the quota section's state whenever `IsQuotaComplete` is true, with no transient confirmation duration and no competition with the Sanctuary text. The only remaining presentation-time feedback is the extraction cancellation message (`_cancellationFeedbackDuration`, unscaled).

The ritual/extraction status keeps one explicit priority: terminal `Extracted`, active extraction countdown, existing cancellation feedback, completed ritual, in-progress ritual, cancelled ritual, and finally the unavailable placeholder. The expedition progress fraction is clamped and floored by `ExpeditionProgressMath`, so 199/200 never shows 100%; a non-positive quota hides the indicator. Progress is individual (MVP): no text or projection speaks of team progress.

`LocalPlayerHudBinder` passes the local `PlayerExtractionController` into `RaidHudPresenter`. The presenter baseline observes the first valid `ExtractionCountdownSnapshot`, so joining during an active countdown or after completion does not emit a false transition. This countdown contract was renamed from `ExtractionProgressSnapshot` when individual quota progress was introduced, so the latter can exclusively describe that progress. A valid `InProgress` snapshot displays the sanitized remaining duration, `InProgress -> None` displays one cancellation message for the configured presentation duration, and `Extracted` displays a persistent terminal label. An invalid or unavailable read clears the observation baseline and shows the unavailable placeholder without fabricating a cancellation or completion.

The HUD adds no team progress projection. `ExtractionProgressSnapshot` is presented as the local individual quota text and expedition progress bar, while assignment and ritual text are derived from the runner-scoped assignment service, registry and Sanctuary snapshot. Pickups and inventory economic text use `SellValuePerUnit`; `ExtractionValuePerUnit` is never displayed as currency.

The extraction HUD section never writes player state, calls an extraction command, or uses a parallel local countdown. The local HUD remains available after `Extracted`; authoritative interaction, damage and loot protocols continue to enforce the existing terminal restrictions.

The extraction binding includes nullable presentation sources for individual progress,
Sanctuary assignment and the runner registry. `LocalPlayerHudBinder` resolves the assignment
service and registry once per binding, but their absence is section-local and cannot disable
the health, combat, inventory, interaction or menu HUD. `RaidHudPresenter.Bind` accepts all
three extraction sources as nullable and evaluates them independently.

`RaidHudPresenter.OnDisable` clears visual output, feedback and observation baselines while
retaining bound references. `OnEnable` rebuilds from the current confirmed state and starts
fresh baselines. `Unbind` and `OnDestroy` remove references and presentation state. A source
that becomes invalid clears only its own baseline, so recovery cannot replay historical quota
feedback or cancellation transitions.

The world Sanctuary presentation is not local assignment state. Its presenter resolves
`Runner.LocalPlayer` and the current `PlayerObject` on every update, derives the current
`EntityId`, and discards private ownership immediately if that context disappears or changes.
No Sanctuary uses `HasInputAuthority`, static identity, scene lookup or a parallel assignment
cache. `ExtractionSanctuaryPresenter` is the exclusive state-visual owner of the Sanctuary's
Off and OnOverlay renderers; the co-located `ExtractionZone` contributes only interaction geometry
and contains no renderer or fallback logic. Both sprites remain untinted white: Off is opaque,
and `SanctuaryActivationVisual` controls OnOverlay alpha (0 outside ritual, progress × soft pulse
during ritual, 1 when completed). See [Extraction Architecture](ExtractionArchitecture.md#ritual-presentation-boundary).

The local minimap is a separate `RaidMinimapPresenter`/`RaidMinimapView` section
bound by `LocalPlayerHudBinder` and composed as the first child of `RaidRightPanel`; `RaidHudPresenter` retains responsibility only for textual HUD
content and the expedition progress bar. Each Raid scene declares its own map with exactly one
`RaidSceneMinimap`, which references that scene's generated `MinimapLayout` asset and the root that
holds its `Floor`, `Walls` and `Obstacles` Tilemaps (for example the `Dungeon_Graybox` instance in
`Gameplay.unity`, or the plain `Dungeon_Graybox` root in `CatacombsMap.unity`).
Catacombs declares `Assets/Data/Minimap/CatacombsMinimapLayout.asset`; Gameplay retains its separate
`Assets/Data/Minimap/DungeonGrayboxMinimapLayout.asset`. Catacombs' generated snapshot covers
291×205 cells, 18,762 floor cells, 212 art batches and four textures (~22.6 MB on disk);
actual Host/Client minimap performance remains a manual acceptance check.
Discovery is declaration-based and already supports multiple Raid scenes; the legacy Gameplay
constants are compatibility/test entry points, not an exclusive scene selector.
`MinimapLayoutGenerator` finds every scene
that contains a `RaidSceneMinimap` and derives one immutable layout per scene from those saved Tilemaps,
including their overrides, world placement,
cell size, occupancy, original tile sprites/UVs/tints/transforms, ordered texture batches bound to
embedded 2x2-averaged copies of the source atlases, and a per-scene versioned dependency hash.
On every bind, `RaidMinimapPresenter` resolves the single active `RaidSceneMinimap` once
(`RaidSceneMinimap.TryResolveLoaded`) and configures the graphic with that layout. The layout serialized
on the HUD prefab is only an editor preview. A loaded scene with zero, several or an empty declaration
makes the minimap configuration invalid and logs an error. It never falls back to another map's layout.
`RaidMinimapGraphic` renders that averaged tile art at reduced scale as
north-up uGUI geometry inside a `RectMask2D`, with a centered local marker and a private Sanctuary marker. It
adds no Canvas, camera, RenderTexture, networked property, RPC, event bus or gameplay timer. A
changed map, scene declaration or imported art dependency regenerates that scene's layout through the permanent editor generator;
the prebuild hook verifies/regenerates every declared scene and fails the build on invalid sources. Only the
generated assets are saved, leaving other dirty assets untouched. Adding a new Raid map requires
one `RaidSceneMinimap` that points to a new layout asset and to the map's Tilemap root; the generator fills the asset. No hand-drawn/static PNG or
runtime Tilemap watcher is retained. The generated pivot is already in scene-world coordinates;
the presenter applies no additional origin offset, keeping the fixed player marker aligned with
the actual placement of the loaded map without per-frame scene lookup or applying scene overrides to the prefab.
Only the local player and its assigned extraction are shown; the latter appears after quota
completion and assignment, before ritual completion, and never reveals another team's assignment.

The map uses `_uiUnitsPerWorldUnit` in local RectTransform units at the Canvas reference
resolution. `MinimapProjection` computes the inverse background translation and the edge
intersection for external Sanctuary positions. Its result uses mathematical angles (`0` east,
`90` north, `180` west, `-90` south); `RaidMinimapView` alone applies the serialized arrow
correction. Zero player/Sanctuary displacement is valid and remains centered.
The view snaps the background's screen pivot to physical pixels after projection, accounting
for viewport placement and Canvas scaling. This prevents movement-dependent Point-filter
sampling changes at reduced scale; its translation error is bounded by half a physical pixel
per axis and does not change the Canvas-wide pixel-perfect setting or the centered player marker.

`RaidMinimapPresenter.LateUpdate` validates the current runner and PlayerObject, projects the
background, reads confirmed extraction, resolves or revalidates only the local assignment, reads
the current ritual snapshot and presents either the interior icon or exterior arrow. Extraction
completion hides only the Sanctuary marker; defeat and extraction leave the minimap visible while
the PlayerObject remains valid. Disable, despawn, replacement, shutdown and re-enable clear
visuals and cached references without replaying historical transitions.

## Layout

Positions below are authored in prefabs and guarded by EditMode layout tests; none has been validated visually in the Game view or Play Mode.

- **Right panel.** `RaidRightPanel` in `LocalGameplayHud.prefab` is a top-right column (`VerticalLayoutGroup`, 240 wide) with four children in order: `RaidMinimap` (240x260; the ornate `Frame` sprite shared with the blocks is drawn over the clipped viewport, with a static gold "Mapa" `Title` and a static `N` `Compass` above it, both outside the viewport; no zone or map name exists in the project data, so the title is static, and the map stays north-up with no zoom, help or other controls), `ObjectivesBlock` ("Objetivos de expedición": quota text, then the expedition progress bar and percentage), `SanctuaryBlock` ("Santuario") and `RitualBlock` ("Estado del ritual"). Block headers and the minimap title are centered, gold, 18 pt in the pixel font. Expedition progress is individual, not team.
- **Bottom row.** The weapon cooldown (`RaidCooldownHud`) and the Q and E ability slots (`RaidAbilityHud`) form one even row of 72x72 slots (8 px gaps) at the bottom center, in the order weapon, Q, E. The ability slots reuse the weapon slot frame style. `ActionBarFrame` (a non-interactive sliced `UI_0` image, 256x96, first among the bottom-row siblings so it draws behind them) is a dark container enclosing the three slots with an even 12 px padding. Each slot has a `KeyBadge` (dark plate) with a `Key` label at its top-left corner: the weapon slot shows `RaidWeaponSlotKeyLabel.Label` (`LMB`), the ability slots `TownAbilitySlotKeyLabels` (`Q`, `E`). Both label sources are constants guarded by EditMode tests against the real Input Actions (`Gameplay/PrimaryAttack` = `<Mouse>/leftButton`; `AbilitySlot1/2`); the weapon label is static text in `RaidCooldownHud.prefab`. Cooldown seconds and key labels use the `alagard SDF Outline` material (outline plus underlay shadow) so they stay readable over icons. State visuals (ready, cooldown, preparing, executing, insufficient resource) are unchanged. The bar has only three slots: no Quick Slots, no item counts and no hotbar.
- **Vitals block.** `RaidMainHud` is a 512x128 modular frame anchored bottom-center (24 px bottom margin). Fixed 112x112 holders sit at the two ends; Health and Mana retain independent 72x72 empty/fill sprites with centered 80x80 frames (`Filled`, Vertical, Bottom). The 96x96 Health ring presents Downed reserve or confirmed revive progress; the 96x96 Mana ring presents Stamina. Confirmed revive takes visual priority over reserve without changing their gameplay state. The existing 256x96 action-bar container and three 72x72 weapon/Q/E slots occupy the central gap (row center 88 px from the bottom). Numeric Health/Mana values remain inside their orbs; the connector Stamina value and obsolete connector ornaments are hidden. Sprite colours are authored, so Images use white tint, Point filtering and 16 PPU. The legacy outer rectangle and holder backing Images are disabled; circular geometry stays fixed. Teammate and right-panel placement remain unchanged.
- **Quick Slots (TASK-214).** `RaidQuickSlotHud` is a provisional bottom-right row of four 56x56 slots authored under the `LocalGameplayHud` instance in `NetworkPlayer.prefab`, so it does not alter `LocalGameplayHud.prefab` or the bottom action bar. Each `RaidQuickSlotHudSlotView` shows the bound definition's icon, the units available in the Raid Inventory summed across stacks, the key (`1`-`4`) and an unavailable overlay (no units or Downed). `RaidQuickSlotHudPresenter` is bound by `LocalPlayerHudBinder` together with a `QuickSlotController`; a shortcut press calls `PlayerConsumableNetworkController.TryRequestConsume`, the same authoritative path as the Inventory, and rejections surface through a short message. `PlayerInputReader.QuickSlotActivated` is raised only while gameplay input is not suppressed, so it never fires with the Inventory or a menu open. Final art and position wait for the US-40 UI assets (#335). Weapon sets A/B still have no HUD indicator.

## Downed and revive HUD (`RaidDownedHudPresenter` / `RaidDownedHudView`, TASK-215)

`RaidDownedHud` is authored under the `LocalGameplayHud` instance in `NetworkPlayer.prefab` (no new Canvas) and is bound by `LocalPlayerHudBinder` with the local `PlayerCharacter` and the `RaidTeammateHudPresenter`. It is presentation-only and adds no HUD-owned state; the only new replicated data is the outcome record of `PlayerDownedRecoveryNetworkController` (`DownedAndReviveArchitecture.md` section 7).

| Element | Source |
| --- | --- |
| Downed state and reserve ring (drain, paused while recovering) | `IsDowned`, `DownedHealth`, `InitialDownedHealth`, `HasValidSession` |
| Revive progress, Downed side | own `PlayerDownedRecoveryNetworkController.TryGetProgress` |
| Revive progress, reviver side | the Duo teammate's controller (`RaidTeammateHudPresenter.TryGetTeammateCharacter`), only while its `ReviverId` is the local avatar |
| Ally Downed and "in range" hint | teammate `IsDowned`; local distance against `ReviveRange` (no side effects, no rule duplication) |
| Interruption and completion notices | `LastOutcomeSequence` edge, kind and reason; reviver side also requires `LastOutcomeReviverId` to be the local avatar |

Pure rules live in `DownedRecoveryFeedbackRules` (clamped progress/reserve, Spanish messages) and `DownedRecoveryOutcomeTracker` (silent first sample or backwards sequence, so late join, rebind, restore and Host Migration never replay an old outcome). The modular status Images use Radial360 fillAmount with unit local scale. Explicit optional reserve/revive ring roots share the Health-orb position; confirmed revive takes visual priority and ending it restores a still-active reserve ring. Reserve/state text, ally hints and outcome notices remain independent. Legacy non-Filled bars retain their scale-X behavior; expedition progress is unchanged. The revive panel's linear bar (`_reviveBarFill`, `ReviveFill`) follows the same progress as the ring (TASK-236 fix: it had been left inactive and unassigned, so its track showed empty). Notices expire on the unscaled clock. Cues: a pulse of the Downed panel on entry, and optional 2D clips for entering Downed, interruption and completion played through `AudioManager`; no clip assets exist yet, so they are silent until assigned on the presenter. The hint reuses no interaction prompt: `InteractionPromptMetadata` on the avatar is shared with its corpse loot container, so the revive wording lives in this HUD instead. The slot for Self-revive and Accelerated Resolution is intentionally absent (out of scope).

## Dungeon Pressure HUD

`DungeonPressureHudPresenter` is bound by `LocalPlayerHudBinder` with `Bind(NetworkRunner, NetworkSpawnManager)` and unbound with the rest of the HUD. It resolves the `DungeonPressureController` through `NetworkSpawnManager.MatchController` and revalidates it against the bound runner; there is no `FindObjectOfType` or scene scan. A missing runner, spawn manager, match controller or controller shows the unavailable timer `--:--` and clears only this section; a runner that stops running unbinds the presenter. It dirty-checks seconds and phase, adds no networked state and owns no clock. The timer and phase texts use the HUD pixel font (alagard) with the outline material so the phase colour stays readable.

## Interaction prompt

The local interaction prompt uses the format `[F] action`, built by `InteractionPromptText.Format` and shown by `InteractionHudPresenter` (`TownRaidPreparationView` uses the same helper). A blank action falls back to `Interactuar`. `InteractionPromptText.KeyLabel` is a constant, not a runtime read of the binding; an EditMode test (`InteractionPromptTextTests`) compares it with the keyboard path of the real `Gameplay/Interact` action (`<Keyboard>/f`) in `PlayerInputActions.inputactions`, so it cannot drift silently. There is a single Interact action; per-action keys are not implemented because they would need input and design decisions. The prompt (`InteractionPrompt` in `LocalGameplayHud.prefab`) is a framed 320x44 strip (the block frame sprite) with its text as a child, centered above the action bar and the ability messages; `InteractionHudPresenter` toggles the strip (`_promptRoot`) and writes the child text (`_promptText`).

## Raid Pause & Defeat Overlay (`RaidMenuPresenter` / `RaidMenuView`)

`RaidMenuPresenter` and `RaidMenuView` manage the local pause and defeat UI overlay on `LocalGameplayHud`.

**Controls screen.** The `Controles` button opens `ControlsPanel.prefab` (`ControlsPanelView`), a read-only list shared with the Town Options
tab. It replaces the fixed help lines of the menu and has the same availability as `Configuración`; closing the menu closes it, and it never
pauses the game. `ControlsReference` builds the rows: keys come from the bindings in `PlayerInputActions.inputactions` through
`InputBindingLabels`, and item gestures from `ItemGestures`. A new action must be added to `ControlsReference`:
`ControlsReferenceTests.EveryAction_ShowsItsCurrentBinding` fails until it is. Rebinding keys is out of scope.
While the participant is `Raiding`, `LocalPlayerHudBinder` owns that composition only when the
linked participant has local Input Authority and identifies this Input Authority avatar through
`CurrentAvatarId`. A link that has not resolved its participant yet leaves the HUD unbound and is
retried during `Render`; only the direct-development composition without a link falls back to the
avatar's Input Authority.

After the local participant becomes `Defeated`, terminal HUD ownership remains with that
`NetworkRaidParticipant`. The avatar can have no Input Authority and the participant can have no
`CurrentAvatarId`, while the same local composition remains bound long enough to present the result
and role-appropriate actions. A remote defeated participant never activates local HUD. This presentation rule
does not restore movement, combat, interaction, loot or consumable input and does not make the body
controllable again. The minimap retains its existing presentation behavior. The spectator controller
may retarget `LocalCameraController`, but never rebinds HUD or authority to the observed avatar.

- **Input Suppression**: Opening the menu acquires a local gameplay input suppression token (`PlayerInputReader.AcquireGameplayInputSuppression`), preventing player movement and attack actions while navigating the menu overlay.
- **Pause State (Living Player)**: Activated by pressing `Escape` / `Cancel` action (`MenuToggleRequested`). Displays basic control bindings and allows resuming gameplay or abandoning the raid.
- **Defeat State (Defeated Player)**: The participant's authoritative `Defeated` state retains input suppression. A Client result offers `Observar` and `Volver al pueblo`; a Host enters spectator automatically and reaches the same Results (`Volver`) from the menu once its result is accepted. There is no Cancel Raid action: a living Host sees the same Abandon action (with the standard two-step confirmation) as any participant, then the loss Results, and leaves by pressing `Volver`, which hands the Host role to a remaining participant (see [Host Migration Recovery](HostMigrationRecoveryArchitecture.md#voluntary-host-exit-handoff)) or, when none is left, uses the closure Return. The remaining participants see `{Nombre} salió. {Nuevo} es el nuevo Host.` (`HostHandoffAnnouncement`, shown by `RaidDownedHudPresenter` for a serialized duration, 5 s by default). Character health is only the direct-development fallback when no participant exists.
- **Session Abandonment and Return**: A living player preserves the existing authoritative abandonment contract. The first Abandon press only opens an explicit confirmation (`RaidMenuView.PresentAbandonConfirmation`) that states the loss: "Perderás todo tu equipamiento e inventario; quedarán en tu cadáver. Pulsá Abandonar otra vez para confirmar o Reanudar para cancelar." (FIX-53). If the authoritative corpse generation fails, the request is rejected and `RaidMenuView.PresentAbandonFailure` shows "No se pudo abandonar: no se pudo generar tu cadáver. Seguís en la incursión con tu equipamiento." The participant stays `Raiding` with nothing lost and may retry only after the failed attempt was fully compensated (`PlayerCorpseGenerationRetryRule`; see [Loot Interaction](LootInteractionArchitecture.md)); otherwise the failure is terminal for that body. A defeated Client sends one `NetworkRaidParticipant.RequestReturn()` intent; State Authority records the generation-scoped Controlled Return before setting `IsReturnAuthorized`. Views never shut down runners or load scenes directly.


## Ability HUD (`RaidAbilityHudPresenter` / `RaidAbilityHudView`)

The two universal ability slots (Q / E) are projected by `RaidAbilityHud`, a bottom-centered root beside `RaidCooldownHud` on `LocalGameplayHud`. It is presentation-only: no `[Networked]` field, no RPC and no simulation input are added, and it reflects **confirmed** state only.

```text
LocalPlayerHudBinder
  -> RaidAbilityHudPresenter.Bind(PlayerAbilityRuntimeNetworkController,
                                  PlayerManaNetworkController, PlayerStaminaNetworkController)
      -> RaidAbilityHudView -> RaidAbilityHudSlotView x2
```

**Sources of truth.**

| Element | Source |
| --- | --- |
| Slot empty / prepared, icon, key label | `TryGetSlot` -> `AbilityDefinition.Icon`; `TownAbilitySlotKeyLabels` |
| Preparing / Executing | `AbilityExecutionSnapshot.Phase` from `TryGetExecutionSnapshot` |
| Cooldown fill and seconds | `IsOnCooldown`, `GetRemainingCooldownSeconds`, total from `AbilityDefinition.CooldownSeconds` |
| Insufficient resource | `PlayerManaNetworkController.CurrentMana` / `PlayerStaminaNetworkController.CurrentStamina` against `AbilityDefinition.Cost`; an unknown balance is never flagged |

`RaidAbilityHudModelBuilder` is the pure, Fusion-free projection from slot facts to `RaidAbilityHudSlotModel` (Empty, Ready, OnCooldown, Preparing, Executing plus the insufficient-resource flag). Cooldown fill is the normalized remaining time and is zero for an invalid total; seconds are rounded up to tenths like the weapon cooldown. The presenter reads through the internal `IRaidAbilityHudSource` seam (adapter `RaidAbilityHudControllerSource`), which exists only so the lifecycle is testable without a runner.

**Binding and baseline rule.** `Bind` always calls `Unbind` first, subscribes `ActivationRejected` / `ExecutionInterrupted` (raised only on the owning Input Authority peer) and owns one `AbilityFeedbackTracker` per slot. On bind and on every re-enable it calls `Baseline` with the *current* confirmed `(Sequence, Phase)`; when the runtime is unconfirmed it resets the tracker so the next sample is adopted silently. Restore, Host Migration, rebind and reactivation therefore never replay a start cue for an execution that was already running. `OnDisable` unsubscribes, clears observed state and empties the view; `OnEnable` resubscribes once.

**Cues.**

- A `Started` edge from a *confirmed* new sequence plays the started cue. This is the only success cue.
- A rejection shows a short Spanish message keyed by `AbilityActivationFailure` (cooldown, insufficient resource, requirements, already executing, behaviour/plan rejected, aim unavailable, generic otherwise) with a brief red flash and shake. It never touches the trackers, so a rejection can never look like a started execution.
- An interruption (every stop except completion and participation teardown, per `AbilityFeedbackPolicy`) shows a short "Interrumpida" message.
- Messages expire on the presenter's unscaled clock; the HUD owns no gameplay clock.

World VFX and audio for abilities are not part of this HUD.

## Known limitations and open decisions

- Enemy health bars are not in the HUD (needs a design decision).
- Level and XP are not shown in Raid.
- No universal Raid timer: the Game Design says it is not universal; only the Dungeon Pressure timer exists.
- Progress is individual (MVP). Whether and how a team progress is shown is undecided.
- Expedition progress is a horizontal bar; the concept image shows a ring, which would need a dedicated sprite.
- Weapon sets A/B have no HUD indicator, and the Quick Slot row layout is provisional until it is validated in the Game view.
- Modular HUD art is integrated for testing; final artistic approval and real multi-process Host/Client, late-join and Host Migration validation remain pending.
- `InteractionPromptText` still uses a fixed `F`; only the controls screen reads the real binding.
- Layout and visuals of the rework (right panel, bottom row, vitals, prompt position) are pending validation in the Game view and Play Mode.

## Alternatives not selected

- A loot-value calculator or projection object would duplicate existing public behavior and add no variation point.
- A HUD-specific timer would compete with Fusion's replicated `TickTimer`.
- A separate label catalog would duplicate values already exposed by the gameplay sources.
- A second binder, Canvas, HUD prefab, or global presentation manager would duplicate the established local-player composition.

## Validation strategy

EditMode tests cover the Dungeon Pressure binding and `--:--` fallback (`DungeonPressureHudPresenterTests`), the right panel composition (`RaidRightPanelPrefabTests`), the bottom row and vitals geometry (`RaidBottomBarLayoutTests`), removal of dead labels (`RaidMainHudPrefabCleanupTests`), the prompt key label against the real binding (`InteractionPromptTextTests`), equipped-weapon icon resolution and clearing, safe cooldown normalization, extraction snapshot mapping, one-shot cancellation presentation, missing-source placeholders, and duplicate view writes.

PlayMode tests use the existing Single Runner style to cover prefab composition, serialized references, initial and clear values, unresolved participant links, local and remote ownership, equipped-icon changes, combat status during and after cooldown, read-only combat queries, loot-value failure and recovery, bind/disable/re-enable cleanup, listener uniqueness, and local participant defeat without hiding the HUD after avatar authority is removed.

Teammate HUD EditMode coverage includes frozen Solo/Duo resolution, ambiguous membership,
sanitization, terminal/cache projections and dirty writes. Single Runner PlayMode covers prefab
composition, local teammate resolution, Health observation, placeholder/lifecycle behavior and
terminal defeat. It does not prove Host/Client isolation, disconnect handling or Host Migration.

Manual validation remains necessary for:

- real Host/Client isolation and observed replication of health and cooldown;
- teammate placeholder while the participant/avatar is absent and re-resolution when an already
  supported lifecycle such as Host Migration/rebind materializes the same `ProfileId`;
- complete session restart;
- layout, anchors, contrast, radial fill, target resolutions, and coexistence of the right panel, bottom row and interaction prompt (the bottom bar and vitals block were observed in a local Play Mode preview harness with sample data, never in a real match);
- defeat, loot collection/transfer, equipped weapon icons, local extraction countdown/cancellation/completion, and extracted-player presentation in the actual game flow.

## Confirmed local feedback (TASK 220)

`RaidStatusFeedbackView` is an authored child surface referenced by `RaidHudPresenter`.
Both previous/next arrows request the opposite of the currently confirmed Weapon Set through
`PlayerInputReader.TryRequestWeaponSet`, preserving the existing input transport and authoritative
validation. The A/B indicator never changes on click. Initial binding and re-enabling baseline the
confirmed set without sound or pulse; only a subsequent confirmed change triggers them.

`LocalPlayerHudBinder` injects the avatar's existing Empower, Purification and Immobilization owners,
Movement controller and Consumable controller through serialized references. Status icons read the
actual confirmed effect timers, including refresh/expiry, and do not invent presentation durations.
The Movement controller's confirmed `SprintRejectedSequence` is baselined on bind and highlights the
existing Stamina fill on a subsequent insufficient-sprint rejection.

The status surface owns the central notice root/text and a configurable three-second default lifetime.
Confirmed consumption successes and specific rejection results go there; Quick Slot local validation
also uses the same surface. Binding/unbinding clears transients and removes owned subscriptions.
Prefab wiring, authored icon art/audio, runtime visual checks and multiplayer verification remain
separate from deterministic feedback-state tests.
