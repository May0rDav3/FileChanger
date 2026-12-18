using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Dv3.FileChanger.Core.Models;

namespace Dv3.FileChanger.App.Infrastructure;

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public bool Hide { get; set; }

    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var b = value is bool v && v;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Hide ? Visibility.Hidden : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Visible when the value is non-null / non-empty (or the opposite with Invert).</summary>
public sealed class NotEmptyToVisibility : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var has = value switch
        {
            null => false,
            string s => s.Length > 0,
            int i => i > 0,
            System.Collections.ICollection col => col.Count > 0,
            _ => true,
        };
        if (Invert) has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class LevelToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var key = value is LogLevel l ? l switch
        {
            LogLevel.Success => "Ok",
            LogLevel.Warning => "Warn",
            LogLevel.Error => "Err",
            _ => "AccentHi",
        } : "Text2";
        return Application.Current.FindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class InverseBool : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is bool b ? !b : value;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is bool b ? !b : value;
}

public sealed class ModeIcon : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is ReplaceMode m ? m switch
    {
        ReplaceMode.Extended => "\uE943",
        ReplaceMode.XPath => "\uE8A5",
        ReplaceMode.Regex => "\uE8B1",
        _ => "\uE8D2",
    } : "\uE8D2";

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
