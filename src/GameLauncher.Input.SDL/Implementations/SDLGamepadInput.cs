using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GameLauncher.Common.Contracts;

namespace GameLauncher.Input.SDL.Implementations;

/// <summary>
/// Implementación real de gamepad sobre la API GameController de SDL2:
/// soporte nativo de DualSense/DualShock/Pro Controller/Xbox One mediante la
/// base de datos de mappings integrada en SDL, rumble por hardware,
/// hot-plug por eventos (sin polling ciego) y stick con curva de repetición
/// estilo consola. Si SDL2.dll no está disponible, degrada a XInput
/// (solo mandos Xbox) manteniendo el mismo contrato IGamepadInput.
/// </summary>
public class SDLGamepadInput : IGamepadInput
{
    // Curva de repetición del stick (idéntica a XInput para consistencia)
    private const int STICK_DEADZONE = 7849;
    private const int STICK_THRESHOLD = 16384;
    private const int STICK_REPEAT_INITIAL_MS = 350;
    private const int STICK_REPEAT_INTERVAL_MS = 120;
    private const short TRIGGER_PRESS_THRESHOLD = 12000;
    private const int RUMBLE_DURATION_MS = 500;
    private const int PUMP_INTERVAL_MS = 10;
    private const int GUIDE_HOLD_THRESHOLD_MS = 450;

    public event EventHandler? HomeTogglePressed;
    public event EventHandler? HomeHoldPressed;
    public event EventHandler<GamepadInputEventArgs>? GamepadConnected;
    public event EventHandler<GamepadInputEventArgs>? GamepadDisconnected;
    public event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    public event EventHandler<GamepadNavigationEventArgs>? NavigationRequested;

    // Estado de pulsación corta vs. mantenida para Start/Guide (botón Play)
    private bool _guideButtonDown;
    private bool _guideHoldTriggered;
    private DateTime _guideDownUtc;

    /// <summary>
    /// Modo juego activo: solo llega el botón guía al launcher; el resto se
    /// suprime para no filtrarse al juego en curso.
    /// </summary>
    public bool SuppressNavigation { get; set; }

    public ControllerType DetectedType { get; private set; } = ControllerType.Unknown;
    public string ControllerName { get; private set; } = string.Empty;

    private volatile bool _useSdl;
    private XInputGamepadInput? _xinputFallback;

    private CancellationTokenSource? _cts;
    private Task? _pumpTask;
    private IntPtr _eventBuffer;

    /// <summary>deviceIndex → mando abierto.</summary>
    private readonly Dictionary<int, OpenedController> _controllers = new();
    private readonly object _gate = new();

    private sealed class OpenedController
    {
        public IntPtr Handle;
        public int InstanceId;
        public short LeftX;
        public short LeftY;
        public bool LeftTriggerPressed;
        public bool RightTriggerPressed;
        public string Name = string.Empty;
        public ControllerType Type = ControllerType.Unknown;

        // Estado de la curva de repetición del stick
        public DateTime LastNavigationUtc = DateTime.UtcNow.AddSeconds(-10);
        public NavigationDirection? DirectionLock;
        public bool RepeatEngaged;
        public bool InitialDelayDone;
    }

    public void Initialize()
    {
        try
        {
            Native.ThrowIfUnavailable();

            // Permitir recibir el botón PS/Guide (K) incluso cuando un juego tiene el foco en primer plano
            Native.SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");

            if (Native.SDL_Init(Native.SDL_INIT_GAMECONTROLLER | Native.SDL_INIT_EVENTS) != 0)
            {
                throw new DllNotFoundException(
                    $"SDL_Init falló: {Native.SDL_GetError()}");
            }

            _eventBuffer = Marshal.AllocHGlobal(64);
            _useSdl = true;

            // Abrir los mandos ya conectados al arrancar
            var count = Native.SDL_NumJoysticks();
            for (var deviceIndex = 0; deviceIndex < count; deviceIndex++)
            {
                TryOpenController(deviceIndex);
            }

            _cts = new CancellationTokenSource();
            _pumpTask = Task.Run(() => PumpLoop(_cts.Token));

            AppLoggerSafeLog($"[SDL] Inicializado: {CountControllers()} mando(s) detectado(s)");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            AppLoggerSafeLog($"[SDL] SDL2 no disponible ({ex.GetType().Name}); fallback a XInput");
            StartXInputFallback();
        }
        catch (Exception ex)
        {
            AppLoggerSafeLog($"[SDL] Error inicializando ({ex.Message}); fallback a XInput");
            StartXInputFallback();
        }
    }

