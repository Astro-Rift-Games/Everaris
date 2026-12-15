# Workflow for HacknPlan task design

## Sources and scope

Read the selected project's AGENTS and existing planning conventions. Current code/serialized configuration prove implementation; approved Architecture owns contracts; current Game Design owns behavior. Use the project's authoritative document connector when available, not cached IDs or memory as the source of gameplay.

For Project Grimhold, route named existing work items through HacknPlan first, relationships through CodeGraph, gameplay intent through grimhold-docs, and Editor-dependent questions through Unity CLI only when needed. Do not open/mutate Unity merely to draft a task. Resolve referenced documents by search rather than baking private project IDs into this skill.

Check existing stories/tasks in the destination and relevant prior boards/backlog. Read likely overlapping items and their parents. Completed foundations may be referenced as predecessors of a corrective task; they do not prove a newly audited guarantee holds. Do not move, reopen, duplicate, or rewrite them without authorization.

Report a conflict before creating a new contract. A user-authorized additional art commission can explicitly sit outside an old production scope; that does not approve new gameplay or amend Game Design.

## Fixed format

Use exactly these seven Markdown `###` headings, in this order, for every story, standalone task, and child:

1. `### Documentos de diseño`
2. `### Objetivo`
3. `### Dependencias`
4. `### Alcance`
5. `### Fuera de alcance`
6. `### Criterios de aceptación`
7. `### Validación`

Use `- [ ]` checkboxes under `### Criterios de aceptación` so reviewers can check off each criterion. Use numbered subsections under `### Alcance` for detail. Add the story's task breakdown inside `### Alcance`, not as a substitute for child records. For a section that genuinely does not apply, say so briefly rather than deleting the heading or inventing material. Replace every template placeholder before publication.

**Títulos concisos y escaneables**: Mantén los títulos en torno a **75–80 caracteres máximo** (evitando exceder 85) para que no se corten en las tarjetas del tablero. Usa siempre el formato `PREFIJO-NÚM — ...` (o `[UI Art] ...` en el tablero dedicado de UI Art). Mueve referencias largas entre paréntesis como `(Docs 09, 14 y 16)`, `(US-83, Sprint 18)` o `(Backend + Unity)` al cuerpo (`### Documentos de diseño` o `### Dependencias`), en lugar de sobrecargar el título.

**Objetivo de historias técnicas**: Reserva `Como <persona>, quiero <resultado>, para <beneficio>` para historias centradas en el jugador o usuario final; en épicas técnicas, de rendimiento o infraestructura, redacta un objetivo directo de 1–2 líneas con el resultado verificable.

**Enlaces obligatorios en `### Documentos de diseño`**: Todo documento citado en `### Documentos de diseño` debe ir como enlace Markdown clickeable `[Título / sección](URL)` — nunca solo nombrado. Resuelve las URLs vivas de Google Drive vía `grimhold-docs` (`list_documents` / `search_documents`) y enlaza los documentos del repositorio (`Project Grimhold/Docs/Architecture/*.md`, `AGENTS.md`) a su URL `blob` verificada en GitHub sobre la rama objetivo. Nunca inventes URLs ni hardcodees IDs sin verificar.

**Prohibido recetar arquitectura o código en Alcance**: HacknPlan define el alcance funcional (el QUÉ) y los criterios de aceptación observables. No redactes recetas técnicas prescriptivas (clases a crear, interfaces o NetworkBehaviours de Fusion, métodos específicos o pseudo-código). El diseño técnico concreto debe surgir orgánicamente durante el ciclo ODD (fase Explore) contrastando los contratos de `Docs/Architecture/` y el código fuente vivo.

Choose the smallest useful unit: a task produces a concrete deliverable; a story groups work needed for a user outcome. Do not manufacture stories for one art prop task. Do not finish a default story-creation request without its executable children; skip children only on an explicit request to do so.

A child includes its parent's real ID and the specific criterion/result it owns, its own deliverables, exclusions, dependencies, acceptance and validation. Split on coherent outcomes and ownership, not an arbitrary number of tasks or lines. Implementation tasks include focused regression tests; an integration-closure task complements those tests rather than deferring them.

