# Guía de Diseño de Niveles — Sistema de Elevación y Verticalidad (US-94 / Doc 24)

> Guía práctica para Game Design y Level Design sobre cómo funciona el sistema de alturas, qué prefabs/assets ya existen y cómo adaptar `CatacombsMap.unity` para trabajar con múltiples niveles.
> Escena de referencia funcionando de punta a punta: `Assets/Scenes/CatacombsElevationTest.unity`.

---

## 1. Cómo funciona el sistema (resumen simple)

El mapa sigue siendo 2D top-down, pero cada entidad, pared, suelo y objeto conoce su **cota (altura lógica)**:

- **`Lower (Z-1)`:** nivel inferior / cripta / subsuelo.
- **`Base (Z0)`:** nivel principal / intermedio (valor por defecto de cualquier objeto sin configurar).
- **`Upper (Z+1)`:** nivel superior / balcón / entrepiso.

### Reglas clave en runtime
- **Aislamiento físico por cota:** dos entidades en el mismo `(X, Y)` pero en cotas distintas **no colisionan ni se golpean en melee**, y las paredes de una cota no bloquean el movimiento, ni el `VisionFog`, ni el LOS/pathfinding de enemigos en otra cota.
- **Piso superior = Techo del piso inferior (Oclusión Dinámica):** cuando dos niveles se superponen en el mismo `(X, Y)`, el piso superior oculta lo que hay abajo. En cuanto el jugador entra por debajo (caminando o cayendo por un agujero), el piso superior desaparece suavemente (`0.15s`) solo para ese jugador y vuelve a aparecer (`0.25s`) al salir.
- **Visión y combate entre cotas:** un suelo sólido bloquea visión y disparos entre pisos. Si hay una **abertura abierta** (suelo quebradizo roto), jugadores y enemigos pueden verse y **dispararse proyectiles** a través del agujero en ambos sentidos. El ataque melee siempre exige misma cota.
- **Caídas y daño:** caer **1 cota** inflige **8% de MaxHP** de daño verdadero + `Landing` breve (`0.25s`) + slow (`0.75s`). Caer **2 cotas** inflige **30% de MaxHP** + `Landing` (`0.70s`) + slow (`1.50s`). Durante la caída el input del jugador queda bloqueado.
- **Enemigos al caer:** todos los enemigos actuales (incluidos los espectros, según Doc 24 §9) reciben daño de caída y nunca se teletransportan de vuelta. Si existe una escalera estructural válida para volver a su zona original, intentan regresar; si quedan aislados, reasignan su zona de guardia a la cota donde cayeron y toman la `EnemyPatrolRoute` más cercana.

---

## 2. Objetos, prefabs y assets disponibles

