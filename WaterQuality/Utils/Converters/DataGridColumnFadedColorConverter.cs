using System;
using System.Windows;
using System.Windows.Data;
using System.Globalization;
using System.Windows.Media;

namespace WaterQuality.Utils.Converters
{
    internal class DataGridColumnFadedColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value as int?) switch
            {
                1 => System.Windows.Application.Current.FindResource("Muted"),
                _ => System.Windows.Application.Current.FindResource("Ink"),
            };
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