## Useful acceptance and evidence

- Separate a requested behavior from observed current behavior, a reproduced failure, a conditional threat, and a proposed decision.
- Make acceptance observable: valid outcome, meaningful invalid cases, preserved existing behavior, and unchanged authoritative/persistent state after rejection when applicable.
- Name only real available validation paths, tailored to the task's discipline (Programming: RED then GREEN + relevant automated suites; Art: technical sheet + in-context visual review; Design: cross-review + owner approval; Sound: in-context audio review + WAV/loudness checks; QA: regression matrix + reproducible evidence). Do NOT add boilerplate like "No aplica TDD" to Art, Design, Sound, or QA tickets. Planning describes checks to run; it never reports those checks as passed.
- For runnable deterministic code corrections, require observed RED then GREEN and relevant regression checks.
- State operational, dependency, schema/data, gameplay and design approvals where they are required; creating a ticket grants none of them.
- Avoid fake precision: estimate only from evidence or a user/team agreement. Missing dimensions/counts/timing become explicit production decisions, not guessed numbers.
- Keep operational state in HacknPlan; ticket design creates no local trackers. ODD execution trackers (`odd/tasks/`) belong to later substantial implementation, not to backlog design.

## Live metadata and capabilities

Before writes, discover current tools and resolve the exact project/board and metadata. Never assume Sprint 14, project IDs, priority IDs, category IDs, team members or tool availability from an example.

- Story: isStory=true and the live User story category when supported.
- Child: isStory=false, actual returned parentStoryId, correct work category and target board.
- Standalone task: isStory=false; no artificial parent.
- Resolve displayed US/TASK numbers by title/work-item lookup; title suffixes are not API IDs. Follow existing naming and verify numbering before adding it.
- Use live priority/stage mappings; do not invent a Critical tier when the service calls it Urgent.
- Verify actual pages/next-page behavior; do not assume totalCount equals returned items.
- Resolve an explicitly requested assignee by exact project membership/name/username. Creator/primaryUser is not assignedUsers. Never infer all future work belongs to a previously mentioned teammate.

### Taxonomía y gestión de tags

Los tags en HacknPlan permiten filtrar y entender el alcance temático de una tarea en el tablero sin tener que abrir su detalle. Sigue estas reglas estrictas:

- **Prohibido usar roles o disciplinas como tags**: Nunca asignes tags de disciplina o rol como `Arte`, `Level Design`, `Game Design`, `Programación`, `Backend` (`BACKEND`) o `QA`. Esos roles ya están declarados en el prefijo del título (`ART`, `TASK`, `GD`, `LD`, `QA`, `SEC`) o en la categoría (`Category`) del work item.
- **Tags de área, sistema o documento rector**: Los tags deben nombrar el subsistema, mapa o documento al que pertenece la tarea, siempre en **español** y en **mayúsculas**.
- **Reutilización y creación bajo demanda**:
  - Consulta primero los tags existentes en el proyecto (`GET /projects/{projectId}/tags`).
  - Reutiliza siempre los tags existentes si la tarea corresponde a un sistema o área ya catalogada.
  - Si una tarea introduce un área, mapa o subsistema nuevo que no tiene tag, **crea el tag bajo demanda** con un color distintivo antes de asociarlo (`POST /projects/{projectId}/tags`).
