namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>
/// Metadatos esenciales extraídos localmente de Steam\appcache\appinfo.vdf.
/// Permite conocer en pocos milisegundos (sin llamadas HTTP ni límites de tasa)
/// el nombre real, tipo (Game vs Tool/DLC/Music), soporte de mando y etiquetas
/// (store_tags) de los cientos de juegos asociados a la cuenta del usuario.
/// </summary>
internal sealed class LocalSteamAppInfo
{
    public required uint AppId { get; init; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string ControllerSupport { get; set; } = string.Empty;
    public int? MetacriticScore { get; set; }
    public List<int> StoreTags { get; } = new();
    public List<int> Genres { get; } = new();

    public bool IsRealGame =>
        string.Equals(Type, "game", StringComparison.OrdinalIgnoreCase);
}

internal static class SteamAppInfoReader
{
    private const uint MagicV27 = 0x07564427;
    private const uint MagicV28 = 0x07564428;
    private const uint MagicV29 = 0x07564429;

    private static readonly object CacheGate = new();
    private static Dictionary<string, LocalSteamAppInfo>? _cachedApps;
    private static DateTime _cachedWriteTimeUtc = DateTime.MinValue;
    private static string? _cachedPath;

    public static IReadOnlyDictionary<string, LocalSteamAppInfo> ReadAll(string steamDir)
    {
        var path = Path.Combine(steamDir, "appcache", "appinfo.vdf");
        if (!File.Exists(path))
            return new Dictionary<string, LocalSteamAppInfo>(StringComparer.Ordinal);

        try
        {
            var writeTime = File.GetLastWriteTimeUtc(path);
            lock (CacheGate)
            {
                if (_cachedApps != null &&
                    string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    writeTime == _cachedWriteTimeUtc)
                {
                    return _cachedApps;
                }
            }

            var parsed = ParseFile(path);
            lock (CacheGate)
            {
                _cachedApps = parsed;
                _cachedPath = path;
                _cachedWriteTimeUtc = writeTime;
            }

            return parsed;
        }
        catch (Exception ex)
        {
            AppLogger.Error("[SteamAppInfoReader] Error leyendo appinfo.vdf", ex);
            return new Dictionary<string, LocalSteamAppInfo>(StringComparer.Ordinal);
        }
    }

    private static Dictionary<string, LocalSteamAppInfo> ParseFile(string path)
    {
        var result = new Dictionary<string, LocalSteamAppInfo>(StringComparer.Ordinal);

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var br = new BinaryReader(fs, Encoding.UTF8);

        if (fs.Length < 16)
            return result;

        uint magic = br.ReadUInt32();
        if (magic != MagicV27 && magic != MagicV28 && magic != MagicV29)
            return result;

        _ = br.ReadUInt32(); // universe

        string[]? stringPool = null;
        long endOfRecords = fs.Length;
        var byteBuffer = new List<byte>(256);

        if (magic == MagicV29)
        {
            long stringTableOffset = br.ReadInt64();
            long recordsStart = fs.Position;

            if (stringTableOffset <= recordsStart || stringTableOffset >= fs.Length)
                return result;

            endOfRecords = stringTableOffset;
            fs.Position = stringTableOffset;
            uint stringCount = br.ReadUInt32();
            stringPool = new string[stringCount];
            for (uint i = 0; i < stringCount; i++)
            {
                stringPool[i] = ReadNullTerminatedUtf8(br, byteBuffer);
            }

            fs.Position = recordsStart;
        }

        int recordHeaderBytes = magic == MagicV27 ? 40 : 60;

        while (fs.Position + 8 <= endOfRecords)
        {
            uint appId = br.ReadUInt32();
            if (appId == 0)
                break;

            uint size = br.ReadUInt32();
            long nextRecordPos = fs.Position + size;
            if (size < recordHeaderBytes || nextRecordPos > endOfRecords)
                break;

            fs.Position += recordHeaderBytes;

            var record = new LocalSteamAppInfo { AppId = appId };
            try
            {
                ParseBinaryMap(br, stringPool, string.Empty, record, byteBuffer, nextRecordPos);
                if (!string.IsNullOrWhiteSpace(record.Name))
                {
                    result[appId.ToString()] = record;
                }
            }
            catch
            {
                // Si un registro individual cambia de formato, saltar limpiamente al siguiente offset
            }

            fs.Position = nextRecordPos;
        }

        return result;
    }

