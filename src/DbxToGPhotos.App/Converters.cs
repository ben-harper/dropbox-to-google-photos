using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace DbxToGPhotos.App;

public class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Translate(object? value, string? parameter)
    {
        var isEmpty = string.IsNullOrEmpty(value as string);
        var invert = parameter as string == "invert";
        var visible = invert ? !isEmpty : isEmpty;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Translate(value, parameter as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class StringNotEmptyToBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasText = !string.IsNullOrEmpty(value as string);
        return parameter as string == "invert" ? !hasText : hasText;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is bool b && !b;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is bool b && !b;
}

public class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => 
        (value is bool b && b) ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => 
        throw new NotImplementedException();
}
