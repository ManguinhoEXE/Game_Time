using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GameLauncher.Common.Contracts;

namespace GameLauncher.Input.SDL.Implementations;

/// <summary>
/// Implementación de input de gamepad usando XInput (Xbox controllers).
/// El hot path (50ms/poll) NO realiza I/O ni logging costoso: los eventos se
/// despachan directamente y el logging queda detrás de GamepadLogger.IsEnabled.
/// </summary>
public class XInputGamepadInput : IGamepadInput
{
    private const int MAX_CONTROLLERS = 4;
    private const int XINPUT_GAMEPAD_DPAD_UP = 0x0001;
    private const int XINPUT_GAMEPAD_DPAD_DOWN = 0x0002;
    private const int XINPUT_GAMEPAD_DPAD_LEFT = 0x0004;
    private const int XINPUT_GAMEPAD_DPAD_RIGHT = 0x0008;
    private const int XINPUT_GAMEPAD_START = 0x0010;
    private const int XINPUT_GAMEPAD_BACK = 0x0020;
    private const int XINPUT_GAMEPAD_LEFT_THUMB = 0x0040;
    private const int XINPUT_GAMEPAD_RIGHT_THUMB = 0x0080;
    private const int XINPUT_GAMEPAD_LEFT_SHOULDER = 0x0100;
    private const int XINPUT_GAMEPAD_RIGHT_SHOULDER = 0x0200;
    private const int XINPUT_GAMEPAD_GUIDE = 0x0400;
    private const int XINPUT_GAMEPAD_A = 0x1000;
    private const int XINPUT_GAMEPAD_B = 0x2000;
    private const int XINPUT_GAMEPAD_X = 0x4000;
    private const int XINPUT_GAMEPAD_Y = 0x8000;

    private const int STICK_DEADZONE = 7849;
    private const int STICK_THRESHOLD = 16384;

    // Curva de repetición estilo consola: primer paso inmediato, luego una
    // pausa inicial larga (evita saltos accidentales) y repetición rápida.
    private const int STICK_REPEAT_INITIAL_MS = 350;
    private const int STICK_REPEAT_INTERVAL_MS = 120;
    private const byte TRIGGER_PRESS_THRESHOLD = 100;
    private const int START_HOLD_THRESHOLD_MS = 450;

    private bool _isRunning;
    private Task? _pollTask;
    private CancellationTokenSource? _cancellationTokenSource;
    private bool[] _wasConnected = new bool[MAX_CONTROLLERS];
    private ushort[] _lastButtons = new ushort[MAX_CONTROLLERS];
    private DateTime[] _lastStickNavigation = new DateTime[MAX_CONTROLLERS];
    private bool[] _lastLeftTriggerPressed = new bool[MAX_CONTROLLERS];
    private bool[] _lastRightTriggerPressed = new bool[MAX_CONTROLLERS];
    private NavigationDirection?[] _stickDirectionLock = new NavigationDirection?[MAX_CONTROLLERS];
    private bool[] _stickRepeatEngaged = new bool[MAX_CONTROLLERS];
    private bool[] _stickInitialDelayDone = new bool[MAX_CONTROLLERS];
    private bool[] _startWasDown = new bool[MAX_CONTROLLERS];
    private bool[] _startHoldTriggered = new bool[MAX_CONTROLLERS];
    private DateTime[] _startDownUtc = new DateTime[MAX_CONTROLLERS];

    // Flag para pausar/reanudar polling
    private bool _isPollingPaused;

    public event EventHandler? HomeTogglePressed;
    public event EventHandler? HomeHoldPressed;
    public event EventHandler<GamepadInputEventArgs>? GamepadConnected;
    public event EventHandler<GamepadInputEventArgs>? GamepadDisconnected;
    public event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    public event EventHandler<GamepadNavigationEventArgs>? NavigationRequested;

    /// <summary>
    /// Modo juego activo: solo se detecta START (HomeToggle); el resto de
    /// botones, stick y gatillos se suprimen para no interferir con el juego.
    /// </summary>
    public bool SuppressNavigation { get; set; }

