# Player Movement Architecture

> **Elevation & Verticality Contract (US-94 / Doc 24):** Vertical states (`Grounded`, `Climbing`,
> `Falling`, `Landing`), per-cota collision filtering (`ElevationSurfaceCollider`), structural stairs,
> landing slowdowns and knockback-induced falls are governed by
> [ElevationArchitecture.md](ElevationArchitecture.md).

## Facing update

`PlayerMovementNetworkController` resolves facing in `FixedUpdateNetwork` after
`Kinematic2DMovementMotor` has applied the current tick displacement. A finite movement
direction above the minimum magnitude supplies the default facing. Cursor direction may
override that movement-facing only while `PrimaryAttack` or `Interact` is present in the
same input tick, while `SecondaryAction` is accepted as shield defense by
`PlayerShieldDefenseNetworkController.CanDefend`, or while `SecondaryAction` is accepted as an
aim stance (see Aim stance). `SecondaryAction` without a defendable shield or an aim-stance weapon
is not a contextual action. Without one, cursor movement does not rotate the character.

For a contextual action, the final player transform is the canonical cursor-aim origin.
`PlayerAimMath` rejects non-finite vectors and directions whose squared magnitude is below
`0.0001f`. Invalid contextual cursor direction falls back to valid movement direction;
if neither direction is valid, the prior `FacingDirection` is preserved. World position
`(0, 0)` remains valid whenever its direction from the final player position is usable.

`FacingDirection` is the networked orientation state that follows the contextual rules above.
The cursor aim is a separate continuous `[Networked]` value, `AimDirection` (see below); no
other cursor-facing state is replicated.
The configured initial facing is normalized with `Vector2.down` as the final fallback.

`PlayerMovementNetworkController` uses `DefaultExecutionOrder(-10)` and
`PlayerCombatNetworkController` uses `DefaultExecutionOrder(-9)`, so Fusion simulates
movement, final position and facing before combat reads it in the same tick. Input
Authority predicts this calculation; State Authority supplies the final replicated
state observed by proxies.

An idle input without `PrimaryAttack`, `Interact`, an accepted defense or an accepted aim stance
preserves facing regardless of the transported cursor position. This removes the previous
ambiguity around a cursor at global `(0, 0)` without adding another input field.

## Aim direction

`AimDirection` is a `[Networked]` normalized `Vector2`: the continuous cursor aim, independent of
locomotion and of the contextual `FacingDirection`. Ranged weapons shoot along it and
`FreeAim`/`AimStance` weapons render along it (see Player Combat Architecture); melee keeps
`FacingDirection`. It is written in the same simulation step as `FacingDirection`, after the motor
has applied the displacement, from the final player position, only while the gameplay phase is
active, input exists and the player is alive.

`PlayerAimMath.ResolveAimDirection` has one rule: a zero `AimWorldPosition` is the "no aim"
sentinel (suppressed input or no camera) and keeps the previous aim, and a cursor that gives no
usable direction from the player position (non-finite, or below the `0.0001f` squared-magnitude
threshold) keeps it too. Any other cursor replaces it. Unlike the contextual facing rule, the aim
therefore treats a cursor at exactly world `(0, 0)` as no aim.

Initialization is restore-safe: a fresh State Authority spawn sets `AimDirection` to the initial
`FacingDirection`, and a spawn restored by `HostMigrationRestoreUtility.IsRestoreSpawn` leaves it
untouched. Like every networked field of the avatar it is restored by `NetworkObject.CopyStateFrom`.

## Aim stance

`IsAimStance` (`NetworkBool`) and `AimStanceStartTick` (`int`, `-1` while none) are `[Networked]`
and replicate the stance to proxies through simulation, never through presentation-only input.
`PlayerAimStanceRules.IsAccepted` accepts the stance only when all of these hold in the tick:

- `SecondaryAction` is held in the input.
- The equipped Main Hand weapon allows it: `AimMode` is `AimStance` and the weapon is two-handed
  (`PlayerAimStanceRules.WeaponAllows`).
- The gameplay phase is active, the player is alive and not Downed.
- No shield is active. A two-handed weapon blocks the Off Hand, so this is a guard, not a competing mode.

An accepted stance is a contextual facing intent exactly like an accepted shield defense: it is passed
to `ResolveFacingDirection(..., isDefenseAccepted, isAimStanceAccepted)`, so the cursor overrides the
locomotion facing for as long as it is held and every peer derives the same facing. Shield defense and
its facing are unchanged.

`AimStanceStartTick` is set to the current tick on the transition into the stance, kept while it is
held and reset on leaving (`AimStanceDraw.NextStartTick`). `AimStanceDraw.IsFullyDrawn` compares the
tick with the start tick plus the weapon's draw time, rounded up to ticks like a release deadline;
combat reads it once at attack acceptance to choose the aimed release delay. Both fields initialize only
when `!IsRestoreSpawn` and are restored by `CopyStateFrom`, so a Host Migration resumes the same drawn state.

Aiming changes no movement speed: the stance does not enter `ResolveVoluntarySpeed`, sprint or the
motor, and the player keeps moving at the same speed while it is held.

Presentation only: `PlayerAnimatorView` may present a different body bucket than `FacingDirection`
for a `FreeAim` weapon (hybrid free arc); that choice is not simulated and does not change
`FacingDirection`.

## Forced displacement

`PlayerMovementNetworkController` exposes a minimal hook for an ability to move the avatar along a fixed
direction at a fixed speed. It is not a general Dash: it owns no duration, input, cooldown or presentation.

- **Ownership:** State Authority only, forward simulation only. `TryBeginForcedDisplacement(direction, speed)`
  rejects a zero or non-finite direction, a non-positive or non-finite speed, a call without State Authority
  or outside forward simulation, and a call while a displacement is already active. `EndForcedDisplacement()`
  is idempotent. The caller (the ability runtime) owns the duration and ends the displacement explicitly, so
  movement keeps no second clock.
- **State:** `ForcedDirection` (unit `Vector2`), `ForcedSpeed` and `ForcedActive` are `[Networked]`, written by
  State Authority and restored by `CopyStateFrom`. They are not initialized in `Spawned()`, and nothing in
  the hook depends on tick values, so a Host Migration restore keeps the displacement until its owner ends it.
- **Tick behaviour:** while active, voluntary input displacement is zero (voluntary and forced movement are
  different events), the tick-derived knockback step still adds, and `direction * speed * DeltaTime` is summed into the
  single displacement passed to `Kinematic2DMovementMotor.Move`. Collision is the motor's, unchanged.
- **Results:** `LastAppliedDisplacement` is what the motor actually applied in the last tick.
  `WasForcedDisplacementBlocked` is true when the avatar advanced less than the forced step along the forced
  direction (beyond `0.0001f`); sliding along a surface counts as blocked. Both are local to the simulating
  peer and not replicated.
- **Downed and death:** the displacement ends automatically on the tick the character is dead or Downed.
- **Pure rules:** `ForcedDisplacementMath` (validation, step, blocked detection, continuation) is
  allocation-free and covered by EditMode tests.

## 1. Propósito

Este documento define la arquitectura v1 del movimiento sincronizado de jugadores para Project Grimhold.

El objetivo es implementar movimiento 2D top-down compatible con Photon Fusion, predicción y resimulación, manteniendo separadas las responsabilidades de entrada, transporte de red, simulación, colisiones, configuración y presentación.

La arquitectura debe ser suficientemente simple para la primera versión, pero conservar límites estables que permitan incorporar nuevas mecánicas sin reemplazar el flujo completo.

La decisión principal es:

- `PlayerInputReader` captura la intención local mediante Unity Input System.
- `FusionInputProvider` entrega esa intención a Fusion como `PlayerNetworkInput`.
- `NetworkPlayerMovementController` consume el input durante `FixedUpdateNetwork`.
- `Kinematic2DMovementMotor` aplica el desplazamiento y resuelve colisiones.
- State Authority determina el resultado autoritativo.
- Input Authority puede ejecutar la misma simulación de forma predicha.
- `NetworkTransform`, si se incorpora al prefab, replica e interpola la transformación simulada.
- `PlayerMovementPresenter` observa el estado producido y actualiza únicamente la representación visual.

---

## 2. Alcance de v1

La primera implementación debe cumplir estos criterios:

1. Recibir una intención de movimiento.
2. Limitar la intención a una magnitud válida.
3. Aplicar una velocidad configurable.
4. Resolver colisiones contra el mundo.
5. Separar movimiento y representación visual.
6. Permitir impedir el movimiento de forma controlada.
7. Sincronizar el resultado entre jugadores conectados.
8. Mantener predicción local para el jugador con Input Authority.
9. Ser compatible con resimulación de Fusion.

Quedan fuera de alcance para v1:

- Colisiones entre jugadores.
- Dash.
- Knockback (implementado posteriormente según Doc 18 §6; véase §20.6).
- Sprint.
- Aceleración o inercia.
- Buffs y debuffs de velocidad.
- Superficies especiales.
- Movimiento por habilidades.
- Root motion.
- Un Event Bus general.
- Un pipeline genérico de modificadores.
- Una máquina de estados completa de locomoción.
- Un sistema genérico de controladores intercambiables.

Estos elementos se consideran puntos de extensión, no requisitos de la primera implementación.

---

## 3. Estado actual confirmado del repositorio

Hechos verificados en el proyecto:

- Unity: `6000.6.8f1`, según `ProjectSettings/ProjectVersion.txt`.
- Photon Fusion: `2.1.1 Stable 2177`, según `Assets/Photon/Fusion/build_info.txt`.
- Unity Input System: `1.20.1`, según `Packages/manifest.json`.
- `NetworkProjectConfig.fusion` se encuentra en `Assets/Photon/Fusion/Resources/NetworkProjectConfig.fusion`.
- `PhysicsForecast` está deshabilitado.
- Lag Compensation está deshabilitado.
- La sesión usa `GameMode.AutoHostOrClient`.
- `FusionSessionLauncher` crea el `NetworkRunner` en runtime.
- `NetworkRunner.ProvideInput` está habilitado.
- El launcher registra `FusionInputProvider` y `NetworkPlayerSpawner` como callbacks.
- `NetworkPlayerSpawner` crea jugadores solamente desde host/servidor.
- El jugador que se conecta recibe Input Authority mediante `runner.Spawn(..., player)`.
- El objeto creado se registra mediante `runner.SetPlayerObject`.

