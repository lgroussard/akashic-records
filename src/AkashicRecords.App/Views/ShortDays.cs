using System.Globalization;

namespace AkashicRecords.App.Views;

// Organisation: the short days beside a finished task (« 12 déc. », with the year when it is another one).
public static class ShortDays
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public static string ShortDay(DateTime date) => date.ToString(date.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", French);
}
