### Documentos de diseño
- [{{Nombre del documento y sección}}]({{URL verificada en Google Drive o GitHub}}) — {{Separar diseño vivo, Architecture, código y evidencia de auditoría.}}

### Objetivo
{{Para historias orientadas al jugador: "Como {{persona}}, quiero {{resultado}}, para {{beneficio}}."}}
{{Para historias técnicas o de infraestructura: objetivo directo en 1–2 líneas con el resultado verificable (sin relleno artificial).}}
{{Si aplica, precisar defecto confirmado o riesgo condicional sin exagerar la evidencia.}}

### Dependencias
- {{Antecedentes y prerrequisitos reales, con IDs/enlaces verificados. No reabrir ni mover elementos anteriores sin autorización.}}

### Alcance
{{Frontera funcional de esta historia, subsistemas afectados y alcance observable (definir el QUÉ sin prescribir clases ni arquitectura interna).}}

1. Desglose de tareas
   - {{Título de una tarea ejecutable y parte del resultado que cubre.}}
   - {{Título de otra tarea coherente cuando corresponda; no imponer un número fijo.}}
   {{Cada tarea se crea como work item hijo real, con la misma plantilla de tareas y parentStoryId confirmado. Este listado no sustituye la relación padre.}}

### Fuera de alcance
- {{Funciones, decisiones de producto, infraestructura y trabajo de otras historias que no se incorporan.}}

### Criterios de aceptación
- [ ] {{Condiciones observables del resultado de la historia.}}
- [ ] {{Cada criterio tiene una tarea responsable; ninguna regla queda solamente en el texto de la historia.}}
- [ ] {{Las tareas necesarias existen y están vinculadas a esta historia; excepciones explícitas o creación parcial se reportan.}}

### Validación
- {{Pruebas propias por tarea y comprobación integrada de la historia según disciplina (código, arte, diseño, sonido o QA).}}
- {{Separar pruebas locales, de integración, Editor/multijugador y revisiones visuales/auditivas según corresponda.}}
- {{Registrar evidencias, fallos, omisiones y aprobaciones pendientes; no declarar la feature implementada al crear planificación.}}
