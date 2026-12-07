namespace GameLauncher.UI.Wpf.Composition;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Services;
using GameLauncher.Data;
using GameLauncher.Data.Implementations;
using GameLauncher.Runtime.Implementations;
using GameLauncher.Runtime.Services;
using System;

/// <summary>
/// Composition root de la aplicación: único punto donde se construyen las
/// instancias compartidas de infraestructura.
///
/// La inicialización es SÍNCRONA y ocurre en App.OnStartup antes de crear
/// cualquier ventana: la BD local tarda ~decenas de milisegundos y así se
/// eliminan por completo las condiciones de carrera entre páginas.
/// </summary>
internal static class AppServices
{
    private static Infrastructure? _infra;

    private sealed record Infrastructure(
        IGameDatabase Database,
        IGameLauncher Launcher,
        IDiscordRpcService Discord);

    /// <summary>Inicializa la infraestructura. Lanza si la BD no está disponible.</summary>
    internal static void Initialize()
    {
        if (_infra != null)
        {
            return;
        }

        try
        {
            AppLogger.Info("[AppServices] Inicializando base de datos...");
            var dbInit = new DatabaseInitializer("GameLauncher.db");
            dbInit.Initialize().GetAwaiter().GetResult();

            var database = new SqliteGameDatabase(dbInit.ConnectionString);
            _infra = new Infrastructure(
                database,
                new GameProcessLauncher(),
                new DiscordRpcService(database));

            AppLogger.Info($"[AppServices] Infraestructura lista | Database={Database != null}, Launcher={GameLauncher != null}, Discord={Discord != null}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("[AppServices] ERROR fatal inicializando infraestructura", ex);
            throw;
        }
    }

    private static Infrastructure Infra =>
        _infra ?? throw new InvalidOperationException(
            "AppServices.Initialize() debe ejecutarse en OnStartup antes de usar cualquier servicio.");

    /// <summary>Base de datos SQLite única para todo el launcher (con caché en memoria).</summary>
    internal static IGameDatabase Database => Infra.Database;

    /// <summary>Lanzador de procesos de juego único.</summary>
    internal static IGameLauncher GameLauncher => Infra.Launcher;

    /// <summary>Servicio compartido de integración con Discord Local RPC.</summary>
    internal static IDiscordRpcService Discord => Infra.Discord;

    /// <summary>Compatibilidad con consumidores que esperaban un Task.</summary>
    [Obsolete("La inicialización ahora es síncrona; llame a Initialize() y acceda directo.")]
    internal static System.Threading.Tasks.Task Ready
    {
        get { Initialize(); return System.Threading.Tasks.Task.CompletedTask; }
    }
}
