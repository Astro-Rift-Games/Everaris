# FIX-17 — Validación multi-aplicación del ciclo de raid en Party

HacknPlan FIX-17 (ID 684). Rama `New-Testing`, base `01dfbb86`. Unity `6000.6.8f1`, Fusion `2.1.1`, Multiplayer Play Mode (MPPM) `3.0.0`, Pipeline `1.0.1`.

**Estado (2026-12-30): los 32 casos tienen resultado. 31 pasan y C5 está BLOQUEADO por falta de memoria para un tercer proceso.** La validación encontró 10 defectos; los 10 están corregidos con tests y los casos afectados se repitieron (sección 6). Ningún caso ejecutado deja al jugador trabado sin mensaje. Los casos Duo corrieron con dos Editores en la misma máquina.

Fuentes: Game Design 01 §8-14 y 02 §7-18; `TownRaidQueueArchitecture.md`; `LobbyAndSessionTransitionArchitecture.md`; `RaidConnectivityContinuityArchitecture.md`.

## 1. Entorno

| Elemento | Valor |
| --- | --- |
| Instancias | Escenario versionado `Assets/Settings/PlayMode/2 players.asset`: Editor principal + clon Player 2. Los casos de 3 procesos agregan Player 3. |
| Backend | Local: `npm run dev:mem` (Mongo en memoria) y menú `Grimhold/Backend/Use Local Backend (localhost:3000)`. No usar el desplegado para los casos con fallos inducidos. |
| Cuentas | `dev:mem` crea solo `tester_a`. `tester_b` se crea con `npm run seed`, con `MONGODB_URI` definida en la sesión y apuntando a la URI que imprime `dev:mem`. Sin definirla, el seed usa la base de `backend/.env`. |
| Protocolos de inventario | Iniciar `dev:mem` y el seed con `INVENTORY_PROTOCOL_GATE`, `INVENTORY_INSTANCE_…`, `_GEM_…`, `_SOCKETS_…`, `_IMBUE_…`, `_PROVENANCE_…`, `_NECKLACE_…` y `_TRACEABILITY_PROTOCOL_GATE` en `true`. Sin ellos el seed crea inventarios v1 y el Entrenador responde "Tu inventario cambió o necesita actualizarse". |
| Equipamiento | Un arma equipada por jugador (el Entrenador da una de entrenamiento). Sin arma, Listo se rechaza. |
| Photon | Real, con la configuración del proyecto. |
| Memoria | Cerrar otras aplicaciones y reiniciar el Editor antes de empezar. Medido: Editor 3,5 GB, clon 2,5 GB y unos 1,6 GB por cada proceso de importación. Con 15,6 GB de RAM hubo que cerrar los procesos de importación; un primer intento bajó la memoria comprometible a 0,3 GB. |

Tiempos que definen cuánto esperar:

| Ventana | Valor |
| --- | --- |
| Confirmación (ACK) de lanzamiento | 15 s |
| Salida de Town | 15 s por etapa, hasta dos etapas |
| Cliente esperando que exista la sala / ser admitido | 40 s / 30 s |
| Host esperando a todo el equipo | 75 s |
| Presupuesto de reconexión en Dungeon | 30 s (valor actual del asset; el de producción documentado es 300 s) |
| Restauración de la Party al volver a Town | 45 s; después, Party Solo |

## 2. Evidencia por caso

1. Antes de cada caso, anotar la longitud de cada log: `Project Grimhold/Logs/Editor.log` y `Project Grimhold/Library/VP/mppm*/Logs/Editor.log`.
2. Al terminar, guardar el tramo nuevo de cada instancia en `odd/evidence/fix-17/<caso>-<instancia>.log`. Git ignora los `.log`: versionar los offsets y citar las líneas decisivas en la sección 3.
3. Capturar la pantalla de ambas instancias en el momento del mensaje o del estado final.
4. Registrar quién es autoridad de Town, Host de raid y Cliente. El log `Release revision N stage S` lo confirma.

Líneas útiles: `[RaidAdmissionTrace]`, `Release revision`, `Launch revision`, `[HM-MULTI]`, `[AUDIT]`.

**Criterio común (AC2).** En todos los casos, cada instancia termina en Town, Dungeon, Resultados o menú principal, con controles utilizables y un mensaje si algo falló. Después del caso se puede preparar otra expedición sin reiniciar la aplicación. Si no, FALLA.