Flujo actual de entrada:

```text
Unity Input System
    → PlayerInputReader
    → FusionInputProvider.OnInput
    → PlayerNetworkInput
    → Fusion input buffer
```

El asset `PlayerInputActions.inputactions` define actualmente:

- Action Map: `Gameplay`.
- Acción: `Move`.
- Tipo: `Vector2`.
- Bindings: WASD.

`PlayerNetworkInput` contiene actualmente:

- `MoveDirection`.
- `AimWorldPosition`.
- `Buttons`.

`PlayerInputReader` actualiza `MoveDirection`. No se confirmó todavía una lectura efectiva de look, fire o interact desde el asset de Input System actual.

El prefab `Assets/Prefabs/NetworkPlayer.prefab` contiene:

- `NetworkObject` en la raíz.
- Un hijo visual `Body`.
- `SpriteRenderer` en el hijo visual.

El prefab todavía no contiene:

- `NetworkTransform`.
- `Rigidbody2D`.
- `Collider2D`.
- Controlador de movimiento.
- Motor de colisiones.
- Presenter de movimiento.

`NetworkTransform` está disponible en la instalación actual de Fusion.

`NetworkRigidbody2D` no fue encontrado entre los tipos instalados en el proyecto. Esto describe el estado del repositorio actual y no implica que el componente no exista en addons u otras distribuciones de Fusion.

`ProjectSettings/TagManager.asset` no define todavía layers específicas para mundo, jugadores u obstáculos de movimiento.

---

## 4. Objetivos arquitectónicos

La arquitectura debe:

- Mantener desacoplada la lectura de dispositivos respecto del movimiento.
- Mantener Fusion fuera del motor de colisiones.
- Ejecutar la simulación dentro del ciclo de ticks de Fusion.
- Conservar una única fuente autoritativa para la posición.
- Evitar sincronizar valores que puedan derivarse.
- Permitir configurar el movimiento sin modificar código.
- Mantener la presentación como consumidora de estado.
- Evitar efectos irreversibles dentro de la simulación predicha.
- Evitar dependencias globales.
- Permitir reemplazar la resolución física sin rehacer input o presentación.
- Permitir incorporar desplazamientos externos sin reemplazar el motor base.
- Permitir incorporar restricciones de movimiento sin convertir la UI local en autoridad de gameplay.

La arquitectura no intenta impedir cualquier refactor futuro. Busca que los cambios futuros se concentren en el componente responsable y no se propaguen por toda la cadena.

---

## 5. Principios de diseño

### 5.1 Simulación tick-driven

El movimiento se calcula desde `FixedUpdateNetwork`.

No se mueve al jugador desde:

- `Update`.
- `LateUpdate`.
- Callbacks de Input System.
- Eventos C# de movimiento continuo.
- RPCs enviados cada frame.

### 5.2 Estado autoritativo y predicción

State Authority determina el resultado autoritativo.

Input Authority provee la intención y puede ejecutar la misma lógica de movimiento de forma predicha. La implementación no debe restringir todo el movimiento a `HasStateAuthority`, porque eso eliminaría la predicción local del cliente.

Los proxies:

- No producen input para ese objeto.
- No ejecutan movimiento voluntario propio.
- Consumen estados replicados e interpolados.

### 5.3 Estado de red mínimo

No se agrega una propiedad `[Networked]` solamente porque un valor sea útil visualmente.

Antes de sincronizar un dato se debe comprobar que:

- No pueda derivarse de otro estado.
- Sea necesario para gameplay, corrección o presentación remota.
- Deba formar parte de snapshots y resimulación.

### 5.4 Presentación read-only

Animación, sprites, audio, VFX, UI y cámara leen estado producido por la simulación.

No pueden:

- Aplicar desplazamiento.
- Alterar autoridad.
- Cambiar posición autoritativa.
- Decidir si un input es válido.
- Desbloquear movimiento.

### 5.5 Extensión por composición

Las nuevas mecánicas deben incorporarse mediante datos, estados o fuentes de desplazamiento concretas, no mediante una jerarquía profunda de controladores.

### 5.6 Abstracciones justificadas

No se crean interfaces, factories, services o pipelines sin una variación real.

Una API pública pequeña y estable puede ser suficiente para desacoplar componentes sin introducir una interfaz desde v1.

---

## 6. Arquitectura v1

```text
┌──────────────────────────────────────────────┐
│ PlayerInputReader                            │
│ Captura intención local                      │
└──────────────────────┬───────────────────────┘
                       │ PlayerNetworkInput
                       ▼
┌──────────────────────────────────────────────┐
│ FusionInputProvider                          │
│ Adapta input local a NetworkInput            │
└──────────────────────┬───────────────────────┘
                       │ Fusion input buffer
                       ▼
┌──────────────────────────────────────────────┐
│ NetworkPlayerMovementController              │
│ FixedUpdateNetwork                           │
│ Valida input, restricciones y velocidad      │
└──────────────────────┬───────────────────────┘
                       │ desplazamiento deseado
                       ▼
┌──────────────────────────────────────────────┐
│ Kinematic2DMovementMotor                     │
│ Casts, skin, sliding y desplazamiento        │
└──────────────────────┬───────────────────────┘
                       │ transformación simulada
                       ▼
┌──────────────────────────────────────────────┐
│ NetworkTransform                             │
│ Replicación e interpolación                  │
└──────────────────────┬───────────────────────┘
                       │ estado renderizado
                       ▼
┌──────────────────────────────────────────────┐
│ PlayerAnimatorView                           │
│ Animator, orientación y estado de movimiento │
└──────────────────────────────────────────────┘

               PlayerMovementConfig
            Configuración compartida inmutable
```

---

## 7. Responsabilidades por componente

### 7.1 `PlayerInputReader`

Responsabilidades:

- Crear y administrar `PlayerInputActions`.
- Leer el dispositivo local.
- Mantener la intención local más reciente.
- Acumular botones cuando sea necesario.
- Entregar un `PlayerNetworkInput` cuando Fusion lo consuma.
- Permitir suprimir input local por un contexto estrictamente local.

Dependencias permitidas:

- Unity Input System.
- `PlayerNetworkInput`.
- Tipos propios de entrada.

Dependencias prohibidas:

- `NetworkBehaviour` de movimiento.
- `Rigidbody2D`.
- `Collider2D`.
- `Animator`.
- `SpriteRenderer`.
- Reglas autoritativas de gameplay.

### 7.2 `FusionInputProvider`

Responsabilidades:

- Implementar el borde entre lectura local y Fusion.
- Consumir `PlayerInputReader` desde `OnInput`.
- Escribir `PlayerNetworkInput` en `NetworkInput`.
- Entregar input por defecto cuando no exista un reader válido.

Dependencias permitidas:

- Fusion.
- `PlayerInputReader`.
- `PlayerNetworkInput`.

Dependencias prohibidas:

- Motor de movimiento.
- Presentación.
- Configuración de velocidad.
- Reglas de bloqueo.
- Resolución de colisiones.

### 7.3 `PlayerNetworkInput`

Responsabilidades:

- Transportar intención por tick.
- Contener datos compactos necesarios para simular acciones del jugador.

No debe contener:

- Posición.
- Velocidad simulada.
- Resultado de colisiones.
- Configuración.
- Referencias a objetos Unity.
- Estado visual.
- Razones de bloqueo.

`MoveDirection` debe validarse nuevamente en el borde de simulación, aunque haya sido producido por código local.

### 7.4 `NetworkPlayerMovementController`

Tipo propuesto:

```text
NetworkBehaviour
```

Responsabilidades:

- Ejecutar movimiento desde `FixedUpdateNetwork`.
- Obtener `PlayerNetworkInput` mediante `GetInput`.
- Tratar ausencia de input como intención cero.
- Limitar `MoveDirection` a magnitud máxima uno.
- Evaluar restricciones autoritativas.
- Leer la configuración base.
- Calcular velocidad efectiva para v1.
- Construir el desplazamiento deseado.
- Delegar la resolución física al motor.
- Exponer estado de solo lectura para presentación.
- Mantener únicamente estado `[Networked]` que tenga una necesidad concreta.

No debe:

- Leer directamente Input System.
- Acceder a `Animator` o `SpriteRenderer`.
- Reproducir audio.
- Instanciar VFX.
- Implementar casts directamente si ya existe el motor.
- Publicar eventos para avanzar movimiento.
- Usar `transform.position` sin pasar por la política de colisiones aprobada.

Regla de ejecución:

- State Authority ejecuta y valida el resultado autoritativo.
- Input Authority ejecuta predicción cuando Fusion dispone de su input.
- Proxies no producen movimiento voluntario.
- El código debe tolerar resimulación y ejecutarse de manera repetible para el mismo estado e input.

### 7.5 `Kinematic2DMovementMotor`

Tipo propuesto:

```text
MonoBehaviour
```

Responsabilidades:

- Encapsular referencias a `Rigidbody2D` y `Collider2D`.
- Recibir un desplazamiento deseado.
- Resolver solapamientos iniciales con la geometría (depenetración) antes de los casts.
- Consultar geometría mediante casts 2D.
- Aplicar skin width.
- Limitar el desplazamiento antes del contacto.
- Proyectar movimiento restante sobre superficies para permitir sliding.
- Aplicar el desplazamiento final al cuerpo.
- Devolver información mínima del resultado cuando sea necesaria.

Dependencias permitidas:

- Unity Physics2D.
- `PlayerMovementConfig` o parámetros ya resueltos por el controlador.

Dependencias prohibidas:

- Fusion.
- Input System.
- `PlayerNetworkInput`.
- Presentación.
- Sistemas de habilidades.
- Estado de UI.

El motor no decide si el jugador puede moverse. Solo resuelve cuánto del desplazamiento solicitado puede aplicarse.

