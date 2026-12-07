using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Rewound.App.Helpers;

/// <summary>True → Collapsed, false → Visible: "show this when there's nothing else".</summary>
public sealed class NotVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not Visibility.Visible;
}

/// <summary>Flips a bool (e.g. a page's choices are enabled while it isn't running).</summary>
public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
