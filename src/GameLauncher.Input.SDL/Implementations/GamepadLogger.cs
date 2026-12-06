using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GameLauncher.Input.SDL.Implementations;

/// <summary>
/// Gestor de logging para gamepad.
/// Diseñado para NO bloquear el hot-path del polling de XInput:
/// - Los mensajes se acumulan en un buffer en memoria (operación O(1), sin I/O).
/// - Se escriben a archivo en lote desde un hilo de fondo cada N segundos.
/// - Se puede desactivar por completo (recomendado en producción) dejando Log() con costo ~0.
/// </summary>
public static class GamepadLogger
{
    private const int FlushIntervalMs = 3000;
    private const int MaxBufferLength = 1_000_000;

    private static readonly object Sync = new();
    private static readonly StringBuilder Buffer = new();
    private static readonly string LogFilePath;
    private static Timer? _flushTimer;

    /// <summary>
    /// Si es false, Log() no hace nada (costo mínimo en el hot path).
    /// Se activa con la variable de entorno GAMEPAD_LOG=1 o en modo Debug.
    /// </summary>
    public static bool IsEnabled { get; set; } = IsDebugBuild();

    static GamepadLogger()
    {
        try
        {
            var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GameLauncher");
            Directory.CreateDirectory(appDir);
            LogFilePath = Path.Combine(appDir, $"GamepadDebug_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

            if (IsEnabled)
            {
                File.WriteAllText(LogFilePath, $"=== GAMEPAD DEBUG LOG ===\nIniciado: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n");
            }
        }
        catch
        {
            LogFilePath = Path.Combine(Path.GetTempPath(), "GamepadDebug.txt");
        }

        StartFlusher();
    }

    private static bool IsDebugBuild()
    {
#if DEBUG
        return true;
#else
        return false;
#endif
    }

    public static void Log(string message)
    {
        if (!IsEnabled) return;

        lock (Sync)
        {
            Buffer.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(" | ").Append(message).Append('\n');
        }
    }

    private static void StartFlusher()
    {
        _flushTimer = new Timer(_ => Flush(), null, FlushIntervalMs, FlushIntervalMs);
    }

    /// <summary>
    /// Escribe el buffer a disco en un solo AppendAllText (una apertura/cierre de archivo
    /// por lote en lugar de una por evento).
    /// </summary>
    public static void Flush()
    {
        if (!IsEnabled) return;

        string chunk;
        lock (Sync)
        {
            if (Buffer.Length == 0) return;
            chunk = Buffer.ToString();
            Buffer.Clear();
        }

        try
        {
            File.AppendAllText(LogFilePath, chunk);
        }
        catch
        {
            // Nunca dejar que el logging rompa el polling
        }
    }

    public static string GetLogPath() => LogFilePath;

    /// <summary>
    /// Detiene el timer de flush y escribe lo pendiente (llamar al cerrar la app).
    /// </summary>
    public static void Shutdown()
    {
        _flushTimer?.Dispose();
        _flushTimer = null;
        Flush();
    }
}