## 3. Matriz

Resultado: PENDIENTE, PARCIAL, PASA, FALLA o BLOQUEADO. Ruta: **R** = ejecutable por control remoto del Editor; **H** = requiere una persona jugando; **R/H** = mixto.

### A. Lanzamiento exitoso

| Caso | Pasos | Esperado | Ruta | Resultado | Evidencia |
| --- | --- | --- | --- | --- | --- |
| A1 Solo | Crear, Listo, Iniciar | Entra a Dungeon; siempre hay texto de estado | R | PASA | Solo: "Conectando a la incursión…" visible durante todo `ConnectingRaid` (muestreo de textos en `A1b-A.log`; capturas `A1-6` a `A1-9`) |
| A2 Duo, autoridad de Town = Host de raid | El que tiene la autoridad crea; el otro se une por código | El Cliente sale primero y el Host último; ambos en Dungeon con el mismo equipo | R | PASA | 2 de 2 lanzamientos. El log libera primero al Cliente y último a la autoridad; cada HUD muestra a su compañero. `A2-*.png`, `A2-*.log`, `A2r-*.log` |
| A3 Duo, autoridad de Town ≠ Host de raid | Crea el que no tiene la autoridad | El Host de raid sale solo primero y la autoridad última; ambos en Dungeon | R | PASA | Falló en 2 de 3 lanzamientos (defecto 2). Después de la corrección, 5 de 5 correctos. Antes: `A3-*`, `A3r-*`, `A3-3-*`, `A3d-*`; después: `N1-*.log`, `N3-*.log`, `A4-*.log`, `R1-*.log` |
| A4 Segundo ciclo | Repetir A2 después de volver, sin reiniciar | Igual que A2, con código nuevo | R/H | PASA | Segundo ciclo sin reiniciar, con código nuevo y autoridad distinta del Host. `A4-*.log` |

### B. Rechazo y cancelación antes de Dungeon

Game Design 01 §14: sin pérdida de loot ni XP, y sin derrota. El equipamiento reservado vuelve.

