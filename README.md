# GameLauncher

Launcher de juegos para Windows con interfaz `WPF`, descubrimiento automático de bibliotecas y navegación con gamepad (enfocado en `GameSir Nova Lite`/XInput).

## Estado de Implementación Actual
- **Sistema de Navegación por Módulos:**  
  Barra de módulos persistente centrada en la parte superior (**Biblioteca · Tienda · Discord**) que permanece visible en todas las pantallas; el módulo activo se resalta con el color de acento (con indicador verde en vivo cuando estás en un canal de voz de Discord). Se cambia con `LB`/`RB` o con las teclas `1`–`3`.
- **Tiendas Híbridas Steam & Epic Games (`StorePage` + `SteamStoreService` + `EpicStoreService` + `WebView2`):**  
  Escaparate nativo en WPF diseñado para mando (`GameSir Nova Lite`) con selector de plataforma **🟦 Steam** y **⬛ Epic Games** y paginación fluida:
  - **Steam:** lee todos los juegos reales de la cuenta local mediante `SteamAppInfoReader` (`appinfo.vdf` binario v27–v29 + `localconfig.vdf` con horas jugadas + `userdata/librarycache`), construyendo recomendaciones **🎯 Para ti** (ponderadas según tus etiquetas más jugadas y excluyendo lo que ya posees), **★ Deseados** en vivo (`IWishlistService` con ofertas primero), **🔥 Grandes ofertas**, **🎮 Con mando** y **📦 Mi Steam** (todos tus juegos por instalar ordenados por horas jugadas), además de buscador unificado y precios en tu moneda regional (`COP`).
  - **Epic Games:** incluye **🎁 Gratis en Epic** (juegos que Epic está regalando esta semana y próximos regalos vía `freeGamesPromotions`) y **📦 Mi Epic Games** (todos tus juegos en propiedad leídos desde `catcache.bin` y cruzados con los manifests `.item` instalados, listos para jugar o instalar vía `com.epicgames.launcher://`).
  - **Panel `WebView2` integrado multi-tienda:** sesión/cookies persistentes (`%APPDATA%\GameLauncher\SteamWebView`) para comprar en Steam o reclamar gratis en Epic sin salir del launcher (con scroll por stick/D-Pad, `X` Carrito, `Y` Instalar, `B` Volver e intercepción automática de protocolos `steam://` y `com.epicgames.launcher://`).
- **Integración con Discord Local RPC (`DiscordPage` + Menú Start):**  
  Conexión directa al cliente local de Discord por Named Pipes (`discord-ipc-0..9`) con autenticación OAuth2 persistida en SQLite (`refresh_token` automático). La vista `DiscordPage` adopta la estética de consola de `HomePage` (estante horizontal virtualizado de servidores con escala + levitación al enfocar, fondo hero atenuado del servidor activo, avatares y logos en squircle casi circular con fallback por defecto de Discord, y renderizado de emojis a color Twemoji vía `EmojiText`). Permite ver **quién está conectado en cada canal antes de entrar y después de unirte** (avatar, apodo y estado `🎙`/`🔇`/`🔕` actualizados en tiempo real vía `VOICE_STATE_*`), **auto-silenciarte** (`SET_VOICE_SETTINGS`), abrir el **mezclador de sala activa** para silenciar localmente a cada participante o ajustar su volumen (`0%–200%` vía `SET_USER_VOICE_SETTINGS`), **organizar y dar prioridad en 2 pasos tanto a servidores como a canales de voz** (pulsar `↕ Ordenar` / `↕ Ordenar servidores`, elegir elemento, pulsar `A` para agarrar, moverlo con `▲▼` o `◀▶`, soltar con `A`, fijar con `★`/`X` y terminar con `✓ Listo` o `B`, todo persistido en SQLite en una lista compacta sin barra/flechas visuales de scroll), unirte o desconectarte 100 % con el mando (`◀ ▶` servidores/volumen, `▲ ▼` canales/participantes, `A` unirse/silenciar, `X` desconectarse rápido, `Y` recargar) y silenciar tu micrófono, ver los integrantes o colgar desde el menú global `Start`.
