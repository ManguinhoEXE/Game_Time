using Microsoft.Data.Sqlite;
using System;
using System.IO;

var dbPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "GameLauncher",
    "GameLauncher.db"
);

if (!File.Exists(dbPath))
{
    Console.WriteLine($"\n❌ Base de datos no encontrada en: {dbPath}\n");
    return 1;
}

using var conn = new SqliteConnection($"Data Source={dbPath}");
conn.Open();

var cmd = conn.CreateCommand();
cmd.CommandText = "SELECT Id, Title, Source, ThumbnailPath FROM Games ORDER BY Source, Title";
var reader = cmd.ExecuteReader();

Console.WriteLine("\n╔══════════════════════════════════════════════════════════════════════════════════════════════════════════════╗");
Console.WriteLine("║                                  📊 TABLA GAMES - GAME LAUNCHER                                               ║");
Console.WriteLine("╚══════════════════════════════════════════════════════════════════════════════════════════════════════════════╝\n");

Console.WriteLine($"{"🎮 TÍTULO",-45} {"📦 FUENTE",-12} {"🖼️  THUMBNAIL PATH"}");
Console.WriteLine(new string('─', 120));

int count = 0;
while (reader.Read())
{
    var title = reader.GetString(1);
    var source = reader.GetString(2);
    var thumb = reader.IsDBNull(3) ? "(null)" : reader.GetString(3);
    
    var displayTitle = title.Length > 42 ? title[..39] + "..." : title;
    var displayThumb = thumb.Length > 58 ? "..." + thumb[^55..] : thumb;
    
    Console.WriteLine($"{displayTitle,-45} {source,-12} {displayThumb}");
    count++;
}

reader.Close();
conn.Close();

Console.WriteLine(new string('─', 120));
Console.WriteLine($"\n✅ Total: {count} juegos registrados\n");

return 0;