| Elemento | Asset / Prefab / Componente | Uso y comportamiento |
| --- | --- | --- |
| **Configuración global** | `Assets/Scriptable Objects/Elevation/DefaultElevationConfig.asset` | Centraliza todos los parámetros balanceables (integridad, costos de desgaste, tiempos de caída/oclusión, velocidades de escalera/soga, % de daño de caída, atenuación de audio y ruido). |
| **Suelo Quebradizo** | `Assets/Prefabs/Elevation/BreakableFloor.prefab` (`NetworkBreakableFloor` + `NetworkDeployableConnection`) | Empieza intacto con **6 de integridad** compartida (caminar 1u = `-1`, ataque pesado = `-3`, habilidad de impacto al suelo = `-6`, otros ataques/flechas = `0`). Al llegar a `0` entra en `Warning` (`0.5s` con temblor/parpadeo) y se rompe de forma irreversible en un pozo. Cualquier personaje que esté encima o camine después sobre el agujero cae derecho hacia el piso inferior. |
| **Escalera Estructural** | Componente `StructuralStairZone` | Conecta dos cotas adyacentes (`Z-1 ↔ Z0` o `Z0 ↔ Z+1`) en ambos sentidos. Permite caminar, correr, apuntar y atacar con transición continua de altura. No consume stamina. |
| **Escalera Portátil** | `Assets/Scriptable Objects/Loot/Definitions/UTIL_PORTABLE_LADDER.asset`<br>`Assets/Prefabs/Loot/LootPickup_PortableLadder.prefab` | Utilidad no apilable (1 unidad por slot), equipable en QuickSlot `1–4` o usable desde inventario (`Usar`). Se instala **solo desde la cota superior** sobre un agujero abierto de **1 cota** (`2.0s` canalizado; cancelar no consume el ítem). Persistente toda la expedición; cualquier jugador presiona **Interactuar** para subir (`W`) o bajar (`S`) sin daño de caída ni consumo de stamina. |
| **Soga** | `Assets/Scriptable Objects/Loot/Definitions/UTIL_ROPE.asset`<br>`Assets/Prefabs/Loot/LootPickup_Rope.prefab` | Utilidad no apilable, equipable en QuickSlot `1–4` o desde inventario (`Usar`). Se instala **desde la cota superior** sobre aberturas de **1 o 2 cotas** (`1.5s` canalizado). Cuelga verticalmente hacia el piso inferior (más lenta que la escalera y más vulnerable a knockback). |
| **Paredes por cota** | Componente `ElevationSurfaceCollider` | Se agrega a cada Tilemap de colisión (`WorldCollision`) para indicar si pertenece solo a `Lower`, `Base`, `Upper`, o si atraviesa todos los pisos (`SpansAllBands = true`). |
| **Techos / Pisos ocluibles** | Componente `DynamicOcclusionSector` | Se coloca sobre el área de un piso superior superpuesto; referencia los `TilemapRenderer` / `SpriteRenderer` de ese piso superior (suelo, paredes y suelos quebradizos de esa cota) para ocultarlos al caminar por debajo. |
| **Patrulla de enemigos** | Componente `EnemyPatrolRoute` | Ruta circular de waypoints asignable en `_patrolRoute` de `EnemyMovementAIController` (en Inspector o para enemigos colocados en escena). |

---

## 3. Cómo adaptar `CatacombsMap.unity` a varios pisos

Actualmente `CatacombsMap.unity` tiene todo en un único nivel (`Z0 / Base`). Para convertir zonas del mapa a múltiples alturas sin romper el resto:

1. **Separar los Tilemaps de suelo por cota (Sorting Layer `Floor`):**
   - `Floor_Z-1` (`Order 0`) para sótanos/criptas.
   - `Floor_Z0_Open` (`Order 10`) para el piso principal abierto y las zonas que pasan por debajo de `Z+1`.
   - `Floor_Z0_Over_Z-1` (`Order 10`) para los tramos de `Z0` que hacen de techo sobre `Z-1`.
   - `Floor_Z+1` (`Order 20`) para entrepisos/balcones que pasan por encima de `Z0`.
2. **Separar los Tilemaps de paredes (`Layer = WorldCollision`) y agregar `ElevationSurfaceCollider`:**
   - **Paredes perimetrales / columnas completas:** `SpansAllBands = true` (bloquean en todos los pisos).
   - **Paredes o barandas exclusivas de un piso:** `SpansAllBands = false` + `Band = Lower / Base / Upper` (así el piso superior tiene barandas en `Upper` que **no bloquean** al jugador cuando camina por debajo en `Base`).
   - **Espalda de escaleras superpuestas:** si una escalera sube a un piso superpuesto, agregar una fila de pared `Base`-only detrás del borde superior para que nadie camine desde abajo hacia la parte trasera de la escalera.
3. **Configurar `DynamicOcclusionSector` sobre cada piso superpuesto:**
   - Crear un GameObject centrado en el sector superior (ej. `RoofSector_Z+1_Over_Z0`) con `DynamicOcclusionSector`.
   - Configurar `SectorBand` (`Upper` si tapa `Z0`, `Base` si tapa `Z-1`), `SectorHalfExtents` cubriendo el área del piso superior (con `+0.2` de margen) y arrastrar a `_sectorRenderers` el `TilemapRenderer` del suelo superior, sus paredes de esa cota y los `SurfaceVisual` de sus `BreakableFloor`.
