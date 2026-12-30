# Local vision: facing cone and near radius

> **Elevation & Verticality Contract (US-94 / Doc 24):** Cross-cota line of sight, aperture partial
> vision, local dynamic sector occlusion (`0.15s`/`0.25s`) and per-cota Fog of War exploration memory
> are governed by [ElevationArchitecture.md](ElevationArchitecture.md).

## Context

The map of a top-down 2D raid is always fully visible, so entity visibility is
what limits what a player can see. Each peer hides world entities its own raid
avatar cannot see, without changing authoritative gameplay, Fusion interest,
interaction, or extraction state.

Floors and walls always render. Only entities are shown, faded, or hidden by
vision. The only in-game presentation of vision is an atmospheric fog that stays
clear inside the vision shape (see Vision fog); it softens the cone and adds
dungeon mood, but it never decides what is visible.

## Vision rule

Entities follow one of two rules, chosen per prefab on its
`EntityVisibilityPresenter`:

- **Dynamic entities** (players, enemies, projectiles, protective orbs) are seen
  when both conditions hold:
  1. They lie within `NearRadius` in any direction, or inside the cone of
     `ConeAngleDegrees` centered on the avatar's
     `PlayerMovementNetworkController.FacingDirection`. The cone has no range
     limit. During aim stance the facing already follows the aim through the
     shared facing rule. `NearRadius` is 3.5 world units, so what is around the
     avatar stays visible whichever way it faces; the cone is for distance.
  2. Nothing blocks the line of sight (see below).

  Inside the cone, a dynamic entity's opacity is also scaled by its position
  against the edge (`VisionConeRules.EdgeFactor`): full until
  `ConeEdgeSoftDegrees` (20°) before the edge, then fading to zero on it, so an
  entity turns transparent as it approaches the edge instead of popping, and
  nothing outside the cone, and so outside the fog's clear shape, shows. Inside
  the near radius, with a 360° cone, or for static objects the factor is 1; a
  cone narrower than the band shrinks the band to its half angle.
- **Static objects** (loot containers, ground loot, breakables, sanctuaries,
  scene traps, player-placed traps, dungeon light props and dungeon doors) are
  marked `_occlusionOnly`. They ignore facing and distance and are hidden only
  when the line of sight is blocked, so turning around never makes a chest in
  the same room disappear, and a torch or door behind a wall never shows through
  it. Hiding a light prop hides its sprites only; its `Light2D` keeps lighting
  the world. Wall-mounted props sample visibility on the floor in front of their
  wall (`_visibilityOffset`, e.g. the Torch variant at (0, -2)); a point inside
  the wall would be occluded by that same wall.
  `LightPropVisibilityPointTests` keeps every Catacombs light prop's point out
  of solid tiles.

The line of sight is blocked when a `Physics2D.Linecast` from the viewer to the
point hits a non-trigger collider on `ObstacleLayer` (walls, doors, obstacles),
ignoring colliders that belong to the target itself or to the viewer's avatar.
Obstacles are the only distance limit of vision. Occlusion queries live
colliders every frame, so a door or obstacle whose collider appears, moves, or
disappears at runtime blocks or unblocks vision without any cache refresh.