- **Estante continuo en Tienda y Discord (rediseño):**  
  Las dos ventanas heredan la gramática del Home (arte a pantalla completa + objetos en un estante + selección desarrollada debajo) en lugar de parecer formularios.
  - **Tienda:** carátulas verticales 200×300 en un estante de 8 columnas (`CatalogColumns` en `StorePage`), con foco que escala 1,05 y levita, insignias de propiedad/mando sobre el arte, descuento y precio bajo cada portada; el bloque de selección se desarrolla sobre el hero con visor de capturas, precio COP y acciones, sin ficha encajonada. El panel `WebView2` usa cabecera nativa compacta de una línea.
  - **Discord:** estante de servidores en squircle de 122 px, canales y mezclador como filas abiertas separadas por una línea de 1 px (sin tarjetas anidadas), nombre del servidor a 40 px y sala activa con el nombre del canal a 30 px.
  - Nuevos tokens `Brush.Hairline`, `Brush.RowSelected` y `Brush.PanelVeil` en `Themes/Brushes.xaml`.
- **Rediseño moderno (tema central):** tema unificado en `Themes/Colors.xaml`, `Themes/Brushes.xaml` y `Themes/Styles.xaml` (claves `Brush.*`, `Color.*`, `Shadow.*` y estilos `ModernButtonStyle`, `PrimaryButtonStyle`, etc.). Se eliminó `DarkTheme.xaml` (código muerto).
- **GameSir Nova Lite Control Mapping:**
  - **LB/RB (`L1`/`R1`):** navegación circular entre módulos principales (Biblioteca ↔ Tienda ↔ Discord).
  - **LT/RT (`L2`/`R2` en DualSense 5):** en **Tienda**, recorre de forma continua toda la sub-barra superior de secciones (pasando por las pestañas de **Steam** y continuando hacia las pestañas de **Epic Games**, con indicadores visuales `L2` y `R2` a los lados; dentro del panel `WebView2` navega atrás/adelante).
  - **A:** confirmar / activar el control enfocado (lanzar juego, **reanudar el juego en curso** bloqueando de nuevo el mando en el launcher, elegir/ejecutar acción en Tienda o unirse a canal de voz en Discord).
  - **B:** atrás real (historial de navegación / cerrar panel `WebView2` en Tienda); en Discord con partida abierta **vuelve directo al juego y bloquea el mando**; en la raíz de Biblioteca abre el menú global.
  - **Botón PS / Guía (`K` en diagrama) — pulsación corta:** va directo a **Discord** (superpuesto `Topmost` sobre el juego si estás en partida; si ya estás en Discord durante una partida, vuelve directo al juego y bloquea el mando).
  - **Botón PS / Guía (`K` en diagrama) — mantener presionado (~0.45 s):** va al **Home de los juegos (Biblioteca)** enfocando el juego activo (`EN JUEGO`) sin cerrarlo para poder reanudarlo con `A`.
  - **Start / Options (`F` en diagrama):** libre para el juego durante una partida (no saca de la partida); dentro del launcher abre/cierra el menú global.
  - **View/Share (⧉):** vuelve directo a la Biblioteca desde cualquier pantalla.
  - **X (`□`):** acción contextual (en **Biblioteca** sobre la tarjeta `● EN JUEGO`: abre la confirmación para **cerrar el juego** directamente desde el Home; en **Tienda**: enfoca buscador o abre Carrito en `WebView2`; en **Discord**: desconectarse al instante del canal de voz actual o fijar `★` en modo ordenamiento). **Y (`△`):** recarga/actualiza la lista actual (en el panel `WebView2` de Tienda lanza la instalación para el juego actual).

