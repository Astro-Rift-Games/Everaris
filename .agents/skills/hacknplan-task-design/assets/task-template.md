### Documentos de diseño
- [{{Nombre del documento y sección}}]({{URL verificada en Google Drive o GitHub}}) — {{Separar diseño vivo, Architecture y código pertinente. Si no aplica diseño, indicarlo con motivo.}}

### Objetivo
{{Un resultado concreto y verificable. Identificar la historia madre por título e ID real cuando sea una tarea hija.}}

### Dependencias
- {{Prerrequisitos reales, otras tareas por título/ID confirmado y decisiones necesarias. Si no hay dependencias, indicarlo.}}
- {{Distinguir referencias en descripción de relaciones de bloqueo realmente cargadas.}}

### Alcance
1. {{Unidad funcional concreta y comportamiento esperado (definir el QUÉ observable; NUNCA recetar clases internas, métodos ni pseudo-código).}}
   - {{Frontera funcional, subsistemas o assets involucrados y entregables observables.}}
2. {{Otra parte necesaria del mismo resultado funcional, si aplica.}}
   - {{Decisiones de diseño o producto pendientes: qué se acuerda, con quién y antes de qué trabajo.}}

### Fuera de alcance
- {{Límites que evitan duplicar trabajo o introducir gameplay, infraestructura, assets o refactors no solicitados.}}

### Criterios de aceptación
- [ ] {{Resultado observable de cada regla solicitada, incluidos casos válidos e inválidos relevantes.}}
- [ ] {{Comportamiento existente que debe conservarse y ausencia de efectos ante rechazo, cuando corresponda.}}
- [ ] {{Entregables completos y quién aprueba su aceptación.}}

### Validación
- {{Validación propia de la disciplina:}}
  - {{Programación: ciclo TDD (RED observado antes del cambio y GREEN después) + suites EditMode/PlayMode/backend/integración aplicables.}}
  - {{Arte: revisión conjunta de ficha técnica y validación visual en contexto a escala y luz reales.}}
  - {{Diseño: revisión cruzada contra documentos/código vigentes y aprobación del owner de Game Design.}}
  - {{Sonido: revisión auditiva en contexto, formato WAV, limpieza de cortes y consistencia de volumen.}}
  - {{QA: matriz de regresión ejecutada sobre build objetivo con pasos reproducibles y evidencia adjunta.}}
- {{Entorno, datos de prueba permitidos y limitaciones o aprobaciones pendientes que impiden el cierre.}}
