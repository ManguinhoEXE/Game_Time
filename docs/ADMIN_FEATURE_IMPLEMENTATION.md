# Admin Feature - Gestión de Procesos (Task Manager Interno)

## Objetivo
Implementar una vista `Admin` dentro del launcher para:
- Ver procesos del sistema.
- Filtrar procesos por nombre o PID.
- Finalizar proceso.
- Finalizar árbol de procesos.
- Cambiar prioridad (`Normal` / `High`).

Todo operable con teclado y gamepad (GameSir).

---

## Fundamento técnico (alineado al documento Xbox)
Basado en el enfoque del ecosistema Xbox:
1. **Separación de responsabilidades**: lógica de sistema en una capa runtime (`ProcessAdminService`), UI en `AdminPage`.
2. **Resiliencia y seguridad**: protección de procesos críticos para evitar dañar el SO o cerrar el launcher.
3. **Navegación universal**: input de gamepad desacoplado de UI (el gamepad emite navegación y teclas simuladas).

---

## Implementación aplicada

### 1) Contratos y modelos
- `src/GameLauncher.Common/Models/SystemProcessInfo.cs`
- `src/GameLauncher.Common/Contracts/IProcessAdminService.cs`

Definen el snapshot de procesos y operaciones administrativas.

### 2) Servicio de administración de procesos
- `src/GameLauncher.Runtime/Implementations/ProcessAdminService.cs`

Incluye:
- Enumeración de procesos con memoria, hilos, estado, ruta e inicio.
- `TryKillProcess(pid, killTree)`
- `TrySetPriority(pid, priority)`
- Bloqueo de procesos protegidos (`System`, `csrss`, `lsass`, etc.) y del launcher.

### 3) Nueva ventana/página Admin
- `src/GameLauncher.UI.Wpf/Views/AdminPage.xaml`
- `src/GameLauncher.UI.Wpf/Views/AdminPage.xaml.cs`

Incluye:
- Lista de procesos (`ListView`).
- Filtro por texto.
- Botones: `Actualizar`, `Finalizar`, `Finalizar árbol`, `Prioridad Normal`, `Prioridad Alta`.
- Atajos:
  - `Enter` / `Delete`: finalizar proceso.
  - `F`: refrescar lista.
  - `T`: finalizar árbol.

### 4) Integración en navegación principal
- `src/GameLauncher.UI.Wpf/MainWindow.xaml`
- `src/GameLauncher.UI.Wpf/MainWindow.xaml.cs`

Se agregó botón inferior:
- `🛠 Admin`

Navegación actual:
1. Biblioteca
2. Ajustes
3. Admin
4. Salir

Atajos numéricos:
- `1` Biblioteca
- `2` Ajustes
- `3` Admin
- `4` Salir

---

## Control 100% con mando (GameSir)
Con la arquitectura de input actual:
- D-Pad / LS -> Flechas (navegar lista y botones)
- `A` -> `Enter` (confirmar/finalizar)
- `X` -> `Tab` (mover foco entre controles)
- `LB/RB` -> cambiar pestañas inferiores

Esto permite operar la vista Admin sin mouse.

---

## Riesgos y límites conocidos
- No todos los procesos permiten lectura de ruta/prioridad (permisos del SO).
- Finalizar procesos protegidos retorna error controlado.
- Algunas acciones pueden requerir ejecutar launcher como administrador.

---

## Próximas mejoras sugeridas
1. Auto-refresh configurable (cada N segundos).
2. Mostrar CPU por delta temporal.
3. Confirmación reforzada para árbol de procesos.
4. Lista de “procesos recomendados para cerrar” (heurística gaming).
5. Persistir filtros/orden en settings.
