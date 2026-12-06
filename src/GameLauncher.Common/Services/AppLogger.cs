using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace GameLauncher.Common.Services;

/// <summary>
/// Logger mínimo con rotación diaria: %APPDATA%\GameLauncher\logs\launcher_yyyyMMdd.log.
/// Hilo-seguro (lock por línea), nunca lanza excepciones hacia el llamador y
/// hace espejo en consola cuando hay un depurador adjuntado.
/// </summary>
public static class AppLogger
{
    private static readonly object Gate = new();
    private static string? _logsDir;
    private static bool _disabled;

    public enum LogLevel
    {
        Debug,
        Info,
        Warn,
        Error
    }

    public static string LogsDirectory
    {
        get
        {
            if (_logsDir == null)
            {
                var baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GameLauncher",
                    "logs");
                Directory.CreateDirectory(baseDir);
                _logsDir = baseDir;
            }
            return _logsDir;
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);
    public static void Error(string message) => Write(LogLevel.Error, message);
    public static void Error(string message, Exception exception)
    {
        var frame = new System.Diagnostics.StackTrace(exception, fNeedFileInfo: false);
        var topFrames = frame.GetFrames() ?? [];
        var traceSummary = string.Join(" <- ",
            topFrames.Take(6).Select(f => $"{f.GetMethod()?.DeclaringType?.Name}.{f.GetMethod()?.Name}"));
        Write(LogLevel.Error, $"{message} | {exception.GetType().Name}: {exception.Message} | EN: {traceSummary}");
    }

    public static void Write(LogLevel level, string message)
    {
        if (_disabled)
        {
            return;
        }

        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant()}] {message}{Environment.NewLine}";

            lock (Gate)
            {
                var file = Path.Combine(LogsDirectory, $"launcher_{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(file, line);

                // Rotación de retención: borrar logs con más de 7 días
                PruneOldLogs();
            }

            if (Debugger.IsAttached)
            {
                Console.Write(line);
            }
        }
        catch (IOException)
        {
            // Sin disco / archivo bloqueado: desactivar silenciosamente esta sesión
            _disabled = true;
        }
        catch (UnauthorizedAccessException)
        {
            _disabled = true;
        }
    }

    private static void PruneOldLogs()
    {
        // Se evalúa como mucho una vez por escritura; barato para ~7 archivos
        try
        {
            foreach (var file in Directory.GetFiles(LogsDirectory, "launcher_*.log"))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7))
                {
                    File.Delete(file);
                }
            }
        }
        catch (IOException)
        {
            // best-effort
        }
    }
}