### 7.6 `NetworkTransform`

Responsabilidades:

- Capturar la transformación simulada.
- Replicar el estado de transformación.
- Interpolar estados para proxies y renderizado.

No es una fuente de verdad independiente.

La fuente autoritativa es el resultado de simulación aceptado por State Authority. `NetworkTransform` sincroniza ese resultado.

La configuración exacta del componente debe validarse durante la implementación en el prefab y con la versión instalada de Fusion.

### 7.7 `PlayerAnimatorView`

Tipo:

```text
MonoBehaviour
```

Responsabilidades:

- Leer `FacingDirection` e `IsMoving` desde `PlayerMovementNetworkController`.
- Utilizar `LateUpdate` para actualizar de forma desacoplada los parámetros del `Animator`.
- Usar hashes estáticos (`MoveX`, `MoveY`, `IsMoving`) para la actualización de parámetros.
- Tolerar la falta de inicialización o referencias temporales en el editor/escena.

No debe:

- Sincronizar o escribir variables `[Networked]`.
- Modificar posición.
- Leer entrada del jugador.
- Depender de referencias directas de Photon Fusion.

### 7.8 `PlayerMovementConfig`

Tipo propuesto:

```text
ScriptableObject
```

Responsabilidades:

- Almacenar configuración estable y compartida.
- Permitir balancear valores sin cambiar código.

Datos iniciales recomendados:

- `BaseSpeed`.
- `CollisionMask`.
- `SkinWidth`.
- `MaxCastIterations`.

Datos que no debe almacenar:

- Posición actual.
- Velocidad runtime.
- Dirección actual.
- Bloqueos activos.
- Buffs o debuffs activos.
- Cooldowns.
- Referencias a instancias de jugadores.
- Resultados de colisión.

El asset debe considerarse inmutable durante la partida.

---

## 8. Fuentes de verdad

| Dato | Fuente de verdad | Tipo |
| --- | --- | --- |
| Input bruto local | Unity Input System | Local |
| Intención acumulada | `PlayerInputReader` hasta `OnInput` | Local |
| Input por tick | Fusion input buffer con `PlayerNetworkInput` | Simulación |
| Configuración base | `PlayerMovementConfig` | Data-driven |
| Posición autoritativa | Resultado validado por State Authority | Autoritativo |
| Posición predicha | Simulación de Input Authority | Predicha |
| Transformación replicada | Snapshot gestionado por `NetworkTransform` | Replicada |
| Posición renderizada | Interpolación/render de Fusion | Visual |
| Capacidad de movimiento | Estado autoritativo de restricciones | Gameplay |
| Velocidad visual | Derivada del desplazamiento renderizado cuando sea posible | Visual |
| Estado del Animator | `PlayerMovementPresenter` | Visual |

No debe existir una segunda propiedad `[Networked]` que replique la posición si `NetworkTransform` ya cumple esa función.

---

## 9. Modelo de autoridad y predicción

### 9.1 Input Authority

Input Authority:

- Pertenece al jugador asignado durante el spawn.
- Produce `PlayerNetworkInput`.
- Ejecuta predicción local cuando Fusion dispone del input.
- No determina el resultado autoritativo final.
- No puede imponer bloqueos o desplazamientos de gameplay al host por fuera del flujo validado.

### 9.2 State Authority

State Authority:

- Resuelve el resultado autoritativo.
- Aplica reglas de gameplay.
- Mantiene estados `[Networked]` necesarios.
- Corrige predicciones divergentes.
- Autoriza bloqueos y desplazamientos externos.

### 9.3 Proxies

Los proxies:

- No capturan input para el objeto remoto.
- No ejecutan movimiento voluntario propio.
- Reciben snapshots.
- Renderizan estados interpolados.

### 9.4 Restricción de implementación

El controlador no debe tener esta política global:

```csharp
if (!HasStateAuthority)
{
    return;
}
```

aplicada al movimiento completo, porque impediría que Input Authority prediga.

La lógica debe ejecutarse dentro del flujo de simulación de Fusion en los peers que correspondan y usar el resultado de State Authority como resultado definitivo.

---

## 10. Estado local, derivado y sincronizado

### 10.1 Estado local

Ejemplos:

- Input leído por `PlayerInputReader`.
- Supresión local de input.
- Estado interno del presenter.
- Última posición renderizada usada para calcular velocidad visual.
- Referencias cacheadas.

### 10.2 Estado derivado

No se sincroniza mientras pueda calcularse de forma fiable:

- Dirección normalizada.
- `CanMove` a partir de restricciones.
- Velocidad deseada.
- Velocidad efectiva.
- `IsMoving` visual.
- Velocidad renderizada.
- Facing visual.

### 10.3 Estado `[Networked]` candidato

Solo se agrega cuando exista una necesidad concreta:

- Máscara de bloqueos autoritativos.
- Modo de locomoción autoritativo.
- Estado de dash.
- Desplazamiento externo activo.
- Parámetro que afecte gameplay y deba restaurarse durante resimulación.

### 10.4 Estado no aprobado para v1

No sincronizar sin una justificación nueva:

- `SimulatedVelocity`.
- Posición duplicada.
- Configuración completa del ScriptableObject.
- `IsMoving` visual.
- Flip del sprite.
- Estado del Animator.
- Menú abierto localmente.

---

## 11. Intención de movimiento

`PlayerNetworkInput.MoveDirection` representa intención, no velocidad ni desplazamiento.

Contrato:

- Rango esperado por eje: `[-1, 1]`.
- Magnitud máxima aceptada: `1`.
- La simulación vuelve a aplicar clamp.
- El input diagonal no puede producir mayor velocidad.
- Input ausente se interpreta como intención cero, salvo que Fusion requiera otra política explícita.

Cálculo conceptual de v1:

```text
validatedDirection = ClampMagnitude(input.MoveDirection, 1)
effectiveSpeed = config.BaseSpeed
desiredDisplacement = validatedDirection × effectiveSpeed × Runner.DeltaTime
```

Este cálculo puede permanecer en el controlador mientras no existan reglas suficientemente complejas para justificar una clase de simulación independiente.

---

## 12. Configuración data-driven

La configuración base se centraliza en `PlayerMovementConfig`.

Ventajas:

- Evita valores duplicados en prefabs.
- Permite balancear sin cambiar código.
- Facilita variantes de jugador mediante assets distintos.
- Mantiene los datos estables separados del estado runtime.

Reglas:

- El controlador recibe una referencia explícita al asset.
- El asset no se modifica en runtime.
- Los valores se validan mediante atributos y `OnValidate` cuando corresponda.
- No se usan singletons para acceder a la configuración.
- Los modificadores futuros no mutan `BaseSpeed` dentro del asset.

---

## 13. Resolución de colisiones

### 13.1 Estrategia seleccionada para v1

```text
Rigidbody2D Kinematic
+ Collider2D
+ casts iterativos
+ skin width
+ sliding
```

El movimiento es explícito y no depende de fuerzas, masa, drag o fricción del solver.

### 13.2 Flujo de resolución

1. Recibir el desplazamiento deseado.
2. Obtener dirección y distancia.
3. Ejecutar un cast con el collider/cuerpo.
4. Buscar el impacto bloqueante más cercano.
5. Aplicar el desplazamiento permitido menos skin width.
6. Calcular el movimiento restante.
7. Eliminar la componente que apunta hacia la superficie.
8. Repetir hasta alcanzar el máximo de iteraciones.
9. Aplicar el desplazamiento resultante.

### 13.3 Supuestos

- Las colisiones iniciales son principalmente contra geometría estática.
- Todos los peers que predicen comparten geometría equivalente.
- Las layers y colliders relevantes son consistentes entre peers.
- Los triggers no bloquean salvo decisión explícita.
- Las colisiones jugador-jugador no forman parte de v1.

### 13.4 Limitaciones

Unity Physics2D no garantiza determinismo matemático perfecto entre plataformas y configuraciones distintas.

El enfoque se considera aceptable para v1 porque:

- El juego es top-down.
- La interacción física inicial es simple.
- No se utilizan fuerzas complejas.
- Los casts permiten controlar la resolución.
- El host conserva autoridad final.

Debe validarse bajo latencia y resimulación.

---

## 14. Alternativas de movimiento consideradas

### 14.1 `transform.position` directo

No seleccionado.

Problemas:

- No resuelve colisiones por sí mismo.
- Puede atravesar geometría.
- Mezcla aplicación de movimiento con una política física implícita.

### 14.2 `Rigidbody2D` dinámico

No seleccionado para v1.

Problemas:

- Introduce fuerzas, masa, fricción y dependencia del solver.
- Aumenta la complejidad de predicción y corrección.
- No existe un requisito actual de interacción física dinámica.

### 14.3 `NetworkRigidbody2D`

No seleccionado para v1.

Motivos:

- No fue encontrado en la instalación actual del proyecto.
- El movimiento inicial no necesita simulación de rigidbodies dinámica.
- No se instalarán addons para resolver un caso que puede cubrirse con un motor cinemático pequeño.

Esta decisión puede revisarse si aparecen requisitos de física dinámica real.

### 14.4 Controlador cinemático genérico completo

No seleccionado.

Un framework general de locomoción sería desproporcionado para los criterios actuales.

### 14.5 `NetworkTransform`

Seleccionado de forma provisional como mecanismo de sincronización de transformación.

La configuración exacta debe validarse en la implementación y en pruebas host/cliente.

---

## 15. Bloqueos autoritativos

Los bloqueos autoritativos representan reglas de gameplay que impiden movimiento voluntario.
La ejecución de un ataque de arma o habilidad solo suprime Sprint; no modifica `canMove`
ni bloquea por sí misma el movimiento base (ver §20.1).

Ejemplos futuros:

- Muerte.
- Stun.
- Root.
- Interacción autoritativa.
- Extracción.
- Transición de gameplay.

Cuando existan múltiples sistemas capaces de bloquear movimiento, debe utilizarse una máscara acumulable:

```csharp
[Flags]
public enum PlayerMovementBlockReason
{
    None = 0,
    Dead = 1 << 0,
    Stunned = 1 << 1,
    Interacting = 1 << 2,
    Extracting = 1 << 3,
    Transition = 1 << 4
}
```

