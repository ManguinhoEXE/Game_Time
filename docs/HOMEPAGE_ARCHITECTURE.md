# Arquitectura Visual - HomePage Cyberpunk Gamepad-First

## 🎮 Flujo de Navegación

```
┌─────────────────────────────────────────────────────────┐
│           MAINWINDOW (Initializer)                       │
│  ┌──────────────────────────────────────────────────────┐ │
│  │ - Initialize SDLGamepadInput                          │ │
│  │ - Create HomePage instance                            │ │
│  │ - Pass _gamepadInput to HomePage                      │ │
│  │ - Navigate to HomePage in MainFrame                   │ │
│  └──────────────────────────────────────────────────────┘ │
└─────────────────────────────────────────────────────────┘
                        │
                        ↓
┌─────────────────────────────────────────────────────────┐
│              HOMEPAGE (MAIN VIEW)                        │
├─────────────────────────────────────────────────────────┤
│                                                          │
│  ┌─────────────────────────────────────────────────┐   │
│  │  BIBLIOTECA DE JUEGOS | EXPLORA TU COLECCIÓN    │   │
│  └─────────────────────────────────────────────────┘   │
│                                                          │
│  ┌─────────────────────────────────────────────────┐   │
│  │ [SearchBox] (Cyan border #00D9FF)                │   │
│  └─────────────────────────────────────────────────┘   │
│                                                          │
│  ┌──────────┐  ┌──────────┐  ┌──────────┐              │
│  │ CARD 1   │  │ CARD 2   │  │ CARD 3   │  ...         │
│  │ [IMAGE]  │  │ [IMAGE]  │  │ [IMAGE]  │              │
│  │ ════════ │  │ ════════ │  │ ════════ │              │
│  │ Title    │  │ Title    │  │ Title    │              │
│  │ Steam    │  │ Epic     │  │ Ubisoft  │              │
│  │ Press A  │  │ Press A  │  │ Press A  │              │
│  └──────────┘  └──────────┘  └──────────┘              │
│      ▲                                                  │
│      │ Focus (magenta border)                          │
│      │                                                  │
│  ┌──────────────────────────────────────────────────┐  │
│  │ GAME INFO PANEL                                  │  │
│  │ Title: Cyberpunk 2077                            │  │
│  │ Description: Lanzando desde: Steam               │  │
│  │ Platform: Steam                                  │  │
│  └──────────────────────────────────────────────────┘  │
│                                                          │
│  ⬅️ ➡️ NAVEGAR | 🅰️ SELECCIONAR | 🅱️ VOLVER          │
│  [🅰️ SELECCIONAR]  [🅱️ VOLVER]                        │
│                                                          │
└─────────────────────────────────────────────────────────┘
```

---

## 🎯 Estados del Sistema

```
                    ┌──────────┐
                    │  IDLE    │
                    └────┬─────┘
                         │
          ┌──────────────┴──────────────┐
          │                             │
    🅰️ Pressed              Menu Button Pressed
          │                             │
          ↓                             ↓
   ┌─────────────┐              ┌─────────────┐
   │ LAUNCHING   │              │   CLOSING   │
   └─────┬───────┘              └──────┬──────┘
         │                              │
   Game Started                    Game Terminates
         │                              │
         ↓                              ↓
   ┌─────────────┐              ┌─────────────┐
   │  IN-GAME    │              │  RETURNING  │
   │ (Paused)    │              │             │
   └─────┬───────┘              └──────┬──────┘
         │                              │
         │◄─────────────────────────────┘
         │
    Return from Game Focus
         │
         ↓
      IDLE
```

---

## 🎮 Mapeo de Controles

### Gamepad (GameSir Nova Lite / XInput)

```
              ┌─────────────────────┐
              │                     │
         ┌────┤  Left Stick (Nav)   ├────┐
         │    │   ← → ↑ ↓           │    │
         │    └────────┬────────────┘    │
         │             │                 │
    LEFT ◄─────────────┼─────────────► RIGHT
    PREV             CENTER             NEXT
                       │
                   ┌────┴─────┐
                   │ ⬆️ ⬇️ ⬅️ ➡️ │ (D-Pad: Menu nav)
                   └────┬─────┘
                        │
    ┌─────────────────────┴──────────────────────┐
    │                                            │
    🅰️ (Green)                          🅱️ (Red)
    SELECT/PLAY                          BACK/EXIT
    │                                      │
    └──────────────┬───────────────────────┘
                   │
            ☰ (Menu Button)
              CLOSE GAME
```

### Teclado

```
← → Arrow Keys
│
├─ ← Previous Card
├─ → Next Card
│
F: Focus SearchBox
Enter/Space: Launch Game
Escape: Close SearchBox
```

---

## 📊 Flujo de Datos

