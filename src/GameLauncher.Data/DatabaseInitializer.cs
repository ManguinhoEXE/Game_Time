namespace GameLauncher.Data;

using Microsoft.Data.Sqlite;
using System;
using System.IO;
using System.Threading.Tasks;

/// <summary>
/// Crea y migra el esquema de la base de datos.
///
/// Las migraciones se controlan con PRAGMA user_version: cada versión aplica
/// sus cambios de forma idempotente. Al terminar se activan WAL (mejor
/// concurrencia de lectura) y foreign_keys (integridad referencial real).
/// </summary>
public class DatabaseInitializer
{
    private const int CurrentSchemaVersion = 2;

    private readonly string _connectionString;

    public DatabaseInitializer(string dbPath)
    {
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GameLauncher"
        );
        Directory.CreateDirectory(dataDir);

        var fullPath = Path.Combine(dataDir, dbPath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
    }

    public async Task Initialize()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        // user_version es la fuente de verdad del esquema (0 = base nueva)
        var version = await GetPragmaIntAsync(connection, "user_version");

        if (version < 1)
        {
            await ApplyMigrationV1_Async(connection);
        }

        if (version < 2)
        {
            await ApplyMigrationV2_Async(connection);
        }

        // Marcar la versión alcanzada
        await SetPragmaAsync(connection, $"PRAGMA user_version = {CurrentSchemaVersion};");

        // Ajustes de conexión persistidos en el archivo (WAL) y por sesión (FK)
        await SetPragmaAsync(connection, "PRAGMA journal_mode = WAL;");
        await SetPragmaAsync(connection, "PRAGMA synchronous = NORMAL;");
        await SetPragmaAsync(connection, "PRAGMA foreign_keys = ON;");

        await connection.CloseAsync();
    }

    /// <summary>V1: esquema base.</summary>
    private static async Task ApplyMigrationV1_Async(SqliteConnection connection)
    {
        await ExecuteAsync(connection, @"
            CREATE TABLE IF NOT EXISTS Games (
                Id TEXT PRIMARY KEY,
                Title TEXT NOT NULL,
                Description TEXT,
                ThumbnailPath TEXT,
                ExecutablePath TEXT,
                LaunchUri TEXT,
                ThemeColor TEXT,
                ArtAssetPath TEXT,
                Source INT NOT NULL,
                PlayTimeMinutes INT DEFAULT 0
            );
        ");

        await EnsureColumnAsync(connection, "Games", "ThemeColor", "TEXT");
        await EnsureColumnAsync(connection, "Games", "ArtAssetPath", "TEXT");

        await ExecuteAsync(connection, @"
            CREATE TABLE IF NOT EXISTS Recent (
                GameId TEXT PRIMARY KEY,
                LastPlayedAt DATETIME,
                FOREIGN KEY(GameId) REFERENCES Games(Id)
            );
        ");

        await ExecuteAsync(connection, @"
            CREATE TABLE IF NOT EXISTS Settings (
                Key TEXT PRIMARY KEY,
                Value TEXT
            );
        ");

        await ExecuteAsync(connection, @"
            CREATE TABLE IF NOT EXISTS Sources (
                Source INT PRIMARY KEY,
                Enabled INT DEFAULT 1
            );
        ");
    }

    /// <summary>V2: índices para las consultas calientes (recientes primero).</summary>
    private static async Task ApplyMigrationV2_Async(SqliteConnection connection)
    {
        await ExecuteAsync(connection, @"
            CREATE INDEX IF NOT EXISTS IX_Recent_LastPlayedAt
                ON Recent (LastPlayedAt DESC);
        ");

        await ExecuteAsync(connection, @"
            CREATE INDEX IF NOT EXISTS IX_Games_Source
                ON Games (Source);
        ");
    }

    private static async Task<int> GetPragmaIntAsync(SqliteConnection connection, string pragma)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {pragma};";
        var result = await command.ExecuteScalarAsync();
        return int.TryParse(result?.ToString(), out var value) ? value : 0;
    }

    private static async Task SetPragmaAsync(SqliteConnection connection, string pragmaStatement)
    {
        using var command = connection.CreateCommand();
        command.CommandText = pragmaStatement;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task EnsureColumnAsync(SqliteConnection connection, string tableName, string columnName, string columnType)
    {
        var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName})";

        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader["name"]?.ToString(), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }

        reader.Close();

        command = connection.CreateCommand();
        command.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnType}";
        await command.ExecuteNonQueryAsync();
    }

    public string ConnectionString => _connectionString;
}
