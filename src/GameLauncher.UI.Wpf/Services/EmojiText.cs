namespace GameLauncher.UI.Wpf.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

/// <summary>
/// Propiedad adjunta <c>EmojiText.Text</c> para <see cref="TextBlock"/>: detecta emojis en
/// el texto (nombres de canales, servidores y usuarios de Discord) y los dibuja como imágenes
/// a color (Twemoji, cacheadas en disco vía <see cref="DecodedSource"/>). Mientras la imagen
/// carga —o si no hay red— se muestra el glifo nativo de Segoe UI Emoji.
///
/// Uso: &lt;TextBlock services:EmojiText.Text="{Binding Name}" /&gt;
/// </summary>
public static class EmojiText
{
    private const string TwemojiBase = "https://cdn.jsdelivr.net/gh/jdecked/twemoji@15.1.0/assets/72x72/";

    private static readonly IValueConverter HideWhenLoaded = new NullToOpacityConverter();

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached(
            "Text",
            typeof(string),
            typeof(EmojiText),
            new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject obj) => (string?)obj.GetValue(TextProperty);
    public static void SetText(DependencyObject obj, string? value) => obj.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock textBlock)
            return;

        textBlock.Inlines.Clear();

        var text = e.NewValue as string;
        if (string.IsNullOrEmpty(text))
            return;

        var codePoints = text.EnumerateRunes().Select(r => r.Value).ToList();
        var plain = new StringBuilder();
        var index = 0;

        void FlushPlain()
        {
            if (plain.Length == 0)
                return;

            textBlock.Inlines.Add(new Run(plain.ToString()));
            plain.Clear();
        }

        while (index < codePoints.Count)
        {
            var cp = codePoints[index];

            // Banderas: dos indicadores regionales consecutivos
            if (IsRegionalIndicator(cp) && index + 1 < codePoints.Count && IsRegionalIndicator(codePoints[index + 1]))
            {
                FlushPlain();
                AddEmoji(textBlock, new List<int> { cp, codePoints[index + 1] });
                index += 2;
                continue;
            }

            if (IsEmojiBase(cp))
            {
                var sequence = new List<int> { cp };
                index++;

                while (index < codePoints.Count)
                {
                    var next = codePoints[index];

                    if (next == 0xFE0F || (next >= 0x1F3FB && next <= 0x1F3FF))
                    {
                        sequence.Add(next);
                        index++;
                    }
                    else if (next == 0x200D && index + 1 < codePoints.Count && IsEmojiBase(codePoints[index + 1]))
                    {
                        sequence.Add(next);
                        sequence.Add(codePoints[index + 1]);
                        index += 2;
                    }
                    else
                    {
                        break;
                    }
                }

                FlushPlain();
                AddEmoji(textBlock, sequence);
                continue;
            }

            plain.Append(char.ConvertFromUtf32(cp));
            index++;
        }

        FlushPlain();
    }

    private static void AddEmoji(TextBlock textBlock, List<int> sequence)
    {
        var glyph = string.Concat(sequence.Select(char.ConvertFromUtf32));

        // Twemoji omite FE0F salvo en secuencias con ZWJ
        var fileParts = sequence.Contains(0x200D)
            ? sequence
            : sequence.Where(cp => cp != 0xFE0F).ToList();
        var fileName = string.Join("-", fileParts.Select(cp => cp.ToString("x", CultureInfo.InvariantCulture)));

        var size = Math.Max(14, textBlock.FontSize * 1.25);

        var image = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        DecodedSource.SetPath(image, TwemojiBase + fileName + ".png");
        image.SetBinding(Image.SourceProperty, new Binding
        {
            RelativeSource = RelativeSource.Self,
            Path = new PropertyPath(DecodedSource.ImageProperty)
        });

        var fallback = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe UI Emoji"),
            FontSize = Math.Max(10, textBlock.FontSize * 0.95),
            Foreground = textBlock.Foreground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        fallback.SetBinding(UIElement.OpacityProperty, new Binding
        {
            Source = image,
            Path = new PropertyPath(DecodedSource.ImageProperty),
            Converter = HideWhenLoaded
        });

        var host = new Grid
        {
            Width = size,
            Height = size,
            Margin = new Thickness(1, 0, 1, 0)
        };
        host.Children.Add(fallback);
        host.Children.Add(image);

        textBlock.Inlines.Add(new InlineUIContainer(host)
        {
            BaselineAlignment = BaselineAlignment.Center
        });
    }

    private static bool IsRegionalIndicator(int cp) => cp >= 0x1F1E6 && cp <= 0x1F1FF;

    private static bool IsEmojiBase(int cp)
    {
        if (cp >= 0x1F3FB && cp <= 0x1F3FF)
            return false; // tonos de piel: se anexan al emoji base

        if (IsRegionalIndicator(cp))
            return false;

        return (cp >= 0x1F000 && cp <= 0x1FAFF)
               || (cp >= 0x2600 && cp <= 0x27BF)
               || (cp >= 0x23E9 && cp <= 0x23F3)
               || (cp >= 0x23F8 && cp <= 0x23FA)
               || (cp >= 0x2B05 && cp <= 0x2B07)
               || cp == 0x231A || cp == 0x231B
               || cp == 0x25B6 || cp == 0x25C0
               || cp == 0x2934 || cp == 0x2935
               || cp == 0x2B1B || cp == 0x2B1C
               || cp == 0x2B50 || cp == 0x2B55
               || cp == 0x203C || cp == 0x2049;
    }

    private sealed class NullToOpacityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value == null ? 1.0 : 0.0;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}