- **Catálogo base de tags en Project Grimhold**:
  - `CATACUMBAS` (`#455A64`): Mapa de Catacumbas, arquitectura, trampas y estructuras del mapa.
  - `PUEBLO` (`#8D6E63`): Escena, arquitectura, tileset y set dressing del Pueblo.
  - `LOBBY` (`#296399`): Preparación de partida, menú principal, lobby y espera de party.
  - `TILESET` (`#546E7A`): Kits modulares de tiles (combinar con `CATACUMBAS` o `PUEBLO`).
  - `COMBATE` (`#E03B24`): Combate, bloqueo, proyectiles, knockback, friendly fire, weapon sets (Docs 11, 17, 18, 19).
  - `ARMAS` (`#1B2697`): Armas, equipamiento específico y arquetipos de combate.
  - `LOOT` (`#F39C12`): Inventario, stash, recolección, consumibles, utilidades, cofres, quick slots (Docs 07, 14, 16).
  - `GEMAS` (`#AB47BC`): Gemas, ranuras, engarce, fusión, imbución elemental y altar de ranuras (Doc 25).
  - `ELEVACION` (`#00838F`): Cotas, verticalidad, escaleras, suelo quebradizo, caídas y FoW por altura (Doc 24).
  - `COLAPSO` (`#E65100`): Inestabilidad de la dungeon, ondas de ruptura, grietas y evacuación (Doc 20).
  - `ABATIDO` (`#9C27B0`): Ciclo de abatido (*downed*), reanimación, auto-reanimador y post-proceso visual (Doc 13).
  - `ESTADOS` (`#607D8B`): Buffs, debuffs y estados alterados.
  - `PRESENTACION` (`#00BCD4`): Feedback visual en pantalla (*screen damage*), efectos de cámara, post-procesos, íconos de HUD (Doc 03).
  - `UI` (`#7B9636`): Interfaces, pantallas, HUD, tooltips y arte de UI.
  - `SEGURIDAD` (`#880E4F`): Prevención de cheating, HMAC, sanitización de payloads de red y protección de credenciales/secretos.
  - `HABILIDADES` (`#3F51B5`): Habilidades activas, pasivas, runtime y compra/desbloqueo (*Ability Vendor*).
  - `MISIONES` (`#009688`): Contratos diarios/semanales, cadenas narrativas y sistema de misiones (Doc 12 / 21).
  - `ECONOMIA` (`#219258`): Comercio, mercaderes, mejoras, respec, recompra y telemetría económica (Docs 22, 23).
  - `ENEMIGOS` (`#9143A3`): IA, navegación, arquetipos, animaciones y fichas de enemigos (GD-28).
  - `EXTRACCION` (`#2E7D32`): Santuarios, cuota, flujo de extracción y recuperación.
  - `PARTY` (`#7B1FA2`): Emparejamiento, grupos/dúos y sincronización de party.
  - `SESION` (`#0288D1`): Ciclo de sesión/raid, reconexión, Host Migration y persistencia.
  - `OPTIMIZACION` (`#FF4800`): Rendimiento, benchmarks, pooling, SpriteAtlas y AOI/ancho de banda.
- **Asignación múltiple coherente**: Una tarea puede tener varios tags si cruza sistemas o áreas (ej. una puerta interactiva lleva `TILESET` + `CATACUMBAS`; screen damage lleva `COMBATE` + `PRESENTACION`; auto-reanimador lleva `LOOT` + `ABATIDO`).
- **Operaciones de API**:
  - Asignar tag: `POST /projects/{projectId}/workitems/{workItemId}/tags` enviando el `tagId` en crudo en el body como número (ej. `"3"`).
  - Desasignar tag: `DELETE /projects/{projectId}/workitems/{workItemId}/tags/{tagId}`.

Use connector mutations when supported. If editing/assignment is unavailable, disclose that and ask for an authorized alternative. Do not obtain ambient API keys, cookies, credentials or browser sessions. Browser approval is scoped to its stated records/operation; an earlier assignment authorization is not permanent permission. Do not recreate/delete existing records merely to change metadata without an explicit user choice.

If dependency relations cannot be set by the available tool, put references in Dependencias and report that formal blocking links were not created. Descriptions are not proof of API relationships.

## Publication and recovery

Build the parent first, capture its confirmed identity, then create its children with that actual ID. Record each confirmed creation immediately so a later failure does not lose successful work.

For a failed or unknown mutation outcome, stop dependent writes and do not blindly retry. Reconcile read-only against confirmed IDs or exact titles in the intended scope. Resolve the exact outcome before another creation; preserve existing partial results and report the next action.

Read back titles, full descriptions, project/board, category, story flag, parent, stage, priority and requested assignees. Check each story's expected child set, no unintended duplicates, and unchanged unrelated records. Verify externally changed state rather than treating a click or API attempt as completion.

A partial batch is not complete: report created IDs, missing children/assignments, and the precise blocker. When only drafting was authorized, return drafts and perform no remote writes.
