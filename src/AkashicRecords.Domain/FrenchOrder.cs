using System.Globalization;

namespace AkashicRecords.Domain;

// French alphabetical order for lists of titles and names, ignoring case (as the phone's French Collator): « Éclair »
// sits with the e's and « avril » with « Août », where SQLite's ORDER BY or an ordinal sort put capitals and accents apart.
public static class FrenchOrder
{
    public static readonly StringComparer Comparer = StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true);
}
