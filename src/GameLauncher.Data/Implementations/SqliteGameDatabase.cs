namespace GameLauncher.Data.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public class SqliteGameDatabase : IGameDatabase
{
    private readonly string _connectionString;
    private readonly object _cacheLock = new();
    private List<GameMetadata>? _cache;

    public SqliteGameDatabase(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<IEnumerable<GameMetadata>> GetAllGames()
    {
        lock (_cacheLock)
        {
            if (_cache != null)
                return _cache.ToList();
        }

        var games = new List<GameMetadata>();

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM Games";

        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            games.Add(ReadGame(reader));
        }

        lock (_cacheLock)
        {
            _cache = games;
            return games.ToList();
        }
    }

    public async Task<GameMetadata?> GetGame(string id)
    {
        lock (_cacheLock)
        {
            var cached = _cache?.FirstOrDefault(g => g.Id == id);
            if (cached != null)
                return cached;
        }

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM Games WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);

        using var reader = await command.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            var game = ReadGame(reader);
            AddToCache(game);
            return game;
        }

        return null;
    }

    public async Task SaveGame(GameMetadata game)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT OR REPLACE INTO Games (Id, Title, Description, ThumbnailPath, ExecutablePath, LaunchUri, ThemeColor, ArtAssetPath, Source, PlayTimeMinutes)
            VALUES (@id, @title, @desc, @thumb, @exe, @uri, @themeColor, @artAssetPath, @source, @playtime)";

        command.Parameters.AddWithValue("@id", game.Id);
        command.Parameters.AddWithValue("@title", game.Title);
        command.Parameters.AddWithValue("@desc", game.Description ?? string.Empty);
        command.Parameters.AddWithValue("@thumb", game.ThumbnailPath ?? string.Empty);
        command.Parameters.AddWithValue("@exe", game.ExecutablePath);
        command.Parameters.AddWithValue("@uri", game.LaunchUri ?? string.Empty);
        command.Parameters.AddWithValue("@themeColor", game.ThemeColor ?? string.Empty);
        command.Parameters.AddWithValue("@artAssetPath", game.ArtAssetPath ?? string.Empty);
        command.Parameters.AddWithValue("@source", (int)game.Source);
        command.Parameters.AddWithValue("@playtime", game.PlayTimeMinutes);

        await command.ExecuteNonQueryAsync();

        AddToCache(game);
    }

    /// <summary>
    /// Inserta/actualiza varios juegos en UNA sola transacción con una única conexión.
    /// Evita el patrón N+1 (una conexión + un INSERT por juego) que ralentizaba el discovery.
    /// </summary>
    public async Task SaveGamesAsync(IEnumerable<GameMetadata> games)
    {
        var list = games.ToList();
        if (list.Count == 0)
            return;

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var transaction = connection.BeginTransaction();

        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"
            INSERT OR REPLACE INTO Games (Id, Title, Description, ThumbnailPath, ExecutablePath, LaunchUri, ThemeColor, ArtAssetPath, Source, PlayTimeMinutes)
            VALUES (@id, @title, @desc, @thumb, @exe, @uri, @themeColor, @artAssetPath, @source, @playtime)";

        var idParam = command.Parameters.Add("@id", SqliteType.Text);
        var titleParam = command.Parameters.Add("@title", SqliteType.Text);
        var descParam = command.Parameters.Add("@desc", SqliteType.Text);
        var thumbParam = command.Parameters.Add("@thumb", SqliteType.Text);
        var exeParam = command.Parameters.Add("@exe", SqliteType.Text);
        var uriParam = command.Parameters.Add("@uri", SqliteType.Text);
        var themeColorParam = command.Parameters.Add("@themeColor", SqliteType.Text);
        var artAssetParam = command.Parameters.Add("@artAssetPath", SqliteType.Text);
        var sourceParam = command.Parameters.Add("@source", SqliteType.Integer);
        var playtimeParam = command.Parameters.Add("@playtime", SqliteType.Integer);

        foreach (var game in list)
        {
            idParam.Value = game.Id;
            titleParam.Value = game.Title;
            descParam.Value = game.Description ?? string.Empty;
            thumbParam.Value = game.ThumbnailPath ?? string.Empty;
            exeParam.Value = game.ExecutablePath;
            uriParam.Value = game.LaunchUri ?? string.Empty;
            themeColorParam.Value = game.ThemeColor ?? string.Empty;
            artAssetParam.Value = game.ArtAssetPath ?? string.Empty;
            sourceParam.Value = (int)game.Source;
            playtimeParam.Value = game.PlayTimeMinutes;
            command.ExecuteNonQuery();
        }

        transaction.Commit();

        AddRangeToCache(list);
    }

    public async Task DeleteGame(string id)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var transaction = connection.BeginTransaction();

        var deleteRecent = connection.CreateCommand();
        deleteRecent.Transaction = transaction;
        deleteRecent.CommandText = "DELETE FROM Recent WHERE GameId = @id";
        deleteRecent.Parameters.AddWithValue("@id", id);
        await deleteRecent.ExecuteNonQueryAsync();

        var deleteGame = connection.CreateCommand();
        deleteGame.Transaction = transaction;
        deleteGame.CommandText = "DELETE FROM Games WHERE Id = @id";
        deleteGame.Parameters.AddWithValue("@id", id);
        await deleteGame.ExecuteNonQueryAsync();

        transaction.Commit();

        lock (_cacheLock)
        {
            _cache?.RemoveAll(g => g.Id == id);
        }
    }

    public async Task<IEnumerable<GameMetadata>> GetRecentGames(int count)
    {
        var games = new List<GameMetadata>();

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT g.* FROM Games g
            INNER JOIN Recent r ON g.Id = r.GameId
            ORDER BY r.LastPlayedAt DESC
            LIMIT @count
        ";
        command.Parameters.AddWithValue("@count", count);

        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            games.Add(ReadGame(reader));
        }

        return games;
    }

    public async Task UpdateRecentGame(string gameId)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT OR REPLACE INTO Recent (GameId, LastPlayedAt)
            VALUES (@gameId, @now)";

        command.Parameters.AddWithValue("@gameId", gameId);
        command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));

        await command.ExecuteNonQueryAsync();
    }

    public async Task<LauncherSettings> GetSettings()
    {
        var settings = new LauncherSettings();

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = "SELECT Key, Value FROM Settings";

        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var key = reader["Key"].ToString();
            var value = reader["Value"].ToString();

            switch (key)
            {
                case "GamepadHomeButtonKey":
                    settings.GamepadHomeButtonKey = value ?? "F12";
                    break;
                case "StartWithWindows":
                    settings.StartWithWindows = bool.TryParse(value, out var startWithWindows) && startWithWindows;
                    break;
                case "LauncherMonitorIndex":
                    settings.LauncherMonitorIndex = int.TryParse(value, out var monitorIndex) ? monitorIndex : 0;
                    break;
                case "LaunchGamesOnLauncherMonitor":
                    settings.LaunchGamesOnLauncherMonitor = !bool.TryParse(value, out var launchOnMonitor) || launchOnMonitor;
                    break;
                case "DisableSteamGuideCapture":
                    settings.DisableSteamGuideCapture = bool.TryParse(value, out var disableGuide) && disableGuide;
                    break;
                case "GamepadStickSensitivity":
                    settings.GamepadStickSensitivity = float.TryParse(value, out var sensitivity) ? sensitivity : 1.0f;
                    break;
                case "UiSoundsEnabled":
                    settings.UiSoundsEnabled = !bool.TryParse(value, out var soundsEnabled) || soundsEnabled;
                    break;
                case "AccentColor":
                    settings.AccentColor = value ?? LauncherSettings.DefaultAccentColor;
                    break;
                case "DiscordClientId":
                    settings.DiscordClientId = value ?? string.Empty;
                    break;
                case "DiscordClientSecret":
                    settings.DiscordClientSecret = value ?? string.Empty;
                    break;
                case "DiscordRedirectUri":
                    settings.DiscordRedirectUri = string.IsNullOrWhiteSpace(value) ? "http://127.0.0.1" : value;
                    break;
                case "DiscordAccessToken":
                    settings.DiscordAccessToken = value ?? string.Empty;
                    break;
                case "DiscordRefreshToken":
                    settings.DiscordRefreshToken = value ?? string.Empty;
                    break;
                case "DiscordChannelOrderJson":
                    settings.DiscordChannelOrderJson = string.IsNullOrWhiteSpace(value) ? "{}" : value;
                    break;
                case "DiscordPinnedChannelsJson":
                    settings.DiscordPinnedChannelsJson = string.IsNullOrWhiteSpace(value) ? "[]" : value;
                    break;
                case "DiscordGuildOrderJson":
                    settings.DiscordGuildOrderJson = string.IsNullOrWhiteSpace(value) ? "[]" : value;
                    break;
                case "DiscordPinnedGuildsJson":
                    settings.DiscordPinnedGuildsJson = string.IsNullOrWhiteSpace(value) ? "[]" : value;
                    break;
            }
        }

        return settings;
    }

    public async Task SaveSettings(LauncherSettings settings)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var transaction = connection.BeginTransaction();

        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR REPLACE INTO Settings (Key, Value) VALUES (@key, @value)";

        var keyParam = command.Parameters.Add("@key", SqliteType.Text);
        var valueParam = command.Parameters.Add("@value", SqliteType.Text);

        var pairs = new Dictionary<string, string>
        {
            { "GamepadHomeButtonKey", settings.GamepadHomeButtonKey },
            { "StartWithWindows", settings.StartWithWindows.ToString() },
            { "LauncherMonitorIndex", settings.LauncherMonitorIndex.ToString() },
            { "LaunchGamesOnLauncherMonitor", settings.LaunchGamesOnLauncherMonitor.ToString() },
            { "DisableSteamGuideCapture", settings.DisableSteamGuideCapture.ToString() },
            { "GamepadStickSensitivity", settings.GamepadStickSensitivity.ToString() },
            { "UiSoundsEnabled", settings.UiSoundsEnabled.ToString() },
            { "AccentColor", settings.AccentColor },
            { "DiscordClientId", settings.DiscordClientId ?? string.Empty },
            { "DiscordClientSecret", settings.DiscordClientSecret ?? string.Empty },
            { "DiscordRedirectUri", string.IsNullOrWhiteSpace(settings.DiscordRedirectUri) ? "http://127.0.0.1" : settings.DiscordRedirectUri },
            { "DiscordAccessToken", settings.DiscordAccessToken ?? string.Empty },
            { "DiscordRefreshToken", settings.DiscordRefreshToken ?? string.Empty },
            { "DiscordChannelOrderJson", string.IsNullOrWhiteSpace(settings.DiscordChannelOrderJson) ? "{}" : settings.DiscordChannelOrderJson },
            { "DiscordPinnedChannelsJson", string.IsNullOrWhiteSpace(settings.DiscordPinnedChannelsJson) ? "[]" : settings.DiscordPinnedChannelsJson },
            { "DiscordGuildOrderJson", string.IsNullOrWhiteSpace(settings.DiscordGuildOrderJson) ? "[]" : settings.DiscordGuildOrderJson },
            { "DiscordPinnedGuildsJson", string.IsNullOrWhiteSpace(settings.DiscordPinnedGuildsJson) ? "[]" : settings.DiscordPinnedGuildsJson },
        };

        foreach (var pair in pairs)
        {
            keyParam.Value = pair.Key;
            valueParam.Value = pair.Value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private void AddToCache(GameMetadata game)
    {
        lock (_cacheLock)
        {
            if (_cache == null) return;
            var index = _cache.FindIndex(g => g.Id == game.Id && g.Source == game.Source);
            if (index >= 0)
                _cache[index] = game;
            else
                _cache.Add(game);
        }
    }

    private void AddRangeToCache(IEnumerable<GameMetadata> games)
    {
        lock (_cacheLock)
        {
            if (_cache == null)
            {
                _cache = games.ToList();
                return;
            }

            foreach (var game in games)
            {
                var index = _cache.FindIndex(g => g.Id == game.Id && g.Source == game.Source);
                if (index >= 0)
                    _cache[index] = game;
                else
                    _cache.Add(game);
            }
        }
    }

    private static GameMetadata ReadGame(SqliteDataReader reader)
    {
        return new GameMetadata
        {
            Id = reader["Id"].ToString() ?? string.Empty,
            Title = reader["Title"].ToString() ?? string.Empty,
            Description = reader["Description"]?.ToString(),
            ThumbnailPath = reader["ThumbnailPath"]?.ToString(),
            ExecutablePath = reader["ExecutablePath"]?.ToString() ?? string.Empty,
            LaunchUri = reader["LaunchUri"]?.ToString() ?? string.Empty,
            ThemeColor = ReadOptionalString(reader, "ThemeColor"),
            ArtAssetPath = ReadOptionalString(reader, "ArtAssetPath"),
            Source = (GameSource)(int)(long)reader["Source"],
            PlayTimeMinutes = (int)(long)reader["PlayTimeMinutes"],
        };
    }

    private static string? ReadOptionalString(SqliteDataReader reader, string columnName)
    {
        try
        {
            var value = reader[columnName];
            return value == DBNull.Value ? null : value?.ToString();
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }
}