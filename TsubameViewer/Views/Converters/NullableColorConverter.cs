using System;
using System.Collections.Generic;
using System.Text;
using Windows.UI;
using Microsoft.UI.Xaml.Data;

namespace TsubameViewer.Views.Converters
{
    public sealed class NullableColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value == null)
            {
                return Windows.UI.Color.FromArgb(0, 0, 0, 0);
            }
            if (value is Color color)
            {
                return color;
            }

            throw new NotSupportedException();
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            if (value is Color color)
            {
                return color == Windows.UI.Color.FromArgb(0, 0, 0, 0) ? default(Color?) : color;
            }

            throw new NotSupportedException();
        }
    }
}