    // XInput siempre es Xbox
    public ControllerType DetectedType => ControllerType.Xbox;
    public string ControllerName => "Xbox Controller (XInput)";

    public void Initialize()
    {
        GamepadLogger.Log("[XInput] 🎮 Inicializando XInput...");
        GamepadLogger.Log("[XInput] 📝 Máximo de controles: " + MAX_CONTROLLERS);
        GamepadLogger.Log("[XInput] 📁 Logs: " + GamepadLogger.GetLogPath());

        // Inicializar _lastStickNavigation con tiempo PASADO para permitir primera navegación
        for (int i = 0; i < MAX_CONTROLLERS; i++)
        {
            _lastStickNavigation[i] = DateTime.UtcNow.AddSeconds(-10);
        }

        _isRunning = true;
        _cancellationTokenSource = new CancellationTokenSource();
        _pollTask = Task.Run(() => PollControllers(_cancellationTokenSource.Token));

        GamepadLogger.Log("[XInput] ✅ Polling iniciado");
    }

    public void Shutdown()
    {
        GamepadLogger.Log("[XInput] 🛑 Deteniendo XInput...");
        _isRunning = false;
        _cancellationTokenSource?.Cancel();
        _pollTask?.Wait(1000);
        GamepadLogger.Log("[XInput] ✅ XInput detenido");
    }

    public void Dispose()
    {
        Shutdown();
        _cancellationTokenSource?.Dispose();
    }

    private async Task PollControllers(CancellationToken cancellationToken)
    {
        GamepadLogger.Log("[XInput] ▶️ POLLING INICIADO");

        while (_isRunning && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                // Si el polling está pausado, solo dormir y continuar
                if (_isPollingPaused)
                {
                    await Task.Delay(100, cancellationToken);
                    continue;
                }

                for (int i = 0; i < MAX_CONTROLLERS; i++)
                {
                    var state = new XINPUT_STATE();
                    var result = ReadXInputStateWithGuide(i, ref state);
                    var isConnected = result == 0;

                    if (isConnected && !_wasConnected[i])
                    {
                        GamepadLogger.Log("[XInput] 🎮 Gamepad " + i + " CONECTADO");
                        _wasConnected[i] = true;
                        GamepadConnected?.Invoke(this, new GamepadInputEventArgs { GamepadIndex = i });
                    }
                    else if (!isConnected && _wasConnected[i])
                    {
                        GamepadLogger.Log("[XInput] ❌ Gamepad " + i + " DESCONECTADO");
                        _wasConnected[i] = false;
                        _startWasDown[i] = false;
                        _startHoldTriggered[i] = false;
                        GamepadDisconnected?.Invoke(this, new GamepadInputEventArgs { GamepadIndex = i });
                    }

                    if (isConnected)
                    {
                        EvaluateGuideButton(i, (state.Gamepad.wButtons & XINPUT_GAMEPAD_GUIDE) != 0);
                        ProcessButtons(i, state.Gamepad);
                        ProcessTriggers(i, state.Gamepad);
                        ProcessSticks(i, state.Gamepad);
                    }
                }

                await Task.Delay(50, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, cancellationToken);
            }
        }

