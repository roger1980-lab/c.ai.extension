using System;
using System.Globalization;
using System.Windows.Data;

namespace c.ai_wpf
{
    /// <summary>數值減去參數（例：寬度 - 40），用於讓訊息泡泡跟著對話窗寬度縮放。</summary>
    public class SubtractConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double v = value is double d ? d : 0;
            double p = parameter != null ? double.Parse(parameter.ToString(), CultureInfo.InvariantCulture) : 0;
            return Math.Max(80, v - p);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