| Caso | Pasos | Mensaje o estado esperado | Ruta | Resultado | Evidencia |
| --- | --- | --- | --- | --- | --- |
| B1 Listo sin arma | Marcar Listo sin arma equipada | Aviso del Entrenador; sigue No Listo | R | PASA | "Necesitás un arma equipada para salir de expedición. Pedile una al Entrenador."; sigue Preparando. `B1-main.png` |
| B2 Código inexistente | Unirse con un código inválido | Motivo específico | R | PASA | "No existe ninguna preparación con ese código." `B2-main.png` |
| B3 `HostLeft` | El Host sale con el Cliente en la sala | "El Host abandonó la preparación. La sala fue disuelta." | R | PASA | "El Host abandonó la preparación. La sala fue disuelta." `B3-1-B.png`, `B3-*.log` |
| B4 `HostDisconnected` | Cerrar el proceso del Host en la sala | "El Host se desconectó. La preparación fue disuelta." | R | PASA | "El Host se desconectó. La preparación fue disuelta." El corte fue un cierre del runner del Host, no del proceso. `B4-1-*.png`, `B4-*.log` |
| B5 `MemberDisconnected` | Cerrar el Cliente después de Iniciar y antes de su salida | "...un integrante se desconectó." El Host conserva la sala o Town | R | PASA | "Se canceló la expedición: un integrante se desconectó." El Host quedó en Town, conservó la Party y creó otra sala; el Cliente volvió solo a Town. El corte fue un cierre del runner del Cliente, no del proceso. `B5-1-*.png`, `B5-*.log` |
| B6 `AcknowledgeTimeout` | Demorar más de 15 s la reserva del Cliente en el backend local | "...expiró el tiempo de confirmación de los integrantes." en ambos | R | PASA | Mismo mensaje en ambos. El equipo del Cliente no volvía hasta el lanzamiento siguiente (defecto 6); después de la corrección vuelve en el momento. Antes: `B6-1-*.png`, `B6-*.log`; después: `B6-2-*.png`, `B6r-*.log` |
| B7 `MemberRejectedLaunch` | Hacer que el backend local rechace la reserva del Cliente | "...un integrante no pudo confirmar su preparación." en ambos | R | PASA | Host: "...un integrante no pudo confirmar su preparación."; Cliente, cuya reserva falló: "No se pudo reservar el loadout de la expedición." `B7-1-*.png`, `B7-*.log` |
| B8 `ReleaseTimeout` | Suspender el proceso ya liberado durante más de 15 s | "...se agotó el tiempo de salida."; al reanudarlo no queda trabado | R | PASA | "...se agotó el tiempo de salida." en ambos. El Cliente retenido 22 s siguió utilizable en Town y el equipo de los dos volvió. Se retuvo su coordinador, no el proceso completo. `B8-1-*.png`, `B8-*.log` |
| B9 `ReleaseFailed` | Sin forma natural conocida de provocarlo; requiere inducir el fallo | "...no se pudo completar la coordinación de salida." | R | PASA | Fallo inducido en la autoridad. Host: "...no se pudo completar la coordinación de salida." El Cliente ya había salido: agotó su espera y volvió con "Volviste al pueblo". `B9-1-*.png`, `B9-2-B.png`, `B9-*.log` |
| B10 Backend caído | Detener el backend local antes de Iniciar | Mensaje de servicio o de reserva; vuelve a Town | R | PASA | Ambos apuntados a un puerto sin servidor. A los 3 s, Host: "...un integrante no pudo confirmar su preparación."; Cliente: "No se pudo reservar el loadout de la expedición." `B10-1-*.png`, `B10-*.log` |
| B11 Cliente perdido en Conectando | Cerrar el Cliente después de salir de Town y antes de ser admitido | El Host cancela y vuelve a Town; nunca empieza como Solo (GD 02 §8) | R | PASA | Cliente cortado en cada intento desde `ConnectingRaid`: el Host ve "Compañero: conectando…", nunca empieza como Solo, cierra a los 75 s (`DeadlineExpired`, 1/2) y vuelve a Town con "Volviste al pueblo — No se pudo completar la conexión"; ambos recuperan el equipo sin reserva pendiente (`B11-3-A.png`, `B11-4-A.png`, `B11b-A.log`, `B11b-B.log`). Un único corte temprano se recuperó solo: el Cliente reintentó y entró |
| B12 Host perdido en Conectando | Cerrar el Host de raid antes de abrir la sala | El Cliente vuelve a Town dentro de su ventana de 40 s, con mensaje | R | PASA | Host: "No se pudo completar la conexión. Volvé a intentar."; Cliente a los 40 s: "El servicio multijugador no está disponible en este momento...". `B12-1-*.png`, `B12-*.log` |

### C. Desconexión en Dungeon

| Caso | Pasos | Esperado | Ruta | Resultado | Evidencia |
| --- | --- | --- | --- | --- | --- |
| C1 Reconexión del Cliente | Cortar el Cliente y volver dentro del presupuesto | Recupera su personaje en el estado actual | R/H | PASA | Volvió a su personaje, también con la extracción en curso. `C1-*.png`, `C1-*.log` |
| C2 Continuar sin compañero | Agotar el presupuesto y confirmar | El ausente sufre derrota definitiva; el otro puede extraer solo | R/H | PASA | Cliente cortado en plena raid y sin volver: A ve "Desconectado: 27s…", a los 30 s aparece "Continuar sin compañero", el compañero pasa a "Abandonado" (`alive=False`) y A extrae solo. B ve en el tablón "Tenés una expedición en curso"; al intentar volver con la raid cerrada recibe "Volviste al pueblo" y puede crear otra. B pierde el equipo llevado (`C2-1` a `C2-6`, `C2-A.log`, `C2-B.log`) |
| C3 Desconexión en la cuenta regresiva | Cortar el Cliente en el Santuario con la cuenta en curso | Se cancela e identifica al ausente; sin controladores `InProgress` (FIX-30) | R/H | PASA | "Extracción bloqueada: Bravo está desconectado"; los dos controladores quedaron en `None`. `C3-1-A.png`, `C3-*.log` |
| C4 Salida abrupta del Host en Duo | Cerrar el proceso del Host | El Cliente continúa por Host Migration o vuelve a Town con mensaje | R/H | PASA | Proceso del Host terminado de golpe con los dos en la raid: el Cliente quedó como nuevo Host en unos 16 s, con "Bravo salió. Alpha es el nuevo Host.", y pudo salir, volver a Town y preparar otra expedición. En una pasada anterior el Editor quedó congelado más de 40 s por un cartel de MPPM: volvió a Town con "Volver a la raid", y al usarla con la raid ya cerrada recibió "Volviste al pueblo". `C4-*.png`, `C4-*.log` |
| C5 Host Migration, 3 procesos | Party Duo + un Solo en la misma raid (procedimiento de FIX-48); cae el Host | Los otros dos continúan | H | BLOQUEADO | Necesita tres procesos y esta máquina no tiene memoria para el tercero (con dos Editores en Play quedaron entre 1,6 y 2,7 GB comprometibles; cada clon usa entre 2,5 y 3,2 GB). La migración con dos procesos se comprobó en C4. Falta repetirlo en un equipo con más memoria o con dos máquinas |

