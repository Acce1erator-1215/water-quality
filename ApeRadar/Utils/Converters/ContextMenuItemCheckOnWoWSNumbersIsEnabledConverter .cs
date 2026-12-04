using System;
using System.Windows;
using System.Windows.Data;
using System.Globalization;
using ApeRadar.Models;

namespace ApeRadar.Utils.Converters
{
    internal class ContextMenuItemCheckOnWoWSNumbersIsEnabledConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is null)
            {
                return DependencyProperty.UnsetValue;
            }
            return value is Player p && WoWsNumbers.IsPlayer(p.Name) && WoWsNumbers.IsSupported(p.Server);
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
