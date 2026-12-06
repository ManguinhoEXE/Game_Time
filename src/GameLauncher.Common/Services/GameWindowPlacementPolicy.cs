namespace GameLauncher.Common.Services;

using System;
using System.Text;

/// <summary>
/// Reglas puras (sin Win32) para decidir si la ventana de un juego debe
/// reubicarse y para reconocer títulos con artefactos (™, ®, edición, etc.).
/// Se mantienen separadas de la capa de P/Invoke para poder testearlas.
/// </summary>
public static class GameWindowPlacementPolicy
{
    public readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public int CenterX => Left + Width / 2;
        public int CenterY => Top + Height / 2;
    }

    /// <summary>
    /// ¿El centro de la ventana cae dentro del monitor? Un juego ya maximizado
    /// en el monitor objetivo cumple esta condición; uno abierto en otro no.
    /// </summary>
    public static bool IsCenterInside(Bounds window, Bounds monitor) =>
        window.CenterX >= monitor.Left && window.CenterX < monitor.Right &&
        window.CenterY >= monitor.Top && window.CenterY < monitor.Bottom;

    /// <summary>Deja solo letras y dígitos en minúsculas: "Fortnite™" → "fortnite".</summary>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(title.Length);
        foreach (var c in title)
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Compara el título de una ventana con el del juego ignorando símbolos.
    /// Exige al menos 4 caracteres en el título del juego para evitar falsos
    /// positivos con ventanas del sistema.
    /// </summary>
    public static bool TitleMatches(string? windowTitle, string gameTitle)
    {
        var normalizedGame = NormalizeTitle(gameTitle);
        if (normalizedGame.Length < 4)
        {
            return false;
        }

        var normalizedWindow = NormalizeTitle(windowTitle);
        return normalizedWindow.Length > 0 &&
               normalizedWindow.Contains(normalizedGame, StringComparison.Ordinal);
    }
}