### D. Extracción, derrota y abandono

| Caso | Pasos | Esperado | Ruta | Resultado | Evidencia |
| --- | --- | --- | --- | --- | --- |
| D1 Extracción Solo | Cumplir la cuota, hacer el ritual y extraer | Resultados y loot acreditado una vez | H | PASA | Solo: botín tomado de un cofre con la interacción y la transferencia reales; Results muestra 3 pilas y 53 XP; el backend las recibió una sola vez (`experience` 0 → 53, secuencia de resultado 4 → 5). Los 53 XP son de loot y exploración: las bajas se forzaron por código y no contaron como eliminaciones, así que el XP de combate no se verificó (`D1-1-cofre.png`, `D1-2-resultados.png`, `D1-A.log`) |
| D2 Extracción conjunta | Ambos dentro del área | Extraen juntos; loot y XP acreditados a cada uno | H | PASA | Extrajeron juntos: el equipo de los dos volvió y hubo un recibo por jugador. No llevaban loot ni XP; la acreditación se comprobó en D1. `D2-1-*.png` |
| D3 Compañero fuera del área | Uno sale durante la cuenta | Se cancela y muestra el motivo; se puede reintentar | H | PASA | "Extracción cancelada: Bravo salió del área" y "Esperando a Bravo en el área (1/2)"; se reintentó. `D3-1-*.png`, `D3-*.log` |
| D4 Derrota de uno en la cuenta | Un miembro es derrotado definitivamente | Reinicia para el sobreviviente; el derrotado no queda `InProgress` (FIX-30) | R/H | PASA | El derrotado quedó en `None`; la cuenta se reinició para el sobreviviente, que extrajo. `D4-1-*.png`, `D4-*.log` |
| D5 Derrota total | Ambos derrotados, con otro equipo en el Santuario si hay 3 procesos | No pueden reiniciar el ritual; el otro equipo puede usarlo | H | PASA | Los dos caídos y luego derrotados con el ritual en curso: el ritual pasa a `Cancelled`, el Santuario rechaza a ambos (`TargetUnavailable`) y los dos ven DERROTA con "Volver al pueblo" (`D5-3-A.png`, `D5-3-B.png`, `D5b-*.log`); también con el ritual ya terminado (`D5-1`, `D5-2`). Que otro equipo pueda usar el Santuario no se comprobó: requiere un tercer proceso |
| D6 Espectador | El derrotado observa y luego sale | Resultados individuales sin afectar al compañero | H | PASA | Observó al compañero y salió con sus Resultados sin afectarlo. `D6-1-B.png` |
| D7 Abandono voluntario | Uno abandona por el menú | Vuelve a Town sin pasar a espectador; el otro continúa | R/H | PASA | Abandonó el Cliente: Resultados y Town; el Host siguió `Raiding`. `D7-*.png`, `D7-*.log` |

### E. Retorno a Town

