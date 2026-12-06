using System;
using System.Collections.Generic;
using System.IO;
using System.Media;

namespace GameLauncher.UI.Wpf.Services;

public enum UiSound
{
    Move,
    Select,
    Back,
    Error,
    Launch
}

/// <summary>
/// Sonido de interfaz estilo consola, sintetizado proceduralmente en memoria
/// (PCM 16-bit mono 44.1 kHz → WAV). Sin archivos externos ni dependencias.
/// Reproduce con SoundPlayer asíncrono: nunca bloquea la hilo de UI.
/// </summary>
public static class UISoundService
{
    private const int SampleRate = 44100;

    private static readonly object _gate = new();
    private static Dictionary<UiSound, MemoryStream>? _cache;

    /// <summary>Persistido en Settings ("UiSoundsEnabled").</summary>
    public static bool IsEnabled { get; set; } = true;

    public static void Play(UiSound sound)
    {
        if (!IsEnabled)
            return;

        try
        {
            var stream = GetOrCreate(sound);
            lock (stream)
            {
                stream.Position = 0;
                new SoundPlayer(stream).Play();
            }
        }
        catch
        {
            // El audio de UI jamás debe romper la experiencia.
        }
    }

    private static MemoryStream GetOrCreate(UiSound sound)
    {
        if (_cache != null && _cache.TryGetValue(sound, out var cached))
            return cached;

        lock (_gate)
        {
            _cache ??= new Dictionary<UiSound, MemoryStream>();
            if (_cache.TryGetValue(sound, out var existing))
                return existing;

            var wav = SynthesizeWav(sound);
            _cache[sound] = wav;
            return wav;
        }
    }

    private static MemoryStream SynthesizeWav(UiSound sound)
    {
        var samples = sound switch
        {
            UiSound.Move => Move(),
            UiSound.Select => Select(),
            UiSound.Back => Back(),
            UiSound.Error => Error(),
            UiSound.Launch => Launch(),
            _ => Move()
        };

        return ToWav(samples);
    }

    // ────────────────────────── Diseño de sonido ──────────────────────────

    // Tick corto y agudo: navegación entre elementos.
    private static short[] Move()
    {
        const double duration = 0.045;
        return Render(duration, t =>
        {
            double freq = 1850 + 450 * (t / duration);
            double env = Math.Exp(-t * 110);
            return 0.32 * env * Math.Sin(2 * Math.PI * freq * t);
        });
    }

    // Doble tono ascendente suave: confirmación.
    private static short[] Select()
    {
        const double duration = 0.13;
        return Render(duration, t =>
        {
            double first = t < 0.055
                ? Math.Exp(-t * 55) * Math.Sin(2 * Math.PI * 990 * t)
                : 0;
            double t2 = t - 0.045;
            double second = t2 > 0
                ? Math.Exp(-t2 * 42) * Math.Sin(2 * Math.PI * 1480 * t2)
                : 0;
            return 0.34 * (first + second);
        });
    }

    // Tono descendente: volver atrás.
    private static short[] Back()
    {
        const double duration = 0.095;
        return Render(duration, t =>
        {
            double progress = t / duration;
            double freq = 720 - 300 * progress;
            double env = Math.Exp(-t * 38);
            return 0.30 * env * Math.Sin(2 * Math.PI * freq * t);
        });
    }

    // Zumbido grave con trémolo: acción no permitida / error.
    private static short[] Error()
    {
        const double duration = 0.17;
        return Render(duration, t =>
        {
            double tremolo = Math.Sin(2 * Math.PI * 30 * t) > 0 ? 1.0 : 0.45;
            double attack = Math.Min(1.0, t * 220);
            double env = attack * Math.Exp(-t * 16);
            return 0.26 * env * tremolo * Math.Sign(Math.Sin(2 * Math.PI * 196 * t));
        });
    }

    // Barrido ascendente con armónico: lanzamiento de juego.
    private static short[] Launch()
    {
        const double duration = 0.34;
        return Render(duration, t =>
        {
            double progress = t / duration;
            double freq = 320 + 820 * Math.Pow(progress, 1.6);
            double env = Math.Pow(Math.Sin(Math.PI * progress), 0.7);
            double tone = Math.Sin(2 * Math.PI * freq * t)
                        + 0.35 * Math.Sin(4 * Math.PI * freq * t);
            return 0.28 * env * tone;
        });
    }

    // ────────────────────────── Síntesis base ──────────────────────────

    private static short[] Render(double duration, Func<double, double> sampleAt)
    {
        int count = (int)(SampleRate * duration);
        var samples = new short[count];

        for (int i = 0; i < count; i++)
        {
            double value = sampleAt(i / (double)SampleRate);

            // Funde los últimos 3 ms a cero para evitar clics de corte.
            double fadeStart = duration - 0.003;
            double t = i / (double)SampleRate;
            if (t > fadeStart)
                value *= (duration - t) / 0.003;

            samples[i] = (short)Math.Clamp(value * short.MaxValue, short.MinValue, short.MaxValue);
        }

        return samples;
    }

    private static MemoryStream ToWav(short[] samples)
    {
        int dataLength = samples.Length * 2;
        var wav = new byte[44 + dataLength];

        WriteAscii(wav, 0, "RIFF");
        WriteInt32(wav, 4, 36 + dataLength);
        WriteAscii(wav, 8, "WAVE");
        WriteAscii(wav, 12, "fmt ");
        WriteInt32(wav, 16, 16);              // tamaño del chunk fmt
        WriteInt16(wav, 20, 1);               // PCM
        WriteInt16(wav, 22, 1);               // mono
        WriteInt32(wav, 24, SampleRate);
        WriteInt32(wav, 28, SampleRate * 2);  // byte rate
        WriteInt16(wav, 32, 2);               // block align
        WriteInt16(wav, 34, 16);              // bits por muestra
        WriteAscii(wav, 36, "data");
        WriteInt32(wav, 40, dataLength);

        for (int i = 0; i < samples.Length; i++)
        {
            wav[44 + i * 2] = (byte)(samples[i] & 0xFF);
            wav[45 + i * 2] = (byte)((samples[i] >> 8) & 0xFF);
        }

        return new MemoryStream(wav, writable: false);
    }

    private static void WriteAscii(byte[] buffer, int offset, string value)
    {
        for (int i = 0; i < value.Length; i++)
            buffer[offset + i] = (byte)value[i];
    }

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteInt16(byte[] buffer, int offset, short value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }
}
