using GameLauncher.Common.Models;
using GameLauncher.Data;
using GameLauncher.Data.Implementations;

namespace GameLauncher.Tests;

/// <summary>
/// Roundtrips contra SQLite real (archivo temporal en %APPDATA%\GameLauncher,
/// nombre único por ejecución; se limpia al terminar).
/// </summary>
public sealed class SqliteGameDatabaseTests : IDisposable
{
    private readonly DatabaseInitializer _initializer;
    private readonly SqliteGameDatabase _db;

    public SqliteGameDatabaseTests()
    {
        _initializer = new DatabaseInitializer($"test_{Guid.NewGuid():N}.db");
        _initializer.Initialize().GetAwaiter().GetResult();
        _db = new SqliteGameDatabase(_initializer.ConnectionString);
    }

    public void Dispose()
    {
        var path = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(_initializer.ConnectionString).DataSource;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + "-wal")) File.Delete(path + "-wal");
            if (File.Exists(path + "-shm")) File.Delete(path + "-shm");
        }
        catch (IOException) { /* archivo bloqueado: el SO lo limpiará */ }
    }

    private static GameMetadata MakeGame(string id, string title = "Juego", GameSource source = GameSource.Steam)
        => new()
        {
            Id = id,
            Title = title,
            Source = source,
            ExecutablePath = @"C:\Games\game.exe",
            ThemeColor = "#3D8BFF"
        };

    [Fact]
    public async Task Initialize_EsIdempotente_YFijaUserVersion()
    {
        // Segunda inicialización sobre la misma base: no debe lanzar
        var second = new DatabaseInitializer(Path.GetFileName(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(_initializer.ConnectionString).DataSource));
        await second.Initialize();

        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(_initializer.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal("2", command.ExecuteScalar()?.ToString());
    }

    [Fact]
    public async Task SaveAndGetAllGames_HaceRoundtripCompleto()
    {
        await _db.SaveGame(MakeGame("steam:123"));
        await _db.SaveGame(MakeGame("epic:abc", "Otro", GameSource.Epic));

        var games = (await _db.GetAllGames()).ToList();

        Assert.Equal(2, games.Count);
        var first = games.Single(g => g.Id == "steam:123");
        Assert.Equal("Juego", first.Title);
        Assert.Equal(GameSource.Steam, first.Source);
        Assert.Equal("#3D8BFF", first.ThemeColor);
    }

    [Fact]
    public async Task SaveGamesAsync_PersisteEnLote()
    {
        var batch = new[]
        {
            MakeGame("g:1"), MakeGame("g:2"), MakeGame("g:3")
        };

        await _db.SaveGamesAsync(batch);

        Assert.Equal(3, (await _db.GetAllGames()).Count());
    }

    [Fact]
    public async Task UpdateRecentGame_OrdenaRecientesPorUltimaEjecucion()
    {
        await _db.SaveGame(MakeGame("a"));
        await _db.SaveGame(MakeGame("b"));

        await _db.UpdateRecentGame("a");
        await Task.Delay(30); // asegurar timestamps distintos
        await _db.UpdateRecentGame("b");

        var recent = (await _db.GetRecentGames(10)).ToList();
        Assert.Equal("b", recent[0].Id);
        Assert.Equal("a", recent[1].Id);
    }

    [Fact]
    public async void Settings_Roundtrip_IncluyeSonidoYAcento()
    {
        var settings = new LauncherSettings
        {
            StartWithWindows = true,
            DisableSteamGuideCapture = true,
            UiSoundsEnabled = false,
            AccentColor = "#8B5CFF",
            LauncherMonitorIndex = 1
        };

        await _db.SaveSettings(settings);
        var loaded = await _db.GetSettings();

        Assert.True(loaded.StartWithWindows);
        Assert.True(loaded.DisableSteamGuideCapture);
        Assert.False(loaded.UiSoundsEnabled);
        Assert.Equal("#8B5CFF", loaded.AccentColor);
        Assert.Equal(1, loaded.LauncherMonitorIndex);
    }

    [Fact]
    public async Task GetSettings_ConBaseNueva_DevuelveDefaultsSeguros()
    {
        var settings = await _db.GetSettings();

        Assert.True(settings.UiSoundsEnabled);
        Assert.Equal(LauncherSettings.DefaultAccentColor, settings.AccentColor);
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public async Task DeleteGame_EliminaYNoDevuelveElJuego()
    {
        // FK enforcement: primero insertar, luego borrar, luego comprobar
        await _db.SaveGame(MakeGame("del:1"));
        await _db.DeleteGame("del:1");

        var games = (await _db.GetAllGames()).ToList();
        Assert.DoesNotContain(games, g => g.Id == "del:1");
    }
}