Dungeon door blockers are non-trigger colliders on `WorldCollision` (layer 6), the
`ObstacleLayer` used by `VisibilitySettings`. `NetworkDoor` toggles them from replicated
state, so the existing live-collider queries already handle both entity and fog occlusion.
The separate authoritative pathfinding region refresh is described in
[Dungeon doors](PlayerInteractionArchitecture.md#task-276-dungeon-doors).

`VisionConeRules` holds the pure shape math. `VisionQuery` adds occlusion with a
reusable hit buffer and no per-frame allocation.

## Transitions

Visibility changes are softened instead of switching in one frame:

- Losing sight keeps the entity fully visible for `GraceSeconds`, so small
  facing changes do not make it flicker.
- After the grace period it fades out over `FadeOutSeconds`.
- Coming into sight fades it in over `FadeInSeconds`, starting from its current
  opacity, and restarts the grace period.

`VisibilityFadeRules` holds this pure, frame-rate independent logic. All balance
values (shape, obstacle layer, and transition timings) live in the
`VisibilitySettings` ScriptableObject and reach the system through the viewer's
`VisionQuery`.

## Ownership

`LocalPlayerVisibilityBinder` is attached to each raid avatar. Only the avatar
with Input Authority that is currently assigned to its participant registers its
`LocalVisionSource` with the scene `EntityVisibilitySystem` as the single
`IVisionViewer`. When an avatar is replaced or despawned, its binder unregisters
only its own viewer. Proxies never register their vision source.

While the local player spectates after definitive defeat,
`LocalRaidSpectatorController` sets the spectated avatar's `LocalVisionSource`
as the spectated viewer, so the spectator sees exactly what that teammate sees
(using its replicated facing). The spectated viewer takes precedence over the
local viewer and is cleared when the target changes or spectating ends.

`EntityVisibilitySystem` evaluates every registered `IVisibilityTarget` in
`LateUpdate` and pushes its opacity, the fade alpha times the target's edge
factor (`IVisibilityTarget.EdgeFactor`), re-applied only when it changes:

- The target owned by the viewer's own avatar is always seen.
- Without any viewer (before spawn, during avatar replacement, or while
  spectating with no valid target) every target is hidden immediately. The
  system fails closed instead of keeping the last state.
- Newly registered targets start hidden and fade in once seen.

Teammates follow the same rule as every other dynamic entity.

## Target presentation

`EntityVisibilityPresenter` owns renderer visibility only and must list every
renderer of its entity, including equipment sprites and particle systems, so no
part leaks through walls.

- At zero opacity it sets `Renderer.forceRenderingOff`, which leaves
  `Renderer.enabled` to other presenters such as armor, weapon, and VFX.
- While partially visible, sprites fade by multiplying their own color alpha.
  Colors written by other presenters (damage flash, sanctuary states, armor
  tints) are adopted as the new base, and the base color is restored exactly
  once the entity is fully visible or hidden. Non-sprite renderers such as
  particle systems stay rendered until the fade ends.

Point-like entities use their configured visibility point. Large authored
entities may opt into sampling their collider center and inset corners;
`ExtractionSanctuary` uses this mode so seeing any meaningful part of its
footprint reveals it.

No vision result is networked and no RPC, event bus, gameplay timer, or
scene-wide per-frame lookup is introduced. Vision may be recalculated freely
because it has no simulation side effects.

## Vision fog

`VisionFogPresenter` draws a fog over the whole Gameplay world that stays clear
inside the active viewer's vision shape. It is a prototype of local presentation
only: nothing is networked, it has no gameplay side effects, and it never
decides entity visibility, which stays owned by `EntityVisibilitySystem`.

- **Shape source.** Each `LateUpdate` the presenter reads
  `EntityVisibilitySystem.TryBuildActiveQuery`, so it follows the same viewer
  as entity visibility (spectated viewer first, then the local viewer) and the
  same shape (`NearRadius`, `ConeAngleDegrees` from `VisibilitySettings`, exposed
  on `VisionQuery`, scaled locally by `VisionRadiusMultiplier` such as `0.75x` while carrying `TRE_WANDERER_EYE`, which `VisionFogPresenter` also applies to `FarFogStart`/`FarFogEnd` without mutating shared `ScriptableObject` assets). There is one source of truth for the cone.
- **Occlusion-aware clear area.** `VisionFogMask` casts a fan of rays from the
  viewer each frame: dense rays across the facing cone (`ConeRayStepDegrees`,
  long enough to leave the camera view) and sparse near-radius rays around the
  rest of the circle (`OuterRayStepDegrees`), with a paired ray at each cone
  edge (`VisionFogFanRules`). Each ray stops at
  `VisionQuery.CastOcclusion`, the same obstacle rule entity visibility uses
  (`ObstacleLayer`, no triggers, the viewer's own colliders ignored), plus an
  optional `WallRevealDepth` (0 by default, so walls are never cleared). The
  resulting polygon is drawn into a low-resolution mask render texture
  (`MaskResolutionScale` of the camera size) covering the camera view.
- **Inward-only soft edge.** The mask is blurred with a separable gaussian at
  a mip level where the blur radius (`EdgeSoftness`, world units) spans a few
  texels, which avoids banding. The fog shader only clears where the blurred
  mask is above 0.5 plus a noise threshold (`EdgeBreakup`), so the fade happens
  inside the visible polygon and erodes inward with noise; outside the polygon
  the blurred value is at most 0.5, so the fog never bleeds onto walls. The
  fog therefore stops at walls exactly where entities are hidden by
  occlusion. An `EdgeSoftness` larger than half a corridor width barely clears
  narrow corridors.
- **Cost.** About 140 raycasts per frame with the default steps, one small
  mesh update, one draw into the mask, a mip generation and two blur passes
  on a small texture, all without per-frame allocations. Only the local peer
  pays it.
- **Fail-closed.** Without a viewer the clear shape fades out over
  `ClearFadeSeconds` and the fog covers everything, matching the hidden
  entities.
- **Feel.** The viewer smooths its facing once per frame
  (`VisibilitySettings.FacingSharpness`, `VisionFacingSmoother` in
  `LocalVisionSource`), and both entity visibility and the fog cone read that
  same query facing, so an entity never appears or vanishes ahead of the fog
  sweeping over it (improvement 8, implemented). The smoother snaps instead of
  sweeping on its first step and after any frame without a query (spectator
  switch, respawn). Edges are softened by the mask blur and broken up with noise,
  fog creeps back inside the cone with distance (`FarFog*`), and faint wisps
  remain inside the clear shape (`InsideDensity`). The noise is procedural, in
  world space, drifts with `WindVelocity` and is snapped to `PixelsPerUnit` to
  match the pixel art. The noise hash avoids `sin()`, which loses GPU
  precision on large arguments and draws stripes.
- **Approved look.** A mid gray-blue mist (`FogColor` 0.38, 0.40, 0.46 at
  alpha 0.6) with large, slow noise, visible wisps inside the clear area and
  fog returning with distance (`FarFogStart` 4, `FarFogEnd` 10). Wide soft
  edges, inside wisps and distance fog keep the clear area from reading as a
  flashlight beam. These are the `VisionFogSettings` defaults.
- **Rendering.** `Grimhold/Visibility/VisionFog` is a hand-written URP unlit
  shader drawn by the 2D Renderer on a built-in quad (`VisionFog` in
  `Gameplay.unity`). It sits on the `Fog` sorting layer, above every world
  layer. Walls remain on `Default`, order 1. Characters and dungeon doors
  Y-sort on `Characters`, order 0, using the active `Renderer2D` Custom Axis
  `(0,1,0)`. Root `SortingGroup`s keep each multi-renderer raid character
  together while preserving its body, equipment and attack-VFX relative orders;
  enemy variants inherit the base group. The single-sprite TrainingDummy uses
  Pivot sorting at order 0. The door's `SortAnchor` group sits 0.6875 units above
  its base, matching the player's measured root-to-drawn-feet offset; its View
  remains on `Characters/0`, Pivot, at local Y -0.6875 so no art or collider moves.
  Player feet north of the door base draw behind it; south draw in front.
  This is player-calibrated, not universal feet sorting: unchanged enemy offsets
  (base 0, ranged 0.4375, slimes 0.5) leave north-side error bands of 0.6875,
  0.25 and 0.1875 units respectively, where enemies still draw in front.
  Damage particles keep independent
  `sortAtRoot` groups (`VFX/0` on the player, `Default/0` on enemies), preserving
  their previous world layers. Canvas UI remains independently sorted; it is
  not part of the character renderer group. The fog overlays the world layers.
  Dynamic entities are only visible inside
  the clear shape, and static occlusion-only objects outside it stay visible
  under partial fog.
- **Lights thin the fog** (improvement 2, implemented). Each frame the
  presenter reads `DungeonLightPropRegistry.Props` and passes up to
  `VisionFogLightRules.MaxLights` (16) lights to the shader as
  (position, outer radius, strength), nearest to the viewer first. A light
  counts only while it is lit and its prop is visible to the viewer
  (`DungeonLightProp.VisibilityAlpha`), so a torch behind a wall never reveals
  the room beyond it. Strength is the light's current intensity over
  `LightReferenceIntensity` (a lit torch, 1.2), times that visibility, so
  flicker and extinguished phases carry into the fog. The clear inside a light
  is full up to `LightInnerRatio` of its radius, fades out at the radius, and is
  scaled by `LightClearStrength`; without a viewer it is zero (fail-closed).
  This follows the Game Design rule that torch light is shared by every nearby
  player and reveals that someone passed through. Screen-space UI draws above it. The quad is
  moved and scaled to cover the orthographic camera in
  `RenderPipelineManager.beginCameraRendering`, after camera followers move,
  so it never lags a frame. It is one full-screen transparent draw with no
  renderer feature and no package dependency.
- **Configuration.** Art values live in the `VisionFogSettings`
  ScriptableObject, separate from the balance values in `VisibilitySettings`.
  The presenter pushes them every frame through a `MaterialPropertyBlock`, so
  they can be tuned live in Play Mode. The project renders in linear color
  space, so a dark fog looks lighter than its alpha suggests; tune
  `FogColor` alpha with that in mind.

`VisionFogRules` holds the pure presentation logic: facing smoothing, the
clear-strength fade and the camera coverage.

### Fog light reaction

The fog reacts to light, not only to the vision shape. This is presentation
only: nothing here is networked, authoritative or published on an event bus.

- **What feeds the fog.** Two sources, both capped at
  `VisionFogLightRules.MaxLights` (16, nearest to the viewer first, matching
  `MAX_FOG_LIGHTS` in the shader): the dungeon light props
  (`DungeonLightPropRegistry`, unchanged) and plain `Light2D` sources in
  `FogLightSourceRegistry`. The first registered source is
  `ParticleDrivenLight2D`, so the magic VFX lights (windup charge, release
  bursts, projectile trail, impact, fizzle) thin the fog while they glow.
- **Registry lifecycle.** It mirrors `DungeonLightPropRegistry`: a source
  registers in `OnEnable`, unregisters in `OnDisable`, and destroyed entries are
  pruned. There are no scene-wide searches and no prefab changes; a new source
  type opts in by registering its `Light2D`. Only lit, enabled point lights are
  read.
- **Tint.** Each light carries its own colour (the `Light2D.color`, converted to
  the shader's colour space by `FogLightSource.ShaderColor`) to a parallel
  `_FogLightColors` array. The shader mixes the fog colour toward the weighted
  light tints by `_LightTintStrength` and adds a small noise-modulated lit-mist
  glow scaled by `_LightTintGlow`, so fire reads warm and magic reads violet.
  `LightTintStrength` 0 gives exactly the previous look. The tinted colour is
  capped at 1.0 per channel because the project Bloom threshold is 1.05 and the
  fog must never bloom.
- **Visibility rule (Game Design Doc 24, section 5).** "No se revela
  automáticamente al atacante por ejecutar acciones o causar daño; se conserva
  el feedback del impacto recibido." A registered source counts only when its
  world position is visible to the local viewer
  (`VisionQuery.IsPointVisible(position, null, requiresCone: true)`, the rule
  dynamic entities follow), so a hidden source never moves the fog. Own actions
  start inside the viewer's near radius and pass that rule; received-hit
  feedback stays allowed. Props keep their existing `VisibilityAlpha`.
- **Configuration.** `VisionFogSettings.LightTintStrength` (default 0.6) and
  `LightTintGlow` (default 0.3). Existing defaults are unchanged; an existing
  settings asset takes these defaults until it is re-saved in the Editor.
- **Tests.** EditMode `VisionFogLightRulesTests` cover the tint slots alongside
  position and strength, hidden lights, cleared slots and the 16-light cap;
  `FogLightSourceRegistryTests` cover the registry lifecycle, that a hidden
  source contributes nothing and the `ParticleDrivenLight2D` registration. The
  look needs manual Play Mode review.

### Fog impulses

Attacks, impacts and magic also push the fog with short radial impulses: for
about 0.7 s an expanding ring thins the fog and displaces its noise. This is
presentation only, local to the viewer: nothing here is networked,
authoritative or published on an event bus, and it never advances simulation.

- **What emits.** Presentation code calls `FogImpulses.Emit(worldPosition,
  power, alwaysAllow)` once per event, never per frame:

  | Event | Call site | Power |
  | --- | --- | --- |
  | Confirmed melee impact | `MeleeImpactParticleEmitter.Emit` | 0.6 at the hit point |
  | Projectile and magic impact (character or geometry) | `ProjectileImpactParticlePresenter.PresentImpact` | 1.0 at the impact |
  | Attack and magic release | `PlayerAttackVfxPresenter.PresentAttack` (not on a resumed presentation) | 0.5 at the attack origin |
  | Received hit (not already pulsed by a confirmed melee impact) | `DamageFeedbackPresenter.TriggerFeedback` | 0.8 at the victim |

  `ProjectileVisualProfilePresenter` listens to the same impact event and adds
  no pulse of its own, so one impact gives one pulse.
- **Single sink.** `FogImpulses` holds one `IFogImpulseSink` (not a list, not a
  bus). `VisionFogPresenter` registers in `OnEnable` and unregisters in
  `OnDisable`, like `FogLightSourceRegistry`; `Unregister` only clears the same
  sink, and `Emit` is a no-op when none is registered (main menu). `Clear` is
  test-only.
- **Visibility rule (Doc 24, section 5).** `TryEnqueue` accepts an impulse only
  where the local viewer can see (`VisionQuery.IsPointVisible(position, null,
  requiresCone: true)`, the same gate as registered lights) and rejects it when
  no viewer query exists yet, so a hidden attacker or victim never moves the
  fog. There are two exceptions, both passing `alwaysAllow: true`: the local
  player's own received hit (`HasInputAuthority` on a valid `PlayerCharacter`
  object, so the "impacto recibido" feedback is kept) and the local player's
  own attack (`HasInputAuthority` of the attack presenter). A position that
  could reveal a hidden attacker is never allowed through.
- **Rules and cap.** `FogImpulseRules` is pure and allocation-free: a fixed
  store of `MaxImpulses` (8, matching `MAX_FOG_IMPULSES` in the shader) slots
  `(x, y, age, power)`; `Add` clamps power to 0..1.5 and replaces the oldest
  when full; `Advance` ages the impulses once per frame in
  `VisionFogPresenter.LateUpdate` (`Time.deltaTime`) and drops the expired;
  `Write` fills the shader array and zeroes the unused slots. The age is
  computed on the CPU, so the shader does not depend on `_Time` matching game
  time.
- **Shader.** For each live impulse the ring radius is `age * _ImpulseSpeed`
  and the envelope `power * (1 - age / _ImpulseDuration)`; a Gaussian ring of
  width `_ImpulseWidth` plus a faint inner clearing thins the fog
  (`_ImpulseClearStrength`), and the noise sample position is pushed outward by
  `_ImpulseDisplacement`. The displacement moves the two existing noise
  evaluations, so it adds no noise cost. With no live impulse, or
  `ImpulseStrength` 0, the output is unchanged.
- **Configuration.** `VisionFogSettings`: `ImpulseStrength` (0..1, default 1; 0
  disables and also scales clear and displacement), `ImpulseDuration` (0.7 s),
  `ImpulseSpeed` (9 world units/s), `ImpulseWidth` (0.7), `ImpulseDisplacement`
  (0.6) and `ImpulseClearStrength` (0.9). An existing settings asset takes
  these defaults until it is re-saved in the Editor.
- **Tests.** EditMode `FogImpulseRulesTests` (add, age, expire, the cap
  replacing the oldest, power clamp, `Write` layout and zeroed tail) and
  `FogImpulsesTests` (no-op without a sink, forwarding, register and
  unregister, `Clear`). The visibility gate in `TryEnqueue`, the hooks and the
  look need manual Play Mode review.

### Possible improvements

These are not implemented. They are listed so the prototype can grow
deliberately once the team validates the look.

1. **Smarter ray placement.** Cast extra rays toward obstacle corners
   (shadow-casting) so wall edges stay crisp at long range with fewer rays.
2. **Lights thin the fog.** Implemented; see Vision fog above.
3. **Explored memory.** Keep a persistent low-resolution texture per raid of
   the areas already seen and draw a lighter fog over them. This changes
   gameplay readability and needs a Game Design decision first.
4. **Lit fog.** Render the fog with the 2D lights (a Sprite-Lit style pass)
   so it darkens with the dungeon ambient light and brightens near torches.
   The current fog is unlit, so a light tone can look bright in a dark room.
5. **Depth-based look.** Vary `FogColor`, density and wind per dungeon floor,
   following the environmental progression by depth in the art direction.
   Implement it by swapping `VisionFogSettings` assets per floor.
6. **Accessibility and options.** A player setting to lower fog intensity or
   disable its motion, for contrast and motion sensitivity.
7. **Gameplay-driven feel.** Short presentation responses such as a
   denser, closer fog while downed, a pulse on taking damage, or a widened
   clear area during specific abilities. Each one must stay presentation-only.
8. **Fog over entity edges.** Implemented through the shared smoothed facing
   (see Feel above) and the edge factor (see Vision rule). Non-sprite renderers
   such as particle systems still switch on and off instead of fading.
9. **Layered fog.** A second, slower and larger noise layer, or a separate
   fog below the walls, for parallax depth.
10. **Retire the legacy visibility mesh.** `Assets/Art/Shaders/VisibilityMesh.shader`
   (built-in pipeline CG) and its material are leftovers from an earlier
   approach, now superseded by `VisionFogMask`; remove them once their test
   reference is checked.
11. **Validation tooling.** A debug toggle that fakes a viewer at the camera
    center, so the look can be tuned without starting a Fusion session.

## Debugging

- `LocalVisionSource` draws Scene-view gizmos: the near radius, the cone edges,
  and a fan of rays cut where obstacles block them (blocked points are marked).
  Rays that hit nothing are drawn to a visual-only length.
- In Play Mode each `EntityVisibilityPresenter` draws its state: green fully
  visible (including grace), yellow fading, red hidden.

## Limitation

This is local presentation only. A client receives every entity of its area of
interest (32 units, see `SessionLifecycleAndSpawning.md`, "Area of interest"),
including what is behind a wall, and every player at any distance. The area saves
traffic; it is not a PvP protection against a modified client.

## Validation

- EditMode `VisionConeRulesTests` cover the cone edge, the near radius behind
  the viewer, the unlimited cone range, and the facing fallback.
- EditMode `VisionConeEdgeFactorTests` cover the fade band inside the cone edge,
  the near radius, zero softness, 360° and narrow cones, and that a query never
  sees past the edge.
- EditMode `VisibilityFadeRulesTests` cover fade-in, grace, fade-out, frames
  crossing the end of grace, regaining sight mid-fade, and instant timings.
- EditMode `VisionFogRulesTests` cover facing smoothing (snapping, shortest
  arc, frame-rate independence), the clear-strength fade and camera coverage.
- EditMode `VisionFogFanRulesTests` cover the ray fan: paired cone-edge rays,
  ordering and step limits, facing shift, full and zero cones, capacity and
  short buffers.
- PlayMode `VisionOcclusionPlayModeTests` also prove `CastOcclusion` stops at a
  wall face and ignores clear rays, the viewer's own collider and triggers.
  The fog look itself requires manual Play Mode review.
- EditMode `VisibilityPrefabCoverageTests` require each hidden entity prefab to
  list every renderer it owns and to use the expected static or dynamic rule.
- Composition tests require raid avatars to include the binder with a
  `LocalVisionSource` referenced by it, and Sanctuary to opt into
  collider-based sampling.
- PlayMode `VisionOcclusionPlayModeTests` prove obstacle occlusion, self-collider
  immunity, runtime-collider blocking, the near radius, unlimited cone range,
  occlusion-only static objects, grace and fade-out with tint preservation,
  fail-closed behavior without a viewer, the viewer's own avatar staying
  visible, and spectated vision taking precedence over the local viewer.
- Host/Client validation must prove that moving a remote avatar never changes
  the local peer's revealed world.
