using System.Globalization;
using System.Windows.Data;

namespace CineBook.Converters;

/// <summary>
/// double -> "0.0" with a dot as decimal separator, regardless of the machine's region
/// (8 -> "8.0", 0 -> "0.0"). Used only by RatingBadge; the model is not changed.
/// </summary>
public class ScoreTextConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is double d ? d.ToString("0.0", CultureInfo.InvariantCulture) : "—";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>
/// Rating (0-10) -> width of the gold star row, so 7.5 fills 75% of the five stars.
/// ConverterParameter = full width of the row. Used by the home hero banner.
/// </summary>
public class RatingWidthConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        double full = double.TryParse(p as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ? w : 100;
        return value is double d ? Math.Clamp(d / 10, 0, 1) * full : 0d;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Any value (enum or string) -> its text, so XAML triggers can compare it. Used by AgeBadge.</summary>
public class ToTextConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value?.ToString() ?? "";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
