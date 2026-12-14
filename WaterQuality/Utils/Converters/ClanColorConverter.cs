using System;
using System.Globalization;
using System.Windows.Data;

namespace WaterQuality.Utils.Converters
{
    internal sealed class ClanColorConverter : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
            ClanColors.Brush(value as string);

        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}