| Caso | Pasos | Esperado | Ruta | Resultado | Evidencia |
| --- | --- | --- | --- | --- | --- |
| E1 Ambos dentro de 45 s | Volver casi juntos | Se restaura la Party Duo, sin preparación previa | R/H | PASA | La Party Duo se restauró en cerca de 1 s, sin preparación previa. `E1-*.log` |
| E2 Compañero aún en Dungeon | Volver uno solo | Antes de 45 s, bloqueo con aviso; después, Party Solo utilizable | R/H | PASA | "Tu compañero sigue en la Dungeon. Esperá a que termine su expedición."; a los 45 s, Solo utilizable. `E2-*.png`, `E2-*.log` |
| E3 Compañero vuelve después de 45 s | Continuar E2 | Ninguno queda bloqueado; pueden formar Party otra vez | R/H | PASA | Los dos pudieron volver a formar Party. `E2-*.log` |
| E4 Retorno del Host con el Cliente en raid | El Host termina y pide volver | Traspaso, o aviso de espera con el motivo | R/H | PASA | Falló antes de la corrección (defecto 3; `E4-1-A.png`). Después, con el Cliente conectado: traspaso en menos de 2 s y el Cliente extrajo como nuevo Host. Con el Cliente ausente: cuenta regresiva y retorno habilitado al agotarse su reconexión. `E4c-*`, `E4w-*` |

Total: 32 casos. La evidencia está en `odd/evidence/fix-17/`; los `.log` y las capturas son locales (las capturas pesan 25 MB y no se versionaron); `offsets.txt` indica el tramo de cada log.

Una quinta corrida Duo (`A3e`) se descartó: B arrastraba una oferta de reconexión por haber detenido Play en plena raid y no llegó a unirse.

En B2 el código se envió por el presentador, no por el campo de texto. Los demás pasos usaron los botones reales, salvo la apertura de los paneles de los NPC y del menú de raid.

## 4. Factibilidad de un escenario automatizado

**Conclusión: es factible en una máquina de desarrollo, sin dependencias nuevas en el proyecto. Se comprobó con el CLI de Unity `1.4.0`: dos aplicaciones reales controladas a distancia, desde el login hasta la Dungeon.** El camino recomendado es un orquestador externo sobre MPPM y Unity Pipeline. No es viable todavía en CI: el workflow actual no ejecuta Unity.

### Qué se comprobó

| Comprobación | Resultado |
| --- | --- |
| Escenario multi-instancia | `2 players.asset` declara Editor principal + Player 2 |
| Descubrimiento de instancias | `editor.playmode list_instances` devuelve puerto y ruta de cada Editor (hoy, solo el principal) |
| Ejecución remota de código | `eval` funciona en el Editor principal. Con poca memoria libre, el primer intento agotó 30 s |
| Tests `[Explicit]` por CLI | No se seleccionan: "No selected tests found", incluso con el nombre completo |
| Control remoto de un clon | **Funciona con el CLI `1.4.0`** (`--project-path` al directorio del clon; confirmado por PID). Con `1.0.0-beta.13` falla: "No Pipeline instance found" |
| Dos Editores en Play a la vez | Funciona: ambos llegaron a Play, con 2,8 a 4,5 GB comprometibles libres y sin procesos de importación |
| Flujo completo por control remoto en el Editor principal | Funciona: login, Town, arma, sala, lanzamiento, abandono y retorno (caso A1) |
| Flujo Duo por control remoto | Funciona: invitación, código, Listo, lanzamiento, corte inducido y evidencia de ambas instancias (A2, A3, B5) |

### Alternativas

| Opción | Cubre | Límite | Decisión |
| --- | --- | --- | --- |
| Dos runners en un proceso (`PeerModes.Multiple`, como `RaidDefeatedReconnectPlayModeTests`) | Admisión y reconexión dentro de la raid | `SessionConnectionCoordinator`, `ApplicationAuthContext` y `ApplicationStashContext` son únicos por proceso: no puede haber dos jugadores completos en Town | Mantener para reglas de raid; no sirve para el lanzamiento en grupo |
| MPPM + Pipeline, orquestado desde afuera | Dos aplicaciones reales con login, Town, lanzamiento y retorno | Memoria, Photon real y una licencia de Editor activa | **Recomendada** |
| Dos builds de desarrollo | Lo más parecido al producto | Requiere construir en cada cambio y exponer control en la build | Más adelante, para releases |

### Arquitectura propuesta

```text
Orquestador (Node, fuera de Assets)
 ├─ Backend local: dev:mem + dos cuentas, con demora o rechazo inducidos
 ├─ Editor principal ── Pipeline ── instancia A
 ├─ Clon Player 2    ── Pipeline ── instancia B
 └─ Evidencia: estado final, tramo de log y captura de cada instancia
```

