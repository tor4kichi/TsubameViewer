using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace TsubameViewer.Views.Converters;

internal class ZeroToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is int intValue)
        {
            return intValue == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (value is double doubleValue)
        {
            return doubleValue == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

internal sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is bool boolValue && boolValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        return Equals(value, Visibility.Visible);
    }
}

internal sealed class BoolToValueConverter : IValueConverter
{
    public object TrueValue { get; set; }
    public object FalseValue { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var boolValue = value is bool valueAsBool && valueAsBool;
        if (bool.TryParse(parameter?.ToString(), out var invert) && invert)
        {
            boolValue = !boolValue;
        }

        return boolValue ? TrueValue : FalseValue;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        var boolValue = Equals(value, TrueValue);
        if (bool.TryParse(parameter?.ToString(), out var invert) && invert)
        {
            boolValue = !boolValue;
        }

        return boolValue;
    }
}

internal sealed class EmptyStringToValueConverter : IValueConverter
{
    public object EmptyValue { get; set; }
    public object NotEmptyValue { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is string stringValue && stringValue.Length > 0 ? NotEmptyValue : EmptyValue;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        return Equals(value, NotEmptyValue);
    }
}

internal sealed class NullToValueConverter : IValueConverter
{
    public object NullValue { get; set; }
    public object NotNullValue { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value == null ? NullValue : NotNullValue;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        return Equals(value, NotNullValue);
    }
}

internal class NotZeroToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is int intValue)
        {
            return intValue != 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (value is double doubleValue)
        {
            return doubleValue != 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

internal class ZeroToOpacity1Converter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is int intValue)
        {
            return intValue == 0 ? 1.0 : 0.0;
        }
        if (value is double doubleValue)
        {
            return doubleValue == 0 ? 1.0 : 0.0;
        }
        return 0.0;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

internal class NotZeroToOpacity1Converter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is int intValue)
        {
            return intValue != 0 ? 1.0 : 0.0;
        }
        if (value is double doubleValue)
        {
            return doubleValue != 0 ? 1.0 : 0.0;
        }
        return 0.0;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

internal class ZeroToTrueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is int intValue)
        {
            return intValue == 0;
        }
        if (value is double doubleValue)
        {
            return doubleValue == 0;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

internal class NotZeroToTrueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is int intValue)
        {
            return intValue != 0;
        }
        if (value is double doubleValue)
        {
            return doubleValue != 0;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}