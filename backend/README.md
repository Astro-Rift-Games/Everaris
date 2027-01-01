# Grimhold Backend

Node.js + Express + Mongoose backend para Project Grimhold.

## Requisitos

- Node.js 20+
- MongoDB Atlas o instancia local

## Setup local

1. Copiar `.env.example` a `.env` y completar los valores locales (nunca versionar `.env` ni credenciales reales).
2. `npm install`
3. `npm run dev`

## Variables de entorno

| Variable         | Requerida                  | Descripción                                                                 |
|------------------|----------------------------|-----------------------------------------------------------------------------|
| `PORT`           | Sí                         | Puerto del servidor                                                         |
| `NODE_ENV`       | No (default `development`) | Entorno de ejecución (`development`, `test`, `staging`, `production`)       |
| `MONGODB_URI`    | Sí                         | Connection string de MongoDB (sin placeholders en producción)               |
| `JWT_SECRET`     | Sí                         | Secreto HMAC-SHA256 para firmar JWT (mín. 32 caracteres de alta entropía en prod) |
| `JWT_EXPIRES_IN` | No                         | Duración del token en segundos (default: `3600`)                            |
| `JWT_REFRESH_EXPIRES_IN` | No                 | Duración del refresh token en segundos, entero positivo (default: `86400`; **placeholder**, Game Design no la definió) |
| `JWT_REFRESH_REUSE_GRACE_SECONDS` | No           | Ventana (segundos desde el primer uso) en la que re-presentar un refresh token ya rotado se trata como reintento de una respuesta perdida y no como robo; entero ≥ 0 (default: `30`; `0` = reuso estricto, revoca la familia) |
| `WEBHOOK_SECRET` | Sí en `production`         | Secreto compartido para endpoints internos/webhooks (mín. 32 caracteres en prod) |
| `INVENTORY_PROTOCOL_GATE` | No (default `false`) | Sólo `true` exige protocolo ≥ 2 y documentos v2/v3/v4, salvo que un gate posterior esté activo |
| `INVENTORY_INSTANCE_PROTOCOL_GATE` | No (default `false`) | Sólo `true` exige protocolo ≥ 3 y documentos v3/v4; tiene precedencia sobre el gate v2. No migra datos |
| `INVENTORY_GEM_PROTOCOL_GATE` | No (default `false`) | TASK-343: sólo `true` exige protocolo 4 y documentos v4 (instancias de gema); precedencia sobre los gates de instancias y v2; los personajes nuevos nacen v4. No migra datos |
| `INVENTORY_SOCKETS_PROTOCOL_GATE` | No (default `false`) | TASK-344: sólo `true` **y** `INVENTORY_GEM_PROTOCOL_GATE=true` exigen protocolo 5 y admiten documentos v5 y v6 (ranuras de gema en todo el equipamiento; los v6 son los de la imbución elemental); sin el gate de gemas no hace nada; los personajes nuevos nacen v5. No migra datos |
| `INVENTORY_IMBUE_PROTOCOL_GATE` | No (default `false`) | TASK-348: sólo `true` **y** `INVENTORY_SOCKETS_PROTOCOL_GATE=true` (que a su vez exige el gate de gemas) exigen protocolo 6 y documentos v6 (imbución elemental); sin el gate de ranuras no hace nada; los personajes nuevos nacen v6. No migra datos |
| `INVENTORY_NECKLACE_PROTOCOL_GATE` | No (default `false`) | US-95: sólo `true` **y** `INVENTORY_PROVENANCE_PROTOCOL_GATE=true` (con toda su cadena de gates) exigen protocolo 8, que es el esquema v7 más el slot de collar. No crea un esquema v8: los documentos admitidos y los personajes nuevos siguen siendo v7. Un cliente que ya envía `8` se acepta donde se acepta `7`, así que el backend se despliega primero y el gate se activa cuando los clientes están actualizados. No migra datos |
| `INVENTORY_TRACEABILITY_PROTOCOL_GATE` | No (default `false`) | US-102 / TASK-383: sólo `true` **y** `INVENTORY_NECKLACE_PROTOCOL_GATE=true` (con toda su cadena de gates) exigen protocolo 9 y documentos v8 (trazabilidad por unidad: `lots[]` FIFO en stackables y `traceability` / `gems[].traceability` en equipamiento y gemas; fusión de stacks mixtos según Doc 07 §6). Los personajes nuevos nacen v8 bajo el gate. No migra datos automáticamente; usar `scripts/migrate_loot_traceability.js` |
| `INVENTORY_SPLIT_ENABLED` | No (default `true`) | Habilita split por slot v2/v3 (sólo stacks, nunca instancias); sólo `false` lo deshabilita; independiente de ambos gates |
| `ENABLE_DEV_DEBUG_ROUTES` | No (default `false`) | Sólo `true` habilita `/character/debug/mock-fusion-result` fuera de producción |
| `ENABLE_LEGACY_EXTRACTION` | No (default `false`) | Sólo `true` habilita `/character/me/inventory/extraction` fuera de producción |
| `RESERVATION_REFUND_WINDOW_MS` | No (default `120000`) | FIX-95: ventana (ms desde `admittedAt`) en la que una reserva admitida aún puede reembolsarse antes del inicio efectivo. **Placeholder**: Game Design no ha definido N |

## Endpoints disponibles

- `GET /health` - Estado del servidor (y de la base de datos)

## Inventario: B1 expand (slots físicos)

