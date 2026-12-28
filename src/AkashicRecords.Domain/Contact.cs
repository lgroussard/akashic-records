namespace AkashicRecords.Domain;

/// <summary>Someone in the address book (Calendrier › « Carnet »). Only the name is asked for. Same table and same rules on
/// the phone (data/Contacts.kt).</summary>
public sealed class Contact
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>As written on an envelope, on several lines if need be.</summary>
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>Door code, floor…</summary>
    public string Notes { get; set; } = "";
    /// <summary>The sync key: two friends can share a first name.</summary>
    public string CreatedAt { get; set; } = "";

    /// <summary>What the search field keeps: every word typed is somewhere in the card (case and accents aside).</summary>
    public bool Matches(string query)
    {
        var text = TextFold.Fold(string.Join("\n", Name, Address, Phone, Email, Notes));
        var digits = new string(Phone.Where(char.IsDigit).ToArray());
        return TextFold.Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.Ordinal) || (word.All(char.IsDigit) && digits.Contains(word, StringComparison.Ordinal)));
    }

    /// <summary>The field to keep when a card open here changed elsewhere meanwhile: what was typed, else the row as it is now.</summary>
    public static string KeepEdit(string before, string typed, string now) => typed != before ? typed : now;
}
