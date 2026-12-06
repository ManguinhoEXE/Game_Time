# GameLauncher

Launcher de juegos para Windows con interfaz `WPF`, descubrimiento automático de bibliotecas y navegación con gamepad (enfocado en `GameSir Nova Lite`/XInput).

## Estado de Implementación Actual
- **Sistema de Navegación por Módulos:**  
  Barra de módulos persistente centrada en la parte superior (Biblioteca · Ajustes) que permanece visible en todas las pantallas; el módulo activo se resalta con el color de acento. Se cambia con `LB`/`RB` o con las teclas `1`–`2`.
- **Rediseño moderno (tema central):** tema unificado en `Themes/Colors.xaml`, `Themes/Brushes.xaml` y `Themes/Styles.xaml` (claves `Brush.*`, `Color.*`, `Shadow.*` y estilos `ModernButtonStyle`, `PrimaryButtonStyle`, etc.). Se eliminó `DarkTheme.xaml` (código muerto).
- **GameSir Nova Lite Control Mapping:**
  - **LB/RB (Left / Right Shoulder):** navegación circular entre módulos (Biblioteca → Ajustes).
  - **A:** confirmar / activar el control enfocado.
  - **B:** atrás real (historial de navegación); en la raíz de Biblioteca abre el menú global.
  - **Start (☰):** abre/cierra el menú global; durante una partida abre el diálogo de cierre.
  - **View/Share (⧉):** vuelve directo a la Biblioteca desde cualquier pantalla.
  - **X:** acción contextual (reservado). **Y:** recarga/actualiza la lista actual.

## Stack y plataforma
- `.NET 8` (`net8.0-windows`)
- `WPF` (`GameLauncher.UI.Wpf`)
- `SQLite` (`Microsoft.Data.Sqlite`)
- Entrada de gamepad por `XInput` con wrapper en `GameLauncher.Input.SDL`
- Control de volumen maestro vía Core Audio COM (sin paquetes extra)
- Control de brillo vía WMI (`WmiMonitorBrightness`) con fallback `dxva2.dll` (DDC/CI)

## Estructura de la solución
La solución `GameLauncher.sln` contiene 7 proyectos:

1. `src/GameLauncher.UI.Wpf`
2. `src/GameLauncher.Common`
3. `src/GameLauncher.Input.SDL`
4. `src/GameLauncher.Discovery`
5. `src/GameLauncher.Data`
6. `src/GameLauncher.Runtime`
7. `src/GameLauncher.Service.Watcher`

## Flujo principal actual
1. `MainWindow` inicia input de gamepad y navega a `HomePage`.
2. `HomePage` inicializa DB (tarea estática compartida), corre discovery en segundo plano (`Steam`, `Epic`, `Ubisoft`) y carga la biblioteca instantáneamente desde caché.
3. Navegación por teclado/gamepad en vista biblioteca.
4. `A`/`Enter` lanza juego (con guard anti doble lanzamiento).
5. Durante la ejecución del juego, el polling sigue activo pero suprimido: solo `Start` llega al launcher para abrir el diálogo de cierre.
6. Al salir del juego, se restaura el foco y se reactiva la navegación normal.

