using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows;
using ApeRadar.Models;

namespace ApeRadar.Utils.Converters
{
    class NotificationMessageColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value as MessageType?) switch
            {
                MessageType.ERROR => System.Windows.Application.Current.FindResource("Red"),
                _ => System.Windows.Application.Current.FindResource("Ink"),
            };
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