Reglas:

- Agregar una razón no elimina las existentes.
- Retirar una razón no habilita el movimiento si quedan otras.
- La escritura autoritativa pertenece a State Authority.
- La capacidad de movimiento se deriva de que la máscara sea `None`.
- La representación `[Networked]` se agrega cuando el bloqueo exista realmente en gameplay.

Para el criterio inicial “permitir habilitar y deshabilitar control”, se puede implementar una API mínima y compatible con la futura máscara. No es necesario implementar razones que todavía no existen.

---

## 16. Supresión local de input

La supresión local evita que el cliente produzca intención temporalmente.

Ejemplos:

- Chat abierto.
- Menú local.
- Campo de texto enfocado.
- Pérdida de foco.
- Dispositivo desconectado.

Reglas:

- Vive en la capa de input local.
- Produce `MoveDirection = Vector2.zero` cuando corresponde.
- No se convierte automáticamente en estado `[Networked]`.
- No representa stun, muerte o root.
- No modifica reglas autoritativas.

La UI no debe escribir directamente el estado de movimiento de red salvo que exista una regla de gameplay específica que lo requiera.

---

## 17. Presentación state-driven

El movimiento continuo y la orientación se presentan observando el estado sincronizado de red, libre de dependencias de red o input. `CharacterAnimatorView` actualiza los parámetros en `Update()` para alimentar al Animator con vectores canónicos discretos antes de la evaluación interna del grafo de animación.

Flujo:

```text
FacingDirection & IsMoving ([Networked])
    → CharacterAnimatorView (Update)
    → CharacterVisualDirectionResolver (SanitizeFacing & Resolve)
    → Canonical vector (MoveX, MoveY) & IsMoving
    → Animator evaluation
```

El visualizador de animación (`PlayerAnimatorView` / `CharacterAnimatorView`):
- Sanitiza `FacingDirection` de `PlayerMovementNetworkController` (usando `Vector2.down` como fallback visual inicial y preservando el último facing válido ante entradas inválidas).
- Resuelve la dirección a uno de los 6 buckets visuales canónicos (`S`, `SE`, `NE`, `N`, `NW`, `SW`).
- Escribe el vector canónico correspondiente en `MoveX` y `MoveY`, posicionando el BlendTree exactamente sobre el nodo del sprite direccionado.
- Lee `IsMoving` para controlar las transiciones entre caminar e idle.

No se sincronizan clips ni variables visuales directamente; la animación se deriva enteramente del estado simulado.

### 17.1 Cámara 2D Local de Presentación

El sistema de cámara sigue exclusivamente al jugador local que posee `Input Authority`. Al pertenecer enteramente a la presentación, la cámara no participa de la simulación de red ni sincroniza datos en red.