- **Acciones:** por los mismos puntos de entrada que usa la interfaz (Crear, Unirse, Listo, Iniciar). No debe escribir estado replicado ni saltearse la vista: la validación de arma vive en el botón "Estoy Listo", y llamar directo al presentador la evita.
- **Esperas:** por estado observable (`SessionConnectionState`, fase de la raid) y con el límite de la ventana correspondiente. Nunca por tiempo fijo.
- **Fallos:** cierre o suspensión de un clon, y demora o rechazo en el backend local.
- **Resultado:** PASA solo si ambas instancias cumplen el criterio común y no hay excepciones nuevas en los logs.

Primer escenario: **A2**, seguido de **A3** y **B5**. Cubren el orden de salida, la admisión y la cancelación más probable. Los tres ya se corrieron con scripts provisorios, que no están en el repositorio. Un lanzamiento Duo tarda unos 30 s; A3 debe repetirse, porque una sola corrida no detecta su fallo.

### Riesgos

- Photon real introduce variación: un fallo de conexión se informa como BLOQUEADO, no como FALLA.
- FIX-48 registró clones que no cargaban `NetworkProjectConfig`; se resolvió desactivándolos y volviéndolos a activar.
- Los casos H necesitan combate y recorrido; automatizarlos exige atajos de desarrollo y queda fuera de este primer escenario.

## 5. Discrepancias para el responsable

- La autoridad de Town acepta Listo sin arma: `AuthorityTrySetReady` no la comprueba y el control es solo del cliente. El documento describe el control en Town y la revalidación al lanzar, así que no se registra como defecto; conviene que el responsable lo confirme.
- `TownRaidQueueArchitecture.md` decía que la continuidad pendiente "has no expiry today", pero el código la vence a los 45 s desde FIX-07 (`88957e3ec`). El documento ya se corrigió.
- Después de un abandono voluntario (D7), el jugador vuelve a Town en una Party Solo y puede crear una sala aunque su compañero siga en la Dungeon. El documento lo prevé ("Explicit abandonment tombstones the local claim"); conviene confirmar que sea la intención de diseño.

## 6. Defectos encontrados

HacknPlan #684 pedía cargar los defectos como tareas nuevas y dejar su corrección afuera. El responsable pidió corregirlos antes de cerrar la validación. No se crearon tareas.

| # | Hallazgo | Corrección | Comprobación |
| --- | --- | --- | --- |
| 1 | En Resultados, "VOLVER AL PUEBLO" se veía sin la última letra a 1280×720 | Ajuste del botón en `RaidMenuPanel.prefab` | Captura y `RaidMenuPrefabConfigurationTests` |
| 2 | A3: el Host admitía al Cliente y empezaba, pero el Cliente no confirmaba a tiempo y volvía a Town sin mensaje (2 de 5 lanzamientos) | El Host armaba la grilla de navegación con el Cliente ya conectado, se congelaba varios segundos y Fusion lo desconectaba. Ahora la arma antes de abrir la sesión; si la conexión se pierde igual, el Cliente deja de esperar y vuelve con aviso | A3 repetido: 5 de 5. Con el Host congelado 15 s, el Cliente vuelve con aviso y equipo, y el Host puede "Continuar sin compañero" (`X3-*`) |
| 3 | E4: tras abandonar, el Host no podía volver a Town si su compañero estaba desconectado | Cuenta regresiva visible; al agotarse la reconexión del ausente se habilita el retorno, y cerrar la raid lo deja derrotado | `E4c-*`, `E4w-*`, `RaidResultsReturnPolicyTests` |
| 4 | La continuidad de la Party se daba por restaurada un instante después de guardarla | Solo cuenta como restaurada si todos los integrantes están en Town | E1, E2, E3 y `TownPartyRulesTests` |
| 5 | Al cambiar la autoridad de Town se podía descartar un registro de identidad ya confirmado, que nunca se reenviaba | El nuevo período de autoridad empieza al recibir el registro, no después | `TownSenderAuthorityHardeningTests` |
| 6 | Al expirar el lanzamiento, el equipo del Cliente no volvía hasta el lanzamiento siguiente | La cancelación viaja por el directorio: la preparación se destruía en el mismo tick y se perdía su mensaje | `B6r-*` |
| 7 | El Host no veía que su compañero seguía conectando | "Compañero: conectando…" | B11, `RaidTeammateHudTests` |
| 8 | Si el backend no respondía al cancelar, la reserva vieja volvía con la sincronización y rechazaba todos los lanzamientos hasta volver a iniciar sesión | El juego recuerda el id exacto que devolvió y repite la devolución, en Town y antes de reservar | En vivo con el backend rechazando la devolución: la reserva reapareció, se devolvió sola y el lanzamiento siguiente entró (`P8-*.log`). `LaunchTicketReleaseTests` |
| 9 | Al volver a Town, un rechazo de identidad momentáneo dejaba al jugador sin Party y con el tablón deshabilitado, sin explicación, hasta volver a iniciar sesión (`T2-*`) | Reintento con espera creciente durante 30 s; si no alcanza, el tablón muestra el motivo | En vivo, 4 vueltas simultáneas: el rechazo apareció en 2 y se recuperó en cerca de 1 s (`T3-*.log`). `TownPartyIdentityRetryPolicyTests`, `TownPartyLocalAuthorityPlayModeTests` |
| 10 | Sin red, fallaban la raid y el regreso a Town, y la pantalla quedaba vacía y sin controles (`N1-*`) | Se vuelve al menú principal, con el motivo y "Reintentar" | En vivo sin Photon: ambos llegaron al menú; al reintentar con red volvieron a Town con su Party (`N2-*`). `FailedSessionMenuExitTests` |

