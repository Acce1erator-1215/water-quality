using System;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WaterQuality
{
    internal static class Appearance
    {
        public static readonly string[] FeaturedFonts =
        {
            "Microsoft JhengHei UI", "Microsoft JhengHei", "PMingLiU", "Microsoft YaHei UI", "Yu Gothic UI",
            "Segoe UI", "Calibri", "Tahoma", "Verdana", "Georgia"
        };

        public static readonly (string NameKey, string Hex)[] BackgroundPresets =
        {
            ("PresetGraphite", "#32373E"), ("PresetMidnight", "#24344C"), ("PresetHarbor", "#264052"),
            ("PresetLagoon", "#225658"), ("PresetPine", "#354B3F"), ("PresetOlive", "#4A5139"),
            ("PresetSand", "#635344"), ("PresetTerra", "#684842"), ("PresetMulberry", "#5A425A"),
            ("PresetIndigo", "#444665")
        };

        public static FontFamily Font(string name) =>
            new($"{name}, Noto Sans TC, Microsoft JhengHei UI, Microsoft YaHei UI, Segoe UI");

        public static bool TryColor(string value, out Color color)
        {
            string hex = value.Trim().TrimStart('#');
            color = Colors.Transparent;
            if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
                return false;

            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }

        public static BitmapSource? ReadImage(string path)
        {
            if (!File.Exists(path)) return null;

            try
            {
                using var stream = File.OpenRead(path);
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                int width = frame.PixelWidth;
                int height = frame.PixelHeight;
                stream.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                const int maxEdge = 4096;
                if (width >= height && width > maxEdge)
                    image.DecodePixelWidth = maxEdge;
                else if (height > maxEdge)
                    image.DecodePixelHeight = maxEdge;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException)
            {
                return null;
            }
        }

        public static Color Mix(Color baseColor, Color overlay, double weight)
        {
            byte Blend(byte a, byte b) => (byte)Math.Round(a * (1 - weight) + b * weight);
            return Color.FromRgb(Blend(baseColor.R, overlay.R), Blend(baseColor.G, overlay.G), Blend(baseColor.B, overlay.B));
        }
    }
}