## Estado funcional implementado
- ✅ **Fase 0 (correcciones críticas)**: kill-list del Modo Boost segura (`ProcessProtection` como única fuente de verdad — nunca mata `svchost`, helpers de Steam/Epic ni antivirus); **confirmación de cierre de juego estilo consola**: durante una partida el polling sigue activo en modo suprimido y `START` abre el diálogo "¿Cerrar el juego?" (A confirma, B cancela; para fuentes Steam/Epic vuelve sin matar nada); base de datos unificada (SettingsPage reutiliza la instancia compartida de HomePage); purga de código muerto (`ListFocusManager`, converters sin uso, bloque experimental del MainViewModel).
- ✅ **Fase 0 — Navegación completa con mando**: toda la interfaz es operable sin mouse. El gamepad ya no simula teclas: `MainWindow` traduce botones/D-Pad a comandos semánticos (`UiCommand`) y cada página implementa `IGamepadPage` para consumirlos. Incluye historial de navegación real (B vuelve por donde se vino), cambio de módulo persistente con LB/RB, foco restaurado por página/menú/modal y `ScrollIntoView` antes de enfocar tarjetas virtualizadas. Los diálogos nativos `MessageBox` del flujo de salida/confirmación se reemplazaron por diálogos temáticos navegables (`ControllerConfirmDialog`, `CloseGameConfirmationDialog`) con la acción segura (Cancelar) preseleccionada. Además: bloqueo de input durante el splash, guard anti doble lanzamiento y vibración enviada al mando activo.
- ✅ **Fase 1 (experiencia consola)**:
  - **Audio de interfaz sintetizado** (`UISoundService`): tonos PCM generados proceduralmente (Move/Select/Back/Error/Launch), sin archivos; activable desde Ajustes ("Sonido de interfaz", persistido en settings).
  - **Transiciones entre páginas**: fade + deslizamiento direccional 240 ms con `CubicEase` al cambiar de módulo.
  - **Toasts estilo consola** (`ToastService`): notificaciones no modales en la esquina inferior derecha (auto-descarte 3.2 s, máx. 3); reemplazan los `MessageBox` de errores/guardado.
  - **Pistas contextuales dinámicas**: propiedad adjunta `GamepadHints.Action`; la barra inferior izquierda muestra "A {acción}" del control enfocado en toda la app (Ajustes y tarjetas "Jugar a {juego}"). La guía se dibuja como HUD de consola: D-pad vectorial + "Navegar", keycaps A/B con color por plataforma, LB/RB en píldora, glifo del botón guía, separadores y pulso/brillo al pulsar. Paleta y forma centralizadas en `Services/ControllerVisuals.cs` y reutilizadas por los diálogos.
  - **Memoria de foco**: al volver a Biblioteca se restaura la última tarjeta enfocada sin reconstruir la lista; corregido bug por el que `KeyDown`/`HomeTogglePressed` quedaban desuscritos tras navegar fuera.
  - **Navegación espacial geométrica** (`SpatialFocusManager`): ⬅️➡️⬆️⬇️ mueven el foco al control más cercano en la dirección pedida usando posiciones reales en pantalla.
  - **Biblioteca virtualizada**: fila de juegos migrada a `ListBox` + `VirtualizingStackPanel` (recycling); miniaturas decodificadas al tamaño del tile vía propiedad adjunta `DecodedSource` (420 px) y hero decodificado a 1600 px — gran ahorro de RAM/GPU.
  - **Splash de arranque + safe zones**: raíz `Viewbox` 1920×1080 (layout proporcional en cualquier resolución) y splash animado estilo consola que funde a la biblioteca.
  - **Curva de repetición del stick**: primer paso inmediato, pausa inicial 350 ms y repetición rápida a 120 ms (antes fijo 200 ms).
- ✅ **Fase 2 (estética consola)**:
  - **Fondo hero vivo** (`AmbientMotionService`): partículas ascendentes + auroras en deriva lenta sobre el hero, con delta-time acotado y paro automático fuera de la biblioteca (durante partida/página inactiva).
  - **Parallax del hero**: el arte de fondo se desplaza sutilmente en sentido contrario al estante (sobrescanco 1.06 para no descubrir bordes).
  - **Color de acento personalizable** (`AccentThemeService`): 6 swatches en Ajustes; el cambio se aplica EN VIVO en toda la UI (claves de acento migradas a `DynamicResource`), deriva tonos secundarios/soft por HSV y persiste en settings (`AccentColor`), aplicándose tras el splash al arrancar.