    private void StartXInputFallback()
    {
        _xinputFallback = new XInputGamepadInput();

        _xinputFallback.GamepadConnected += (_, e) => GamepadConnected?.Invoke(this, e);
        _xinputFallback.GamepadDisconnected += (_, e) => GamepadDisconnected?.Invoke(this, e);
        _xinputFallback.ButtonPressed += (_, e) => ButtonPressed?.Invoke(this, e);
        _xinputFallback.NavigationRequested += (_, e) => NavigationRequested?.Invoke(this, e);
        _xinputFallback.HomeTogglePressed += (_, e) => HomeTogglePressed?.Invoke(this, e);
        _xinputFallback.HomeHoldPressed += (_, e) => HomeHoldPressed?.Invoke(this, e);

        _xinputFallback.Initialize();
    }

    private static void AppLoggerSafeLog(string message)
    {
        try
        {
            Common.Services.AppLogger.Info(message);
        }
        catch
        {
            // el logger es best-effort aquí
        }
    }

    private int CountControllers()
    {
        lock (_gate)
        {
            return _controllers.Count;
        }
    }

    private void TryOpenController(int deviceIndex)
    {
        lock (_gate)
        {
            if (_controllers.ContainsKey(deviceIndex))
                return;

            if (Native.SDL_IsGameController(deviceIndex) == 0)
                return;

            var handle = Native.SDL_GameControllerOpen(deviceIndex);
            if (handle == IntPtr.Zero)
                return;

            var instanceId = Native.SDL_JoystickGetDeviceInstanceID(deviceIndex);

            // Leer nombre del mando para detectar tipo
            var namePtr = Native.SDL_GameControllerName(handle);
            var name = namePtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(namePtr) ?? "" : "";
            var type = DetectControllerType(name);

            _controllers[deviceIndex] = new OpenedController
            {
                Handle = handle,
                InstanceId = instanceId,
                Name = name,
                Type = type
            };

            // Actualizar tipo global (el último mando conectado gana)
            DetectedType = type;
            ControllerName = name;
        }

        GamepadLogger.Log($"[SDL] 🎮 Mando {deviceIndex} abierto ({ControllerName})");
        GamepadConnected?.Invoke(this, new GamepadInputEventArgs { GamepadIndex = deviceIndex });
    }

    private static ControllerType DetectControllerType(string name)
    {
        if (string.IsNullOrEmpty(name))
            return ControllerType.Generic;

        var lower = name.ToLowerInvariant();

        if (lower.Contains("xbox") || lower.Contains("xinput") || lower.Contains("microsoft"))
            return ControllerType.Xbox;

        if (lower.Contains("playstation") || lower.Contains("dualshock") || lower.Contains("dualsense")
            || lower.Contains("ps4") || lower.Contains("ps5") || lower.Contains("wireless controller")
            || lower.Contains("sony"))
            return ControllerType.PlayStation;

        if (lower.Contains("nintendo") || lower.Contains("switch") || lower.Contains("pro controller")
            || lower.Contains("joy-con"))
            return ControllerType.Nintendo;

        return ControllerType.Generic;
    }

    private void CloseControllerByInstanceId(int instanceId)
    {
        int? deviceIndex = null;

        lock (_gate)
        {
            foreach (var pair in _controllers)
            {
                if (pair.Value.InstanceId == instanceId)
                {
                    deviceIndex = pair.Key;
                    break;
                }
            }

            if (deviceIndex.HasValue)
            {
                Native.SDL_GameControllerClose(_controllers[deviceIndex.Value].Handle);
                _controllers.Remove(deviceIndex.Value);
                _guideButtonDown = false;
                _guideHoldTriggered = false;
            }
        }

        if (deviceIndex.HasValue)
        {
            GamepadLogger.Log($"[SDL] ❌ Mando {deviceIndex} desconectado");
            GamepadDisconnected?.Invoke(this, new GamepadInputEventArgs { GamepadIndex = deviceIndex.Value });
        }
    }