Las secciones B1/B2/T6 documentan v1/v2. Para v3 y su cutover independiente, ver
[Instancias de equipamiento](#inventario-instancias-de-equipamiento-v3) abajo. Ningún despliegue
ni lectura realiza una migración implícita.

B1 amplía el formato y protege los datos; **no es el cutover**. B2 (T3, abajo) añade
operaciones por slot y recepción/capacidad v2. La migración explícita es T2.

### Formato y lectura

- `inventory.inventorySchemaVersion`: ausente o `1` = listas agregadas legacy; `2` = slots físicos.
  El esquema Mongoose tiene default `1`. La creación por `POST /character/me` y el seed
  crean versión `2` sólo con el gate activo, de lo contrario `1`. El seed usa la configuración
  validada del backend; nunca cambia la versión de personajes existentes.
- Las entradas de `stash`, `loadout` y `pendingReservation.items` aceptan
  `{ slot?, lootId, amount }`. `slot` es un entero no negativo opcional para compatibilidad v1.
  Los subdocumentos siguen siendo estrictos: campos futuros deben declararse en su propio expand;
  no se persisten campos arbitrarios recibidos del cliente.
- `GET /character/me/inventory` incluye `inventorySchemaVersion`. En v2 devuelve las tres listas
  ordenadas por `slot`, conservando duplicados de `lootId`, huecos y slots de overflow.
  El ordenamiento afecta sólo la respuesta, nunca el documento persistido.
- Ninguna lectura migra aliases, fusiona stacks, reasigna slots, incrementa `revision` ni guarda.
  Los documentos legacy con duplicados permanecen intactos hasta una migración explícita.
- En el contrato v2 los slots son únicos por lista, capacidad Loadout 30 / Stash 60 y overflow
  sólo reducible. B2 aplica estas reglas en las escrituras v2; ninguna lectura migra datos.

### Header y superficie del gate

Con `INVENTORY_PROTOCOL_GATE=true`, enviar **`X-Grimhold-Inventory-Protocol: 2`** además del JWT
(`Authorization: Bearer ...`). La comprobación ocurre antes de validar el body o ejecutar la
operación. Sin header o con otro valor: `426 CLIENT_UPGRADE_REQUIRED`; con header correcto y
personaje no v2/v3: `409 INVENTORY_MIGRATION_REQUIRED`. Con ambos gates apagados el header se ignora.
No se migra durante la petición. Los hosts también deben actualizarse; se comprueba el documento
del destinatario de resultados y del participante de tickets, además del caller autenticado.

Rutas protegidas (prefijo `/character`):

| Método | Ruta |
| --- | --- |
| GET | `/me/inventory` |
| PUT | `/me/inventory/order`, `/me/inventory/prepared-equipment` |
| POST | `/me/inventory/stash/move-to-loadout`, `/me/inventory/loadout/move-to-stash`, `/me/inventory/slots/move`, `/me/inventory/slots/split` (si está habilitado), `/me/inventory/transfer-all` |
| POST | `/me/inventory/shop/sell`, `/me/inventory/shop/buy`, `/me/inventory/shop/buyback`, `/me/inventory/shop/trade` |
| POST | `/me/inventory/training-weapon` |
| POST / DELETE | `/me/inventory/reservation` |
| POST | `/me/inventory/reservation/admit`, `/me/inventory/reservation/refund`, `/me/inventory/reservation/raid-started`, `/me/inventory/extraction`, `/me/extraction/commit` |
| POST | `/debug/mock-fusion-result`, `/me/raid/admission-ticket`, `/raid/verify-admission`, `/raid/extraction-result` |
| POST | `/me` (crea las listas; permite crear sin personaje previo) |

Debug y extracción legacy permanecen `404 NOT_FOUND` en producción (o sin su flag), incluso
con el gate activo. Nunca se habilitan por enviar el header.

`GET /me` y `GET /me/profile` sólo devuelven identidad/perfil, no listas: no se gatean.
Ability purchase, progression commit y Town session ticket quedan exentos porque sus updates
son path-scoped y no reescriben listas (auditoría V3-V5 abajo). `PATCH /me/profile` tampoco
reescribe listas y utiliza el esquema ampliado al guardar.

### Solicitud de arma de entrenamiento (TASK-278)

`POST /character/me/inventory/training-weapon`, JWT y gate de protocolo compartido.
Body exacto: `{weaponId, destinationSlot?, expectedRevision}`; no se aceptan aliases ni campos
adicionales. `weaponId`: `training_short_sword`, `training_dagger` o `training_wand`;
`destinationSlot`: omitido o `''` para Loadout, `weaponSlot1` o `weaponSlot2` para equipar.
`expectedRevision` es entero no negativo obligatorio. Requiere inventario v2/v3.
Retira todas las armas de entrenamiento de Stash, Loadout y equipo preparado y entrega exactamente
una nueva; el arma normal desplazada vuelve a Loadout. Una única escritura guardada por revisión y
ausencia de reserva incrementa revisión una vez. Desequipar conserva la instancia en Loadout.
HTTP 200: `{preparedEquipment,stash,loadout,revision}`; listas completas ordenadas por slot,
equipo v2 como strings y v3 como `null | {lootId,instance}`. No incluye currency ni buyback.
Errores: `400 VALIDATION_FAILED`, `401` autenticación, `404 CHARACTER_NOT_FOUND`,
`409 INVENTORY_MIGRATION_REQUIRED`, `409 RESERVATION_PENDING`, `409 REVISION_CONFLICT`,
`409 INVENTORY_FULL`, `400 INVALID_INVENTORY`, `426 CLIENT_UPGRADE_REQUIRED`.
Forma compartida: `{error,message,details?}`. Rechazos no escriben ni incrementan revisión.
Las armas de entrenamiento no se venden (`404 ITEM_NOT_SELLABLE`) ni se recompran
(`409 BUYBACK_NOT_ELIGIBLE`) en ninguna versión; su clasificación de equipo no implica elegibilidad.
Sólo esta solicitud emite armas de entrenamiento: PUT prepared-equipment exige una instancia propia
existente y rechaza IDs inventados con `422 ITEM_NOT_FOUND`.

### Escrituras durante B1

- v1 conserva las operaciones por `lootId`. Los aliases se comparan canónicamente sin reparar
  el resto del inventario. Move/sell/buy/buyback rechazan duplicados legacy **del item abordado**
  dentro de cada lista afectada con `409 INVENTORY_MIGRATION_REQUIRED`, incluyendo aliases que
  resuelvan al mismo ID. Order rechaza duplicados de toda su lista; Equipment y creación de
  reserva comprueban todas las listas que pueden usar (incluida la reserva al recrearla).
  No se fusionan duplicados para hacer posible una escritura. Otras entradas no se reorganizan.
- Entrada por slot (`slot`, `fromSlot`, `toSlot`, `sourceSlot`, `destinationSlot`, `slotOrder`)
  sobre una ruta existente con documento v1 devuelve `409 INVENTORY_MIGRATION_REQUIRED` incluso
  con gate apagado. El nuevo endpoint por slot forma parte de B2.
- B1 rechazaba todas las escrituras de listas v2. B2 reemplaza esos rechazos por el contrato de
  slots descrito abajo: sólo fuentes sin dirección y order por `lootIds` siguen rechazándose.
- v2 permite lectura, admisión de reserva y consumo como pérdida (sin rollback), que sólo cambian
  sus paths específicos. Los tickets agregan los items por `lootId` exclusivamente en el payload
  de admisión a Raid; nunca reemplazan los subdocumentos persistidos.
- Extracción v1 conserva el agregado de su payload de recompensa, sin normalizar Stash ni reserva
  durante el lookup. Resultados autoritativos y receipts no cambian de formato.

| HTTP | Código | Significado |
| --- | --- | --- |
| 426 | `CLIENT_UPGRADE_REQUIRED` | El gate exige header de protocolo `2` |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | Documento legacy con gate activo, input por slot en v1 o item legacy ambiguo |
| 409 | `INVENTORY_SLOT_ADDRESS_REQUIRED` | Move/sell v2 sin `sourceSlot`, u order v2 sin `slotOrder` o con `lootIds` |

### Auditoría de writers (V3, V4, V5)

Todos los moves/copies de entradas almacenadas llevan el subdocumento completo, no una
reconstrucción `{lootId, amount}`. No se elimina `slot` ni `inventorySchemaVersion` en los
writers permitidos; borrar una reserva como pérdida es consumo deliberado, no pérdida de campos.

| Writer | Persistencia | Preservación / gate |
| --- | --- | --- |
| `AbilityService` | `findOneAndUpdate`, `$inc inventory.currency` + abilities/receipt/revision | No reescribe listas/version; exento |
| `ExtractionCommitService` | Update path-scoped de Loadout, Equipment, reserva, receipts y progresión | Agrega sólo payload Raid, aplica recepción v2 antes del claim; conserva Stash |
| `InventoryService` | Updates path-scoped con revisión; sólo extracción legacy v1 usa `save()` | Copia entradas completas; recepción, order, move y reserva/rollback v2 slot-aware; admisión/pérdida path-scoped |
| `RaidResultService` | Sólo lee Character; crea `AuthoritativeExtractionResult` | No escribe inventory/version; payload Raid agregado separado; gate caller/target |
| `SessionTicketService` | Town: `$set inventory.buyback`; Raid: sólo lectura | Listas/version intactas; Town exento; Raid gated y agrega sólo DTO |
| `CharacterService` | Creación y perfil con `save()` (Mongoose guarda paths modificados) | Schema slot-aware; creación selecciona versión; perfil sólo modifica `profile.*`, sin reconstruir inventory |
| `ProgressionService` | `$inc characterAttributes.*` y revision | No escribe inventory; exento |
| `CurrencyService` | Sólo lectura | No escribe inventory |
| `scripts/seed-test-accounts.js` | Upsert, `$setOnInsert` de nombre y versión | Sólo nuevos documentos; no reemplaza listas ni cambia versión existente |
| `scripts/migrate_legacy_data.js` | Driver raw, pipeline `$set` de atributos/revision | No escribe inventory ni version; no necesita cambios |
| `scripts/migrate_revisions.js` | `updateMany`, `$set revision` | No escribe inventory ni version; no necesita cambios |

Despliegue: completar B1 y drenar instancias viejas antes de migrar. No activar el gate ni
migrar para uso productivo hasta completar T2/T3 y actualizar clientes/hosts. Tras migrar,
no volver a backend anterior a B1 ni desactivar el gate; rollback sólo según el plan aprobado.

## Inventario: B2 (T3) — contrato v2

Estas operaciones se habilitan por `inventorySchemaVersion: 2`, incluso con gate apagado.
El gate de B1 no cambia; **no se activa ni se migra por desplegar B2**. Prefijo HTTP `/character`;
JWT obligatorio y header `X-Grimhold-Inventory-Protocol: 2` cuando el gate está activo.
El nuevo `POST /me/inventory/slots/move` usa el mismo gate. Split se añade por separado en T6 (abajo).

### Reglas de slots (C2, C5–C7)

- Loadout 30 / Stash 60 **entradas ocupadas**, no IDs distintos ni cantidades. Recibir incrementa
  el stack compatible de menor `slot` **dentro de capacidad**; si no existe, usa el menor hueco
  libre y requiere occupied count < capacidad. Si no cabe: **409 `INVENTORY_FULL`**.
  Un stack de overflow nunca recibe, aunque coincida su ID; sí puede venderse, equiparse o salir.
- Transferir/vender elimina sólo la entrada direccionada cuando llega a cero: quedan huecos.
  No se fusionan ni renumeran las demás entradas. `lootId` es una guarda del origen.
- Slot move mueve el stack entero: destino vacío → move; mismo ID → merge total; otro ID → swap.
  También funciona dentro de la misma lista. `toSlot` debe estar dentro de capacidad y un swap
  no puede colocar el desplazado en un `fromSlot` de overflow. A la misma dirección es no-op
  (devuelve snapshot sin incrementar revisión). Una inserción entre listas exige espacio ocupado;
  un merge/swap no aumenta el número de entradas destino.
- Order exige una permutación exacta de los slots ocupados. `slotOrder[i]` identifica la entrada
  que pasa a `slot: i`, sin fusionar IDs repetidos. Es la única compactación explícita. Rechaza
  listas con más entradas que capacidad con `INVENTORY_FULL`, para no colocar en overflow.
- Cada mutación usa una escritura atómica guardada por `revision`; rechazos no cambian moneda,
  listas, receipts ni revisión. V1 conserva el contrato agregado y las comprobaciones B1.

### Requests Unity (JSON exacto de ejemplo)

| Operación | Body |
| --- | --- |
| POST `/me/inventory/stash/move-to-loadout` | `{"lootId":"RES_WITHERED_BONE","amount":2,"sourceSlot":9,"expectedRevision":4}` |
| POST `/me/inventory/loadout/move-to-stash` | `{"lootId":"RES_WITHERED_BONE","amount":2,"sourceSlot":3,"expectedRevision":5}` |
| PUT `/me/inventory/order` | `{"list":"stash","slotOrder":[9,3],"expectedRevision":6}` |
| POST `/me/inventory/slots/move` | `{"fromList":"stash","fromSlot":9,"toList":"loadout","toSlot":2,"lootId":"RES_WITHERED_BONE","expectedRevision":7}` |
| POST `/me/inventory/transfer-all` | `{"direction":"toLoadout","expectedRevision":7}` |
| POST `/me/inventory/shop/sell` | `{"transactionId":"sale-1","lootId":"placeholder_helmet","amount":1,"sourceSlot":8,"expectedRevision":8}` |
| POST `/me/inventory/shop/buy` | `{"transactionId":"buy-1","lootId":"healthpotion","amount":1,"expectedRevision":9}` |
| POST `/me/inventory/shop/buyback` | `{"transactionId":"rebuy-1","entryId":"sale-line-uuid","amount":1,"expectedRevision":10}` |
| PUT `/me/inventory/prepared-equipment` | `{"weaponSlot1":"arming_sword","weaponSlot2":"","offHand1":"","offHand2":"","helmet":"","armor":"","gloves":"","boots":"","expectedRevision":11}` |
| POST `/me/inventory/reservation` | `{"reservationId":"reservation-1","preparedAbilities":{"slot1":"","slot2":""}}` |
| DELETE `/me/inventory/reservation?rollback=true` | Sin body |
| POST `/me/extraction/commit` | `{"raidId":"raid-1","resultSequence":1}` |

`preparedAbilities` (opcional, slots vacíos permitidos) se valida contra el catálogo del backend
(`src/config/abilityCatalog.js`) y `unlockedAbilities` del personaje, tanto al guardar la reserva como al emitir el
ticket de admisión Raid, sin modificar el personaje si se rechaza: `422 UNKNOWN_ABILITY` (fuera del catálogo),
`422 ABILITY_NOT_UNLOCKED` (en catálogo, no desbloqueada), `400 INVALID_PREPARED_ABILITIES` (forma inválida,
id de más de 64 caracteres o la misma habilidad en ambos slots). Los ids se normalizan a minúsculas sin espacios.

`list`/`fromList`/`toList`: `stash` o `loadout`. Slots son números enteros no negativos
(no strings, null ni fracciones). `sourceSlot` es obligatorio sólo para moves/sell v2;
v1 con ese campo o `slotOrder` devuelve `409 INVENTORY_MIGRATION_REQUIRED`.
V2 sin fuente o con order `lootIds` devuelve `409 INVENTORY_SLOT_ADDRESS_REQUIRED`.
`declaredPrice`/`declaredSellValue` siguen opcionales y no afectan el precio autoritativo.
El receipt sell v2 vincula también `sourceSlot`: reusar el transactionId con otro slot devuelve
`TRANSACTION_ID_REUSED`, incluso si coincide el ID y la cantidad. Buyback conserva líneas sin slot.

### Trade atómico (compras y ventas mezcladas)

`POST /character/me/inventory/shop/trade`, JWT obligatorio; mismo gate de protocolo que buy/sell
(header `X-Grimhold-Inventory-Protocol: 2` con gate v2, `3` con gate de instancias).

```json
{"transactionId":"trade-1","expectedRevision":8,"purchases":[{"lootId":"CON_HEALTH_POTION","amount":1}],"sales":[{"lootId":"placeholder_helmet","amount":1,"sourceSlot":8}]}
```

- Ambos arrays son obligatorios; pueden estar vacíos individualmente, pero debe existir al menos
  una línea. Máximo 16 compras y 30 ventas, alineado con los límites del cliente.
- `transactionId`: string no vacío de hasta 128 caracteres; `expectedRevision`: número entero
  seguro no negativo. Cada `lootId` es string no vacío y `amount` número entero de 1 a 999.
- No se aceptan campos adicionales, incluidos `declaredPrice` y `declaredSellValue` en cualquier
  nivel. Precios autoritativos del catálogo; equipo v3 incluye el valor de sus gemas instaladas.
- IDs normalizados únicos dentro de cada lado; slots fuente de venta no repetidos.
  `sourceSlot` es entero seguro no negativo, obligatorio para ventas v2/v3; v1 lo ignora.
- Primero se venden todas las líneas; después se colocan las compras en orden de ticket con el
  mismo receptor de buy (incluida emisión de instancias v3). Oro y capacidad consideran las ventas.
  Stash y equipo preparado no cambian. Buyback conserva elegibilidad legacy, precio congelado,
  FIFO 16 y epoch Town; ventas v3 no crean buyback.
- Una única escritura guarda Loadout, Oro, buyback y un receipt `type: trade` e incrementa revisión
  exactamente una vez, guardada por revisión, ausencia de reserva y epoch de buyback.
- HTTP 200: mismo snapshot shop mostrado abajo más `alreadySecured:false`. Repetir transactionId
  y las mismas líneas normalizadas **en el mismo orden** devuelve el snapshot actual con
  `alreadySecured:true`, sin escribir, incluso con revisión vieja o reserva pendiente.
  El fingerprint es el JSON canónico de las líneas guardado en `receipt.intent`; no incluye revisión
  ni sourceSlot v1. Otra intención u operación bajo ese ID devuelve `409 TRANSACTION_ID_REUSED`.
  Se conservan los últimos 64 receipts, como las demás operaciones shop; fuera de esa ventana rige
  la retención descrita en "Retención de receipts shop y compra de habilidades (FIX-31)".

Errores: `400 VALIDATION_FAILED` (DTO, duplicados, límites, campos adicionales),
`400 INTEGER_OVERFLOW` (totales, saldo o merge no seguros), `404 CHARACTER_NOT_FOUND`,
`404 ITEM_NOT_OFFERED`, `404 ITEM_NOT_SELLABLE`, `409 INSUFFICIENT_ITEMS`,
`409 INSUFFICIENT_FUNDS`, `409 INVENTORY_FULL`, `409 INVENTORY_SLOT_ADDRESS_REQUIRED`,
`409 INVENTORY_MIGRATION_REQUIRED`, `409 REVISION_CONFLICT`, `409 RESERVATION_PENDING`,
`409 TRANSACTION_ID_REUSED`, `409 TRANSACTION_RETENTION_EXCEEDED`, y los errores compartidos de
autenticación/protocolo (`401`, `426 CLIENT_UPGRADE_REQUIRED`) o inventario v3 inválido (`400 INVALID_INVENTORY`).
Forma de error: `{error,message,details?}`; ningún rechazo aplica parcialmente el ticket.
Buy/sell/buyback individuales conservan su contrato anterior.

### Responses

Order, ambos transfers y slot move devuelven HTTP 200:

```json
{"stash":[{"slot":3,"lootId":"RES_WITHERED_BONE","amount":4}],"loadout":[{"slot":2,"lootId":"RES_WITHERED_BONE","amount":2}],"revision":8}
```

Shop devuelve HTTP 200 (replay añade `"alreadySecured":true`):

```json
{"revision":9,"currency":505,"stash":[],"loadout":[],"preparedEquipment":{"weaponSlot1":"arming_sword","weaponSlot2":"","offHand1":"","helmet":"","armor":"","gloves":"","boots":"","offHand2":""},"buyback":{"entries":[{"entryId":"sale-line-uuid","lootId":"placeholder_helmet","amount":1,"unitPrice":8}]}}
```

Equipment devuelve `{preparedEquipment,stash,loadout,revision}` (mismas formas).
GET inventory mantiene el snapshot B1 con `inventorySchemaVersion:2`, listas ordenadas por slot,
`currency`, `preparedEquipment`, `pendingReservation` (o null), `buyback`,
`lastAppliedExtractionReceipt` (o null) y `revision`. **No usar índice del array como slot**.
Reserva (201), admisión (200) y replay devuelven `{pendingReservation,revision}`, donde:

```json
{"pendingReservation":{"reservationId":"reservation-1","admittedAt":null,"items":[{"slot":9,"lootId":"RES_WITHERED_BONE","amount":2}],"preparedEquipment":{"weaponSlot1":"arming_sword","weaponSlot2":"","offHand1":"","helmet":"","armor":"","gloves":"","boots":"","offHand2":""}},"revision":12}
```

DELETE devuelve `{"pendingReservation":null,"revision":13}`; reconciliar GET para listas restauradas.

**Reembolso previo al inicio (FIX-95).** `pendingReservation.startedAt` (ISO o `null`) lo fija el Host:

- `POST /me/inventory/reservation/raid-started` `{raidId}` marca `startedAt` en toda reserva admitida
  ligada a `raidId` y devuelve `{raidId,marked}` (idempotente; reintento `marked:0`). El llamador debe
  tener su propia reserva admitida en ese raid, si no `403 HOST_NOT_IN_RAID`. Una reserva que se admite
  después del marcador (`/reservation/admit` con `raidId` ya marcado) recibe `startedAt` en la misma
  escritura y ya no puede reembolsarse.
- `POST /me/inventory/reservation/refund` `{reservationId}` restaura los items como un rollback, borra la
  reserva y devuelve `{pendingReservation:null,revision,refunded:true}`. Sin reserva activa devuelve `200`
  con `refunded:false` y sin escribir (reintento tras respuesta perdida). Rechazos `409` sin escritura: `RESERVATION_MISMATCH`,
  `RAID_ALREADY_STARTED`, `REFUND_WINDOW_EXPIRED` (ver `RESERVATION_REFUND_WINDOW_MS`),
  `EXTRACTION_RESULT_PENDING`, `RESULT_ALREADY_CONSUMED`, `REVISION_CONFLICT`.
Unified extraction devuelve HTTP 201 (replay 200): `{alreadySecured,loadout,level,experience,
characterAttributes,revision}`; el payload autoritativo sigue agregado, y `loadout` devuelve slots v2.

### Reserva, Equipment y extracción (V1, V2, V9)

- **V1 audit:** order y nuevas operaciones shop (buy/sell/buyback) bloquean con
  `409 RESERVATION_PENDING`; replay shop ya aplicado sigue permitido. Los transfers legacy y
  Equipment no bloqueaban por reserva: se conserva esa conducta para v1 y v2. El nuevo slot move
  sí bloquea, igual que order. No confundir V1 (auditoría) con schema v1.
- **V2 audit:** sell lee/escribe sólo Loadout, moneda, receipt y buyback elegible; nunca Stash.
  Buyback escribe Loadout, moneda, línea/receipt; nunca Stash. La línea es
  `{entryId,lootId,amount,unitPrice}` (sin slot), con precio congelado ceil(sell × 1.5), FIFO 16 y
  epoch Town existentes. Recompra parcial reduce la línea; total la elimina. Ambas recepciones
  aplican capacidad antes de débito/receipt.
- Equipment v2 reasigna primero unidades ya equipadas entre assignments sin recepción intermedia;
  para unidades adicionales consume el stack de menor slot Loadout, luego Stash, antes de devolver desplazados
  a Loadout con la regla de recepción; capacidad se evalúa sobre el intercambio final. No compacta.
- Reserva guarda entradas completas con slots exactos. Requiere un arma equipada en `weaponSlot1`
  o `weaponSlot2` después de restaurar una reserva abortada; las armas de entrenamiento cuentan.
  Sin arma: **409 `PREPARED_WEAPON_REQUIRED`**, sin escritura ni incremento de revisión.
  Mensaje: `Equip a weapon in a Weapon Set or ask the Trainer before preparing an expedition.`
  La misma regla aplica al replay de reserva y a la emisión del ticket de admisión.
  Nunca equipa ni entrega armas automáticamente, aunque haya una `arming_sword` en Loadout/Stash.
  El ticket conserva exactamente el arma reservada. Más de 30 entradas Loadout rechaza `INVENTORY_FULL`.
  Rollback pre-admisión conserva posiciones originales libres primero; colisiones usan menor hueco
  libre y luego menor overflow libre. Nunca fusiona ni pierde unidades, aunque haya Loadout nuevo.
  Equipment reservado no sobrescribe asignaciones nuevas: se restaura en slots vacíos y los
  desplazados se conservan en Loadout mediante la misma restauración sin pérdidas.
- Tickets de admisión siguen agregando por `lootId` sólo en `snapshot.items` (sin slots ni IDs
  repetidos), compatible con el contrato RaidAdmission; no reescriben la reserva persistida.
- Extracción empieza con Loadout vacío (`LOADOUT_NOT_EMPTY` en otro caso), agrega el payload por
  lootId y recibe en slots 0..n−1; más de 30 IDs distintos rechaza defensivamente antes del claim
  del resultado, nunca trunca. Stash no cambia. La ruta legacy no productiva aplica igual colocación.

### Errores B2

| HTTP | Código | Condición |
| --- | --- | --- |
| 409 | `INVENTORY_FULL` | Sin capacidad o intento de placement/retorno swap en overflow |
| 409 | `INVENTORY_SLOT_ADDRESS_REQUIRED` | Fuente/order v2 no direccionados |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | Operación por slot sobre v1 (o gate B1) |
| 409 | `RESERVATION_PENDING` | Order, slot move o nueva transacción shop durante reserva |
| 409 | `REVISION_CONFLICT` | Revisión stale o carrera del write atómico |
| 409 | `TRANSACTION_ID_REUSED` | Replay con intención distinta, incluido sourceSlot sell |
| 409 | `TRANSACTION_RETENTION_EXCEEDED` | Id con timestamp ya expulsado de la ventana de 64 receipts; no se aplicó nada |
| 409 | `INSUFFICIENT_STASH_ITEMS` / `INSUFFICIENT_LOADOUT_ITEMS` / `INSUFFICIENT_ITEMS` | Guarda/cantidad de transfer o venta no coincide |
| 422 | `ITEM_NOT_FOUND` | Guarda del source slot move inválida o equipo no disponible |
| 400 | `VALIDATION_FAILED` | DTO inválido o slotOrder no es permutación exacta |
| 400 | `INTEGER_OVERFLOW` | Merge v2 excede cantidad entera segura |

### Retención de receipts shop y compra de habilidades (FIX-31)

`appliedShopReceipts` conserva sólo los últimos 64 receipts de buy, sell, buyback, trade, install-gem y
`POST /character/me/abilities/purchase`. Repetir un `transactionId` dentro de esa ventana devuelve
`alreadySecured:true` sin escribir. Fuera de ella el receipt ya no existe, por lo que el backend aplica
esta política explícita:

- **Ids con timestamp** (`<ms Unix>_<32 hex>`, el formato de `ShopTransactionId.ToString()` en Unity).
  Toda escritura que expulsa receipts avanza `Character.shopReceiptWatermark` con `$max`, en el mismo
  `findOneAndUpdate` atómico y guardado por revisión, al mayor timestamp de los receipts expulsados. Ese
  timestamp se limita a la hora del servidor con que se guardó el receipt, de modo que un reloj de cliente
  adelantado o falsificado no puede bloquear la tienda. Un `transactionId` con timestamp, sin receipt y con
  timestamp `<=` al watermark se rechaza con `409 TRANSACTION_RETENTION_EXCEEDED` antes de cualquier
  mutación: moneda, inventario, revisión, receipts y watermark no cambian. Se evalúa tras la búsqueda de
  receipt y antes de las guardas de reserva y revisión.
- **Ids legacy** (GUID sin timestamp u otro string) no tienen timestamp que comparar y conservan el
  comportamiento anterior: fuera de la ventana un replay se trata como transacción nueva, limitada sólo por
  `expectedRevision` y las guardas de cada operación. Los ids nuevos con timestamp posterior al watermark se
  aceptan con normalidad.
- Respuesta: `409 {"error":"TRANSACTION_RETENTION_EXCEEDED","message":"..."}`. Es definitiva para ese id
  (no se aplicó ni se reaplicará): el cliente debe reconciliar el perfil y emitir una transacción nueva.
- Los ids deben cumplir `<ms>_<32 hex>` (hasta 15 dígitos para el timestamp); la compra de habilidades
  admite hasta 64 caracteres (el id timestamped usa 46).

## Inventario: T6 — split autoritativo (TASK-281, C8)

`POST /character/me/inventory/slots/split` divide un stack en la misma lista; no mueve entre
listas, no fusiona ni intercambia entradas. Requiere JWT; está habilitado por defecto.
Con `INVENTORY_SPLIT_ENABLED=false` devuelve **403 `FEATURE_DISABLED` antes de leer el inventario**, incluso con el gate
activo. Si está habilitado, usa el middleware de protocolo de B1: gate activo sin header
`X-Grimhold-Inventory-Protocol: 2` → 426; documento v1 (con o sin gate) → 409, sin migración.
La flag no activa el gate ni migra documentos. TASK-282 (UI) no forma parte de este endpoint.

### Request y respuesta

```json
{"list":"stash","sourceSlot":9,"amount":8,"destinationSlot":1,"lootId":"RES_WITHERED_BONE","expectedRevision":4}
```

- `list`: `stash` o `loadout`; `sourceSlot`, `destinationSlot` y `expectedRevision`: números
  enteros seguros no negativos, no strings. `lootId` no vacío es una guarda de identidad del
  slot fuente, no un selector de otro stack con el mismo ID.
- `amount`: número entero seguro en `[1, sourceAmount - 1]`; deja al menos una unidad en origen.
  No hay `StackMax` ni `Origin` en este contrato Town. Se copia el subdocumento fuente completo
  al destino, cambiando sólo `slot` y `amount` (campos futuros declarados viajan con él).
- Destino distinto del origen, vacío y menor que capacidad (Loadout 30 / Stash 60).
  El número de entradas ocupadas, incluidas las de overflow, debe ser menor que capacidad.
  Una fuente de overflow puede dividirse hacia un hueco dentro de capacidad sólo bajo esa regla;
  nunca crece el stack de overflow ni se coloca el nuevo stack en overflow.
- Rechaza durante una reserva pendiente. Una única escritura atómica guardada por revisión y
  ausencia de reserva modifica sólo la lista elegida e incrementa `revision` una vez. Rechazos
  no cambian cantidades, otras listas/campos ni revisión; no hay retry automático.

HTTP 200, misma forma que slot move, listas ordenadas por slot. Ejemplo con 13 unidades en slot 9:

```json
{"stash":[{"slot":1,"lootId":"RES_WITHERED_BONE","amount":8},{"slot":9,"lootId":"RES_WITHERED_BONE","amount":5}],"loadout":[],"revision":5}
```

### Errores split

| HTTP | Código | Condición |
| --- | --- | --- |
| 403 | `FEATURE_DISABLED` | Split apagado; precede al gate y a lecturas de inventario |
| 426 | `CLIENT_UPGRADE_REQUIRED` | Split habilitado y gate activo sin header de protocolo 2 |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | Documento legacy/ausente versión 2 |
| 404 | `CHARACTER_NOT_FOUND` | No existe personaje para la cuenta autenticada |
| 400 | `VALIDATION_FAILED` | Lista/slots/lootId/revisión inválidos, o destino igual al origen |
| 400 | `INVALID_QUANTITY` | Cantidad ausente, no entera segura, menor que 1 o no deja unidades en origen |
| 409 | `INSUFFICIENT_STASH_ITEMS` / `INSUFFICIENT_LOADOUT_ITEMS` | Fuente ausente o guarda `lootId` no coincide |
| 409 | `SLOT_OCCUPIED` | Destino ocupado, incluso por el mismo `lootId` |
| 409 | `INVENTORY_FULL` | Destino fuera de capacidad o occupied count >= capacidad |
| 409 | `RESERVATION_PENDING` | Hay una reserva pendiente al validar |
| 409 | `REVISION_CONFLICT` | Revisión stale o carrera del write atómico (incluida una reserva concurrente) |

## Inventario: transferencia masiva (Take All / Leave All)

`POST /character/me/inventory/transfer-all` mueve todos los stacks de la lista origen en **una
solicitud y como máximo una escritura** guardada por `expectedRevision`. Usa el middleware de
protocolo de las demás rutas de slots (gate activo sin header → 426) y requiere inventario v2/v3
(v1 → 409 `INVENTORY_MIGRATION_REQUIRED`). No depende de `INVENTORY_SPLIT_ENABLED`.

```json
{"direction":"toLoadout","expectedRevision":7}
```

- `direction`: `toLoadout` (Stash → Loadout, Take All) o `toStash` (Loadout → Stash, Leave All);
  `expectedRevision`: entero seguro no negativo.
- Cada stack se mueve completo con las reglas exactas de `stash/move-to-loadout` /
  `loadout/move-to-stash` (v2 y v3, instancias incluidas), en orden ascendente de slot origen. Un
  stack rechazado se omite y los siguientes se siguen evaluando; la operación no es todo-o-nada.
- Si nada se mueve no hay escritura ni cambia `revision`. Revisión obsoleta (`REVISION_CONFLICT`),
  reserva pendiente (`RESERVATION_PENDING`) o personaje inexistente (404 `CHARACTER_NOT_FOUND`)
  rechazan todo sin escribir.

Respuesta 200:

```json
{"stash":[...],"loadout":[...],"revision":8,
 "results":[{"slot":3,"lootId":"RES_WITHERED_BONE","amount":2,"moved":true},
            {"slot":9,"lootId":"axe","amount":1,"moved":false,"errorCode":"INVENTORY_FULL"}]}
```

`results` sigue el orden de slot origen; `errorCode` sólo aparece en stacks rechazados
(`INVENTORY_FULL`, `INTEGER_OVERFLOW`, …, el código que daría la transferencia individual).

| HTTP | `error` | Causa |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | `direction` o `expectedRevision` inválidos |
| 404 | `CHARACTER_NOT_FOUND` | Sin personaje |
| 409 | `REVISION_CONFLICT` | `expectedRevision` obsoleto o escritura perdida |
| 409 | `RESERVATION_PENDING` | Hay una reserva de Raid pendiente |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | Inventario v1 |
| 426 | `CLIENT_UPGRADE_REQUIRED` | Gate activo sin header de protocolo válido |

## Inventario: instancias de equipamiento v3

Contrato: [ItemInstanceArchitecture.md](../Project%20Grimhold/Docs/Architecture/ItemInstanceArchitecture.md),
§2–§5 y §7. V1/v2 conservan sus formatos, elegibilidad de venta y buy-back anteriores;
los precios comunes se alinean con Unity (tabla abajo). El gate de instancias **no se activa al desplegar**.

### Formato, validación y creación

- `inventorySchemaVersion: 3`: Weapon, Shield, Helmet, Armor, Gloves y Boots tienen
  `amount: 1` y `instance: {instanceId, modifiers?}`. El ID es un ObjectId de 24 caracteres
  hexadecimales minúsculos emitido sólo por el backend. Otros tipos no tienen `instance`.
- Weapon puede llevar `{primary?, secondary?, gemSocketCount, gems}`. Atributos:
  `vitality`, `resistance`, `strength`, `dexterity`, `intelligence`, `luck`; grados: `E`–`S`.
  Primary coincide con el atributo natural; secondary requiere primary y otro atributo.
  Las armas de entrenamiento no poseen escalado (Doc 09 §15): `primary`/`secondary` se rechazan
  con `400 INVALID_INVENTORY` (resultados de raid, extracción, creación y validación de inventario);
  sólo se admiten `gemSocketCount`/`gems`.
  `gemSocketCount` es 0–2 y `gems` tiene esa longitud, con `null` por socket vacío o, en v3, una gema como
  string (en v4 cada gema es una instancia con id y Origin: ver «Inventario: instancias de gema v4»). Escudos/armaduras
  no llevan modifiers. Los ids retirados `RES_RUBY_GEM`/`RES_SAPPHIRE_GEM`/`RES_ATTUNEMENT_GEM` sólo se toleran como
  strings en documentos v3 sin migrar; ya no pertenecen a ningún catálogo de gemas (el Attunement es un material).
  Formas inconsistentes, IDs repetidos entre ubicaciones o modifiers ilegales: `400 INVALID_INVENTORY`.
- `preparedEquipment.<slot>` es `null | {lootId, instance}`. La reserva y su snapshot de admisión
  conservan entradas completas, slots, IDs y modifiers (v3 no agrega equipamiento por lootId).
- Las instancias nunca se apilan, fusionan ni dividen. Recibir cada unidad ocupa el menor hueco
  libre bajo las reglas existentes Loadout 30 / Stash 60; overflow es sólo reducible.
  Slot move entre dos instancias del mismo template hace swap. Split habilitado sobre una instancia
  rechaza `409 INSTANCE_NOT_SPLITTABLE`; para stacks no cambia T6.
- Move/order/equip/unequip/rollback conservan IDs y modifiers. Equip requiere intención
  `{lootId, instanceId}`, no acepta modifiers enviados por el cliente; desasignar usa `null`.
  Los slots omitidos se desasignan, como en el contrato de reemplazo anterior:

  ```json
  {"weaponSlot1":{"lootId":"arming_sword","instanceId":"0123456789abcdef01234567"},"weaponSlot2":null,"expectedRevision":4}
  ```

- Buy crea una instancia por unidad; migration y la solicitud al Entrenador usan el emisor central.
  Un arma plain tiene `{gemSocketCount:0,gems:[]}` y primary según el coeficiente legacy de su
  template (actualmente los 14 son 0: sin primary, daño previo intacto). No existe arma fallback:
  reserva y ticket requieren un arma equipada (`409 PREPARED_WEAPON_REQUIRED` si falta).
- Cada instancia de equipo excepto armas de entrenamiento se puede vender, **incluso por 0**. Valor = template + cada gema
  instalada (v4: su `sellValue` de catálogo; un v3 sin migrar conserva 70 por gema); se ignora `declaredSellValue`. La venta v3 no añade buy-back.
  El endpoint de recompra sigue disponible para líneas preexistentes; no crea nuevas líneas v3.

### Cutover independiente

| Configuración | Header obligatorio | Personaje admitido | Nuevos personajes/seed |
| --- | --- | --- | --- |
| Ambos gates false | Ninguno | v1/v2/v3, según operación | v1 |
| Sólo `INVENTORY_PROTOCOL_GATE=true` | `X-Grimhold-Inventory-Protocol: 2` | v2 o v3 | v2 |
| `INVENTORY_INSTANCE_PROTOCOL_GATE=true` (con o sin gate v2) | `X-Grimhold-Inventory-Protocol: 3` | Sólo v3 | v3 |

Falta/otro header: `426 CLIENT_UPGRADE_REQUIRED`; documento no migrado:
`409 INVENTORY_MIGRATION_REQUIRED`. Se aplica a las mismas rutas B1, incluida creación,
caller/target de Raid y la nueva ruta de gemas. Split apagado conserva su rechazo previo al gate.

### Incrustar gema (Town, remoto primero; contrato v3 histórico)

> **TASK-343:** la incrustación es **sólo schema v4** y exige `gemInstanceId` (ver «Inventario: instancias de gema v4»). Este
> apartado describe el endpoint v3 anterior; un documento v3 recibe ahora `409 INVENTORY_MIGRATION_REQUIRED`.

`POST /character/me/inventory/gems/install`, JWT y header según la tabla anterior:

```json
{"transactionId":"install-1","weaponList":"stash","weaponSlot":9,"instanceId":"0123456789abcdef01234567","gemList":"loadout","gemSlot":3,"gemLootId":"RES_RUBY_GEM","expectedRevision":4}
```

`weaponList`/`gemList`: `stash` o `loadout`; slots/revisión: enteros seguros no negativos;
`transactionId`: string no vacío de hasta 128 caracteres. Sólo schema v3. No admite armas equipadas
(primero desequipar) ni una reserva Raid pendiente. El cliente debe pedir confirmación irreversible
antes de enviar; el backend no tiene un flag de confirmación. No existe extracción/reemplazo de gemas.

Éxito HTTP 200: `{stash,loadout,revision}` con listas completas ordenadas por slot; una sola escritura
`findOneAndUpdate` valida revisión y ausencia de reserva, ocupa el menor socket vacío, consume una
unidad de la gema (elimina la entrada al llegar a 0), guarda receipt y aumenta revision una vez.
Ejemplo de respuesta cuando se consume la última gema:

```json
{"stash":[{"slot":9,"lootId":"arming_sword","amount":1,"instance":{"instanceId":"0123456789abcdef01234567","modifiers":{"gemSocketCount":1,"gems":["RES_RUBY_GEM"]}}}],"loadout":[],"revision":5}
```

Repetir intención/transactionId devuelve **el snapshot almacenado del resultado**, añadiendo
`alreadySecured:true`, incluso con una revisión vieja o después de mover el arma. Una intención
cambiada rechaza `TRANSACTION_ID_REUSED`. Comparte la ventana de 64 receipts y la política de
retención de shop (un id con timestamp expulsado devuelve `409 TRANSACTION_RETENTION_EXCEEDED`; los ids
legacy sólo quedan protegidos por la revisión fuera de esa ventana). Rechazos no consumen gemas ni
cambian IDs, listas, moneda, receipts o revisión:

| HTTP | Código | Condición |
| --- | --- | --- |
| 409 | `INSTANCE_MISMATCH` | Slot no contiene esa instancia de Weapon |
| 409 | `GEM_NOT_AVAILABLE` | Gema ausente, lootId incorrecto o no pertenece al catálogo de gemas |
| 409 | `GEM_NO_SOCKETS` | Arma sin sockets |
| 409 | `GEM_NO_EMPTY_SOCKET` | Todos los sockets ocupados |
| 409 | `REVISION_CONFLICT` | Revisión obsoleta o carrera del write atómico |
| 409 | `RESERVATION_PENDING` | Hay una reserva Raid pendiente |
| 409 | `TRANSACTION_ID_REUSED` | Receipt existente con otra intención/operación |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | Schema no v3 |
| 400 | `VALIDATION_FAILED` | DTO inválido |

### Extracción v3

El host publica items `{lootId,amount,modifiers?}`: cada equipo lleva `amount:1`; dos variantes del
mismo template son dos entradas. Equipment del resultado es `null | {lootId,modifiers?}` por slot.
**No enviar instanceId**. Las reglas de template/gemas se validan antes de persistir y también antes
del claim del commit. Los resultados almacenados quedan ID-free; commit emite IDs nuevos tanto
para items como para equipo preparado, manteniendo modifiers. Replay no emite IDs ni aplica XP otra
vez. Capacidad/validación fallidas dejan el resultado sin consumir. La derrota mantiene su pérdida
actual. No hay regeneración de seeds ni nueva validación de membresía/provenance de Raid.

El host sigue siendo de confianza. La firma HMAC legacy no se amplía para modifiers: resultados
firmados v3/endurecimiento de esa autoridad quedan fuera de esta entrega (§7 del contrato).

### Migración explícita v2 → v3

Desde `backend/`:

```sh
node scripts/migrate_item_instances.js --help
node scripts/migrate_item_instances.js --dry-run
node scripts/migrate_item_instances.js
```

Usa `MONGODB_URI` del entorno/archivo local; nunca imprime la URI ni errores raw del driver.
**No ejecutar con tráfico activo.** Primero migrar v1 con `migrate_inventory_slots.js` según su
procedimiento; este script sólo transforma v2, omite v1/versiones desconocidas y v3 ya migrado.

1. Preparar backup consistente de **characters y authoritativeextractionresults**, poner Town/Raid
   en mantenimiento y drenar todos los backends/hosts que escriben. Probar restauración y dry-run
   sobre una copia. Desplegar backend, clientes y hosts capaces de v3 antes de admitir tráfico v3.
2. Dry-run informa una línea JSON por personaje y un summary; no escribe. Entradas/revisiones
   inválidas abortan ese personaje sin descartar unidades. Revisar `aborted`/`conflicts` antes de aplicar.
3. Aplicar durante mantenimiento. Cada stack de N equipos se expande en N IDs nuevos: primero
   conserva el slot original; extras ocupan los menores huecos y luego overflow. Conserva todos
   los slots originales antes de colocar extras; migra también equipo preparado y reservas.
4. Primero convierte resultados del account a unidades ID-free y equipment con modifiers; luego
   migra el personaje en un update guardado por schema/revision, aumentando revision exactamente 1.
   Son escrituras separadas, **no una transacción entre colecciones**. Un conflicto re-lee/replanifica
   el personaje hasta tres retries; un conflicto de resultado o datos inválidos aborta ese personaje.
   Un corte puede dejar resultados convertidos con personaje aún v2: mantener mantenimiento y
   reejecutar (conversión de resultados idempotente), no reabrir tráfico a mitad de migración.
5. Verificar summary y snapshots; activar `INVENTORY_INSTANCE_PROTOCOL_GATE=true` al reabrir
   sólo con clientes/hosts de protocolo 3. No desactivar el gate ni volver a un backend viejo sobre
   datos v3. Si hace falta rollback, restaurar **ambas colecciones** del backup durante mantenimiento.

Summary: `dryRun,scanned,planned,migrated,skipped,aborted,conflicts,exitCode`. Exit 0: éxito;
1: algún aborto/error de base; 2: argumentos CLI inválidos. Reejecutar v3 no cambia IDs ni revision.

### Ids legados de ítems (`healthpotion` → `CON_HEALTH_POTION`)

La tabla de alias es única: `InventoryLootIdNormalizer`. Los tickets de Raid v3 (items y equipo
preparado) emiten el id canónico **sólo al serializar**: nunca reescriben el documento guardado ni
mezclan stacks; los ids desconocidos pasan sin cambios. Las lecturas de inventario siguen devolviendo
los ids guardados tal cual (contrato de lectura arriba; el cliente los canonicaliza al hidratar). Los
datos guardados se reescriben únicamente con el script manual:

```sh
node scripts/migrate_legacy_item_ids.js --help
node scripts/migrate_legacy_item_ids.js            # dry-run (por defecto): no escribe
node scripts/migrate_legacy_item_ids.js --apply    # escribe
```

Usa `MONGODB_URI` del entorno/archivo local; no se invoca desde ninguna ruta de request. **Riesgo
alto (reescribe datos persistidos):** backup de `characters`, dry-run sobre una copia y aplicar en
mantenimiento.

- Cubre `inventory.stash`, `inventory.loadout`, `pendingReservation.items`, `preparedEquipment` y
  `pendingReservation.preparedEquipment`; conserva schema version, slots, instancias y demás campos.
- Dentro de una lista, el stack legado se fusiona en el stack canónico de menor slot (stash/loadout:
  dentro de capacidad) o, si no hay, el de menor slot legado absorbe a los demás; el slot liberado
  queda libre. Equipo con instancia no se fusiona (sólo cambia el id). No fusiona entre listas ni
  dos stacks ya canónicos. Los totales por id canónico se verifican; una suma insegura o
  inconsistente aborta ese personaje sin escribir.
- Idempotente: sin ids legados el personaje queda `unchanged` y un segundo `--apply` no escribe
  ni cambia `revision`. Cada escritura es un `$set` + `$inc revision` guardado por revision
  (hasta 3 reintentos ante conflicto).
- Salida: una línea JSON por personaje (`status`, `changes`, `lists` con totales antes/después) y un
  summary `dryRun,scanned,planned,migrated,unchanged,skipped,aborted,conflicts,exitCode`. Exit 0:
  éxito; 1: aborto/error de base; 2: argumentos inválidos (`--dry-run` explícito está permitido,
  no combinable con `--apply`).

### Ítem retirado `bone` (sustituido por `RES_WITHERED_BONE`)

`bone` salió de `SELL_CATALOG`, así que ya no es un id conocido (`isKnownLootId("bone") === false`). **No hay alias**:
por decisión de producto los `bone` guardados se eliminan, no se convierten (el ítem vigente es Hueso Marchito,
`RES_WITHERED_BONE`). Un `bone` que llegue de un cliente sin migrar sigue la ruta de id desconocido ya existente:
`RaidResultService` rechaza el resultado con `422 UNKNOWN_LOOT_ID`, y la venta a mercader falla con `404 ITEM_NOT_SELLABLE` porque
`getSellOffer("bone")` es `null`. Los datos guardados se limpian únicamente con el script manual:

```sh
node scripts/migrate_retired_loot_ids.js --help
node scripts/migrate_retired_loot_ids.js            # dry-run (por defecto): no escribe
node scripts/migrate_retired_loot_ids.js --apply    # escribe
```

Usa `MONGODB_URI` del entorno/archivo local; no se invoca desde ninguna ruta de request. **Riesgo alto (borra datos
persistidos):** backup de `characters` **y** `authoritativeextractionresults`, dry-run sobre una copia y aplicar en
mantenimiento, con el backend sin `bone` ya desplegado y **antes** de publicar clientes/Hosts que ya no conocen el ítem
(un Host sin actualizar enviaría resultados de Raid que el backend rechaza).

- Lista de ids retirados: `RETIRED_LOOT_IDS` en el propio script (coincidencia exacta; no toca `Bone`, `" bone "` ni
  `withered_bone`). Cubre `inventory.stash`, `inventory.loadout`, `pendingReservation.items`, `buyback.entries` y los
  `items` de cada resultado autoritativo guardado (consumido o no: uno sin consumir acreditaría el id retirado al
  Stash al hacer commit). Los slots liberados no se compactan.
- No toca `appliedShopReceipts` (historial de idempotencia), equipo preparado (sólo guarda plantillas de equipo),
  telemetría económica, `inventorySchemaVersion` ni ningún otro campo.
- Idempotente: sin ids retirados el documento queda `unchanged` y un segundo `--apply` no escribe ni cambia
  `revision`. Cada personaje se escribe con un `$set` + `$inc revision` guardado por revision (hasta 3 reintentos);
  los resultados se escriben primero, guardados por el array `items` leído.
- Salida: una línea JSON por personaje/resultado cambiado (`status`, `removed` con `stacks` y `units` por lista) y un
  summary `dryRun,scanned,planned,migrated,unchanged,skipped,aborted,conflicts,resultsScanned,resultsPlanned,resultsMigrated,resultsAborted,removed,exitCode`.
  Exit 0: éxito; 1: aborto/error de base; 2: argumentos inválidos (`--dry-run` explícito está permitido, no
  combinable con `--apply`). Nunca imprime payloads de ítems ni errores del driver.

### Alineación de precios con Unity

`shop.catalog.parity.test.js` compara todos los LootDefinitions (precio/eligibilidad), e
`item.instances.parity.test.js` compara templates, atributo natural, coeficiente legacy y las 43 gemas (tipo, tamaño, familia,
engarzable, `sellValue`, `objectValue`) con sus LootDefinitions/GemDefinitions.
Cambio de ofertas existentes: `healthpotion` compra **20 → 40**, venta **10 → 20**.
Se incorporan además las ofertas Unity antes ausentes (sin cambiar eligibility legacy de equipo).
El efecto de las gemas aún no existe (TASK-345/346): ningún valor de daño se duplica aquí.

## Inventario: instancias de gema v4 (TASK-343)

Contrato: [ItemInstanceArchitecture.md](../Project%20Grimhold/Docs/Architecture/ItemInstanceArchitecture.md);
Game Design Doc 25 §2/§3 y Doc 14. Extiende v3 sin cambiar el equipamiento; `inventorySchemaVersion: 4`.

### Catálogo (`config/shopCatalog.js`)

`GEM_CATALOG` tiene las **43** definiciones `GEM_<TYPE>_<SIZE>` con `{ type, size, family, socketable, sellValue, objectValue }`
(valores del Doc 25 §13: **placeholders** editables en Unity; `item.instances.parity.test.js` los compara con los assets):

- Tipos: convencionales `SWIFTNESS FORTITUDE PHYSICAL_PROTECTION MAGIC_PROTECTION GUARDIAN ENERGY MANA AGILITY FOCUS`; elementales
  `FIRE ICE LIGHTNING TOXIC`; especiales `STABILITY HEALING RECOVERY` (sólo tamaño `GEM`). Tamaños `FRAGMENT SHARD GEM PERFECT`.
- `socketable` es `false` en los elementales (se consumen para imbuir). `RES_RUNE_FRAGMENT` y `RES_ATTUNEMENT_GEM` son materiales
  planos y **nunca** se engarzan. `RES_RUBY_GEM`/`RES_SAPPHIRE_GEM` se retiraron de todo catálogo; sólo la migración los conoce.
  Las gemas no se compran (TASK-350) y, por su clasificación, no son elegibles para recompra suelta.

### Formato

```text
gem entry   { slot, lootId, amount: 1, instance: { instanceId, origin, secondaryEffect? } }
socket      weapon.instance.modifiers.gems: [ null | { instanceId, lootId, origin, secondaryEffect? } ]
```

- `instanceId`: ObjectId de 24 hex emitido sólo por el backend, mismo emisor y **mismo espacio de ids** que el equipamiento: la
  unicidad se valida entre Stash, Loadout, equipo preparado, reserva y gemas instaladas (`400 INVALID_INVENTORY` si se repite).
- `origin`: `"town"` o `"dungeon"` (el id de mapa queda diferido al contrato de Origin de los Docs 07/05; **provisional**).
- `secondaryEffect`: opcional, string con un tipo convencional o especial distinto del primario, **sólo en tamaño `PERFECT`**.
- Una gema es siempre una unidad (`amount: 1`): `receiveItem` nunca fusiona; cada unidad ocupa su propio slot (menor hueco libre,
  mismas reglas de capacidad) y recibe id nuevo con origin `"town"` en toda fuente de Town. Mover, swap, order, transferencias
  masivas, equipar/desequipar, reserva y recompra conservan id y Origin. Split rechaza `409 INSTANCE_NOT_SPLITTABLE`.
- Venta: una gema suelta se vende por unidad y línea (`sourceSlot`) a su `sellValue`; un arma suma el `sellValue` de cada gema
  instalada. La recompra de un arma devuelve la misma instancia con sus gemas (ids y Origin).

### Cutover (`INVENTORY_GEM_PROTOCOL_GATE`)

| Configuración | Header | Documentos admitidos | Personajes nuevos |
| --- | --- | --- | --- |
| Gate de imbución (con gates de ranuras y de gemas, TASK-348) | `X-Grimhold-Inventory-Protocol: 6` | Sólo v6 | v6 |
| Gate de ranuras (con gate de gemas, TASK-344) | `5` o `6` | v5 y v6 | v5 |
| Gate de gemas | `4`, `5` o `6` | v4, v5 y v6 | v4 |
| Gate de instancias (sin gate de gemas) | `3`, `4`, `5` o `6` | v3, v4, v5 y v6 | v3 |
| Gate v2 | `2`, `3`, `4`, `5` o `6` | v2, v3, v4, v5 y v6 | v2 |

Falta/otro header: `426 CLIENT_UPGRADE_REQUIRED` (el mensaje nombra el protocolo del gate más alto activo); documento no admitido:
`409 INVENTORY_MIGRATION_REQUIRED`. Un v3 sin migrar sigue legible (gemas legadas como strings) mientras el gate de gemas esté apagado.

### Incrustar gema (v4 y v5; cualquier pieza desde TASK-344)

`POST /character/me/inventory/gems/install` (mismo gate y receipts que v3):

```json
{"transactionId":"install-1","weaponList":"stash","weaponSlot":9,"instanceId":"<weapon id>","gemList":"loadout","gemSlot":3,
 "gemLootId":"GEM_FORTITUDE_FRAGMENT","gemInstanceId":"<gem id>","expectedRevision":4}
```

**Pieza objetivo (TASK-344, Doc 25 sección 6).** El cuerpo no cambia: `weaponList`/`weaponSlot` conservan su nombre por
compatibilidad y ahora significan «lista/slot del **objetivo**», que puede ser cualquier pieza de equipo (Weapon, Shield, Helmet,
Armor, Gloves, Boots) en `stash` o `loadout`; una pieza equipada (preparada) sigue sin ser direccionable (primero desequipar). Un arma
se engarza igual en schema 4 y 5; el resto de piezas exige **schema 5** (`409 INVENTORY_MIGRATION_REQUIRED` en schema 4). Antes de
cualquier escritura se comprueba la compatibilidad por tipo de efecto (`canSocket(tipo de la gema, tipo de pieza)` de
`src/config/gemSockets.js`): ofensivas en arma, escudo y guantes; defensivas en escudo, pechera, guantes, casco y botas; utilidad en
todas. Una pareja incompatible rechaza `409 GEM_INCOMPATIBLE` sin cambiar equipo, inventario, receipts ni revisión. Orden de
comprobaciones: DTO, migración, receipt, revisión, reserva, objetivo (`INSTANCE_MISMATCH`), schema del objetivo, gema no engarzable,
gema disponible, compatibilidad, `GEM_NO_SOCKETS`, `GEM_NO_EMPTY_SOCKET`.

La entrada de gema del slot debe coincidir con **`gemLootId` y `gemInstanceId`**; la gema ocupa el menor socket vacío **conservando
su `instanceId`, `origin` y `secondaryEffect`** y su entrada se elimina (una sola escritura con receipt y `revision + 1`). El `intent`
del receipt añade `gemInstanceId`: reutilizar un `transactionId` con otra intención (incluido un receipt v3 sin `gemInstanceId`)
rechaza `TRANSACTION_ID_REUSED`; repetir la intención devuelve el snapshot guardado con `alreadySecured: true`.

| HTTP | Código | Condición |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | DTO inválido, incluido `gemInstanceId` ausente o no hexadecimal de 24 |
| 409 | `INSTANCE_MISMATCH` | El slot no contiene esa instancia de una pieza de equipo (Weapon, Shield, Helmet, Armor, Gloves o Boots) |
| 409 | `GEM_NOT_SOCKETABLE` | **Nuevo.** `gemLootId` es una gema elemental o uno de los materiales (`RES_ATTUNEMENT_GEM`, `RES_RUNE_FRAGMENT`): ninguna ruta los engarza |
| 409 | `GEM_NOT_AVAILABLE` | Sin entrada de gema con ese slot, `gemLootId` e `gemInstanceId`, o lootId fuera del catálogo |
| 409 | `GEM_INCOMPATIBLE` | **Nuevo (TASK-344).** El tipo de efecto de la gema no es compatible con el tipo de pieza (Doc 25 sección 6); no cambia nada |
| 409 | `GEM_NO_SOCKETS` / `GEM_NO_EMPTY_SOCKET` | Pieza sin sockets / todos ocupados |
| 409 | `REVISION_CONFLICT`, `RESERVATION_PENDING`, `TRANSACTION_ID_REUSED` | Como v3 |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | El documento no es v4 ni v5, o el objetivo no es un arma y el documento es v4 (el engarce de arma funciona igual en v5) |

Los rechazos no consumen la gema ni cambian listas, receipts ni revisión. Las mejoras NPC (`/inventory/upgrades`) y el resto de rutas
de instancias funcionan igual en v3 y v4.

### Fusión, extracción y destrucción de gemas (TASK-347, Doc 25 secciones 5, 11 y 12)

Tres operaciones de Pueblo, todas con el gate, el header `X-Grimhold-Inventory-Protocol`, `transactionId` y `expectedRevision` de
`gems/install`. Exigen schema 4 o 5 (la pieza que no es arma, schema 5), están bloqueadas por `pendingReservation` y escriben listas, Oro y receipt en
**una** escritura guardada por revisión. El receipt guarda el resultado completo: repetir la misma intención con el mismo `transactionId` devuelve
ese resultado con `alreadySecured: true` sin volver a tirar el azar ni cobrar; otra intención con el mismo id rechaza `409 TRANSACTION_ID_REUSED`
(cada operación tiene su `type` de receipt: `fuse_gems`, `extract_gems`, `remove_gems`; el `intent` lleva además `operation: fuse|extract|remove`).

| Operación | Ruta | Cuerpo | Respuesta (además de `stash`, `loadout`, `revision`, `alreadySecured`) |
| --- | --- | --- | --- |
| Fusionar (Arcanista) | `POST /character/me/inventory/gems/fuse` | `{transactionId, expectedRevision, gems: [{list, slot, lootId, instanceId} x3]}` | `fusedGem {list: "loadout", slot, lootId, instanceId, origin: "town", secondaryEffect?}`, `goldSpent`, `currency` |
| Extraer (Arcanista) | `POST /character/me/inventory/gems/extract` | `{transactionId, expectedRevision, pieceList, pieceSlot, instanceId}` o, equipada, `{..., pieceList: "equipment", equipmentSlot, instanceId}` | `extractedGems [{slot, lootId, instanceId}]`, `destroyedInstanceId`, `preparedEquipment` (sólo si la pieza estaba equipada) |
| Quitar gemas (Herrero) | `POST /character/me/inventory/gems/remove` | igual que extraer | `destroyedGemCount`, `preparedEquipment` (sólo si la pieza estaba equipada) |

**Fusión.** Tres instancias distintas del mismo `lootId` (convencional o elemental) por debajo de Perfecta producen una del tamaño siguiente
(Fragmento, Esquirla, Gema, Perfecta) con `instanceId` nuevo y `origin: "town"`; no hereda nada de las consumidas. Coste (`src/config/gemFusion.js`,
espejado en `GemFusionRules.cs` y fijado por `tests/gem.fusion.parity.test.js`): 3 Fragmentos 50 Oro, 3 Esquirlas 150, 3 Gemas 350. Las gemas pueden venir de
`loadout` o `stash` (los mismos identificadores que `gemList` de install); el resultado va siempre al `loadout` y la fusión se rechaza entera
(`409 INVENTORY_FULL`) si no cabe (cada entrada que sale del `loadout` libera su slot). La Perfecta **convencional** creada tira un secundario espontáneo
del 15 %: con una tirada `r` en [0, 1), `r < 0.12` da un efecto convencional al azar uniforme, `r < 0.15` un efecto especial al
azar uniforme, y en otro caso ninguno. Sólo entran los efectos compatibles con el principal (Doc 25 §5: ofensivo admite ofensivo o utilidad; defensivo,
defensivo o utilidad; utilidad, sólo utilidad; nunca el mismo); las Perfectas elementales no tiran. El secundario dirigido
queda desactivado (`DIRECTED_SECONDARY_ENABLED = false`) y no tiene ruta.

**Extracción.** Todas las gemas instaladas pasan al `loadout` conservando `instanceId`, `origin` y `secondaryEffect` (no se crean instancias) y la pieza se
destruye con sus escalados. Gratis. La pieza se direcciona como el objetivo de install (`pieceList`: `stash` o `loadout` con `pieceSlot`) o, si está equipada,
con `pieceList: "equipment"` y `equipmentSlot` (el nombre de slot de equipo que acepta `upgradeItem`, p. ej. `weaponSlot1`; `pieceSlot` se ignora); `instanceId`
debe coincidir (`409 INSTANCE_MISMATCH` si no). Una pieza equipada se retira de `preparedEquipment` y libera ese slot de equipo. Sólo una pieza destruida en el
`loadout` libera hueco del `loadout`; una de `stash` o equipada no. Sin hueco para todas las gemas se
rechaza entera (`409 INVENTORY_FULL`). Una pieza sin gemas instaladas rechaza `409 NO_GEMS_INSTALLED` (suposición A2).

**Quitar gemas.** Destruye todas las gemas instaladas; la pieza conserva su lugar (también equipada: no se desequipa), sus ranuras (`gemSocketCount`), sus escalados y su imbución. Gratis.
Se aplica a cualquier pieza compatible, física o mágica (TASK-366, Doc 23 sección 9). Sin gemas, `409 NO_GEMS_INSTALLED`. Las mejoras NPC siguen conservando las gemas.

| HTTP | Código | Condición |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | DTO inválido (lista fuera de `stash`/`loadout`/`equipment`, slot, `equipmentSlot` que no es un slot de equipo, ids, ticket) |
| 400 | `GEM_FUSION_INVALID_INPUT` | No son exactamente 3 instancias distintas |
| 409 | `GEM_FUSION_INVALID_INPUT` | Una entrada no es una gema del catálogo |
| 409 | `GEM_NOT_AVAILABLE` | Ninguna gema con ese slot, `lootId` e `instanceId` en la lista indicada |
| 409 | `GEM_FUSION_MISMATCH` | Las tres gemas no comparten `lootId` |
| 409 | `GEM_FUSION_MAX_SIZE` | Perfectas o gemas especiales (sólo existen en tamaño Gema) |
| 409 | `INSUFFICIENT_FUNDS` | Oro insuficiente para el tamaño de entrada |
| 409 | `INVENTORY_FULL` | El `loadout` no puede recibir el resultado |
| 409 | `INSTANCE_MISMATCH` | El slot no contiene esa pieza de equipo |
| 409 | `NO_GEMS_INSTALLED` | Pieza sin gemas instaladas |
| 409 | `REVISION_CONFLICT`, `RESERVATION_PENDING`, `TRANSACTION_ID_REUSED`, `INVENTORY_MIGRATION_REQUIRED` | Como install |

Los rechazos no cambian listas, Oro, receipts ni revisión. Tests: `tests/inventory.gems.fusion.test.js`, `tests/inventory.gems.extraction.test.js`.

### Raid: admisión y extracción (Origin)

El estado de Raid sigue llevando sólo índices de catálogo (L3): la admisión firma `items` por unidad (`{lootId, amount: 1}` para las
gemas sueltas) y `modifiers.gems` como **lootIds** (`[lootId | null]`), sin `instanceId` ni `origin`. El host publica el mismo
formato sin ids (`items[].lootId/amount`, equipo `{lootId, modifiers?}`); gemas elementales, materiales, instancias o campos
extra en sockets se rechazan (`400 INVALID_INVENTORY`) antes de reclamar el resultado.

Al confirmar la extracción (`ExtractionCommitService.commit` y `InventoryService.commitExtraction`) cada unidad de gema extraída
(suelta o instalada, incluido el equipo derivado de la reserva) recibe **id nuevo**. Su **Origin** se toma de una gema reservada del
mismo `lootId` que el jugador llevó a la Raid, consumida uno a uno (una unidad suelta consume antes las sueltas reservadas y una
instalada las instaladas; después la otra clase); sin gema reservada equivalente es `"dungeon"`. **Limitación conocida:** como la Raid
no transporta identidad, dos gemas del mismo `lootId` con Origin distinto pueden intercambiarlos al volver; la identidad por instancia
a través de la Raid es seguimiento (Docs 07/05).

### Migración explícita v3 → v4

Desde `backend/`:

```sh
node scripts/migrate_gem_instances.js --help
node scripts/migrate_gem_instances.js --dry-run
node scripts/migrate_gem_instances.js
```

Mismo procedimiento y garantías que la migración v2 → v3 (`MONGODB_URI` del entorno, **sin tráfico activo**, backup de **characters y
authoritativeextractionresults**, dry-run sobre una copia, migrar antes v2 → v3, resultados y personaje en escrituras separadas y no
transaccionales, tres reintentos por conflicto, exit 0/1/2; reejecutar no cambia ids ni `revision`). Tras migrar, activar
`INVENTORY_GEM_PROTOCOL_GATE=true` al reabrir sólo con clientes/hosts de protocolo 4.

- **Gemas placeholder: borrado sin compensación** (Game Design Doc 25 §2, FIX-157 / GD-27; ya no hay tabla de mapeo ni opción de
  mapeo). Regla explícita en `src/config/gemMigrationMap.js`: `RES_RUBY_GEM` y `RES_SAPPHIRE_GEM` se borran **en todas partes**
  (stacks sueltos y sockets); `RES_ATTUNEMENT_GEM` se borra **sólo si está instalada en un socket**. Un stack suelto de
  `RES_ATTUNEMENT_GEM` se conserva: es el material definitivo de Gema de Afinación (mismo lootId, indistinguible, y Doc 25 §2
  prohíbe borrarlo). Nada se devuelve ni se compensa (ni oro ni materiales).
- Se conservan el equipamiento, su `instanceId` y las ranuras desbloqueadas: un socket cuya gema se borra queda en `null` y
  `gemSocketCount` no cambia. La instancia no guarda ningún valor derivado, así que ObjectValue y precio de venta se recalculan al
  leer sin la gema borrada (base + bonus de socket). Las gemas del catálogo (`GEM_CATALOG`) que un v3 pudiera contener siguen
  convirtiéndose: cada unidad de un stack pasa a instancia `origin: "town"` (la primera conserva el slot, el resto los menores huecos y
  luego overflow) y las instaladas pasan a sockets del mismo arma.
- Cubre `stash`, `loadout`, `preparedEquipment`, `pendingReservation` (ítems y equipo), `buyback.entries` y los resultados guardados
  del account. En una reserva el borrado es en la propia reserva (nunca se devuelve nada a un loadout, que la extracción exige vacío).
- **Recompra:** una línea de `buyback.entries` cuyo `lootId` es `RES_RUBY_GEM`/`RES_SAPPHIRE_GEM` se **elimina** (antes abortaba con
  `INVALID_BUYBACK`); una línea de `RES_ATTUNEMENT_GEM` suelta se conserva. Un arma vendida conserva su instancia y su `unitPrice`
  congelado; sólo se vacían sus sockets placeholder (socket `null`).
- **Resultados guardados:** se descartan los ítems placeholder y se vacían los sockets placeholder de `items[].modifiers.gems` y de
  `preparedEquipment`; **nunca** se añade un material devuelto. Un resultado cuyos ítems quedan todos borrados queda con `items: []`
  (válido para `validateResultItems` y para el commit de extracción, que no itera nada). Siguen sin ids y sólo se reescriben los que
  contenían placeholders.
- Verifica **por lootId** que las unidades poseídas después sean exactamente las de antes menos las borradas (stacks, equipo y sockets;
  las entradas de recompra son artículos vendidos, no unidades poseídas, y se verifican igual aparte) y la validez v4 completa
  (unicidad de ids incluida). Cualquier diferencia (`COUNT_MISMATCH`) aborta ese personaje sin escribir. Un socket de una entrada de
  recompra o de un resultado guardado con un id que no es placeholder ni gema engarzable del catálogo (la versión anterior lo devolvía
  como material) también aborta ese personaje; por eso conviene correr `--dry-run` sobre una copia antes. Los datos v3 inválidos también
  abortan, sin repararlos.
- **Idempotente:** un personaje migrado es v4; reejecutar informa `skipped` con `reason: "ALREADY_V4"` y no escribe.
- Summary: `dryRun,scanned,planned,migrated,skipped,aborted,conflicts,exitCode` y una línea JSON por personaje (`status`, `results` =
  documentos de resultado reescritos, `deletedPlaceholders`). `deletedPlaceholders` es
  `{ owned: { lootId: n }, buyback: { lootId: n }, results: { lootId: n } }` (unidades borradas por lootId; objetos vacíos si no se
  borró nada; también en `--dry-run`). Sustituye al antiguo `droppedBuybackMaterials`.
- La lectura v3 de estos ids (`LEGACY_V3_GEM_IDS`, valor plano 70 de un socket legado) se mantiene hasta que la migración se haya
  ejecutado en la base desplegada.

## Inventario: ranuras de gema en todo el equipamiento v5 (TASK-344)

Contrato: [ItemInstanceArchitecture.md](../Project%20Grimhold/Docs/Architecture/ItemInstanceArchitecture.md) (sección 4.8);
Game Design Doc 25 sección 6. `inventorySchemaVersion: 5`. Un documento v4 válido ya es un documento v5 válido: v5 sólo amplía las
ranuras que cada pieza puede llevar. Esta entrega persiste y valida; el desbloqueo en NPC (sección siguiente) ya está disponible, mientras
que el engarce en piezas distintas del arma y la compatibilidad por tipo de efecto son entregas posteriores de TASK-344.

Máximos por pieza (`src/config/gemSockets.js`, `MAX_SOCKETS`; la categoría del template se resuelve con `PIECE_KIND_BY_CATEGORY`):
Weapon 4, Shield 4, Armor (pechera) 5, Gloves 2, Helmet 1, Boots 2. Ninguna pieza supera su máximo.

| Pieza | Modifiers v5 (almacenado) | Sin ranuras |
| --- | --- | --- |
| Weapon | `{ primary?, secondary?, gemSocketCount, gems }`, 0 a 4 | Como v4 (`gemSocketCount: 0`) |
| Helmet, Armor, Gloves, Boots | `{ upgradeLevel, gemSocketCount?, gems? }`: `upgradeLevel` 0 a 3; los campos de ranura van juntos con 1 a máximo ranuras, o se omiten ambos | Se omiten ambos (forma canónica única): el documento es idéntico al de v4. `gemSocketCount: 0` explícito, o un campo sin el otro, es `400 INVALID_INVENTORY` |
| Shield | `{ gemSocketCount, gems }`, 1 a 4 | Sin `modifiers` |

`gems.length` es `gemSocketCount`; cada entrada es `null` o un socket `{ instanceId, lootId, origin, secondaryEffect? }`. El resultado de
Raid usa el mismo shape con lootIds (`gems: [lootId | null]`), sin ids. Con schema menor que 5 el contrato no cambia: arma con a lo
sumo 2 ranuras, armadura sólo `{ upgradeLevel }` y escudo sin modifiers (`400 INVALID_INVENTORY` en otro caso).

`validateResultItems(items, schema)` y `validateResultEquipment(equipment, schema)` reciben el schema del dueño del resultado; sin él
aplican el contrato anterior a v5. `tests/fixtures/socket-wire-contract.json` publica la tabla de documentos y veredictos que el test de
Unity carga también (generada por `tests/item.instances.wire.contract.test.js`).

### Desbloqueo de ranuras en NPC (`unlock_socket`)

`POST /character/me/inventory/upgrades` con `operation: "unlock_socket"` desbloquea la **siguiente** ranura que un NPC puede abrir en la
pieza indicada (Doc 25 sección 6; reglas en `src/config/gemSockets.js`: `nextNpcUnlock`, `resolveUnlockMerchant`,
`pieceKindOfCategory`). Sólo cuesta Oro, **sin materiales**: 1.ª ranura 100, 2.ª ranura 250. La ranura nueva queda vacía (`null`) y las
ranuras y gemas existentes no cambian.

| Pieza | Ranuras por NPC | Merchant |
| --- | --- | --- |
| Weapon (física) | 2 | `blacksmith` |
| Weapon (mágica) | 2 | `blacksmith` |
| Shield | 2 | `blacksmith` |
| Armor (pechera) | 2 | `blacksmith` |
| Gloves | 1 | `blacksmith` |
| Boots | 1 | `blacksmith` |
| Helmet | 0 | ninguno |

El resto de ranuras hasta el máximo de la pieza se desbloquea en el Altar de Dungeon, no aquí. Rechazos: `409 UPGRADE_SOCKET_LIMIT` (la pieza
no tiene ranura de NPC pendiente: el casco siempre, o la cuenta de ranuras ya alcanza las de NPC aunque el máximo sea mayor),
`422 UPGRADE_WRONG_MERCHANT` (sólo el Herrero desbloquea ranuras, en cualquier pieza física o mágica; el Arcanista conserva el escalado de las armas mágicas y
rechaza el desbloqueo), `422 UPGRADE_NOT_ELIGIBLE`, `409 INSUFFICIENT_FUNDS` y los de siempre (revisión, reserva, idempotencia).
Una pieza que no es arma sólo guarda ranuras desde el schema 5: con un inventario menor se rechaza `409 INVENTORY_MIGRATION_REQUIRED`
(un arma desbloquea en schema 3, 4 y 5). Forma resultante: pieza de armadura `{ upgradeLevel, gemSocketCount, gems }` (nivel 0 si no tenía),
escudo `{ gemSocketCount, gems }`, arma como hasta ahora.

`first_socket` sigue aceptándose como alias de compatibilidad: es `unlock_socket` sólo para un arma con 0 ranuras (100 Oro, sin materiales)
y, si ya tiene alguna, responde `409 UPGRADE_SOCKET_EXISTS`; en piezas que no son arma es `422 UPGRADE_NOT_ELIGIBLE`. Ya no cobra los
180 Oro ni los materiales anteriores. El valor de objeto no cambia: el arma suma +60 con cualquier ranura y la armadura y el escudo
ignoran las ranuras (el Doc 25 sección 14 deja abiertos los pesos). La telemetría registra el Oro en `socket_unlock`
para todas las piezas (TASK-402), con la cuenta de ranuras como `levelAfter`.

### Cutover (`INVENTORY_SOCKETS_PROTOCOL_GATE`)

Orden de despliegue: (1) desplegar el backend con soporte v5 **antes de cualquier cliente u host que envíe el header de protocolo 5**;
(2) desplegar clientes y hosts capaces de leer v5; (3) migrar; (4) activar el gate. El orden de (1) importa: un backend sin soporte v5
responde `426 CLIENT_UPGRADE_REQUIRED` al header 5 siempre que haya algún gate de inventario activo (su lista de headers termina en 4),
así que un cliente v5 publicado antes queda sin inventario. Un rollback del backend a una versión sin soporte v5 una vez publicados esos
clientes tiene el mismo efecto (y tampoco lee los documentos v5 migrados): sólo se revierte junto con los clientes. El gate exige también
`INVENTORY_GEM_PROTOCOL_GATE=true`: v5 implica v4, y el flag solo no cambia nada. Con el gate activo se exige el header
`X-Grimhold-Inventory-Protocol: 5` (`426 CLIENT_UPGRADE_REQUIRED`, mensaje "Inventory protocol 5 is required.") y un documento v5
(`409 INVENTORY_MIGRATION_REQUIRED`). Un header 5 también es válido con los gates anteriores.

### Migración explícita v4 → v5

Desde `backend/`:

```sh
node scripts/migrate_socket_instances.js --help
node scripts/migrate_socket_instances.js --dry-run
node scripts/migrate_socket_instances.js
```

Mismas condiciones que la migración v3 → v4 (`MONGODB_URI` del entorno, **sin tráfico activo**, backup de **characters**, dry-run sobre
una copia, migrar antes v3 → v4, tres reintentos por conflicto, exit 0/1/2). Sólo se migran documentos v4 y sólo sube
`inventory.inventorySchemaVersion` a 5 con `revision + 1`, en una escritura guardada por versión y revisión: no reescribe inventario
ni resultados guardados (no llevan ids). Valida el origen como v4 y el candidato como v5; un v4 inválido aborta ese personaje sin
escribir ni reparar (`INVALID_INVENTORY`). Un v5 se omite (`ALREADY_V5`) y otra versión también (`UNSUPPORTED_VERSION`); reejecutar no
cambia nada. Summary: `dryRun,scanned,planned,migrated,skipped,aborted,conflicts,exitCode`.

## Inventario: imbución elemental v6 (TASK-348)

Game Design Doc 25 sección 10 (imbución), sección 11 y 12 (operaciones del Herrero: identidad, vista previa, atomicidad) y sección 13
(ObjectValue). `inventorySchemaVersion: 6`. Un documento v5 válido ya es un documento v6 válido: v6 sólo añade el modifier opcional
`imbue`, y un documento sin `imbue` es válido en todos los schemas. Los parámetros viven en `src/config/gemImbuing.js`, se espejan en
`GemImbuingRules.cs` y los fija `tests/gem.imbuing.parity.test.js`.

El Herrero consume **una** gema elemental (Fuego `FIRE`, Hielo `ICE`, Electricidad `LIGHTNING`, Tóxico `TOXIC`) y aplica una única
imbución a una instancia de equipamiento (TASK-363: la imbución **no tiene niveles**). El elemento es el de la gema; aplicar o reemplazar
cuesta siempre 350 Oro más esa gema. El éxito es del 100 % y el efecto persiste en la instancia hasta que se reemplaza o se destruye.

| Concepto | Valor |
| --- | --- |
| Oro por aplicar o reemplazar | 350 |
| Gema consumida | una gema elemental del elemento elegido (una sola talla desde TASK-362) |
| Resistencia de una pieza defensiva imbuida (escudo, armadura) | 15 % a su elemento; `n` piezas activas del mismo elemento dan `1 − 0,85^n`, con tope global del 75 % |
| Daño elemental de un arma | ninguno propio (TASK-367): la imbución asigna el elemento a todo el daño del golpe; el multiplicador de afinidad y resistencia lo aplica Unity y el backend no lo usa |
| ObjectValue de la imbución (provisional, FIX-165) | 180 para los cuatro elementos |

### Modifier `imbue` (schema 6)

`modifiers.imbue = { element }` con `element` uno de `FIRE`, `ICE`, `LIGHTNING`, `TOXIC`; sin `imbue` la pieza no está
imbuida. Una clave `level` (el shape anterior a TASK-363) es `400 INVALID_INVENTORY`: los documentos almacenados con ella se corrigen con
`scripts/migrate_imbue_levels.js` (ver abajo). Lo admiten las **armas físicas y mágicas** (cualquier arma que no sea de entrenamiento), los
escudos y las cuatro piezas de armadura (Helmet, Armor, Gloves, Boots), tanto en el shape almacenado como en el shape de resultado de Raid
(mismo objeto, sin ids). Un arma de entrenamiento con `imbue` es `400 INVALID_INVENTORY`; con schema menor que 6 la clave tampoco
existe (`400 INVALID_INVENTORY`). No ocupa ranuras ni cambia su compatibilidad. La forma canónica de cada pieza no cambia:

| Pieza | Modifiers v6 con imbución |
| --- | --- |
| Weapon | `{ primary?, secondary?, gemSocketCount, gems, imbue }` (el arma sigue declarando sus ranuras, 0 a 4) |
| Helmet, Armor, Gloves, Boots | `{ upgradeLevel, gemSocketCount?, gems?, imbue }` (`upgradeLevel` sigue siendo obligatorio; las ranuras van juntas o se omiten) |
| Shield | `{ gemSocketCount, gems, imbue }` con 1 a 4 ranuras, o **sólo `{ imbue }`** si no tiene ranuras; `{}` y `gemSocketCount: 0` siguen siendo inválidos |

`validateResultItems(items, schema)` y `validateResultEquipment(equipment, schema)` aceptan `imbue` sólo con el schema 6 del dueño del resultado
(sin schema aplican el contrato estricto anterior). `equipmentToResult` y `resultEquipmentToInstances` conservan `imbue`.
`tests/fixtures/imbue-wire-contract.json` publica la tabla de documentos y veredictos que el test de Unity carga también (generada por
`tests/item.instances.imbue.test.js` con `WRITE_IMBUE_WIRE_FIXTURE=1`).

### Imbuir (Herrero)

`POST /character/me/inventory/gems/imbue` (mismo router, autenticación y gate que las demás operaciones de gemas; exige schema 6):

```json
{"transactionId":"imbue-1","expectedRevision":4,"pieceList":"stash","pieceSlot":2,"instanceId":"<piece id>",
 "gem":{"list":"loadout","slot":7,"lootId":"GEM_FIRE_GEM","instanceId":"<gem id>"}}
```

La pieza se direcciona como en `extract`/`remove`: `pieceList` `stash` o `loadout` con `pieceSlot` o, si está equipada,
`{"pieceList":"equipment","equipmentSlot":"<slot de equipo preparado>","instanceId":"<piece id>"}`. La gema sale de `stash` o `loadout`
(`gem.list`). Respuesta: `stash`, `loadout`, `revision`, `currency`, `alreadySecured` más:

| Campo | Contenido |
| --- | --- |
| `imbue` | `{ element }` que quedó en la pieza |
| `replacedImbue` | `{ element }` anterior; sólo si la pieza ya tenía una imbución (se pierde sin devolución) |
| `consumedGemInstanceId` | `instanceId` de la gema consumida |
| `goldSpent` | Oro cobrado: siempre 350 |
| `preparedEquipment` | Sólo si la pieza estaba equipada |

La pieza conserva su `instanceId`, sus ranuras, sus gemas instaladas y sus escalados: sólo cambia `imbue`. Las operaciones de modificación
del Herrero conservan identidad y trazabilidad: la remoción de gemas y las mejoras NPC (`/inventory/upgrades`) conservan `imbue`, y la
extracción del Arcanista destruye la pieza con su imbución. Se usa el mismo runner que fusión, extracción y remoción: una sola escritura
guardada por revisión de listas, `preparedEquipment` (si aplica), Oro y receipt; el receipt (`type: "imbue_gem"`, `intent.operation: "imbue"`)
guarda el resultado completo, así que repetir la misma intención con el mismo `transactionId` devuelve ese resultado con
`alreadySecured: true` sin cobrar ni consumir de nuevo, y otra intención con el mismo id rechaza `409 TRANSACTION_ID_REUSED`. Reemplazar una
imbución está siempre permitido.

| HTTP | Código | Condición |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | DTO inválido (ticket, pieza o `gem`; `gem.list` sólo `stash` o `loadout`) |
| 409 | `INVENTORY_MIGRATION_REQUIRED` | El documento tiene schema menor que 6 |
| 409 | `INSTANCE_MISMATCH` | El slot no contiene esa instancia de una pieza de equipo |
| 409 | `GEM_NOT_AVAILABLE` | Sin entrada de gema con ese slot, `lootId` e `instanceId` en esa lista |
| 409 | `GEM_NOT_ELEMENTAL` | **Nuevo.** La gema no es de la familia elemental (convencional o especial) |
| 409 | `IMBUE_PIECE_NOT_ELIGIBLE` | **Nuevo.** Arma de entrenamiento o pieza que no se puede imbuir (un arma mágica sí se puede) |
| 409 | `INSUFFICIENT_FUNDS` | Oro menor que 350 |
| 409 | `REVISION_CONFLICT`, `RESERVATION_PENDING`, `TRANSACTION_ID_REUSED` | Como las demás operaciones de gemas |

Orden de comprobaciones: DTO, schema, receipt (repetición), retención, revisión, reserva, pieza (`INSTANCE_MISMATCH`), gema
(`GEM_NOT_AVAILABLE`, `GEM_NOT_ELEMENTAL`), pieza elegible (`IMBUE_PIECE_NOT_ELIGIBLE`), Oro. Ningún rechazo cambia listas, equipo, Oro,
receipts ni revisión. Tras el primer commit se registra un evento de telemetría `gem_imbue` (sumidero de Oro `gem_imbue`, detalle
`{ gemLootId, pieceLootId, element, replaced }`); una repetición o un rechazo no registran nada.

**ObjectValue.** `objectValue(lootId, instance)` suma 180 por una imbución vigente, independiente del elemento; reemplazarla deja un
solo 180, así que no acumula. Una pieza sin `imbue` vale exactamente lo de antes. La venta al comerciante y la
telemetría usan esa misma función.

### Cutover (`INVENTORY_IMBUE_PROTOCOL_GATE`)

Orden de despliegue: (1) desplegar el backend con soporte v6 **antes de cualquier cliente u host que envíe el header de protocolo 6**;
(2) desplegar clientes y hosts capaces de leer v6; (3) migrar con `scripts/migrate_imbue_instances.js --apply`; (4) activar el gate. El
orden de (1) importa: un backend sin soporte v6 responde `426 CLIENT_UPGRADE_REQUIRED` al header 6 siempre que haya algún gate de inventario
activo (su lista de headers termina en 5), así que un cliente v6 publicado antes queda sin inventario. Un rollback del backend a una
versión sin soporte v6 una vez publicados esos clientes tiene el mismo efecto (y tampoco lee los documentos v6 migrados): sólo se revierte
junto con los clientes. El gate exige también `INVENTORY_SOCKETS_PROTOCOL_GATE=true` (y por tanto `INVENTORY_GEM_PROTOCOL_GATE=true`): v6
implica v5, y el flag solo no cambia nada. Con el gate activo se exige el header `X-Grimhold-Inventory-Protocol: 6` (`426
CLIENT_UPGRADE_REQUIRED`, mensaje "Inventory protocol 6 is required.") y un documento v6 (`409 INVENTORY_MIGRATION_REQUIRED`). Con el gate
apagado el endpoint `gems/imbue` sigue existiendo pero responde `409 INVENTORY_MIGRATION_REQUIRED` a todo personaje que no sea v6, y un header 6 es
válido con los gates anteriores.

### Eliminación de los niveles (TASK-363)

El shape almacenado cambió de `{ element, level }` a `{ element }` **sin subir** `inventorySchemaVersion` (los schemas 6 y 7 llevan el mismo shape).
Decisión del owner: la pieza conserva su elemento (15 % de resistencia, 180 de ObjectValue) y no se devuelve nada. Un `{ element, level }`
almacenado hace inválido todo el documento de inventario hasta migrarlo, así que se despliega en una sola ventana de mantenimiento el
backend, los clientes y hosts de Unity que ya no conocen el nivel y la migración:

```sh
node scripts/migrate_imbue_levels.js --help
node scripts/migrate_imbue_levels.js            # simulación (por defecto): no escribe
node scripts/migrate_imbue_levels.js --apply    # quita `level` de cada imbuing
```

Cubre `characters` (stash, loadout, `pendingReservation`, buyback y equipo preparado) y `authoritativeextractionresults`; es idempotente; exige backup
previo de ambas colecciones y sin tráfico activo, y aborta sin reparar un `imbue` que no sea exactamente `{ element, level 1..4 }`. Los recibos de
imbuiciones pasadas conservan su resultado histórico.

### Migración explícita v5 → v6

Desde `backend/`:

```sh
node scripts/migrate_imbue_instances.js --help
node scripts/migrate_imbue_instances.js            # simulación (por defecto): no escribe
node scripts/migrate_imbue_instances.js --dry-run  # igual que sin argumentos
node scripts/migrate_imbue_instances.js --apply    # migra
```

A diferencia de las migraciones anteriores, **simula por defecto**: sólo `--apply` escribe (`--dry-run` y `--apply` juntos son un error de uso,
exit 2). Mismas condiciones que la migración v4 → v5 (`MONGODB_URI` del entorno, **sin tráfico activo**, backup de **characters**, simulación
sobre una copia, migrar antes v4 → v5, tres reintentos por conflicto, exit 0/1/2). Sólo se migran documentos v5 y sólo sube
`inventory.inventorySchemaVersion` a 6 con `revision + 1`, en una escritura guardada por versión y revisión: no reescribe inventario ni
resultados guardados (no llevan ids). Valida el origen como v5 y el candidato como v6; un v5 inválido (por ejemplo con `imbue`) aborta ese
personaje sin escribir ni reparar (`INVALID_INVENTORY`). Un v6 se omite (`ALREADY_V6`) y otra versión también (`UNSUPPORTED_VERSION`); reejecutar no
cambia nada. Summary: `dryRun,scanned,planned,migrated,skipped,aborted,conflicts,exitCode`.

## Valores de gemas y materiales (TASK-350, Doc 25 sección 13)

`src/config/gemEconomy.js` es la única fuente de la compra, la venta al comerciante y el ObjectValue de cada gema y de los dos materiales
de la economía de gemas. `shopCatalog.js` construye de ahí `GEM_CATALOG` y las ofertas de venta de los materiales; Unity refleja las mismas
tablas y `tests/fixtures/gem-economy-wire-contract.json` (generado desde las tablas de producción y fijado por `gem.economy.parity.test.js`)
publica gemas, materiales y piezas de ejemplo con su ObjectValue y precio de venta.

| Ítem | Compra | Venta | ObjectValue |
| --- | --- | --- | --- |
| Gema convencional o elemental, Fragmento | 50 | 15 | 20 |
| Esquirla | 200 | 60 | 60 |
| Gema | 750 | 225 | 180 |
| Perfecta sin secundario | no se compra | 825 | 540 |
| Perfecta + secundario convencional | no se compra | 1050 | 675 |
| Perfecta + secundario especial | no se compra | 1300 | 840 |
| Gema especial (sólo tamaño Gema) | no se compra | 450 | 300 |
| `RES_RUNE_FRAGMENT` | 40 | 12 | 15 |
| `RES_ATTUNEMENT_GEM` | no se compra | 75 (antes 70) | 100 |

Un precio de compra no es una oferta: ninguna gema está en `BUY_CATALOG` (las gemas en venta de cada semana salen del catálogo de gemas, ver
más abajo); `gemBuyPrice(lootId)` sólo informa el Oro que cobrará un comerciante. El único material en venta es el Fragmento Rúnico: oferta
permanente del Mercader General a 40 Oro (precio de `MATERIAL_VALUES`), sin límite de stock, igual que los consumibles permanentes de Doc 23
sección 5.1 (`PERMANENT_BUY_CATALOG`, `BUY_CATALOG` y `commerceConfig.json` `permanentOffers`, sin segundo literal de precio); el Arcanista y el
Herrero no lo venden, sigue vendiéndose a 12 y con recompra. La Gema de Afinación no se compra.

**Valor de una instancia de gema.** `gemSellValue(lootId, instance)` y `gemObjectValue(lootId, instance)` (`ItemInstances.js`) resuelven la
fila por tamaño y, para una Perfecta, por la categoría de su `secondaryEffect` (convencional o especial, de `GEM_FAMILIES`); el secundario se ignora
en cualquier otro tamaño. Sirven para la gema suelta, la instalada (`socketedGemSellValue` y `socketedGemObjectValue`, que también aceptan el
string legacy v3) y la telemetría. Una gema instalada legacy v3 (`RES_RUBY_GEM`, `RES_SAPPHIRE_GEM`, `RES_ATTUNEMENT_GEM`) conserva su valor plano de 70.

**ObjectValue del equipamiento.** `objectValue(lootId, instance)` conserva sus términos (valor del template, grado de escalado, bono de la
primera ranura, bono de mejora de armadura, imbución; los pesos de ranuras e imbución siguen provisionales, FIX-165) y suma el 100% del
ObjectValue de cada gema instalada, sin multiplicador: quitar las gemas devuelve el valor previo. Lo leen la venta, el resultado de las mejoras NPC
(`upgrade.objectValue`, receipt y telemetría `objectValueAfter`) y la telemetría de cierre de Raid.

**Precio de venta.** Una pieza se vende por su ObjectValue **total** (con el bono de demanda semanal donde ya aplicaba): las gemas instaladas
se cuentan una sola vez, ya no se suma aparte su valor de venta, así que una Gema instalada aporta 180 y no 225. Una gema suelta se vende por su
valor de la tabla (los precios específicos prevalecen sobre la fórmula general), con el secundario de su instancia. La recompra sigue siendo
`ceil(1,5 × Oro recibido)` y las entradas ya guardadas conservan su `unitPrice`. `InventoryService.saleUnitValue(lootId, instance, { version, isDemand })`
expone esa regla de lectura. Sin bump de schema, sin gate nuevo y sin cambios en los documentos guardados.

## Catálogo de gemas, stock semanal, recompra y recompensas (TASK-350, Doc 25 secciones 4, 4.1 y 13)

**Catálogo (Arcanista).** Sólo el Arcanista vende gemas (Doc 23 sección 3). Los números viven en `src/config/commerceConfig.json`, bloque
`gemCatalog` (`merchant`, `permanent` con `size` y `weeklyStock`, `rotating` con `size`, `typesPerWeek` y `weeklyStock`); los precios salen
de `gemEconomy.js` vía `gemBuyPrice`, nunca se repiten.

- **Permanente:** los 13 tipos convencionales y elementales en Fragmento (50 Oro, stock semanal 6) y Esquirla (200 Oro, stock 3) = 26 ofertas.
- **Rotativo:** 2 tipos de tamaño Gema por semana (750 Oro, stock 1 por tipo ofrecido), elegidos de la ventana semanal (`getWeeklyWindow`) con
  el mismo generador sembrado de la rotación (semilla `grimhold_gems_<weekId>`, propia: agregar gemas no movió ninguna otra oferta de la semana;
  la rotación de armas, armaduras, utilidades y demanda quedó idéntica) y nunca el mismo tipo dos veces en la semana.
- **Nunca se ofrecen:** Perfectas, gemas especiales, ni `RES_ATTUNEMENT_GEM` (sólo se vende, 75); el Fragmento Rúnico no es oferta del catálogo del Arcanista (es del General). Las gemas **no** están en
  `BUY_CATALOG`: sólo el catálogo de la semana las ofrece (`shopBuy`, la compra suelta, responde `404 ITEM_NOT_OFFERED` para toda gema).
- **Merchant:** cada oferta lleva `merchant: "arcanist"` como el resto de la rotación; `isAllowedByMerchant('arcanist', 'buy', gema)` admite
  las gemas con precio de compra, y `general`/`blacksmith` las rechazan (`422 INVALID_MERCHANT_ITEM` si el cliente declara `merchant`). El Arcanista
  también **compra** toda gema del catálogo (de cualquier tamaño y familia, Perfectas y especiales incluidas) al mismo precio que el General
  (`saleUnitValue`) y cada venta crea su entrada de recompra; no compra materiales ni otros ítems fuera de sus armas mágicas, y el Herrero sigue
  rechazando gemas.

**Wire.** `getWeeklyRotation()` agrega `permanentGems` (26) y `rotatingGems` (2); cada oferta es
`{ lootId, merchant, objectValue, buyPrice, sellPrice, stock }` (`objectValue` y `sellPrice` son los de la gema sin secundario). `GET
/character/me/inventory/shop/state?merchant=arcanist` (y la vista sin merchant) devuelve `offers.permanentGems` y `offers.rotatingGems` con
`remainingStock` = stock − unidades compradas esta semana por ese jugador; el General y el Herrero no los exponen. Campos aditivos.
`tests/fixtures/gem-shop-wire-contract.json` (generado desde producción y fijado por `gem.shop.parity.test.js`; regenerar con
`WRITE_GEM_SHOP_WIRE_FIXTURE=1`) publica las ofertas permanentes, una rotación de ejemplo y respuestas de ejemplo con el stock restante.

**Compra.** Es la misma transacción de `POST /character/me/inventory/shop/trade` (`purchases: [{ lootId, amount }]`): `transactionId` con
receipt y retención, `expectedRevision`, `weekId` (`409 ROTATION_EXPIRED`), `merchant` opcional y una sola escritura con guarda de revisión.
Cada unidad es una instancia individual no apilable (un slot) con id nuevo y Origin `town` (`createGem` vía `receiveItem`). Un pedido que no
cabe se rechaza completo (`409 INVENTORY_FULL`, sin Oro ni stock consumidos). Comprar más que el stock da `409 STOCK_EXHAUSTED`; una gema fuera
de catálogo (Perfecta, especial, Gema que no rota esta semana) `404 ITEM_NOT_OFFERED`; por debajo del schema 4 `409 INVENTORY_MIGRATION_REQUIRED`.
La telemetría de la compra cuenta como `offerType: "gem"` (valor nuevo, el enum sólo crece).

**Stock semanal.** Reusa `inventory.weeklyStock { weekId, purchased }`: contador por jugador y por lootId, con la semana de la ventana UTC del lunes.
Una semana nueva parte de cero, sin acumulación ("Reposición lunes 00:00 UTC"). La recompra no consume ni repone stock de catálogo.

**Recompra de gemas.** Toda gema vendida (también Perfectas y especiales, que nunca son oferta de catálogo) y los dos materiales de gemas
(`RES_RUNE_FRAGMENT`, `RES_ATTUNEMENT_GEM`) entran en el FIFO compartido de 16 con su instancia intacta (id, Origin, secundario) y se recompran
a `ceil(1,5 × Oro realmente recibido)`; una pieza vuelve con sus gemas instaladas, escalado, ranuras, nivel de armadura e imbución. Elegibilidad
(`isBuybackEligible`): gemas y los dos materiales desde el schema 4; con el schema por defecto (3) y menores rige la regla anterior (los
Recursos y Tesoros siguen sin recompra).

**Secundario del botín de Raid.** Al commit de extracción (`ExtractionCommitService.commit` y `InventoryService.commitExtraction`), una Perfecta
**convencional** que llega del Raid sin equivalente reservado (instancia nueva, Origin `dungeon`) tira 10%: 8% secundario convencional y 2% especial
(`config/gemRewards.js`), uniforme entre los efectos compatibles con el principal (Doc 25 §5); sale de `GemOperations.rollSecondary` con la tabla de
botín (la fusión conserva 12% + 3%). La instancia y la tirada se guardan en la misma escritura del commit, así que un replay devuelve lo guardado y
no vuelve a tirar. Una gema que el jugador llevó al Raid conserva el Origin reservado y no tira, aunque ese Origin sea `dungeon`; las Perfectas
elementales y los tamaños menores nunca tiran. Una Perfecta instalada que vuelve sin equivalente reservado sigue la misma regla.

**Regla de recompensas (`services/GemRewards.js`, módulo puro, todavía no se llama desde el Claim de misiones).**
`resolveGemReward(spec, { origin, rng })` convierte una especificación en entradas `{ lootId, amount: 1, instance }`: `{ lootId }` (gema fija) o
`{ family, size }` (tipo uniforme dentro de la familia), `amount` (1 a 30, cada unidad se resuelve sola) y `secondary` = `{ mode: 'none' }`,
`{ mode: 'fixed', effect }` o `{ mode: 'random', category: 'conventional' | 'special' }`; el secundario sólo vale en una Perfecta convencional y
debe ser compatible con el principal (Doc 25 §5). El Origin lo da quien llama (`town` en Pueblo, `dungeon` en un evento dentro de la expedición) y la aleatoriedad se
inyecta. Una especificación inválida da `400 INVALID_GEM_REWARD` antes de sortear nada.

## Métricas de gemas y simulador económico (TASK-402, Doc 22 sección 10)

Cada fusión, imbución, extracción, destrucción e instalación de gemas registra un evento de telemetría tras el commit. Contrato completo:
`Project Grimhold/Docs/Architecture/EconomyTelemetryArchitecture.md`. `services/EconomyTelemetryMetrics.js` los agrega (sólo lectura, sin ruta).

El simulador de estrés económico no usa base de datos ni `.env`, y los mismos argumentos dan siempre el mismo reporte:

```bash
node scripts/simulate_economy.js                                     # JSON por salida estándar
node scripts/simulate_economy.js --format markdown --out reporte.md  # tablas en un archivo
node scripts/simulate_economy.js --seed 7 --players 5000 --expeditions 50
```

Los precios salen del catálogo real; los supuestos (éxito, kit, loot, consumibles) están en `ASSUMPTIONS` de `scripts/economySimulator.js`. Los
resultados son hipótesis, no valores de balance.

## Oferta semanal de collar del Arcanista (US-95 T5, Doc 23 sección 5.4.1)

Los collares son una categoría rotativa independiente del Arcanista: pool de 5 (`vitality_necklace`, `endurance_necklace`, `arcane_necklace`,
`protection_necklace`, `mystic_necklace`), **una** oferta por semana en la misma ventana UTC del lunes, stock 1 por jugador, compra 120 y
venta 60. No ocupa ninguna ranura de la rotación de armas ni de armaduras.

- **Configuración:** `src/config/commerceConfig.json` `rotationCounts.necklaces` (1) y `pools.necklaces` (los 5 ids). Se validan al cargar el
  módulo (`resolveNecklaceConfig`): pool vacío o que no es un array, un id duplicado, desconocido o que no es un collar con precio, y un conteo
  no entero, menor que 1 o mayor que el pool abortan el arranque con un `Error` que nombra la clave. A diferencia de los pools más antiguos, no
  hay literal de respaldo: la clave debe estar en el archivo (Unity la exporta con `TownCommerceConfiguration.ExportToBackendFile`).
- **Precio:** sale del catálogo estático, sin segundo literal: la compra de `BUY_CATALOG` (120) y el valor de `SELL_CATALOG` (60).
- **Sorteo:** semilla propia `grimhold_necklace_<weekId>` (como `grimhold_gems_...`): no consume el flujo compartido `grimhold_week_<weekId>`, así
  que ninguna otra oferta de la semana se movió (armas, arma especial, armaduras, utilidades, demanda, gemas permanentes y rotativas;
  `tests/fixtures/commerce-rotation-baseline.json` fija seis semanas capturadas antes del cambio).
- **Wire:** `getWeeklyRotation()` agrega `necklaces` (un arreglo; hoy de 1 oferta) con la misma forma de las demás ofertas semanales,
  `{ lootId, merchant: "arcanist", objectValue: 60, buyPrice: 120, sellPrice: 60, stock: 1 }`. `GET /character/me/inventory/shop/state?merchant=arcanist`
  (y la vista sin merchant) devuelve `offers.necklaces` con `remainingStock` (1 antes de comprar, 0 después, otra vez 1 la semana siguiente);
  el General y el Herrero no lo exponen. Campo aditivo; `tests/fixtures/gem-shop-wire-contract.json` lo incluye en las respuestas del Arcanista.
- **Compra:** la misma transacción `POST /character/me/inventory/shop/trade` (`purchases: [{ lootId, amount }]`). Un collar que no es la oferta de la
  semana responde `404 ITEM_NOT_OFFERED` **con o sin `merchant`**; con `merchant` `general` o `blacksmith`, `422 INVALID_MERCHANT_ITEM`; la unidad
  siguiente (o `amount` 2) en la semana, `409 STOCK_EXHAUSTED`; `weekId` vencido, `409 ROTATION_EXPIRED`. Entrega una instancia individual sin
  modificadores en el Inventario (slot libre más bajo) y anota la compra en `inventory.weeklyStock`. `shopBuy` (compra suelta) sigue
  respondiendo `404 ITEM_NOT_OFFERED` para todo collar.
- **Venta y recompra (sin cambios):** el General, o sin `merchant`, compra un collar a 60 y la venta entra en la recompra (90, con su instancia); el
  Herrero y el Arcanista no lo compran por `shopTrade` (`422 INVALID_MERCHANT_ITEM`). `POST /me/inventory/shop/sell` no recibe `merchant`.
- **`merchant` en el ticket:** `shopTrade` lee el campo `merchant` (`general`, `blacksmith` o `arcanist`) y el validador rechaza con 400 cualquier clave
  desconocida del cuerpo, incluida `merchantId`.

## Resultados autoritativos: unicidad y dedupe (FIX-22)

`authoritativeextractionresults` requiere índices **unique** `{resultId:1}` y
`{raidId:1,accountId:1}`. La publicación concurrente equivalente es idempotente;
recompensas distintas devuelven `409 RESULT_CONFLICT` y resultados consumidos
`409 RESULT_ALREADY_CONSUMED`. El índice TTL `{createdAt:1}`, 86400 segundos, no cambia.
Al arrancar se intenta construir los índices y se comprueba su existencia real: si faltan,
se registra un error claro **sin cerrar el servidor**; ese aviso no garantiza unicidad.

Desde `backend/` (usa `MONGODB_URI` del entorno/archivo local, nunca imprime la URI):

```sh
node scripts/dedupe_authoritative_results.js --help
node scripts/dedupe_authoritative_results.js
node scripts/dedupe_authoritative_results.js --apply
```

Por defecto/`--dry-run` no escribe. Agrupa por ambas claves, prioriza consumidos y luego
el menor `createdAt`; `_id` desempata (fecha ausente se trata como la más antigua).
Resuelve claves solapadas en ese orden global: cada documento conservado reclama ambas
claves. No fusiona recompensas ni receipts. `--apply` elimina sólo documentos perdedores de
esa colección; no toca personajes, otras colecciones ni índices. Summary JSON:
`dryRun,scanned,duplicateResultIds,duplicateRaidAccounts,kept,plannedDeletes,deleted`.
Exit 0: éxito/help; 1: fallo de base; 2: argumentos inválidos.

**Despliegue con datos existentes:** el dueño prepara backup y prueba dry-run en una copia;
pone mantenimiento y drena todos los writers antes del dry-run definitivo y `--apply`.
Revisar summary (incluidos duplicados consumidos: el script no revierte créditos históricos).
Después, inspeccionar índices: si existe el antiguo `resultId_1` **no unique**, retirarlo
explícitamente durante mantenimiento y reconstruirlo como unique; dedupe por sí solo no
convierte ese índice. Reiniciar el backend para construir/comprobar los índices requeridos,
verificar ambos unique y el TTL, y sólo entonces reabrir tráfico con writers actualizados.
No usar `syncIndexes` ni borrar otros índices/colecciones. Una advertencia de arranque requiere
corrección del dueño antes de considerar desplegada la garantía. Ejecutar esto en Render u
otro entorno desplegado requiere autorización explícita; esta entrega no lo ejecuta.

## Autenticación y renovación del JWT (FIX-34)

`POST /auth/login` y `POST /auth/register` devuelven `{ token, expiresIn, refreshToken, refreshExpiresIn }`
(segundos). El refresh token es opaco, de un solo uso y rota en cada renovación; sólo se guarda su hash
SHA-256 (`RefreshToken`, índice TTL sobre `expiresAt`). El JWT lleva `sid` (familia del refresh token).

`POST /auth/refresh` (sin `Authorization`, límite por IP independiente de login/register, 429 al excederlo):
cuerpo `{ "refreshToken": "..." }` (string no vacío, máx. 512 caracteres; si no, `400 VALIDATION_FAILED`).

| Resultado | Respuesta |
|-----------|-----------|
| Válido, sin usar, no vencido ni revocado | `200 { token, expiresIn, refreshToken, refreshExpiresIn }`; el anterior queda usado |
| Desconocido, vencido o revocado | `401 REFRESH_INVALID` |
| Ya usado, dentro de `JWT_REFRESH_REUSE_GRACE_SECONDS` desde su primer uso (reintento) | `200` con un par nuevo de la misma familia; el sucesor anterior se revoca si no se usó |
| Ya usado, fuera de la ventana (o gracia `0`) | `401 REFRESH_INVALID` y se revoca toda la familia |

De varias peticiones simultáneas con el mismo refresh token, una lo consume; dentro de la ventana de gracia las demás pueden responder `200`, pero queda exactamente un sucesor vivo sin usar y la familia no se revoca. Fuera de la ventana cuentan como reuso y se revoca la familia.
`POST /auth/logout` revoca además la familia del `sid` del JWT presentado.

En rutas autenticadas un JWT con firma válida pero vencido responde `401 TOKEN_EXPIRED` (el cliente debe
renovar); firma inválida, token malformado o revocado siguen respondiendo `401 UNAUTHORIZED`.
Contrato completo: `Project Grimhold/Docs/Architecture/RemoteIdentityAndAuthArchitecture.md`.

- `scripts/migrate_gem_instances.js`: migración v3 → v4 (instancias de gema).
- `scripts/migrate_socket_instances.js`: migración v4 → v5 (ranuras de gema en equipamiento).
- `scripts/migrate_imbue_instances.js`: migración v5 → v6 (imbución elemental).
- `scripts/migrate_loot_traceability.js`: migración v7 → v8 (US-102 / TASK-383, Opción A fail-closed: dry-run por defecto; usar `--apply` sólo con autorización explícita y respaldo previo).

### Cutover de trazabilidad v8 (`INVENTORY_TRACEABILITY_PROTOCOL_GATE`)

1. Desplegar el backend compatible con esquema v8 y protocolo 9 (backward-compatible con v1..v7).
2. Ejecutar `node scripts/migrate_loot_traceability.js` (dry-run) y luego `--apply` tras respaldo y ventana de mantenimiento.
3. Desplegar clientes/hosts Unity (Save v21 / protocolo 9) y activar `INVENTORY_TRACEABILITY_PROTOCOL_GATE=true`.

## Atlas Network Access

Si se usa MongoDB Atlas, agregar la IP del equipo en **Network Access** antes de iniciar el servidor.

## Deployment en Railway

1. Crear el proyecto en Railway enlazado a este repositorio.
2. Railway detectará Node.js automáticamente. Configurar el Root Directory a `backend` si el repositorio contiene otras carpetas.
3. Configurar en Variables de Entorno:
   - `NODE_ENV=production`
   - `MONGODB_URI` (El de Atlas de testing/prod)
   - `JWT_SECRET` (Fuerte, único y de al menos 32 caracteres)
   - `WEBHOOK_SECRET` (Fuerte, único y de al menos 32 caracteres)
   - `JWT_EXPIRES_IN` (Opcional, por ej. `3600`)
   - `JWT_REFRESH_EXPIRES_IN` (Opcional, por ej. `86400`)
   - `JWT_REFRESH_REUSE_GRACE_SECONDS` (Opcional, por ej. `30`; `0` desactiva la gracia)
   - **NO configurar `PORT`**, Railway lo inyecta automáticamente.
4. En **MongoDB Atlas Network Access**, agregar `0.0.0.0/0` (Allow from anywhere) para que Railway pueda conectarse a la DB.
5. Ir a Settings -> Deploy en Railway y configurar el Healthcheck:
   - Healthcheck Path: `/health`
   - Healthcheck Timeout: `30`
6. Ir a Settings -> Networking -> Public Networking y hacer clic en **Generate Domain**.
7. Copiar el dominio `https://<tu-app>.up.railway.app` y usarlo en Unity (`BackendConfiguration_Remote.asset`).