- ✅ **Fase 3 (arquitectura y calidad) — en curso**:
  - **SQLite endurecido** (`DatabaseInitializer`): migraciones versionadas con `PRAGMA user_version` (V1 esquema base, V2 índices `IX_Recent_LastPlayedAt` e `IX_Games_Source`), `journal_mode=WAL`, `synchronous=NORMAL`, `foreign_keys=ON` y connection string explícito (sin pooling).
  - **Proyecto de tests xUnit** (`tests/GameLauncher.Tests`, 32 tests en verde): roundtrips reales de `SqliteGameDatabase` (juegos, recientes ordenados por fecha, settings con acento/sonido, idempotencia de migraciones), ciclo completo de `LauncherStateMachine` (con filtrado de transiciones duplicadas) y regresión de la kill-list (`ProcessProtection`: nunca toca `svchost.exe` normalizado, `upc` de Ubisoft, helpers de Steam/Epic ni antivirus). Los fallos iniciales destaparon 2 huecos reales ya corregidos en producción.
  - **Logging rotativo** (`AppLogger`): archivo diario en `%APPDATA%\GameLauncher\logs\launcher_yyyyMMdd.log` con retención de 7 días, hilo-seguro, a prueba de fallos (nunca lanza); integrado en los puntos críticos de lanzamiento/discovery de HomePage.
- ✅ **Fase 3 (arquitectura y calidad) — completada**:
  - **Composition root DI** (`Composition/AppServices`): punto único de construcción de la infraestructura (base de datos SQLite compartida, lanzador de procesos). MainWindow, SettingsPage y HomePage consumen las mismas instancias — eliminadas las API estáticas duplicadas de HomePage.
  - **MVVM extraído**: `ViewModels/LibraryViewModel` (carga desde caché, discovery en background con fusión de metadatos, limpieza de desinstalados, orden por recientes — sin dependencias de WPF) y `Services/GameSessionService` (ciclo Launching/InGame/Returning/Idle, proceso activo compartido para el Modo Boost, cierre forzado, retorno automático por foco de ventana). El code-behind de HomePage quedó solo con pintura e input.
  - **EpicDiscovery dividido** (853 → 97 líneas): `EpicManifestReader` (validación de manifests: DLC, instalaciones incompletas/obsoletas) + `EpicArtworkProvider` (arte oficial del catálogo público de la tienda por slug: carátula vertical 1200×1600 y hero 2560×1440 con caché versionada `_v2`; después CDN de Epic, ícono del exe, carpeta del juego y webcache por fecha). Además se eliminó el log al Escritorio en favor de `AppLogger`.
- ✅ **Fase 4 (input SDL2 real)**:
  - **`SDLGamepadInput` reescrito sobre la API GameController de SDL2**: soporte nativo de DualSense/DualShock/Switch Pro/Xbox One vía la base de mappings integrada de SDL; eventos push (`SDL_PollEvent`) en vez de polling ciego; hot-plug real por eventos `CONTROLLERDEVICEADDED/REMOVED`; rumble por hardware (`SDL_GameControllerRumble`).
  - **Curva de stick idéntica a XInput** (primer paso inmediato, pausa 350 ms, repetición 120 ms) evaluada sobre reloj real dentro del bucle de bomba; D-Pad, botones A/B/X/Y, hombros, gatillos análogos y START/Guide como botón guía.
  - **Degradación automática**: si `SDL2.dll` no está disponible junto al ejecutable, cae a XInput (solo mandos Xbox) sin tocar el contrato `IGamepadInput`. Se distribuye SDL2 2.30.11 x64 oficial con la app.