    private void PumpLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                // Drenar todos los eventos pendientes (push en vez de polling ciego)
                while (Native.SDL_PollEvent(_eventBuffer) == 1)
                {
                    HandleEvent(Marshal.PtrToStructure<Native.SDL_Event>(_eventBuffer));
                }

                EvaluateGuideHold();
                EvaluateStickRepeat();
                Thread.Sleep(PUMP_INTERVAL_MS);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                Thread.Sleep(100);
            }
        }
    }

    private void HandleEvent(Native.SDL_Event sdlEvent)
    {
        switch (sdlEvent.Type)
        {
            case Native.SDL_CONTROLLERDEVICEADDED:
                TryOpenController(sdlEvent.Device.Which);
                break;

            case Native.SDL_CONTROLLERDEVICEREMOVED:
                CloseControllerByInstanceId(sdlEvent.Device.Which);
                break;

            case Native.SDL_CONTROLLERBUTTONDOWN:
                HandleButtonDown(sdlEvent.Button.Which, sdlEvent.Button.Button);
                break;

            case Native.SDL_CONTROLLERBUTTONUP:
                HandleButtonUp(sdlEvent.Button.Which, sdlEvent.Button.Button);
                break;

            case Native.SDL_CONTROLLERAXISMOTION:
                HandleAxisMotion(sdlEvent.Axis.Which, sdlEvent.Axis.Axis, sdlEvent.Axis.Value);
                break;
        }
    }

    private OpenedController? FindByInstance(int instanceId)
    {
        lock (_gate)
        {
            foreach (var controller in _controllers.Values)
            {
                if (controller.InstanceId == instanceId)
                    return controller;
            }
        }
        return null;
    }

    private int IndexOfInstance(int instanceId)
    {
        lock (_gate)
        {
            foreach (var pair in _controllers)
            {
                if (pair.Value.InstanceId == instanceId)
                    return pair.Key;
            }
        }
        return -1;
    }

    private void HandleButtonDown(int instanceId, byte button)
    {
        var gamepadIndex = IndexOfInstance(instanceId);
        if (gamepadIndex < 0)
            return;

        // Botón PS / Guide ('K'): único botón guía global (activo incluso durante partida).
        // Pulsación corta (< 450 ms) -> Discord; mantener presionado (>= 450 ms) -> Home de juegos.
        if (button == Native.SDL_CONTROLLER_BUTTON_GUIDE)
        {
            lock (_gate)
            {
                if (!_guideButtonDown)
                {
                    _guideButtonDown = true;
                    _guideHoldTriggered = false;
                    _guideDownUtc = DateTime.UtcNow;
                }
            }

            GamepadLogger.Log($"[SDL] 🔘 Botón PS/Guide DOWN (mando {gamepadIndex})");
            return;
        }

        // Modo juego: Start ('F') y el resto de botones quedan exclusivamente para el juego
        if (SuppressNavigation)
        {
            return;
        }

        switch (button)
        {
            case Native.SDL_CONTROLLER_BUTTON_DPAD_UP:
                FireNavigation(gamepadIndex, NavigationDirection.Up);
                break;
            case Native.SDL_CONTROLLER_BUTTON_DPAD_DOWN:
                FireNavigation(gamepadIndex, NavigationDirection.Down);
                break;
            case Native.SDL_CONTROLLER_BUTTON_DPAD_LEFT:
                FireNavigation(gamepadIndex, NavigationDirection.Left);
                break;
            case Native.SDL_CONTROLLER_BUTTON_DPAD_RIGHT:
                FireNavigation(gamepadIndex, NavigationDirection.Right);
                break;

            case Native.SDL_CONTROLLER_BUTTON_A:
                RaiseButton(GamepadButton.A, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_B:
                RaiseButton(GamepadButton.B, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_X:
                RaiseButton(GamepadButton.X, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_Y:
                RaiseButton(GamepadButton.Y, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_LEFTSHOULDER:
                RaiseButton(GamepadButton.LeftShoulder, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_RIGHTSHOULDER:
                RaiseButton(GamepadButton.RightShoulder, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_BACK:
                RaiseButton(GamepadButton.Back, gamepadIndex);
                break;
            case Native.SDL_CONTROLLER_BUTTON_START:
                RaiseButton(GamepadButton.Start, gamepadIndex);
                break;
        }

        GamepadLogger.Log($"[SDL] 🔘 Botón {button} (mando {gamepadIndex})");
    }

    private void HandleButtonUp(int instanceId, byte button)
    {
        if (button != Native.SDL_CONTROLLER_BUTTON_GUIDE)
            return;

        if (IndexOfInstance(instanceId) < 0)
            return;

        bool fireShortPress = false;
        lock (_gate)
        {
            if (_guideButtonDown)
            {
                fireShortPress = !_guideHoldTriggered;
                _guideButtonDown = false;
                _guideHoldTriggered = false;
            }
        }

        if (fireShortPress)
        {
            HomeTogglePressed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void EvaluateGuideHold()
    {
        bool fireHold = false;
        lock (_gate)
        {
            if (_guideButtonDown &&
                !_guideHoldTriggered &&
                (DateTime.UtcNow - _guideDownUtc).TotalMilliseconds >= GUIDE_HOLD_THRESHOLD_MS)
            {
                _guideHoldTriggered = true;
                fireHold = true;
            }
        }

        if (fireHold)
        {
            GamepadLogger.Log("[SDL] ⏱️ Guide/Start HOLD detectado");
            HomeHoldPressed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void HandleAxisMotion(int instanceId, byte axis, short value)
    {
        var controller = FindByInstance(instanceId);
        if (controller == null)
            return;

        if (axis == Native.SDL_CONTROLLER_AXIS_LEFTX)
            controller.LeftX = value;
        else if (axis == Native.SDL_CONTROLLER_AXIS_LEFTY)
            controller.LeftY = value;
        else if (axis == Native.SDL_CONTROLLER_AXIS_TRIGGERLEFT)
        {
            var pressed = value >= TRIGGER_PRESS_THRESHOLD;
            if (pressed && !controller.LeftTriggerPressed && !SuppressNavigation)
            {
                RaiseButton(GamepadButton.LeftTrigger, IndexOfInstance(instanceId));
            }
            controller.LeftTriggerPressed = pressed;
        }
        else if (axis == Native.SDL_CONTROLLER_AXIS_TRIGGERRIGHT)
        {
            var pressed = value >= TRIGGER_PRESS_THRESHOLD;
            if (pressed && !controller.RightTriggerPressed && !SuppressNavigation)
            {
                RaiseButton(GamepadButton.RightTrigger, IndexOfInstance(instanceId));
            }
            controller.RightTriggerPressed = pressed;
        }
    }

    /// <summary>
    /// Curva de repetición del stick evaluada contra reloj real (el flujo es
    /// por eventos, así que la repetición se calcula en el bucle de bomba).
    /// </summary>
    private void EvaluateStickRepeat()
    {
        List<(int Index, OpenedController Controller)>? candidates = null;

        lock (_gate)
        {
            foreach (var pair in _controllers)
            {
                var c = pair.Value;
                var absX = Math.Abs(c.LeftX);
                var absY = Math.Abs(c.LeftY);

                if (absX < STICK_DEADZONE && absY < STICK_DEADZONE)
                {
                    c.DirectionLock = null;
                    c.RepeatEngaged = false;
                    c.InitialDelayDone = false;
                    continue;
                }

                if (SuppressNavigation)
                {
                    c.DirectionLock = null;
                    c.RepeatEngaged = false;
                    c.InitialDelayDone = false;
                    c.LastNavigationUtc = DateTime.UtcNow;
                    continue;
                }

                candidates ??= new List<(int, OpenedController)>();
                candidates.Add((pair.Key, c));
            }
        }

        if (candidates == null)
            return;

        var now = DateTime.UtcNow;

        foreach (var (index, c) in candidates)
        {
            var verticalActive = Math.Abs(c.LeftY) >= STICK_THRESHOLD;
            var horizontalActive = Math.Abs(c.LeftX) >= STICK_THRESHOLD;

            if (!c.DirectionLock.HasValue)
            {
                if (verticalActive)
                    c.DirectionLock = c.LeftY < 0 ? NavigationDirection.Up : NavigationDirection.Down;
                else if (horizontalActive)
                    c.DirectionLock = c.LeftX > 0 ? NavigationDirection.Right : NavigationDirection.Left;
                else
                    continue;

                // Dirección recién enganchada: primer paso inmediato
                c.LastNavigationUtc = now;
                c.RepeatEngaged = true;
                c.InitialDelayDone = false;
                FireNavigation(index, c.DirectionLock.Value);
                continue;
            }

            if (!c.RepeatEngaged)
                continue;

            var sinceLast = (now - c.LastNavigationUtc).TotalMilliseconds;
            var requiredDelay = c.InitialDelayDone
                ? STICK_REPEAT_INTERVAL_MS
                : STICK_REPEAT_INITIAL_MS;

            if (sinceLast < requiredDelay)
                continue;

            c.InitialDelayDone = true;
            c.LastNavigationUtc = now;
            FireNavigation(index, c.DirectionLock.Value);
        }
    }

    private void FireNavigation(int gamepadIndex, NavigationDirection direction)
    {
        NavigationRequested?.Invoke(this, new GamepadNavigationEventArgs
        {
            Direction = direction,
            GamepadIndex = gamepadIndex
        });
    }

    private void RaiseButton(GamepadButton button, int gamepadIndex)
    {
        ButtonPressed?.Invoke(this, new GamepadButtonEventArgs
        {
            Button = button,
            GamepadIndex = gamepadIndex
        });
    }

    public void Vibrate(int controllerIndex, ushort leftMotor, ushort rightMotor)
    {
        if (_xinputFallback != null)
        {
            _xinputFallback.Vibrate(controllerIndex, leftMotor, rightMotor);
            return;
        }

        IntPtr handle;
        lock (_gate)
        {
            _controllers.TryGetValue(controllerIndex, out var controller);
            handle = controller?.Handle ?? IntPtr.Zero;
        }

        if (handle != IntPtr.Zero)
        {
            Native.SDL_GameControllerRumble(handle, leftMotor, rightMotor, RUMBLE_DURATION_MS);
        }
    }

    public void StopPolling()
    {
        if (_xinputFallback != null)
        {
            _xinputFallback.StopPolling();
        }
        // En SDL los eventos siguen fluyendo; la supresión es lógica, no de bombeo.
    }

    public void StartPolling()
    {
        _xinputFallback?.StartPolling();
    }

    public void Shutdown()
    {
        _cts?.Cancel();
        try
        {
            _pumpTask?.Wait(1000);
        }
        catch { }

        lock (_gate)
        {
            foreach (var controller in _controllers.Values)
            {
                Native.SDL_GameControllerClose(controller.Handle);
            }
            _controllers.Clear();
        }

        if (_eventBuffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_eventBuffer);
            _eventBuffer = IntPtr.Zero;
        }

        if (_useSdl)
        {
            Native.SDL_Quit();
            _useSdl = false;
        }

        _xinputFallback?.Shutdown();
        GamepadLogger.Log("[SDL] Detenido");
    }

    public void Dispose()
    {
        Shutdown();
        _cts?.Dispose();
        _xinputFallback?.Dispose();
    }

    // ---------------- Interop SDL2 ----------------

    private static class Native
    {
        private static bool _availabilityChecked;
        private static bool _available;

        public const uint SDL_INIT_GAMECONTROLLER = 0x00002000u;
        public const uint SDL_INIT_EVENTS = 0x00004000u;

        public const int SDL_CONTROLLERAXISMOTION = 0x650;
        public const int SDL_CONTROLLERBUTTONUP = 0x651;
        public const int SDL_CONTROLLERBUTTONDOWN = 0x652;
        public const int SDL_CONTROLLERDEVICEADDED = 0x653;
        public const int SDL_CONTROLLERDEVICEREMOVED = 0x654;

        public const byte SDL_CONTROLLER_BUTTON_A = 0;
        public const byte SDL_CONTROLLER_BUTTON_B = 1;
        public const byte SDL_CONTROLLER_BUTTON_X = 2;
        public const byte SDL_CONTROLLER_BUTTON_Y = 3;
        public const byte SDL_CONTROLLER_BUTTON_BACK = 4;
        public const byte SDL_CONTROLLER_BUTTON_GUIDE = 5;
        public const byte SDL_CONTROLLER_BUTTON_START = 6;
        public const byte SDL_CONTROLLER_BUTTON_LEFTSHOULDER = 9;
        public const byte SDL_CONTROLLER_BUTTON_RIGHTSHOULDER = 10;
        public const byte SDL_CONTROLLER_BUTTON_DPAD_UP = 11;
        public const byte SDL_CONTROLLER_BUTTON_DPAD_DOWN = 12;
        public const byte SDL_CONTROLLER_BUTTON_DPAD_LEFT = 13;
        public const byte SDL_CONTROLLER_BUTTON_DPAD_RIGHT = 14;

        public const byte SDL_CONTROLLER_AXIS_LEFTX = 0;
        public const byte SDL_CONTROLLER_AXIS_LEFTY = 1;
        public const byte SDL_CONTROLLER_AXIS_TRIGGERLEFT = 4;
        public const byte SDL_CONTROLLER_AXIS_TRIGGERRIGHT = 5;

        public static void ThrowIfUnavailable()
        {
            if (_availabilityChecked)
            {
                if (!_available)
                    throw new DllNotFoundException("SDL2.dll no disponible");
                return;
            }

            // Fuerza la carga temprana para poder degradar limpiamente
            _ = SDL_GetErrorSafe();
            _available = true;
            _availabilityChecked = true;
        }

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SDL_GetError();

        private static IntPtr SDL_GetErrorSafe()
        {
            try
            {
                return SDL_GetError();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                _availabilityChecked = true;
                _available = false;
                throw new DllNotFoundException("SDL2.dll no disponible", ex);
            }
        }

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_SetHint(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_Init(uint flags);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern void SDL_Quit();

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_NumJoysticks();

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_IsGameController(int deviceIndex);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SDL_GameControllerOpen(int deviceIndex);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern void SDL_GameControllerClose(IntPtr gameController);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SDL_GameControllerGetJoystick(IntPtr gameController);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SDL_GameControllerName(IntPtr gameController);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_JoystickGetDeviceInstanceID(int deviceIndex);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_GameControllerRumble(
            IntPtr gameController, ushort lowFrequency, ushort highFrequency, uint durationMs);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int SDL_PollEvent(IntPtr eventPtr);

        [StructLayout(LayoutKind.Explicit, Size = 56)]
        public struct SDL_Event
        {
            [FieldOffset(0)] public int Type;

            [FieldOffset(0)] public SDL_ControllerButtonEvent Button;
            [FieldOffset(0)] public SDL_ControllerAxisEvent Axis;
            [FieldOffset(0)] public SDL_ControllerDeviceEvent Device;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SDL_ControllerButtonEvent
        {
            public uint Type;
            public uint Timestamp;
            public int Which;
            public byte Button;
            public byte State;
            public byte Padding1;
            public byte Padding2;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SDL_ControllerAxisEvent
        {
            public uint Type;
            public uint Timestamp;
            public int Which;
            public byte Axis;
            public byte Padding1;
            public byte Padding2;
            public byte Padding3;
            public short Value;
            public ushort Padding4;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SDL_ControllerDeviceEvent
        {
            public uint Type;
            public uint Timestamp;
            public int Which;
        }
    }
}