#### Componentes
- `LocalCameraController` (MonoBehaviour): Adjunto a la cámara principal de la escena. Maneja el seguimiento suave, el offset fijo, el offset dinámico por cursor, el clamp a los límites del mapa, el tamaño ortográfico y la profundidad absoluta del eje Z. Expone `UpdateCamera(deltaTime)`, invocado desde `LateUpdate`.
- `LocalPlayerCameraBinder` (NetworkBehaviour): Adjunto al prefab del jugador. Actúa como adaptador local del ciclo de vida de red de Fusion.
- `GameplayCameraConfig` (ScriptableObject, `Assets/Scriptable Objects/GameplayCameraConfig.asset`): parámetros de 03 §11 (distancia máxima del offset, velocidad de seguimiento, tiempo de suavizado, tamaño ortográfico) más el offset fijo de encuadre (`_offset`), el snap inicial al asignar objetivo (`_snapOnTargetAssigned`), la zona muerta del cursor, el margen seguro y los rangos que puede elegir el jugador (distancia máxima, suavizado, velocidad de seguimiento). Todos son editables en el asset y se leen en cada frame (el snap, en cada asignación de objetivo), por lo que los cambios en Play Mode se aplican sin recompilar. El tamaño ortográfico es solo del diseñador: el jugador no tiene override de zoom. Sobre el componente `LocalCameraController` solo queda la profundidad Z (`_zDepth`) y las referencias de escena.
- `GameplayCameraPreferences` (estática, C#): overrides locales del jugador sobre el config, guardados en `PlayerPrefs` (`Grimhold.Presentation.Camera.<Setting>`) con caché en memoria, siguiendo el precedente de `ScreenDamageAccessibility`. Ver *Preferencias del jugador*.
- `CameraOptionsView` (MonoBehaviour, `UI/Settings`): sección de Settings con 3 sliders y un botón Restablecer, dentro del prefab `SettingsPanel` (compartido por menú principal, Pueblo y Raid).
- `CameraMapBounds` (MonoBehaviour, uno por escena con mapa): rectángulo en coordenadas de mundo que la vista no debe exceder. Se referencia por campo serializado desde el `LocalCameraController` de la misma escena (Pueblo y Catacumbas). Sin referencia, la cámara no aplica límites.
- `GameplayCameraMath` (estática, C# puro): curva del offset por cursor (zona muerta + rampa proporcional) y clamp a límites; cubierta por `GameplayCameraMathTests`.
- `CameraLookAheadRules` (estática, C# puro): reglas del look-ahead de sprint (objetivo, suavizado y combinación con el offset por cursor, incluido el clamp por eje al margen seguro); cubierta por `CameraLookAheadRulesTests`.
- `ObservedMotion` (struct, C# puro): dirección y velocidad planar observadas de un transform renderizado, medidas sobre el tiempo desde el último cambio de su posición (independientes de la tasa de frames y de la granularidad de ticks de red); lo comparten el look-ahead de cámara, el feedback de sprint (17.2) y la cadencia de pasos (`AudioArchitecture.md`); cubierta por `ObservedMotionTests`.
- `GameplayCameraSprintSource` (estática, C#): adaptador de presentación que lee solo `PlayerMovementNetworkController.IsSprinting` del objetivo seguido (con guarda `Object.IsValid`); `LocalCameraController.SetSprintSource` permite sustituirlo en pruebas.
- `ICameraCursorSource`: frontera de presentación para leer el puntero en espacio viewport. La implementa `PlayerInputReader` (objeto de escena), referenciado por `LocalCameraController._cursorInput`.

#### Registro e Inicialización
Se utiliza un mecanismo de registro estático para desacoplar el orden de inicialización:
1. **Si la cámara aparece primero**: `LocalCameraController` se registra en `OnEnable` como `Instance`. Cuando el jugador local spawnea, `LocalPlayerCameraBinder.Spawned()` detecta `HasInputAuthority`, se registra como `LocalPlayerInstance` y le asigna su transform a `LocalCameraController.Instance.SetTarget(transform)`.
2. **Si el jugador aparece primero**: El binder se registra como `LocalPlayerInstance`. Cuando la cámara se habilita en `OnEnable`, consulta `LocalPlayerInstance` y establece inmediatamente su objetivo.

#### Liberación del Objetivo y Respawn
- **Despawn/Destrucción**: El binder centraliza su limpieza de forma idempotente en un método privado. Al destruirse o despawnearse el jugador, se llama a `ClearTarget(transform)` pasándose a sí mismo como argumento.
- **Identidad en Limpieza**: `LocalCameraController.ClearTarget` solo borra el objetivo si coincide exactamente con el transform provisto. Esto asegura que si el jugador anterior es destruido *después* de que el nuevo jugador ya haya hecho respawn y se haya registrado, el OnDestroy tardío del anterior no limpie el nuevo objetivo.
- **Reset de Velocidad**: `SmoothDamp` requiere reiniciar su velocidad interna (`_followVelocity`) a cero al cambiar o limpiar el objetivo para evitar aceleraciones residuales.
- **Snapping Inicial**: La opción `_snapOnTargetAssigned` de `GameplayCameraConfig` permite que al recibir un objetivo por primera vez, la cámara se posicione instantáneamente sin suavizado inicial. El snap también respeta los límites del mapa.

#### Seguimiento por frame
1. Se aplica el tamaño ortográfico configurado.
2. Centro deseado = objetivo + `_offset` (de `GameplayCameraConfig`) + offset combinado (cursor + look-ahead de sprint, ver *Look-ahead de sprint*). El offset por cursor se calcula desde la posición del puntero relativa al centro de la pantalla (viewport), no desde su posición de mundo, para que la cámara no persiga su propia proyección. Curva: el cursor se normaliza por eje (borde de pantalla = 1) y su magnitud se limita a 1; el radio hasta la zona muerta central (`_cursorDeadZone`, fracción 0–0.9 de ese radio normalizado, por defecto 0.1) da offset cero y el resto se remapea linealmente de 0 a 1, de modo que el offset crece proporcionalmente por toda la pantalla y llega a la distancia máxima con el cursor en el borde (`offset = dirección × remapeo × distanciaMáxima`). Luego se limita, por eje, al margen seguro, de modo que el objetivo nunca sale del área visible segura.
3. El centro deseado se ajusta a `CameraMapBounds`; si el mapa es más chico que la vista en un eje, se centra en ese eje.
4. `SmoothDamp` con tiempo de suavizado y velocidad máxima (velocidad de seguimiento) sobre una posición de seguimiento propia, que se vuelve a ajustar a los límites.
5. La posición renderizada = posición de seguimiento + `CameraShakeController.ShakeOffset`. El shake nunca realimenta el seguimiento.

#### Look-ahead de sprint
Mientras el jugador local corre, la cámara se adelanta en su dirección de movimiento. Es solo presentación (sección 5.4 y 17): no hay simulación nueva ni estado `[Networked]` nuevo; `LocalCameraController` lo calcula en `LateUpdate` (`UpdateCamera`) y solo lee estado ya replicado.
- **Condición**: el objetivo es el jugador local (`followCursor`, no un compañero espectado) y `PlayerMovementNetworkController.IsSprinting` es verdadero (el mismo estado replicado que usa `PlayerAnimatorView`, true solo en ticks donde el sprint aplica).
- **Dirección**: la del movimiento planar observado del transform renderizado (`ObservedMotion`). La velocidad no se calcula por frame sino como desplazamiento dividido por el tiempo acumulado desde el último cambio de la posición de render: así el frame en que cae un tick de red (la posición solo cambia en ticks, p. ej. 64 Hz con 360 fps) no se lee como un salto y la dirección no se pierde a tasas altas de frames. Se ignoran velocidades <= 0.1 u/s (quieto) y > 30 u/s (saltos o teletransportes); una posición repetida conserva la última dirección hasta pasar 0.2 s sin cambios, y se libera al detenerse. El primer cambio tras quedarse quieto solo fija la línea base (no se conoce cuánto tiempo se movió), así que la dirección llega un tick después de empezar a moverse.
- **Objetivo**: `dirección normalizada × _sprintLookAheadDistance`; sin sprint, sin dirección observada o con distancia 0 el objetivo es cero.
- **Suavizado**: `Vector2.SmoothDamp` crítico sobre el offset de look-ahead con `_sprintLookAheadSmoothTime` (entra y sale sin saltos ni sobreimpulso; 0 lo aplica al instante), independiente del suavizado de seguimiento.
- **Límites**: el offset por cursor y el look-ahead se suman y la suma se limita a la distancia máxima de offset efectiva (`_maxOffsetDistance`, incluido el override del jugador, por lo que un valor 0 del jugador también anula el look-ahead) y, por eje, al margen seguro (la misma garantía del paso 2 de *Seguimiento por frame*: el look-ahead nunca acerca al jugador al borde de pantalla más que el cursor; una suma que ya está dentro no cambia); luego aplican el clamp a `CameraMapBounds` y el seguimiento habituales. El shake sigue siendo aditivo y no realimenta.
- **Configuración** (`GameplayCameraConfig`, solo diseñador, sin slider en Settings): `_sprintLookAheadDistance` (por defecto 1 unidad de mundo; 0 lo desactiva) y `_sprintLookAheadSmoothTime` (por defecto 0.25 s). Se leen en cada frame.

#### Preferencias del jugador
- Se exponen en Settings solo la intensidad del desplazamiento (distancia máxima), el suavizado y la velocidad de seguimiento. El tamaño ortográfico (zoom) no es ajustable por el jugador (03 §8.1 excluye el zoom manual del MVP).
- `GameplayCameraPreferences.Get(setting, config)` devuelve el override del jugador limitado al rango del config, o el valor del config si no hay override; por lo tanto un cambio del asset sigue aplicándose en vivo mientras el jugador no haya ajustado ese parámetro. `Set` limita al rango del config al escribir y `Get` vuelve a limitar al leer, de modo que un cambio de rango en el asset se aplica a valores ya guardados. `ResetAll` borra los overrides.
- `LocalCameraController` lee los valores efectivos en cada frame desde la caché en memoria (nunca consulta `PlayerPrefs` por frame), por lo que mover un slider se aplica en vivo.
- `CameraOptionsView` toma el rango de cada slider del config, escribe vía `Set` en `onValueChanged` y sincroniza los valores al habilitarse y al restablecer.

#### Offset por cursor, UI y espectador
- `SetTarget(target, followCursor)`: el binder del jugador local pasa `followCursor: true`; el espectador (`LocalRaidSpectatorController`) usa el valor por defecto `false`, por lo que sigue al compañero con el mismo suavizado y límites pero sin offset por cursor.
- Mientras `PlayerInputReader.IsGameplayInputSuppressed` es verdadero (inventario, comercio, stash, menús, diálogo), el puntero no está disponible y el offset vuelve suavemente a cero.

#### Limitaciones conocidas y Validaciones Manuales
- **Limitación**: Solo debe haber un `LocalCameraController` activo en la escena. Si se detectan múltiples instancias, se reportará una advertencia en la consola.
- **Validación Host/Cliente**: Comprobar que en sesiones multijugador la cámara del host sigue únicamente al jugador local del host y la cámara del cliente sigue únicamente al jugador del cliente. Los proxies remotos deben ser ignorados por el binder de la cámara local.

### 17.2 Feedback de inicio y fin de sprint

Todos los peers presentan una nube de polvo al empezar a correr, un squash corto y una inclinación leve mientras corre. Es solo presentación (sección 5.4, 17 y 18): sin simulación nueva ni estado `[Networked]` nuevo.

- **Señal**: `IPlayerPresentationState.IsSprinting` (`PlayerMovementNetworkController.IsSprinting`, `[Networked]` y reescrita en cada tick; la misma lectura que `PlayerAnimatorView`). `SprintFeedbackPresenter` (raíz del jugador, `LateUpdate`) la compara con el valor observado en el frame renderizado anterior (`SprintFeedbackEdgeDetector`); un tick resimulado que nunca se renderiza no puede dispararla dos veces. La primera observación, y cualquier frame con el objeto no legible, solo toman línea base (sin efecto al hacer spawn, al unirse tarde ni tras una restauración de Host Migration). No hay compuerta extra de vivo, caído, aturdido o aéreo: el sprint ya es falso en esos estados.
- **Inicio**: ráfaga de polvo (`ParticleSystem.Emit`, sin `Instantiate` ni asignaciones por borde) en los pies, empujada contra la dirección de movimiento observada (`ObservedMotion`, la misma observación de render que el look-ahead de cámara y los pasos), y un squash sobre el hijo visual (`VisualRoot`, nunca la raíz de red). Un sprint que se corta y se reanuda dentro de `_dustMinInterval` repite el squash pero no el polvo (p. ej. una compuerta de ataque).
- **Fin**: asentamiento más pequeño que el squash de inicio.
- **Inclinación**: `-direcciónX * _leanDegrees` mientras corre y se observa movimiento, suavizada (`_leanSmoothTime`); el movimiento vertical no inclina.
- **Escritura de pose**: solo mientras hay un efecto activo, más una escritura final a la pose de reposo; un presenter en reposo no pisa a otros escritores de `VisualRoot` (`EntityVerticalVisualPresenter` maneja su escala y posición en caídas y aterrizajes). Corre con `DefaultExecutionOrder(100)` para ganar los pocos frames en que se solapan.
- **Visibilidad**: en `NetworkPlayer` el renderer del polvo está registrado en `EntityVisibilityPresenter._renderers`, así que la niebla oculta el polvo de un jugador no visible.
- **Configuración** (campos serializados del presenter; 0 desactiva cada efecto): `_dustBurstCount` 4, `_startSquashAmount` 0.08 (y 0.06 de ancho) durante 0.12 s, `_stopSettleAmount` 0.03 durante 0.1 s, `_leanDegrees` 3 con `_leanSmoothTime` 0.08 s.
- **Sprint rechazado (`SprintRejectedSequence`)**: el HUD local ya lo presenta (`RaidHudPresenter` pulsa la barra de stamina al cambiar la secuencia; la primera lectura es solo línea base). No existe una clave de audio de "agotado" que lo justifique, por lo que no se añade audio.
- **Discrepancia registrada**: la sección 20.1 afirma que el sprint no tiene un flag `[Networked]` independiente, pero `PlayerMovementNetworkController.IsSprinting` es `[Networked]` en el código (lo leen `PlayerAnimatorView` y la cámara). Se deja el contrato sin cambios hasta que su dueño decida cuál es la fuente de verdad.
- **Limitaciones**: una mala predicción de un frame en el Input Authority puede producir un borde espurio (una nube); el squash se repite cada vez que una compuerta de acción apaga y reanuda el sprint; el pivote del squash es el centro del sprite (los pies quedan unos 0.05 u por encima del suelo durante 0.12 s) y su aspecto con pixel art (16 ppu) y el offset de pies del polvo (`SprintDust` a -0.6 u de `VisualRoot`) requieren validación visual manual.

### 17.3 Respiración agitada por agotamiento (Exhaustion)

Todos los peers ven un vaho de respiración sobre la cabeza de un jugador agotado, y lo oyen (ver `AudioArchitecture.md`). Es una señal de combate deliberada: el agotamiento ya es estado replicado (`PlayerStaminaNetworkController.IsExhausted`, `[Networked]`), y mostrarlo a los rivales les dice que ese jugador no puede correr ni gastar stamina. Es solo presentación (sección 5.4, 17 y 18): sin simulación nueva ni estado `[Networked]` nuevo. La sección `6.1` de `03 - Player Design` debería registrar este aviso visible; el Game Design no se modifica aquí.

- **Señal**: `IPlayerPresentationState.IsExhausted`. `NetworkPlayerPresentationState` la lee del `PlayerStaminaNetworkController` detrás de la validez de su propio `Object` (una lectura `[Networked]` antes de `Spawned()` lanza `InvalidOperationException`); falso sin controlador o sin objeto válido. El constructor recibe el controlador como último parámetro opcional (`stamina`), por lo que los consumidores existentes no cambian; `NetworkPlayerPresentationState.ForExhaustionFeedback(owner)` resuelve movimiento, controlador de Downed, personaje y stamina desde la raíz de red. La interfaz declara `IsExhausted` con implementación por defecto `false`, para el espécimen de preview del editor de animaciones de ataque (`PreviewPlayerPresentationState`), que no tiene stamina.
- **Regla** (`ExhaustionFeedbackRules.Resolve`, C# puro, compartida por el overlay y el audio): `Hidden` si el objeto no es legible, el jugador está muerto o en Downed (corte inmediato); `Breathing` si está agotado; `Recovered` si no. La señal es un nivel, no un evento: un jugador que ya está agotado la primera vez que se observa (unión tardía, restauración por Host Migration) muestra el estado estable, y nunca hay una ráfaga puntual. Por eso no se reutiliza `SprintFeedbackEdgeDetector`: su línea base descarta la primera observación y ocultaría el aviso justo en esos frames.
- **Overlay** (`ExhaustionFeedbackPresenter`, raíz del jugador, `LateUpdate`): mantiene `ExhaustionFeedbackFade` (`Hidden`, `Breathing`, `FadingOut`). Agotado activa el `GameObject` `_overlay` y reproduce el `ParticleSystem` opcional `_particles`; al recuperarse detiene la emisión y deja el overlay activo `_fadeOutSeconds` (0.3 s) para que los últimos vahos se desvanezcan; luego lo desactiva. Solo escribe el estado activo del overlay y su sistema de partículas, nunca la pose del jugador ni la raíz de red.
- **Arte placeholder** (`NetworkPlayer.prefab`, `VisualRoot/ExhaustionBreath`, inactivo en el prefab): `ParticleSystem` en bucle a (0, 0.72) sobre la cabeza (el sprite abarca unos ±0.69), un vaho cada 0.625 s (`rateOverTime` 1.6), vida 0.5 s, sube 0.45-0.65 u/s, tamaño 0.14-0.22 que crece 0.6x a 1.4x, gris/blanco con alfa 0.25-0.35 que entra y sale con la vida, espacio de simulación `Local` (acompaña la cabeza), `Sprite-Unlit-Default`, capa `Characters` orden 40 (por encima de todo el rig, cuyo máximo es 31). No hay textura suave: son cuadrados pequeños hasta que llegue el arte. Su renderer está registrado en `EntityVisibilityPresenter._renderers` (la niebla oculta el aviso con el jugador; `VisibilityPrefabCoverageTests` lo exige).
- **Cambiar el placeholder por arte final, sin código**: colocar una animación de sprite (o sustituir los hijos) bajo `_overlay`; dejar `_particles` vacío (o apuntando a un sistema restante); registrar cada `Renderer` nuevo en `EntityVisibilityPresenter._renderers`; mantener el overlay inactivo en el prefab; si la animación debe desvanecerse, hacerlo dentro de `_fadeOutSeconds`. `SocialPlayer` no lo lleva: la ciudad no tiene stamina.
- **Limitaciones**: el aspecto (cuadrados, tamaño, altura sobre la cabeza y orden de dibujo frente a armas y efectos) no se ha comprobado en Play Mode; una mala predicción de un frame en el Input Authority puede alternar el estado un frame (el overlay lo absorbe, el audio puede reiniciar el bucle); la lectura de `IsExhausted` verdadera sobre un objeto replicado solo se puede probar con un runner (las pruebas EditMode cubren el guard no replicado y la lógica).

---

## 18. Uso limitado de eventos

No se implementa un Event Bus general en v1.

Los eventos no son fuente de verdad para:

- Posición.
- Movimiento continuo.
- Velocidad autoritativa.
- Bloqueos.
- Colisiones de gameplay.

Los eventos pueden utilizarse más adelante para sucesos discretos, por ejemplo:

- Muerte confirmada.
- Stun aplicado.
- Dash iniciado.
- Interacción aceptada.
- Extracción iniciada.
- Feedback de un impacto confirmado.

Los efectos generados durante predicción pueden repetirse o invalidarse durante resimulación. Filtrar únicamente por número de tick no garantiza que un efecto predicho siga siendo válido.

Para v1 se prefiere:

- Estado renderizado para locomoción continua.
- Comparación local de estados para transiciones visuales.
- Eventos solamente cuando exista un suceso discreto y una política clara de confirmación o deduplicación.

---

## 19. Contratos mínimos

### 19.1 API del controlador

El controlador debe exponer solo datos necesarios para otros componentes.

Ejemplos posibles:

```csharp
public bool CanMove { get; }
public Vector2 DesiredVelocity { get; }
```

No se exige que estos nombres o propiedades sean `[Networked]`.

### 19.2 API del motor

La API del motor de colisiones es concreta y directa para la v1:

```csharp
public Vector2 Move(Vector2 desiredDisplacement);
```

Retorna el desplazamiento físico neto realmente aplicado tras resolver colisiones, deslizamientos e iteraciones del motor. Esto permite al controlador determinar con precisión si el personaje se desplazó o quedó bloqueado contra una pared.

### 19.3 Interfaces

No se crea `IMovementMotor`, `IMovementStateReader` u otra interfaz en v1 sin una segunda implementación o necesidad concreta.

El límite arquitectónico se conserva mediante:

- Responsabilidades separadas.
- Referencias explícitas.
- API pública pequeña.
- Ausencia de dependencias inversas innecesarias.

Si aparece un segundo motor real, la interfaz puede extraerse en ese momento sin modificar input, configuración o presenter.

---

## 20. Puntos de extensión

### 20.1 Sprint

Sprint is implemented as a held intention in `PlayerNetworkInput`. The movement controller
derives whether Sprint applies for the current tick from valid movement intention, gameplay
availability and a successful complete payment to `PlayerStaminaNetworkController`. Sprint has
no independent `[Networked]` flag: when payment fails, the same input continues at walking speed.

`ShouldSprint` reevaluates `isActionExecuting` every tick (Game Design 17 §5, TASK-248). It is true
while `PlayerCombatNetworkController.IsExecutingWeaponAttack` (Execution Window) or
`HasPendingAttackRelease` (the accepted attack has not resolved yet), while
`PlayerAbilityRuntimeNetworkController.HasActiveExecution`, while consuming, and on the tick
`PlayerCombatNetworkController.IsOffensiveStartRequested(buttons)` reports a weapon start the
active set can accept. While it is true, Sprint provides no speed bonus, spends no sprint Stamina
and emits no sprint-rejection telemetry. It resumes when execution ends if still held; `canMove`
and base movement are unaffected by this Sprint gate.

Movement runs at execution order `-10`, before combat at `-7`. The offensive-request query lets
Movement end Sprint on the attack's own tick: that tick already moves at walking speed and leaves
the sprint Stamina for the attack cost. The query reads only replicated state (equipped weapon
input mode, combat `PreviousButtons`, hand availability), so the predicting Input Authority
evaluates it the same way. A request it reports that combat then rejects costs one tick of Sprint.

`PlayerStaminaNetworkController.FixedUpdateNetwork()` runs before
`PlayerMovementNetworkController.FixedUpdateNetwork()`. The current configured orders are `-11`
and `-10`; the architectural contract is the relative order `Stamina < Movement`. Regeneration
and Exhaustion recovery therefore may make Sprint available in that same tick before Movement
attempts `SprintCostPerSecond * Runner.DeltaTime`.

The Stamina owner uses all-or-nothing payment. An insufficient continuous payment preserves its
remainder, activates Exhaustion and rejects Sprint for that tick. A complete payment that leaves
zero succeeds for the current tick and activates Exhaustion for subsequent ticks. Collision does
not refund a paid tick because Sprint is based on valid movement intention, not final displacement.

The input provider, collision motor, `NetworkTransform` and presentation remain unchanged.

### 20.2 Slow y haste

Componente afectado:

- Cálculo de velocidad efectiva.

Cuando exista el primer modificador real, puede extraerse un pipeline pequeño de modificadores runtime.

No se modifica `PlayerMovementConfig.BaseSpeed` en runtime.

### 20.3 Stun o root

Estado actual (TASK-220, TASK-284): la inmovilización de Trampa (`PlayerImmobilizationNetworkEffect`) y el Stun (`PlayerStunNetworkEffect`) son efectos concretos con su propio `[Networked]` deadline; `PlayerMovementNetworkController` los lee al calcular `canMove`, de modo que cualquiera de ellos anula el movimiento voluntario sin pisar al otro. El Stun además suprime Sprint y aim stance. Knockback y desplazamiento forzado siguen aplicándose. La máscara `PlayerMovementBlockReason` (§15) no se introdujo: cada causa conserva su propio estado y la combinación es un AND de lecturas.

Componente afectado:

- Estado de bloqueos autoritativos.

No debería modificar:

- Motor.
- Input reader.
- Replicación de transformación.

### 20.4 Muerte

Componente afectado:

- Bloqueo autoritativo.
- Presentación.

El presenter observa el estado de muerte o locomoción, pero no lo decide.

### 20.5 Dash

Componente afectado:

- Composición futura de desplazamientos.

Necesidades posibles:

- Estado autoritativo de dash.
- Dirección y duración.
- Desplazamiento externo por tick.
- Política de colisión específica.

No debería reemplazar la cadena de input ni la presentación base.

### 20.6 Knockback

Knockback no es solamente un bloqueo.

Modelo implementado según «18 - Resolución de Impactos, Proyectiles y Knockback», §6:

```text
movimiento final = movimiento voluntario + desplazamiento forzado + paso de knockback
PE efectiva = max(0, PE original − RE)
```

`KnockbackForce` en `DamageRequest`, `AttackExecutionParameters`, `WeaponDefinition`,
`ProjectileSpawnRequest` y las habilidades Charge/Seismic expresa PE original, no unidades/s.
`CharacterBase` (`IKnockbackReceiver`) resta RE: en jugadores suma
`ArmorDefinition.KnockbackResistance` del equipo mediante `EquipmentStatisticsModifiers`, sin escalado
por atributos primarios. `PlayerCharacter.ResolveKnockbackResistance` sumará efectos temporales cuando
se diseñen. En enemigos usa `EnemyCharacter._knockbackResistance` (serializado, 0 por defecto).
PE efectiva 0 absorbe el empuje sin desplazamiento, incremento de `KnockbackSequence` ni interrupción
de habilidades; el daño no cambia.

`PlayerMovementNetworkController` y `EnemyMovementAIController`, mediante
`IKnockbackMotor.TryApplyKnockback`, mantienen un único estado `[Networked]` escrito por State Authority:
Active, Direction, EffectivePower, Distance, StartTick y DurationTicks. Solo una PE efectiva
estrictamente mayor reemplaza el activo, reiniciando desde la posición actual; empates o valores
menores lo conservan, sin acumulación vectorial. En jugadores solo iniciar o reemplazar incrementa
`KnockbackSequence` y solicita interrupción de habilidades según sus reglas.

El primer paso ocurre en el tick posterior a la aceptación. Cada paso se deriva del tick y del perfil
acumulativo de `KnockbackCurveConfig`, sin acumuladores locales (seguro ante resimulación).
`Assets/Scriptable Objects/KnockbackCurveConfig.asset`, referenciado por NetworkPlayer, SocialPlayer y
NetworkEnemy, convierte PE efectiva a distancia (0.1 m/PE, máximo 3 m) y duración
(0.03 s/PE limitada a [0.1, 0.5] s, redondeada hacia arriba a ticks), con perfil ease-out.
Son valores provisionales pendientes de Balance (Doc 18 §9). Configuración ausente o inválida hace
fallar `ValidateDependencies` con error.

En jugadores, la gema Estabilidad (TASK-346) multiplica la `KnockbackDistance` almacenada por
`GemEffectRules.KnockbackDisplacementFactor` al iniciar o reemplazar el knockback, después de resolver la PE efectiva: no modifica
PE, RE, la comparación de reemplazo ni la duración (menos distancia en el mismo tiempo). El desprendimiento de escalada
(`KnockbackFallRules.ShouldDetachFromClimb`) no se escala, porque no tiene desplazamiento horizontal. Véase
[Item Instances §6.6](ItemInstanceArchitecture.md#66-special-gem-effects-task-346-as-built).

El desplazamiento forzado suprime el voluntario; el paso de knockback sigue sumándose en el mismo tick.
`Kinematic2DMovementMotor` conserva collide-and-slide: la distancia bloqueada por paredes se pierde,
sin daño ni stun por pared. Host Migration conserva el estado copiado y StartTick en el dominio de ticks
reanudado; solo un spawn nuevo lo reinicia (véase `HostMigrationRecoveryArchitecture.md`).

### 20.6.1 Estado Downed (Abatido)

Mientras `PlayerDownedStateNetworkController.IsDowned` es verdadero, `PlayerMovementNetworkController`
reduce la velocidad voluntaria multiplicándola por `DownedMovementSpeedMultiplier` (0.35 provisional) y
desactiva Sprint (no se paga Stamina). `IsAlive` sigue siendo verdadero, por lo que el movimiento no se
bloquea por muerte. Se lee estado `[Networked]`, por lo que es seguro ante resimulación. Según Doc 18 §6.4 y Doc 13 §5, `DamageResolver` captura
`IKnockbackReceiver.IsKnockbackEligible` antes de `ApplyDamage`: solo Active (`IsAlive && !IsDowned`)
autoriza impactos. Ya Downed no inicia ni reemplaza knockback; uno autorizado antes de entrar en
Downed continúa. Defeat definitivo (`!IsAlive`) lo cancela en el siguiente tick de movimiento. Mecánicas futuras (Revive, Self-revive, Accelerated
Resolution, pose y HUD de Downed) quedan fuera de este alcance.

### 20.7 Carga de objetos

Componente afectado:

- Velocidad efectiva o modo de locomoción.

La carga no modifica el asset compartido; produce un modificador runtime autoritativo.

### 20.8 Superficies

Componente afectado:

- Fuente futura de modificadores o reglas de movimiento.

No se incorporan al motor hasta existir una regla concreta como slow, hielo o daño.

### 20.9 Bots

Los bots pueden producir intención mediante otra fuente, pero deben entrar al mismo controlador de simulación.

Cuando exista esa segunda fuente real puede extraerse un contrato de intención común.

---

## 21. Crecimiento controlado del controlador

`NetworkPlayerMovementController` puede comenzar con responsabilidades de orquestación simples.

Debe reevaluarse cuando acumule lógica de:

- Modificadores.
- Dash.
- Knockback.
- Múltiples modos de locomoción.
- Movimiento por habilidades.
- Reglas de terreno.

Criterio para extraer una clase de simulación pura:

- Existen reglas no triviales independientes de Unity Physics.
- Las reglas necesitan pruebas unitarias propias.
- Existen múltiples fuentes de desplazamiento.
- El controlador comienza a mezclar orquestación de Fusion con cálculo de dominio.

No se extrae una clase que únicamente ejecute:

```text
direction × speed × deltaTime
```

---

## 22. Estructura de archivos propuesta

```text
Assets/
└── Scripts/
    └── Player/
        ├── Input/
        │   ├── PlayerInputReader.cs
        │   ├── PlayerInputButton.cs
        │   └── PlayerNetworkInput.cs
        │
        ├── Movement/
        │   ├── NetworkPlayerMovementController.cs
        │   ├── Kinematic2DMovementMotor.cs
        │   ├── PlayerMovementConfig.cs
        │   └── PlayerMovementBlockReason.cs
        │
        └── Presentation/
            ├── PlayerAnimatorView.cs
            ├── LocalCameraController.cs
            └── LocalPlayerCameraBinder.cs

Assets/
└── Scripts/
    └── Networking/
        ├── FusionInputProvider.cs
        ├── FusionSessionLauncher.cs
        ├── NetworkPlayerSpawner.cs
        └── NetworkRunnerCallbacksAdapter.cs
```

Notas:

- `PlayerMovementBlockReason.cs` se crea cuando se implemente una máscara de bloqueos.
- No se crea una carpeta de interfaces sin tipos reales.
- No se crea un manager de movimiento.
- No se crea un service locator.
- No se crea una factory para componentes del prefab.

---

## 23. Prefab objetivo

Estructura conceptual:

```text
NetworkPlayer
├── NetworkObject
├── NetworkTransform
├── Rigidbody2D
├── Collider2D
├── NetworkPlayerMovementController
├── Kinematic2DMovementMotor
├── LocalPlayerCameraBinder
└── Body
    ├── SpriteRenderer
    ├── Animator
    └── PlayerMovementPresenter
```

Configuración conceptual del cuerpo:

- `Rigidbody2D`: Kinematic.
- Gravity Scale: `0`.
- Rotación física bloqueada si el juego no la utiliza.
- Interpolation de `Rigidbody2D`: debe configurarse en `Interpolate` para asegurar suavizado visual local bajo predicción.
- Collider: forma y tamaño pendientes de definir.
- Collision Mask: pendiente de crear layers reales.

La configuración exacta debe realizarse y validarse durante la implementación.

---

## 24. Diagramas de flujo

### 24.1 Captura y envío de input

```mermaid
flowchart LR
    Device[Keyboard WASD] --> Actions[PlayerInputActions Gameplay Move]
    Actions --> Reader[PlayerInputReader]
    Reader --> Provider[FusionInputProvider OnInput]
    Provider --> Payload[PlayerNetworkInput]
    Payload --> Buffer[Fusion input buffer]
```

### 24.2 Simulación de un tick

```mermaid
flowchart TD
    Tick[FixedUpdateNetwork] --> Input{GetInput disponible}
    Input -- no --> Zero[Usar intención cero]
    Input -- sí --> Validate[Clamp MoveDirection]
    Zero --> Restriction{Movimiento permitido}
    Validate --> Restriction
    Restriction -- no --> DesiredZero[Desplazamiento voluntario cero]
    Restriction -- sí --> Calculate[Dirección x velocidad x DeltaTime]
    DesiredZero --> Motor[Kinematic2DMovementMotor]
    Calculate --> Motor
    Motor --> Apply[Aplicar desplazamiento permitido]
```

### 24.3 Predicción y autoridad

```mermaid
flowchart LR
    Client[Input Authority] -->|envía intención| Fusion[Fusion input]
    Client -->|simula predicción| Predicted[Transform predicha]
    Fusion --> Host[State Authority]
    Host -->|simula y valida| Authoritative[Transform autoritativa]
    Authoritative --> Snapshot[Snapshot]
    Snapshot --> Client
    Snapshot --> Proxies[Proxies]
    Client -->|corrige si diverge| Predicted
```

### 24.4 Resolución de colisiones

```mermaid
flowchart LR
    Desired[Desplazamiento deseado] --> Cast[Cast 2D]
    Cast --> Hit{Impacto bloqueante}
    Hit -- no --> Full[Aplicar desplazamiento completo]
    Hit -- sí --> Limited[Aplicar distancia permitida]
    Limited --> Slide[Proyectar movimiento restante]
    Slide --> Iteration{Quedan iteraciones}
    Iteration -- sí --> Cast
    Iteration -- no --> Apply[Aplicar resultado]
    Full --> Apply
```

### 24.5 Bloqueo autoritativo

```mermaid
flowchart TD
    Gameplay[Gameplay autoritativo] --> Mask[Movement block mask]
    Mask --> CanMove{Mask igual a None}
    CanMove -- sí --> Voluntary[Permitir movimiento voluntario]
    CanMove -- no --> Stop[Movimiento voluntario cero]
```

### 24.6 Supresión local

```mermaid
flowchart TD
    UI[Chat o menú local] --> Suppression[Input suppression]
    Suppression --> Reader[PlayerInputReader]
    Reader --> ZeroInput[MoveDirection cero]
    ZeroInput --> Provider[FusionInputProvider]
```

### 24.7 Presentación

```mermaid
flowchart TD
    Transform[Transform renderizada] --> Presenter[PlayerMovementPresenter]
    State[Estado observable] --> Presenter
    Presenter --> Animator[Animator]
    Presenter --> Sprite[Sprite y facing]
    Presenter --> Feedback[Audio VFX UI]
```

### 24.8 Desplazamiento externo futuro

```mermaid
flowchart TD
    InputMove[Movimiento voluntario] --> Compose[Composición]
    Ability[Dash o knockback autoritativo] --> External[Desplazamiento externo]
    External --> Compose
    Restrictions[Bloqueos y reglas] --> Compose
    Compose --> Motor[Motor cinemático]
    Motor --> Transform[Transformación]
```

---

## 25. Matriz de estabilidad

| Decisión | Clasificación | Motivo |
| --- | --- | --- |
| Input transportado con `PlayerNetworkInput` | Estable | Ya está integrado con Fusion |
| Simulación en `FixedUpdateNetwork` | Estable | Necesario para predicción y resimulación |
| State Authority como autoridad final | Estable | Modelo de autoridad Host/Client |
| Predicción en Input Authority | Estable | Evita latencia visible en control local |
| Separación input/simulación/presentación | Estable | Límite arquitectónico principal |
| Configuración en `PlayerMovementConfig` | Estable | Datos compartidos sin estado runtime |
| Estado de red mínimo | Estable | Evita duplicación y snapshots innecesarios |
| Motor cinemático con casts | Provisional aprobada | Adecuado para los requisitos actuales |
| `NetworkTransform` | Provisional aprobada | Debe validarse en prefab y Play Mode |
| Máscara de bloqueos | Extensión cercana | Se agrega cuando exista más de una causa real |
| Pipeline de modificadores | Extensión futura | Solo cuando exista un modificador real |
| Interfaz del motor | Extensión futura | Solo con segunda implementación |
| Event Bus | Descartado para v1 | No existe necesidad concreta |
| Colisión jugador-jugador | Pendiente | Requiere política de diseño y red específica |

---

## 26. Plan incremental

### Etapa 1: configuración y motor mínimo

Objetivo:

- Crear configuración data-driven.
- Crear motor cinemático con una API pequeña.

Archivos:

- `PlayerMovementConfig.cs`.
- `Kinematic2DMovementMotor.cs`.

Validaciones automatizables:

- Input diagonal limitado.
- Desplazamiento calculado según velocidad y delta.
- Cast impide atravesar un collider estático.
- Sliding conserva movimiento tangencial.

### Etapa 2: integración con Fusion

Objetivo:

- Consumir `PlayerNetworkInput` desde `FixedUpdateNetwork`.
- Ejecutar movimiento predicho y autoritativo.

Archivo:

- `NetworkPlayerMovementController.cs`.

Validaciones:

- Host puede mover su jugador.
- Cliente puede mover su jugador.
- El cliente mantiene respuesta local predicha.
- El host corrige divergencias.
- Un proxy no consume input local.

### Etapa 3: prefab y sincronización

Objetivo:

- Incorporar los componentes necesarios al prefab.
- Configurar sincronización de transformación.

Cambios manuales:

- `NetworkTransform`.
- `Rigidbody2D`.
- `Collider2D`.
- Controller.
- Motor.
- Config asset.
- Layers y collision mask.

Validaciones:

- Host y cliente observan el mismo movimiento.
- No aparecen teletransportes constantes.
- La colisión funciona en ambos peers de simulación.

### Etapa 4: presentación desacoplada

Objetivo:

- Crear `PlayerMovementPresenter`.
- Actualizar animator y facing desde estado renderizado.

Validaciones:

- El presenter no escribe estado de gameplay.
- Los proxies usan su estado renderizado, no input local.
- Inicio y final visual de movimiento no requieren Event Bus.

### Etapa 5: primera restricción real

Objetivo:

- Incorporar la primera causa concreta de bloqueo.
- Extraer máscara acumulable solo si existen múltiples causas o una necesidad inmediata de escalabilidad.

Validaciones:

- Bloquear movimiento produce intención efectiva cero.
- Retirar una razón no elimina otras.
- El estado se restaura correctamente durante resimulación.

### Etapa 6: primera extensión real

Implementar sprint, slow o dash cuando el diseño lo requiera; knockback ya sigue Doc 18 §6 (§20.6).

Solo en esta etapa se evalúa extraer:

- Pipeline de modificadores.
- Compositor de desplazamientos.
- Clase pura de simulación.
- Interfaz del motor.
- Eventos discretos.

---

## 27. Trazabilidad de criterios de aceptación

| Criterio | Responsable | Estado | Ejecución | Validación |
| --- | --- | --- | --- | --- |
| Recibir intención | `NetworkPlayerMovementController` | Input por tick | `FixedUpdateNetwork` | Host y cliente responden a WASD |
| Aplicar velocidad configurable | Controller + `PlayerMovementConfig` | Config local compartida | Tick de simulación | Distancia recorrida coincide con velocidad |
| Resolver colisiones | `Kinematic2DMovementMotor` | Estado físico | Cada solicitud de movimiento | No atraviesa paredes y desliza |
| Separar visuales | `PlayerMovementPresenter` | Estado visual derivado | `Render` o ciclo visual aprobado | Animator no modifica movimiento |
| Habilitar/deshabilitar control | Controller y restricción autoritativa | Local o `[Networked]` según caso real | Tick de simulación | Movimiento cero mientras está bloqueado |
| Sincronizar jugadores | Fusion + `NetworkTransform` | Transformación replicada | Snapshots/render | Ambos peers observan posiciones coherentes |
| Mantener predicción | Fusion + Controller | Estado predicho | `FixedUpdateNetwork` | Cliente local responde sin esperar round trip |
| Tolerar resimulación | Controller y motor | Estado reproducible | Reejecución de ticks | Sin side effects irreversibles duplicados |

---

## 28. Riesgos y mitigaciones

| Riesgo | Probabilidad | Impacto | Mitigación | Reevaluación |
| --- | --- | --- | --- | --- |
| Configuración incorrecta de `NetworkTransform` | Media | Alto | Probar host/cliente antes de agregar presentación | Etapa 3 |
| Geometría diferente entre peers | Baja/Media | Alto | Mantener colliders y layers dentro del contenido compartido | Etapa 3 |
| Jitter entre Rigidbody2D y NetworkTransform | Media | Medio/Alto | Validar modos de actualización e interpolación | Etapa 3 |
| Duplicar posición o velocidad en red | Media | Medio | Revisar toda nueva propiedad `[Networked]` | Cada extensión |
| Controlador crece demasiado | Media | Medio | Extraer reglas puras cuando existan múltiples fuentes o modos | Primera extensión real |
| Eventos predichos duplicados | Media | Medio | Usar presentación state-driven y confirmar sucesos discretos | Al agregar efectos |
| Layers inexistentes o mal configuradas | Alta | Alto | Definir layers antes de probar colisiones | Etapa 3 |
| Colisiones jugador-jugador producen divergencia | Alta si se habilitan | Alto | Mantenerlas fuera de v1 y diseñar política específica | Antes de habilitarlas |
| Física 2D diverge durante resimulación | Baja/Media | Medio | Mantener resolución simple, casts estáticos y host autoritativo | Pruebas con latencia |
| UI local se convierte en autoridad de gameplay | Media | Medio | Separar input suppression de bloqueos autoritativos | Al implementar UI |

---

## 29. Pruebas futuras

### 29.1 Edit Mode

- `MoveDirection` diagonal se limita a magnitud uno.
- Input cero produce desplazamiento cero.
- Velocidad configurable produce el desplazamiento esperado.
- Un bloqueo produce movimiento voluntario cero.
- Múltiples bloqueos no se pisan.
- El motor selecciona el impacto más cercano.
- El motor respeta skin width.
- El motor conserva la componente tangencial al deslizar.
- El motor no genera asignaciones por tick en su camino principal.

### 29.2 Play Mode automatizable

- State Authority mueve el jugador.
- Input Authority ejecuta predicción.
- El proxy no procesa input local.
- `NetworkTransform` replica el resultado.
- La corrección no rompe el estado del motor.
- Ausencia de input produce comportamiento estable.
- Deshabilitar control detiene movimiento voluntario.

### 29.3 Validación manual

- Revisar prefab completo.
- Revisar collider y dimensiones.
- Revisar layers.
- Revisar collision mask.
- Revisar comportamiento en esquinas.
- Revisar sliding.
- Revisar jitter.
- Revisar correcciones bajo latencia.
- Revisar pérdida de paquetes.
- Revisar que el presenter no controle el root.
- Revisar movimiento simultáneo de varios jugadores.

---

## 30. Decisiones pendientes

Antes o durante la implementación se debe definir:

- Forma y tamaño del `Collider2D`.
- Layers de mundo y jugador.
- Política de triggers.
- Si el jugador colisiona con otros jugadores.
- Configuración exacta de `NetworkTransform` e interacción con `Rigidbody2D` (resuelto: la posición debe aplicarse tanto a `_rigidbody.position` como a `transform.position` en el mismo tick de simulación para que `NetworkTransform` la capture correctamente).
- Valor inicial de velocidad.
- Skin width.
- Máximo de iteraciones.
- Si v1 necesita una máscara de bloqueos o una política mínima compatible.
- Qué datos públicos requiere el presenter.
- Si `AimWorldPosition` y `Buttons` deben permanecer en `PlayerNetworkInput` antes de tener acciones activas.

Estas decisiones no cambian los límites principales entre input, simulación, motor y presentación.

---

## 31. Checklist arquitectónico

- [x] El input local está separado de la simulación.
- [x] Fusion transporta intención por ticks.
- [x] El movimiento se ejecuta en `FixedUpdateNetwork`.
- [x] State Authority conserva autoridad final.
- [x] Input Authority puede ejecutar predicción.
- [x] Los proxies no generan movimiento voluntario.
- [x] La posición tiene una sola fuente autoritativa.
- [x] `NetworkTransform` no se trata como fuente independiente.
- [x] No se sincroniza `SimulatedVelocity` en v1.
- [x] La configuración es data-driven.
- [x] El estado runtime no vive en ScriptableObjects compartidos.
- [x] El motor no depende de Fusion.
- [x] La presentación no modifica gameplay.
- [x] El movimiento continuo no depende de eventos.
- [x] No se incorpora Event Bus.
- [x] No se crean interfaces especulativas.
- [x] Knockback implementado como desplazamiento externo por perfil acumulativo (Doc 18 §6).
- [x] Supresión local y bloqueo autoritativo son conceptos distintos.
- [x] La arquitectura permite agregar extensiones sin reemplazar el flujo completo.

---

## 32. Arquitectura aprobada para v1

La arquitectura v1 se compone de cuatro responsabilidades nuevas principales:

```text
PlayerMovementConfig
NetworkPlayerMovementController
Kinematic2DMovementMotor
PlayerMovementPresenter
```

El flujo de entrada existente se mantiene:

```text
PlayerInputReader
    → FusionInputProvider
    → PlayerNetworkInput
```

La simulación se ejecuta en ticks de Fusion. State Authority determina el resultado definitivo e Input Authority puede ejecutar la misma lógica de forma predicha. El motor cinemático resuelve colisiones sin conocer Fusion, mientras que la presentación observa el estado renderizado sin modificarlo.

La arquitectura evita implementar infraestructura prematura, pero conserva límites claros para incorporar bloqueos, modificadores y desplazamientos externos cuando aparezcan requisitos reales.