- ✅ **Correcciones de estabilidad e imágenes (post-Fase 4)**:
  - **Crash silencioso al arrancar corregido**: la infraestructura (BD) ahora se inicializa de forma SÍNCRONA en `App.OnStartup` (~40 ms, antes de cualquier ventana), eliminando la condición de carrera que construía páginas con dependencias nulas. Además: mutex de instancia única (`Local\GameLauncher.SingleInstance`), manejadores globales de excepción con log + diálogo visible, y aborto claro si la BD no está disponible.
  - **Constantes de eventos SDL corregidas** (`SDL_CONTROLLERBUTTONDOWN = 0x652`, `AXISMOTION = 0x650`, `DEVICEADDED = 0x653`, `REMOVED = 0x654`): estaban desplazadas y por eso los mandos SDL2 reales (p. ej. GameSir en modo dongle) no navegaban.
  - **Portadas remotas con caché local**: `DecodedSource` resuelve URLs http(s) descargándolas UNA vez a `%APPDATA%\GameLauncher\Covers\` y decodificando después desde disco (tiles síncronos instantáneos en arranques siguientes; el hero usa el mismo resolver con token anti-carrera). Sin red, los tiles conservan su color temático.
  - **Barra de pistas contextual dinámica**: una única barra inferior izquierda muestra `A {acción del foco}`, `B Volver/Menú`, `LB/RB Módulo` y el botón guía del mando detectado, con estética de teclas física (degradado, borde claro, glow y animación al pulsar). Se oculta durante el splash y se alimenta de `GamepadHints.Action` del control enfocado.
  - **Carpeta de salida unificada** (`AppendTargetFrameworkToOutputPath=false` + `OutputPath` fijo): las compilaciones por solución (x64) y por proyecto caen en `bin\Debug\net8.0-windows\` — imposible ejecutar binarios viejos duplicados. El arranque registra en el log la ruta del ejecutable y su fecha de compilación.
- ✅ **Rediseño moderno**: cards planas con esquinas redondeadas, `BitmapCache` en las imágenes, sin efectos de desenfoque pesados
- ✅ **Arranque rápido**: DB inicializada una sola vez en tarea estática; `HomePage` reutiliza servicios compartidos y una única instancia al navegar
- ✅ **Cache de biblioteca**: `SqliteGameDatabase` con caché en memoria y `SaveGamesAsync` (batch en una transacción)
- ✅ **Discovery paralelo**: `DiscoveryFactory` lanza las fuentes con `Task.WhenAll`; `EpicDiscovery` usa `HttpClient` compartido
- ✅ **Logging sin bloqueos**: `GamepadLogger` estático con buffer en memoria y flush en lote cada 3 s; desactivable
- ✅ **Navegación con gamepad**: ⬅️ ➡️ para juegos, indicadores `LB/RB` animados, `A` jugar, `B` volver
- ✅ **START como botón guía durante partida**: abre confirmación de cierre (juegos exe directo) o vuelve al launcher (Steam/Epic), sin filtrar pulsaciones al juego (`SuppressNavigation`)
- ✅ **Navegación con gamepad en todas las páginas**: `SettingsPage` implementa `IGamepadPage` y recibe comandos semánticos (no teclas simuladas). Los sliders y selectores consumen ◀ ▶ para ajustar su valor; el resto de controles navega con foco circular. El teclado sigue funcionando con `PreviewKeyDown` para caret en campos de texto.
- ✅ **Cursor de selección visible (estilo consola)**: `FocusRingStyle` con resalte translúcido de acento + anillo sobre botones, sliders, checkboxes y listas; los botones escalan 1.05 al recibir foco para que "se sienta" por dónde va la selección
- ✅ **Biblioteca solo con juegos instalados**: `GameInstallationChecker` valida en disco por fuente (exe en Steam/Ubisoft, carpeta en Epic) y filtra en `FilterJunkGames`; el discovery ahora descarta manifests obsoletos (Epic comprueba `InstallLocation`, Steam comprueba la carpeta `steamapps/common/{installdir}`) y tras cada discovery se limpia la BD de juegos no instalados
- ✅ **Cards sin overlay "JUGAR"**: eliminada la píldora hover; la selección se mantiene con escala + levitación y borde de acento
- ✅ **Ajustes de sistema (`SettingsPage`)**: control real de **volumen maestro** (slider + silencio + ±5 %) y **brillo** (slider, WMI/dxva2)
- ✅ **Selector de monitor**: la tarjeta "Pantalla del launcher" permite elegir con ◀ ▶ en qué monitor se proyecta el launcher (`LauncherMonitorIndex` persistido); `MonitorService` enumera monitores por Win32 y mueve/maximiza la ventana al monitor elegido al arrancar y al guardar
- ✅ **Arte actualizado**: Steam usa `library_600x900_2x.jpg` (600×900 reales; el 1x solo entrega 300×450 y se veía borroso) y `library_hero_2x.jpg` (hasta 3840×1240), con fallback automático a la variante 1x si no existe; Epic resuelve carátula/hero desde su catálogo de tienda (Fortnite y Rocket League ya muestran arte propio)
- ✅ **Render nativo por monitor (PerMonitorV2)**: el manifiesto declara DPI awareness por monitor, así Windows ya no estira el bitmap al mover el launcher entre pantallas con escalados distintos (el monitor 4K a 300 % se veía borroso como si fuera 720p). `MonitorService` lee resolución y DPI reales (`GetDpiForMonitor`), y `DisplayMetrics` calcula la escala del Viewbox 1920×1080 para decodificar cada portada/hero exactamente al tamaño físico que ocupa (con tope en la resolución nativa de la imagen), recodificando al cambiar de pantalla o de escalado
- ✅ **Modo Boost (`SettingsPage`)**: libera recursos cerrando procesos no esenciales (navegadores, mensajería, música...) y prioriza el juego activo a ALTA
- ✅ Lanzamiento de juegos con manejo especial para launchers (`Steam`/`Epic`)
- ✅ Persistencia SQLite de juegos, recientes y settings
- ✅ Resiliencia de retorno estilo Xbox: recuperación del gamepad basada en evento `Activated`
- ✅ Dependencias sin vulnerabilidades conocidas (`SixLabors.ImageSharp` 3.1.12, se retiró `ImageSharp.Web` por licencia)

## Mapeo de control GameSir Nova Lite
- Botón de menú (arriba derecha) => `HomeTogglePressed`
- Botón de inicio (arriba izquierda) => `Start`
- D-Pad => `Left/Right/Up/Down`
- Palanca izquierda (`LS`) => navegación analógica
- `L3` => pulsación de palanca izquierda
- ABXY => `A/B/X/Y`
- Palanca derecha (`RS`) => analógico derecho
- `R3` => pulsación de palanca derecha
- `LB/LT` y `RB/RT` => hombros/gatillos
- Botón `M` => extra
- Botón de captura => captura

## Próximas Mejoras (Arquitectura Objetivo)
Para alcanzar un estándar de estabilidad similar al ecosistema nativo de Xbox, las siguientes áreas están marcadas para refactorización. Las iremos abordando paso a paso:

- [x] **1. Abstracción de Lanzamiento (GameLaunchStrategy)**: crear clases dedicadas para manejar protocolos específicos por tienda en lugar de depender de rutas directas a ejecutables.
- [x] **2. Gestión de Foco (FocusManager)**: implementar un servicio centralizado de navegación espacial por ejes que reemplace la lógica dispersa en `HomePage`.
- [x] **3. Desacoplamiento Input-UI**: enviar comandos de UI desde el gamepad en lugar de acoplar directamente el control con la manipulación de listas en vistas.
- [x] **4. Máquina de Estados del Launcher (StateMachine)**: control robusto del ciclo de vida del juego (`Idle`, `Launching`, `InGame`, `Returning`) para suspender el polling y recursos de forma segura.
- [x] **5. Sincronización Reactiva**: arranque con carga instantánea desde caché + discovery en segundo plano (sin bloqueo de UI).
- [x] **6. Política de Logging Estratégica**: telemetría del hot-path de XInput movida a buffer en memoria con flush en lote.
- [ ] **7. Sincronización Reactiva avanzada**: `FileSystemWatcher` para detectar instalaciones/desinstalaciones en segundo plano.

## Regla de mantenimiento
A partir de ahora, cada cambio relevante del proyecto debe actualizar este `README` con el estado actual.

---

## 📚 Documentación de Cambios Recientes

- [docs/HOMEPAGE_REDESIGN_COMPLETE.md](docs/HOMEPAGE_REDESIGN_COMPLETE.md): análisis completo del rediseño Cyberpunk + restauración de navegación gamepad
- [docs/HOMEPAGE_GAMEPAD_TESTING.md](docs/HOMEPAGE_GAMEPAD_TESTING.md): guía detallada para testing de la nueva interfaz
- [docs/UI_REDESIGN_SUMMARY.md](docs/UI_REDESIGN_SUMMARY.md): descripción visual del estilo cyberpunk aplicado

# GameSir Nova Lite Controller Mapping
## Do not remove## Do not remove