## Stack y plataforma
- `.NET 8` (`net8.0-windows`)
- `WPF` (`GameLauncher.UI.Wpf`) + `Microsoft.Web.WebView2` (panel híbrido de cuenta/carrito de Steam)
- `SQLite` (`Microsoft.Data.Sqlite`)
- Entrada de gamepad por `XInput` con wrapper en `GameLauncher.Input.SDL`
- Control de volumen maestro vía Core Audio COM (sin paquetes extra)
- Integración nativa con Discord Desktop vía Named Pipes (`discord-ipc-0..9`) + OAuth2 RPC (`identify`, `rpc`)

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
4. `A`/`Enter` lanza juego (con guard anti doble lanzamiento) mostrando un **overlay bloqueante de carga** (`INICIANDO PARTIDA · Mando bloqueado para la partida · Espera un momento...`) hasta que la ventana real del juego toma el primer plano.
5. Durante la ejecución del juego, el polling sigue activo pero suprimido (`SuppressNavigation = true`): el launcher no mueve tarjetas ni lanza juegos en segundo plano, y solo el botón `PS` (`K`) llega al launcher (pulsación corta para superponer Discord, o mantener presionado para volver al Home).
6. En el Home, la tarjeta activa (`● EN JUEGO`) permite **reanudar con `A`/`✖`** (bloqueando de nuevo el mando en el launcher) o **cerrar el juego directamente con `□`/`X`** (mostrando la pista dinámica en la barra inferior). Si el juego se cierra desde dentro, el watchdog limpia la sesión y restaura el launcher.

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
- ✅ **Navegación con gamepad en todas las páginas**: `DiscordPage` implementa `IGamepadPage` y recibe comandos semánticos (no teclas simuladas). El teclado sigue funcionando con `PreviewKeyDown`, respetando el caret en campos de texto.
- ✅ **Cursor de selección visible (estilo consola)**: `FocusRingStyle` con resalte translúcido de acento + anillo sobre botones, sliders, checkboxes y listas; los botones escalan 1.05 al recibir foco para que "se sienta" por dónde va la selección
- ✅ **Biblioteca solo con juegos instalados**: `GameInstallationChecker` valida en disco por fuente (exe real en Steam/Ubisoft y carpeta con ejecutables reales en Epic, descartando carpetas residuales vacías o con solo restos de `.egstore`/configuración tras desinstalar como ocurría con Fortnite); `SteamDiscovery` busca ejecutables también en subcarpetas filtrando helpers/crash-handlers (`crashpad_handler`, `UnityCrashHandler`, `dotNetFx`, `vcredist`, etc.), y `LibraryViewModel` + `DiscoveryFactory.DiscoverAllGamesWithStatus` eliminan de SQLite cualquier juego de Steam/Epic/Ubisoft cuyo manifest oficial (`.acf`, `.item` o clave `Uninstall`) haya desaparecido al desinstalar
- ✅ **Cards sin overlay "JUGAR"**: eliminada la píldora hover; la selección se mantiene con escala + levitación y borde de acento
- ✅ **Módulo de Ajustes eliminado**: se retiró la página de Ajustes (pantalla del launcher, boost, personalización) por falta de uso; el monitor, sonido de interfaz y color de acento quedan con el último valor guardado en SQLite. `MonitorService` sigue moviendo el launcher al monitor guardado al arrancar.
- ✅ **Arte actualizado (incluyendo formato SHA-1 de Steam)**: `SteamArtworkResolver` y `DecodedSource` soportan tanto el CDN clásico (`library_600x900_2x.jpg` / `library_hero_2x.jpg`) como el nuevo formato con subcarpetas hash SHA-1 de lanzamientos recientes de Steam (`store_item_assets/steam/apps/{appid}/{sha1}/library_capsule_2x.jpg` y `library_hero_2x.jpg`, p. ej. ROB RUN o Hades II) leyendo `appcache\librarycache\{appid}`, con fallback automático a variante 1x y a la caché local de Steam sin conexión; Epic resuelve carátula/hero desde su catálogo de tienda
- ✅ **Render nativo por monitor (PerMonitorV2)**: el manifiesto declara DPI awareness por monitor, así Windows ya no estira el bitmap al mover el launcher entre pantallas con escalados distintos (el monitor 4K a 300 % se veía borroso como si fuera 720p). `MonitorService` lee resolución y DPI reales (`GetDpiForMonitor`), y `DisplayMetrics` calcula la escala del Viewbox 1920×1080 para decodificar cada portada/hero exactamente al tamaño físico que ocupa (con tope en la resolución nativa de la imagen), recodificando al cambiar de pantalla o de escalado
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