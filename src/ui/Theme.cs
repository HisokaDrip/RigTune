using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace RigTune.Ui
{
    /// <summary>
    /// Windows 11's Fluent colours. Follows the light or dark setting and the accent colour picked in Windows,
    /// and high contrast when that's on. The layers are slightly see-through, so the Mica material shows.
    /// </summary>
    static class Theme
    {
        //                                              dark        light
        static readonly Dictionary<string, string[]> Colours = new Dictionary<string, string[]>
        {
            { "Base",           new[] { "#FF202020", "#FFF3F3F3" } },
            { "Layer",          new[] { "#4C3A3A3A", "#80FFFFFF" } },
            { "Solid",          new[] { "#FF2B2B2B", "#FFFBFBFB" } },
            { "Card",           new[] { "#0DFFFFFF", "#B3FFFFFF" } },
            { "Stroke",         new[] { "#38000000", "#14000000" } },
            { "Divider",        new[] { "#14FFFFFF", "#0F000000" } },
            { "Control",        new[] { "#0FFFFFFF", "#B3FFFFFF" } },
            { "ControlHover",   new[] { "#17FFFFFF", "#0A000000" } },
            { "ControlStroke",  new[] { "#17FFFFFF", "#1F000000" } },
            { "SwitchStroke",   new[] { "#9EFFFFFF", "#80000000" } },
            { "NavHover",       new[] { "#0FFFFFFF", "#0A000000" } },
            { "NavSelected",    new[] { "#14FFFFFF", "#0D000000" } },
            { "Text",           new[] { "#FFFFFFFF", "#E4000000" } },
            { "Text2",          new[] { "#CCFFFFFF", "#A3000000" } },
            { "Text3",          new[] { "#A6FFFFFF", "#8C000000" } },
            { "Good",           new[] { "#FF6CCB5F", "#FF0F7B0F" } },
            { "Warn",           new[] { "#FFFCE100", "#FF9D5D00" } },
            { "WarnSoft",       new[] { "#FF433519", "#FFFFF4CE" } },
            { "Bad",            new[] { "#FFFF99A4", "#FFC42B1C" } },
            { "BadHover",       new[] { "#FFFFB3BA", "#FFB0261A" } },
            { "OnBad",          new[] { "#FF1A0003", "#FFFFFFFF" } },
            { "RowHover",       new[] { "#09FFFFFF", "#06000000" } },
            { "BarUsed",        new[] { "#8CFFFFFF", "#73000000" } },
            { "BarFree",        new[] { "#1FFFFFFF", "#17000000" } },
            { "Dim",            new[] { "#99000000", "#4D000000" } },
            { "CloseHover",     new[] { "#FFC42B1C", "#FFC42B1C" } },
            { "OnClose",        new[] { "#FFFFFFFF", "#FFFFFFFF" } }
        };

        // Windows' default blue, for when Windows doesn't say: lightest to darkest.
        static readonly string[] DefaultAccent = { "#FF99EBFF", "#FF4CC2FF", "#FF0091F8", "#FF0078D4", "#FF005FB8", "#FF004A83", "#FF002F5A" };

        /// <summary>The highlight colours on the Settings page. Each blends towards a second hue on buttons and the ring.</summary>
        public static readonly Swatch[] Accents =
        {
            new Swatch("rigtune", "RigTune violet", 252, 0.92, 192),
            new Swatch("blue", "Blue", 206, 1.0, 226),
            new Swatch("teal", "Teal", 176, 0.85, 152),
            new Swatch("green", "Green", 140, 0.62, 100),
            new Swatch("amber", "Amber", 32, 0.96, 12),
            new Swatch("rose", "Rose", 334, 0.86, 300)
        };

        public sealed class Swatch
        {
            public readonly string Id, Name;
            public readonly double Hue, Saturation, BlendHue;
            public Swatch(string id, string name, double hue, double saturation, double blendHue) { Id = id; Name = name; Hue = hue; Saturation = saturation; BlendHue = blendHue; }
            public Color Sample { get { return Hsl(Hue, Saturation, 0.62); } }
        }

        public static bool IsDark()
        {
            return Reg.Int(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme") == 0;
        }

        public static bool Dark { get; private set; }

        public static void Apply(Window window) { Apply(window, IsDark()); }

        public static void Apply(Window window, bool dark)
        {
            Dark = dark;
            foreach (KeyValuePair<string, string[]> c in Colours)
                Set(window, c.Key, Parse(c.Value[dark ? 0 : 1]));

            // Fluent uses the lighter accent tones on dark, the darker ones on light.
            Swatch own = Own();
            Color[] a = own == null ? AccentPalette() : Tones(own.Hue, own.Saturation);
            Color fill = dark ? a[1] : a[4], text = dark ? a[0] : a[5];
            Color blend = own == null ? (dark ? a[0] : a[3]) : Hsl(own.BlendHue, own.Saturation, dark ? 0.66 : 0.40);
            Set(window, "Accent", fill);
            var gradient = new LinearGradientBrush(fill, blend, new Point(0, 0), new Point(1, 1));
            gradient.Freeze();
            window.Resources["AccentBlend"] = gradient;
            Set(window, "AccentHover", Color.FromArgb(0xE6, fill.R, fill.G, fill.B));
            Set(window, "AccentSoft", Color.FromArgb(dark ? (byte)0x2E : (byte)0x1F, fill.R, fill.G, fill.B));
            Set(window, "AccentGlow", Color.FromArgb(0x66, fill.R, fill.G, fill.B));
            Set(window, "AccentDeep", dark ? a[3] : a[2]);
            Set(window, "AccentText", text);
            Set(window, "OnAccent", Readable(fill, blend));

            if (SystemParameters.HighContrast) HighContrast(window);
            Chrome.Refresh(window, dark);
        }

        static Color Parse(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        static Swatch Own()
        {
            if (SystemParameters.HighContrast || Prefs.Accent == "windows") return null;
            foreach (Swatch s in Accents) if (s.Id == Prefs.Accent) return s;
            return Accents[0];
        }

        /// <summary>Seven tones of one hue, lightest first, spaced like the ones Windows makes from its accent.</summary>
        static Color[] Tones(double hue, double saturation)
        {
            double[] light = { 0.82, 0.70, 0.58, 0.49, 0.41, 0.31, 0.20 };
            var tones = new Color[7];
            for (int i = 0; i < 7; i++) tones[i] = Hsl(hue, saturation, light[i]);
            return tones;
        }

        public static Color Hsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, hp = (h % 360 + 360) % 360 / 60, x = c * (1 - Math.Abs(hp % 2 - 1)), m = l - c / 2;
            double r = 0, g = 0, b = 0;
            if (hp < 1) { r = c; g = x; } else if (hp < 2) { r = x; g = c; } else if (hp < 3) { g = c; b = x; }
            else if (hp < 4) { g = x; b = c; } else if (hp < 5) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromRgb(Byte(r + m), Byte(g + m), Byte(b + m));
        }

        static byte Byte(double v) { return (byte)Math.Round(Math.Max(0, Math.Min(1, v)) * 255); }

        /// <summary>The seven accent tones Windows derives from the colour picked in Settings.</summary>
        static Color[] AccentPalette()
        {
            var palette = new Color[7];
            for (int i = 0; i < 7; i++) palette[i] = Parse(DefaultAccent[i]);
            var raw = Reg.Get(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette") as byte[];
            if (raw == null || raw.Length < 28 || SystemParameters.HighContrast) return palette;
            for (int i = 0; i < 7; i++) palette[i] = Color.FromRgb(raw[i * 4], raw[i * 4 + 1], raw[i * 4 + 2]);
            return palette;
        }

        /// <summary>Black or white, whichever reads better across both colours of a blend.</summary>
        static Color Readable(Color a, Color b)
        {
            double worstBlack = Math.Min(Contrast(a, true), Contrast(b, true)), worstWhite = Math.Min(Contrast(a, false), Contrast(b, false));
            return worstBlack >= worstWhite ? Colors.Black : Colors.White;
        }

        static double Contrast(Color c, bool black)
        {
            double l = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
            return black ? (l + 0.05) / 0.05 : 1.05 / (l + 0.05);
        }

        static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }

        static void Set(Window window, string key, Color colour)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            window.Resources[key] = brush;
        }

        static void HighContrast(Window window)
        {
            foreach (string k in new[] { "Base", "Layer", "Solid", "Card", "Control", "BarFree", "WarnSoft", "AccentSoft", "AccentGlow", "RowHover", "Dim", "NavHover", "NavSelected", "ControlHover" })
                Set(window, k, SystemColors.WindowColor);
            foreach (string k in new[] { "Text", "Text2", "Text3", "Stroke", "Divider", "ControlStroke", "SwitchStroke", "BarUsed", "Good", "Warn", "Bad", "AccentText" })
                Set(window, k, SystemColors.WindowTextColor);
            foreach (string k in new[] { "Accent", "AccentBlend", "AccentHover", "AccentDeep", "BadHover", "CloseHover" }) Set(window, k, SystemColors.HighlightColor);
            Set(window, "OnAccent", SystemColors.HighlightTextColor);
            Set(window, "OnClose", SystemColors.HighlightTextColor);
            Set(window, "OnBad", SystemColors.WindowColor);
        }
    }
}
