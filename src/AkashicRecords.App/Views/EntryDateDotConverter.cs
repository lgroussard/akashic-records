using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AkashicRecords.App.Views;

// The redesigned journal's calendar marks a written day with a dot under its number (the classic one tints the
// cell, see EntryDateBackgroundConverter, whose set of dates it shares).
public sealed class EntryDateDotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime date && EntryDateBackgroundConverter.DatesWithEntries.Contains(date.Date) ? Visibility.Visible : Visibility.Hidden;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
