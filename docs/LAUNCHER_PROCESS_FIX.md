# 🔧 FIX: Problema de cierre inmediato al lanzar juegos de Steam/Epic

## Problema

Cuando se lanzaba un juego desde Steam o Epic Games:
1. El proceso launcher (steam.exe / EpicGamesLauncher.exe) se iniciaba
2. El launcher iniciaba el juego real como proceso hijo
3. El launcher se cerraba inmediatamente (~14ms)
4. El evento `Process.Exited` se disparaba
5. El sistema pensaba que el juego había cerrado y reactivaba el gamepad
6. El juego seguía ejecutándose en segundo plano, pero el launcher volvía al menú principal

## Root Cause

Cuando usas `UseShellExecute = true` con URIs de Steam (`steam://rungameid/...`) o Epic Games:
- El proceso retornado por `Process.Start()` es el **launcher**, no el juego real
- El launcher solo recibe la URI, inicia el juego como proceso hijo separado, y sale
- No hay forma fácil de obtener una referencia al proceso del juego real desde el launcher

## Solución Implementada

### 1. GameProcessLauncher.cs

**Cambios:**
- Agregado logging detallado para identificar launchers
- Detectar cuando el juego es de Steam/Epic
- No intentar monitorear el cierre de procesos launcher

```csharp
if (game.Source == GameSource.Steam || game.Source == GameSource.Epic)
{
    Console.WriteLine($"[GameLauncher] ⚠️ Launcher detectado. El proceso retornado se cerrará pronto.");
    Console.WriteLine($"[GameLauncher] 💡 El juego real es un proceso hijo separado.");
}
```

### 2. HomePage.xaml.cs - LaunchSelectedGame

**Cambios:**
- **NO suscribirse** al evento `Process.Exited` para juegos de Steam/Epic
- El usuario debe presionar START manualmente para volver al launcher
- Logging claro sobre el comportamiento esperado

```csharp
if (_runningProcess != null)
{
    // Solo monitorear el proceso si NO es un launcher (Steam/Epic)
    if (game.Source != GameSource.Steam && game.Source != GameSource.Epic)
    {
        _runningProcess.EnableRaisingEvents = true;
        _runningProcess.Exited += RunningProcess_Exited;
        GamepadLogger.Log("[HomePage] 🧪 Exited handler suscrito - PID: " + _runningProcess.Id);
    }
    else
    {
        GamepadLogger.Log("[HomePage] 🎮 Launcher detectado (Steam/Epic). NO se monitoreará el cierre automático.");
        GamepadLogger.Log("[HomePage] 💡 El usuario debe presionar START (menú) para volver al launcher.");
    }
}
```

### 3. HomePage.xaml.cs - CloseRunningGame

**Cambios:**
- Detectar si el juego es de un launcher
- Para launchers: Simplemente limpiar el estado y volver al menú (sin intentar matar el proceso)
- Para juegos directos: Matar el proceso normalmente

```csharp
bool isLauncher = _runningGame?.Source == GameSource.Steam || _runningGame?.Source == GameSource.Epic;

if (isLauncher)
{
    GamepadLogger.Log("[HomePage] 🎮 Juego de launcher - Limpiando estado y volviendo al menú");
    
    // Vibración de confirmación
    _gamepadInput?.Vibrate(0, 65535, 0);
    await Task.Delay(200);
    _gamepadInput?.Vibrate(0, 0, 0);
    
    // El juego sigue ejecutándose, solo limpiamos nuestro estado
    RestoreAfterGameExit("CloseRunningGame - launcher");
    return;
}
```

## Comportamiento Esperado

### Juegos de Steam/Epic

1. **Al lanzar:**
   - Se inicia el launcher
   - El launcher abre el juego real
   - El launcher se cierra (esperado)
   - El gamepad se desactiva
   - El juego sigue ejecutándose

2. **Para volver al launcher:**
   - Usuario presiona START (botón de menú)
   - Se reactiva el gamepad
   - Se muestra el menú principal
   - El juego sigue ejecutándose en segundo plano

### Juegos Directos (ejecutables .exe)

1. **Al lanzar:**
   - Se inicia el ejecutable directamente
   - Se desactiva el gamepad
   - Se monitorea el cierre del proceso

2. **Cierre automático:**
   - Cuando el juego cierra, el evento `Exited` se dispara
   - Se reactiva el gamepad automáticamente
   - Se vuelve al menú principal

## Testing

Para probar la corrección:

1. Lanzar un juego de Steam (ej: Terraria)
2. Verificar que el juego se inicia correctamente
3. Verificar que el gamepad NO se reactive automáticamente
4. Presionar START mientras el juego está ejecutándose
5. Verificar que el gamepad se reactive y se vuelva al menú
6. Verificar que el juego sigue ejecutándose en segundo plano

## Notas Adicionales

- Los logs ahora incluyen información sobre si el proceso es un launcher
- Se agregó feedback de vibración cuando se vuelve al menú
- El comportamiento es consistente con la experiencia de consolas (presionar START para volver al menú)

## Archivos Modificados

- `src/GameLauncher.Runtime/Implementations/GameLauncher.cs`
- `src/GameLauncher.UI.Wpf/Views/HomePage.xaml.cs`