    private static void ParseBinaryMap(
        BinaryReader br,
        string[]? stringPool,
        string parentPath,
        LocalSteamAppInfo rec,
        List<byte> buf,
        long limitPos)
    {
        var stream = br.BaseStream;
        while (stream.Position < limitPos)
        {
            byte valueType = br.ReadByte();
            if (valueType == 0x08 || valueType == 0x0B)
                break;

            string key;
            if (stringPool != null)
            {
                uint keyIdx = br.ReadUInt32();
                key = keyIdx < stringPool.Length ? stringPool[keyIdx] : string.Empty;
            }
            else
            {
                key = ReadNullTerminatedUtf8(br, buf);
            }

            string currentPath = parentPath.Length == 0 ? key : parentPath + "/" + key;

            switch (valueType)
            {
                case 0x00:
                    ParseBinaryMap(br, stringPool, currentPath, rec, buf, limitPos);
                    break;

                case 0x01:
                {
                    var str = ReadNullTerminatedUtf8(br, buf);
                    ApplyStringField(currentPath, str, rec);
                    break;
                }

                case 0x02:
                case 0x03:
                case 0x04:
                case 0x05:
                case 0x06:
                {
                    int intVal = br.ReadInt32();
                    ApplyIntField(currentPath, intVal, rec);
                    break;
                }

                case 0x07:
                case 0x0A:
                    _ = br.ReadInt64();
                    break;

                default:
                    // Tipo desconocido: abortar este registro hasta nextRecordPos
                    stream.Position = limitPos;
                    return;
            }
        }
    }

    private static void ApplyStringField(string path, string val, LocalSteamAppInfo rec)
    {
        if (path.Equals("appinfo/common/name", StringComparison.OrdinalIgnoreCase))
        {
            rec.Name = val;
        }
        else if (path.Equals("appinfo/common/type", StringComparison.OrdinalIgnoreCase))
        {
            rec.Type = val;
        }
        else if (path.Equals("appinfo/common/controller_support", StringComparison.OrdinalIgnoreCase))
        {
            rec.ControllerSupport = val;
        }
        else if (path.Equals("appinfo/common/metacritic_score", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(val, out var score) && score > 0)
                rec.MetacriticScore = score;
        }
        else if (path.StartsWith("appinfo/common/store_tags/", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(val, out var tag) && tag > 0 && !rec.StoreTags.Contains(tag))
                rec.StoreTags.Add(tag);
        }
        else if (path.StartsWith("appinfo/common/genres/", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(val, out var genre) && genre > 0 && !rec.Genres.Contains(genre))
                rec.Genres.Add(genre);
        }
    }

    private static void ApplyIntField(string path, int val, LocalSteamAppInfo rec)
    {
        if (val <= 0)
            return;

        if (path.Equals("appinfo/common/metacritic_score", StringComparison.OrdinalIgnoreCase))
        {
            rec.MetacriticScore = val;
        }
        else if (path.StartsWith("appinfo/common/store_tags/", StringComparison.OrdinalIgnoreCase))
        {
            if (!rec.StoreTags.Contains(val))
                rec.StoreTags.Add(val);
        }
        else if (path.StartsWith("appinfo/common/genres/", StringComparison.OrdinalIgnoreCase))
        {
            if (!rec.Genres.Contains(val))
                rec.Genres.Add(val);
        }
    }

    private static string ReadNullTerminatedUtf8(BinaryReader br, List<byte> buffer)
    {
        buffer.Clear();
        var stream = br.BaseStream;
        while (stream.Position < stream.Length)
        {
            byte b = br.ReadByte();
            if (b == 0)
                break;
            buffer.Add(b);
        }

        return buffer.Count == 0 ? string.Empty : Encoding.UTF8.GetString(buffer.ToArray());
    }
}