        GamepadLogger.Log("[XInput] ⏹️ POLLING DETENIDO");
    }

    private void EvaluateGuideButton(int controllerIndex, bool isGuideDown)
    {
        if (isGuideDown)
        {
            if (!_startWasDown[controllerIndex])
            {
                _startWasDown[controllerIndex] = true;
                _startHoldTriggered[controllerIndex] = false;
                _startDownUtc[controllerIndex] = DateTime.UtcNow;
                return;
            }

            if (!_startHoldTriggered[controllerIndex] &&
                (DateTime.UtcNow - _startDownUtc[controllerIndex]).TotalMilliseconds >= START_HOLD_THRESHOLD_MS)
            {
                _startHoldTriggered[controllerIndex] = true;
                HomeHoldPressed?.Invoke(this, EventArgs.Empty);
            }
        }
        else if (_startWasDown[controllerIndex])
        {
            var fireShort = !_startHoldTriggered[controllerIndex];
            _startWasDown[controllerIndex] = false;
            _startHoldTriggered[controllerIndex] = false;

            if (fireShort)
            {
                HomeTogglePressed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void ProcessButtons(int controllerIndex, XINPUT_GAMEPAD gamepad)
    {
        var currentButtons = gamepad.wButtons;
        var lastButtons = _lastButtons[controllerIndex];

        if (currentButtons == lastButtons)
            return;

        var pressed = (ushort)(currentButtons & ~lastButtons);
        _lastButtons[controllerIndex] = currentButtons;

        if (pressed == 0)
            return;

        // Modo juego activo: START lo gestiona EvaluateStartButton (corto/mantenido);
        // el resto de eventos se suprimen para no filtrarse al juego.
        if (SuppressNavigation)
        {
            return;
        }

        // D-Pad
        if ((pressed & XINPUT_GAMEPAD_DPAD_UP) != 0)
            NavigationRequested?.Invoke(this, new GamepadNavigationEventArgs { Direction = NavigationDirection.Up, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_DPAD_DOWN) != 0)
            NavigationRequested?.Invoke(this, new GamepadNavigationEventArgs { Direction = NavigationDirection.Down, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_DPAD_LEFT) != 0)
            NavigationRequested?.Invoke(this, new GamepadNavigationEventArgs { Direction = NavigationDirection.Left, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_DPAD_RIGHT) != 0)
            NavigationRequested?.Invoke(this, new GamepadNavigationEventArgs { Direction = NavigationDirection.Right, GamepadIndex = controllerIndex });

        // Face buttons
        if ((pressed & XINPUT_GAMEPAD_A) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.A, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_B) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.B, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_X) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.X, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_Y) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.Y, GamepadIndex = controllerIndex });

        // Shoulders
        if ((pressed & XINPUT_GAMEPAD_LEFT_SHOULDER) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.LeftShoulder, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_RIGHT_SHOULDER) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.RightShoulder, GamepadIndex = controllerIndex });

        // Start ('F') y Back (View/Share)
        if ((pressed & XINPUT_GAMEPAD_START) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.Start, GamepadIndex = controllerIndex });
        if ((pressed & XINPUT_GAMEPAD_BACK) != 0)
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.Back, GamepadIndex = controllerIndex });

        GamepadLogger.Log("[XInput] 🔘 Botones: " + pressed.ToString("X4") + " (gamepad " + controllerIndex + ")");
    }

    private void ProcessTriggers(int controllerIndex, XINPUT_GAMEPAD gamepad)
    {
        if (SuppressNavigation)
        {
            _lastLeftTriggerPressed[controllerIndex] = gamepad.bLeftTrigger >= TRIGGER_PRESS_THRESHOLD;
            _lastRightTriggerPressed[controllerIndex] = gamepad.bRightTrigger >= TRIGGER_PRESS_THRESHOLD;
            return;
        }

        bool leftPressed = gamepad.bLeftTrigger >= TRIGGER_PRESS_THRESHOLD;
        bool rightPressed = gamepad.bRightTrigger >= TRIGGER_PRESS_THRESHOLD;

        if (leftPressed && !_lastLeftTriggerPressed[controllerIndex])
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.LeftTrigger, GamepadIndex = controllerIndex });

        if (rightPressed && !_lastRightTriggerPressed[controllerIndex])
            ButtonPressed?.Invoke(this, new GamepadButtonEventArgs { Button = GamepadButton.RightTrigger, GamepadIndex = controllerIndex });

        _lastLeftTriggerPressed[controllerIndex] = leftPressed;
        _lastRightTriggerPressed[controllerIndex] = rightPressed;
    }

    private void ProcessSticks(int controllerIndex, XINPUT_GAMEPAD gamepad)
    {
        var leftX = gamepad.sThumbLX;
        var leftY = gamepad.sThumbLY;

        int absX = Math.Abs(leftX);
        int absY = Math.Abs(leftY);

        if (absX < STICK_DEADZONE) leftX = 0;
        if (absY < STICK_DEADZONE) leftY = 0;

        if (leftX == 0 && leftY == 0)
        {
            _stickDirectionLock[controllerIndex] = null;
            _stickRepeatEngaged[controllerIndex] = false;
            _stickInitialDelayDone[controllerIndex] = false;
            return;
        }

        // Modo juego activo: sin navegación por stick
        if (SuppressNavigation)
        {
            _stickDirectionLock[controllerIndex] = null;
            _stickRepeatEngaged[controllerIndex] = false;
            _stickInitialDelayDone[controllerIndex] = false;
            _lastStickNavigation[controllerIndex] = DateTime.UtcNow;
            return;
        }

        var now = DateTime.UtcNow;

        if (!_stickDirectionLock[controllerIndex].HasValue)
        {
            var verticalActive = absY >= STICK_THRESHOLD;
            var horizontalActive = absX >= STICK_THRESHOLD;

            if (verticalActive)
            {
                _stickDirectionLock[controllerIndex] = leftY > 0 ? NavigationDirection.Up : NavigationDirection.Down;
            }
            else if (horizontalActive)
            {
                _stickDirectionLock[controllerIndex] = leftX > 0 ? NavigationDirection.Right : NavigationDirection.Left;
            }
            else
            {
                return;
            }

            // Dirección recién enganchada: primer paso inmediato (respuesta táctil)
            _lastStickNavigation[controllerIndex] = now;
            _stickRepeatEngaged[controllerIndex] = true;
            _stickInitialDelayDone[controllerIndex] = false;
            FireStickNavigation(controllerIndex, _stickDirectionLock[controllerIndex]!.Value);
            return;
        }

        if (!_stickRepeatEngaged[controllerIndex])
        {
            return;
        }

        var sinceLast = (now - _lastStickNavigation[controllerIndex]).TotalMilliseconds;
        var requiredDelay = _stickInitialDelayDone[controllerIndex]
            ? STICK_REPEAT_INTERVAL_MS
            : STICK_REPEAT_INITIAL_MS;

        if (sinceLast < requiredDelay)
        {
            return;
        }

        _stickInitialDelayDone[controllerIndex] = true;
        _lastStickNavigation[controllerIndex] = now;
        FireStickNavigation(controllerIndex, _stickDirectionLock[controllerIndex]!.Value);
    }

    private void FireStickNavigation(int controllerIndex, NavigationDirection direction)
    {
        NavigationRequested?.Invoke(this, new GamepadNavigationEventArgs
        {
            Direction = direction,
            GamepadIndex = controllerIndex
        });

        GamepadLogger.Log("[XInput] 🕹️ Navegación: " + direction);
    }

    public void Vibrate(int controllerIndex, ushort leftMotor, ushort rightMotor)
    {
        var vibration = new XINPUT_VIBRATION
        {
            wLeftMotorSpeed = leftMotor,
            wRightMotorSpeed = rightMotor
        };
        XInputSetState(controllerIndex, ref vibration);
    }

    // Detener polling (cuando un juego está activo)
    public void StopPolling()
    {
        GamepadLogger.Log("[XInput] ⏸️ Polling pausado - juego activo");
        _isPollingPaused = true;
    }

    // Reanudar polling (cuando el juego se cierra)
    public void StartPolling()
    {
        GamepadLogger.Log("[XInput] ▶️ Polling reanudado");
        _isPollingPaused = false;
    }

    private static bool _guideApiUnsupported;

    private static int ReadXInputStateWithGuide(int userIndex, ref XINPUT_STATE state)
    {
        if (!_guideApiUnsupported)
        {
            try
            {
                return XInputGetStateEx(userIndex, ref state);
            }
            catch (EntryPointNotFoundException)
            {
                _guideApiUnsupported = true;
            }
            catch (DllNotFoundException)
            {
                _guideApiUnsupported = true;
            }
        }

        return XInputGetState(userIndex, ref state);
    }

    [DllImport("xinput1_4.dll", EntryPoint = "#100")]
    private static extern int XInputGetStateEx(int dwUserIndex, ref XINPUT_STATE pState);

    [DllImport("xinput1_4.dll")]
    private static extern int XInputGetState(int dwUserIndex, ref XINPUT_STATE pState);

    [DllImport("xinput1_4.dll")]
    private static extern int XInputSetState(int dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }
}