4. **Conectar pisos con escaleras estructurales (`StructuralStairZone`):**
   - Pintar los tiles de escalera de `Catacombs-Atlas` en el Tilemap `Access`.
   - Colocar un `StructuralStairZone` encima asignando `LowerBand`, `UpperBand` (diferencia siempre de 1 cota), `LowerAnchor` (extremo Sur), `UpperAnchor` (extremo Norte) y `HalfWidth`.
5. **Agregar suelos quebradizos (`BreakableFloor.prefab`):**
   - Instanciar `BreakableFloor.prefab` en el punto exacto donde el piso superior se superpone al inferior.
   - Dejar el hijo `Receptor` en `LocalPosition = (0, 0, 0)` (mismo XY) y configurar `UpperBand` y `LowerBand` (1 o 2 cotas hacia abajo) tanto en `NetworkBreakableFloor`, `NetworkDeployableConnection` como en `Receptor`.
   - Ajustar `Sorting Order` de `SurfaceVisual` según su cota (`25` en `Z+1`, `15` en `Z0`).
6. **Asignar cota inicial a enemigos y pickups:**
   - En cada enemigo colocado en `Z-1` o `Z+1`, configurar `EntityElevationNetworkController._initialBand`.
   - En cada pickup o cofre fuera de `Z0`, configurar `WorldObjectElevation._initialBand`.
   - *(Tip)* En `CatacombsMap`, cualquier entidad/objeto no tocado queda en `Base (Z0)` automáticamente.

---

## 4. Qué tener en cuenta durante el diseño (Checklist LD / GD)

- **Superposición real en XY:** los pisos conectados por un `BreakableFloor` deben superponerse en las mismas coordenadas `(X, Y)` para que al caer el jugador aterrice justo debajo del agujero y el techo desaparezca de forma coherente.
- **Sin soft-locks (regla obligatoria de receptores):** toda zona donde aterrice un `BreakableFloor` debe tener **salida estructural segura** (ej. una `StructuralStairZone` cercana) para que ningún jugador quede encerrado si no tiene soga ni escalera portátil.
- **Zonas prohibidas para suelos quebradizos:** nunca colocar un `BreakableFloor` ni su `Receptor` sobre puntos de spawn de jugadores ni dentro de un Santuario de Extracción (`ExtractionSanctuary`).
- **Orientación de escaleras y desplegables:** el arte y el control de escalado (`W` = subir, `S` = bajar) asumen orientación **Norte = Arriba (+Y)** y **Sur = Abajo (-Y)**. Dejar espacio caminable libre justo al Norte (`+1.35u`, borde superior) y al Sur (`-1.40u`, base inferior) de cada `BreakableFloor` para poder instalar y trepar sin chocar contra paredes.
- **Patrullas cerca de suelos quebradizos:** si un enemigo patrulla en un piso superior con suelos quebradizos, trazá los waypoints **alrededor** de las losas (no por el centro) para que no las rompa solo antes de que lleguen los jugadores.
- **Enemigos y capacidades verticales:**
  - Terrestres estándar (`NetworkEnemy`, `NetworkEnemyRanged`) y Espectros (`NetworkEnemySpecter`): usan escaleras estructurales, desgastan suelos quebradizos y reciben daño de caída (Doc 24 §9); **no** usan escaleras portátiles ni sogas, y no cambian de cota libremente.
- **Distribución de loot vertical:** `UTIL_PORTABLE_LADDER` y `UTIL_ROPE` ya están registrados en `LootDefinitionCatalog.asset` — se pueden agregar a tablas de contenedores o colocar directamente como `LootPickup_*` en zonas elevadas o previas a desniveles.
- **Balance sin tocar código:** todos los valores de gameplay (integridad, daño de caída, tiempos de instalación, velocidades de trepada, rangos de ruido y atenuación de audio) se ajustan desde `DefaultElevationConfig.asset`.
