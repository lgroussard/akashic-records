using AkashicRecords.Domain;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>The address book (Calendrier › « Carnet »). A deleted card goes to the Akashic bin (<see cref="AkashicBin"/>).</summary>
public sealed class ContactRepository(SqliteConnectionFactory factory)
{
    private const string Columns = "Id, Name, Address, Phone, Email, Notes, CreatedAt";

    /// <summary>In French alphabetical order.</summary>
    public IReadOnlyList<Contact> GetAll()
    {
        using var connection = factory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM Contact WHERE DeletedAt IS NULL";
        using var reader = command.ExecuteReader();
        var all = new List<Contact>();
        while (reader.Read()) all.Add(Read(reader));
        return all.OrderBy(c => c.Name, FrenchOrder.Comparer).ThenBy(c => c.Id).ToList();
    }

    public Contact? GetById(int id)
    {
        using var connection = factory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM Contact WHERE Id = $id AND DeletedAt IS NULL";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public int Add(Contact contact)
    {
        if (contact.CreatedAt.Length == 0) contact.CreatedAt = DateTime.Now.ToString("o");
        using var connection = factory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Contact (Name, Address, Phone, Email, Notes, CreatedAt) VALUES ($name, $address, $phone, $email, $notes, $created);
            SELECT last_insert_rowid();
            """;
        Bind(command, contact);
        command.Parameters.AddWithValue("$created", contact.CreatedAt);
        return contact.Id = Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public void Update(Contact contact)
    {
        using var connection = factory.CreateOpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Contact SET Name = $name, Address = $address, Phone = $phone, Email = $email, Notes = $notes WHERE Id = $id";
        Bind(command, contact);
        command.Parameters.AddWithValue("$id", contact.Id);
        command.ExecuteNonQuery();
    }

    private static void Bind(SqliteCommand command, Contact contact)
    {
        command.Parameters.AddWithValue("$name", contact.Name);
        command.Parameters.AddWithValue("$address", contact.Address);
        command.Parameters.AddWithValue("$phone", contact.Phone);
        command.Parameters.AddWithValue("$email", contact.Email);
        command.Parameters.AddWithValue("$notes", contact.Notes);
    }

    private static Contact Read(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0), Name = r.GetString(1), Address = r.GetString(2), Phone = r.GetString(3),
        Email = r.GetString(4), Notes = r.GetString(5), CreatedAt = r.GetString(6),
    };
}
