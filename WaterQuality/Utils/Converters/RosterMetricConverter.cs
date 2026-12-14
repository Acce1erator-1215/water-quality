using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WaterQuality.Utils.Converters
{
    internal sealed class RosterMetricConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not double n || !double.IsFinite(n) || n < 0)
                return parameter as string == "Percent" ? "—" : Application.Current.FindResource("Muted");
            if (parameter as string == "Percent") return (100 * n).ToString("F1", culture);

            string key = (string)parameter switch
            {
                "Battles" => n < 2000 ? "Red" : n < 5000 ? "Orange" : n < 9000 ? "Gold"
                    : n < 14000 ? "Green" : n < 20000 ? "Cyan" : "Violet",
                "AccountWinrate" or "ShipWinrate" => n < .47 ? "Red" : n < .49 ? "Orange"
                    : n < .52 ? "Gold" : n < .54 ? "Green" : n < .56 ? "DeepGreen"
                    : n < .60 ? "Cyan" : n < .65 ? "Purple" : "Violet",
                "AccountAvgDamage" or "ShipAvgDmgPerBattle" => n < 16000 ? "Red" : n < 22000 ? "Orange"
                    : n < 33000 ? "Gold" : n < 38000 ? "Green" : n < 48500 ? "Cyan" : "Purple",
                _ => "Ink"
            };
            return Application.Current.FindResource(Properties.Settings.Default.ColorStyle == 0 ? "Ink" : key);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