```
┌──────────────────────────────────┐
│   IGameDatabase                   │
│   (SQLite Async Access)           │
└──────────────┬───────────────────┘
               │
               ↓
        GetAllGames()
               │
               ↓
    ┌──────────────────────┐
    │ List<GameMetadata>   │
    │ _allGames            │
    └──────────┬───────────┘
               │
               ↓
   RefreshGameCards()
       ┌─────────────────────────────────┐
       │ FOR EACH game IN _allGames:      │
       │  - Create Button                 │
       │  - Set DataContext = game        │
       │  - Apply GameCardStyle           │
       │  - Subscribe to events           │
       │  - Add to GameCardsPanel         │
       └─────────────────────────────────┘
               │
               ↓
    GameCardsPanel.Children
    ┌────────────────────────────┐
    │ [Button] [Button] [Button] │
    │ Card 1   Card 2   Card 3   │
    └────────────────────────────┘
               │
               ↓
        GameCard_GotFocus()
               │
               ├─ Update _currentGameIndex
               ├─ Call UpdateGameInfo()
               └─ Call AutoScrollToCard()
               │
               ↓
        UpdateGameInfo()
               │
               ├─ GameInfoTitle.Text = game.Title
               ├─ GameInfoDesc.Text = game.Source
               └─ GameInfoSource.Text = game.Source.ToString()
```

---

## 🎨 Paleta de Colores Cyberpunk

```
┌─────────────────────────────────────┐
│  BACKGROUND: #0a0e27               │ Oscuro profundo
│  (Color.FromArgb(10, 14, 39))       │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  PRIMARY: #00D9FF                   │ Cyan neon (accento)
│  (Color.FromArgb(0, 217, 255))      │
│  - Borders                           │
│  - Text secundario                   │
│  - Highlight dimmer                  │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  SECONDARY: #FF00FF                 │ Magenta (focus)
│  (Color.FromArgb(255, 0, 255))      │
│  - Focus border                      │
│  - Highlight brillante               │
│  - Botón secundario                  │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  CARDS: #16213E                     │ Azul oscuro
│  (Color.FromArgb(22, 33, 62))       │
│  - Background de cards               │
│  - Separadores                       │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  OVERLAY: #0F1620                   │ Azul más oscuro
│  (Color.FromArgb(15, 22, 32))       │
│  - Overlay en info                   │
│  - Fondo search                      │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  TEXT PRIMARY: #FFFFFF              │ Blanco
│  (Color.FromArgb(255, 255, 255))    │
│  - Títulos principales               │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  TEXT SECONDARY: #CCCCCC            │ Gris claro
│  (Color.FromArgb(204, 204, 204))    │
│  - Descripción                       │
│  - Detalles                          │
└─────────────────────────────────────┘

┌─────────────────────────────────────┐
│  ACCENT WARM: #FFAA00               │ Naranja
│  (Color.FromArgb(255, 170, 0))      │
│  - "PRESIONA A PARA JUGAR"           │
│  - Llamadas a acción                 │
└─────────────────────────────────────┘
```

---

## 💾 Estructura de Datos

```
GameMetadata {
  Id: string
  Title: string
  Source: GameSource (Steam/Epic/Ubisoft)
  LaunchUri: string
  ExecutablePath: string
  ThumbnailPath: string
  Description: string (optional)
  ...
}

HomePage {
  _allGames: List<GameMetadata>          // Master list
  _gameCardButtons: List<Button>         // UI representation
  _currentGameIndex: int                 // Selection tracker
  _runningGame: GameMetadata?            // Current game running
  _runningProcess: Process?              // Process handle
  _stateMachine: ILauncherStateMachine   // State management
}
```

---

## 🔄 Ciclo Completo de Selección y Lanzamiento

```
USER ACTION: Left Stick →
  ↓
HomePage_KeyDown() / OnGamepadNavigation()
  ↓
if (Key == Right) {
  _gameCardButtons[_currentGameIndex + 1].Focus()
}
  ↓
GameCard_GotFocus() triggered
  ↓
  ├─ _currentGameIndex = new index
  ├─ UpdateGameInfo()       // Panel actualiza
  └─ AutoScrollToCard()     // ScrollViewer se desplaza
  ↓
GameInfoPanel muestra detalles del juego
  ↓
USER ACTION: 🅰️ (A Button)
  ↓
PlayGame_Click() / HomePage_KeyDown(Return)
  ↓
LaunchSelectedGame(_allGames[_currentGameIndex].Id)
  ↓
_stateMachine.TransitionToLaunching()
  ↓
DisableGamepadInput("StateMachine_Launching")
  ↓
_gameLauncher.LaunchGame(game)
  ↓
Vibración feedback (0-200ms)
  ↓
Juego se abre
  ↓
_stateMachine.TransitionToInGame()
  ↓
Gamepad polling pausado
  ↓
USER: Juega
  ↓
USER: Cierra juego / Menu Button presionado
  ↓
RunningProcess_Exited() o GamepadInput_MenuButtonPressed()
  ↓
_stateMachine.TransitionToReturning()
  ↓
RestoreAfterGameExit()
  ↓
  ├─ _runningGame = null
  ├─ _runningProcess = null
  ├─ _stateMachine.TransitionToIdle()
  ├─ mainWindow.Activate()
  ├─ this.Focus()
  └─ EnableGamepadInput()
  ↓
Gamepad polling reanudado
  ↓
HomePage lista para nuevos lanzamientos
  ↓
VOLVER A: GameCard GotFocus
```

---

## ✨ UX Improvements

1. **Visual Feedback**: Border magenta al focus brinda feedback inmediato
2. **Info Panel**: Muestra detalles antes de lanzar
3. **Auto-Scroll**: El usuario nunca ve cards fuera de vista
4. **Vibration**: Feedback háptico en lanzamiento
5. **Instrucciones**: Guía de controles siempre visible
6. **Large Targets**: Cards de 280x420px fáciles de navegar
7. **High Contrast**: Cyan + Magenta + Oscuro profundo es muy legible