### Hallazgos menores, sin corregir

- El Host repite en el log "TryAssign rejected… NoAuthority" en cada tick de Resultados después del cierre.
- Publicar el resultado de una derrota reintenta con `NO_ACTIVE_RESERVATION`.
- La barra de espectador muestra el id del perfil en vez del nombre y se superpone con el reloj.
- "[Desconectado: 21s]" sobresale un poco de su panel.
- Después de una migración, el panel del compañero ausente dice "Compañero: — / —" y no indica que está desconectado (`C4-3-despues.png`).
- En B12, el texto del Cliente culpa al servicio multijugador aunque el que falló fue el Host.
- Al intentar volver a una raid ya cerrada, el mensaje invita a "volver a intentar".
- Si el Cliente se pierde en plena raid, solo se entera de la expedición en curso al abrir el tablón.
- **Sin verificar:** si el Host se congela más de 10 s justo durante la admisión, el Cliente recupera su equipo mientras su personaje sigue en la raid del Host. El cuerpo estaba vacío en la prueba, pero no se descartó una duplicación con armas que sí caen.

### Límites de la validación

- Los cortes de B4, B5 y B8 a B12 se indujeron cerrando la conexión o reteniendo el coordinador, no el proceso. C4 sí terminó el proceso.
- La falta de red del defecto 10 se reprodujo con una caída real (`N1-*`); la comprobación del arreglo usó un servidor Photon inalcanzable.
- D1: el XP de combate no se verificó. D5: que otro equipo use el Santuario requiere un tercer proceso.

### Suites automáticas (2026-12-31)

| Suite | Total | Pasan | Fallan |
| --- | --- | --- | --- |
| EditMode | 14717 | 14707 | 10 |
| PlayMode | 1687 | 1641 | 46 |

- **Causada por FIX-17 y corregida (1, EditMode):** `CharcoalUiMigrationTests` fijaba el ancho anterior del botón del defecto 1. Se actualizó el manifiesto y la clase pasa 6/6; la suite completa no se repitió.
- **EditMode, previas (9):** las mismas clases que ya fallaban en la corrida de FIX-30: `ProjectileVisualAssignment` (5), `AudioConfigKeyValidation`, `EnemySpawnIntegration`, `RaidLootOriginWordCount` y `ConsumableUseAnimator`. Las de proyectiles y consumibles esta vez también fallan solas (dos instancias del mismo sprite); la causa no se determinó.
- **PlayMode, audio (45):** coinciden con la lista base de FIX-45: audio nativo desactivado y eventos que faltan en el banco de Wwise.
- **PlayMode, intermitente (1):** `TownPartyDirectoryMembership` falla en su propia medición de memoria. Falló también sola y pasó 2/2 después de recargar el Editor; ya figuraba como intermitente en TASK-413.
