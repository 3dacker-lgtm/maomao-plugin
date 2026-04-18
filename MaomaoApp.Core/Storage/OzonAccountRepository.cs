using MaomaoApp.Core.Models;
using Microsoft.Data.Sqlite;

namespace MaomaoApp.Core.Storage;

public sealed class OzonAccountRepository
{
    private readonly Database _database;

    public OzonAccountRepository(Database database)
    {
        _database = database;
    }

    public IReadOnlyList<OzonAccount> GetAll()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, Name, SellerId, ApiKey, IsCurrent, UpdatedAt
            FROM Accounts
            ORDER BY IsCurrent DESC, UpdatedAt DESC;
            """;

        using var reader = command.ExecuteReader();
        var accounts = new List<OzonAccount>();
        while (reader.Read())
        {
            accounts.Add(new OzonAccount
            {
                Id = reader.GetString(0),
                Name = reader.IsDBNull(1) ? null : reader.GetString(1),
                SellerId = reader.GetString(2),
                ApiKey = reader.GetString(3),
                IsCurrent = reader.GetInt32(4) == 1,
                UpdatedAt = DateTimeOffset.Parse(reader.GetString(5))
            });
        }

        return accounts;
    }

    public string Create(string? name, string sellerId, string apiKey, bool setCurrent)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;

        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO Accounts (Id, Name, SellerId, ApiKey, IsCurrent, UpdatedAt)
                VALUES ($id, $name, $sellerId, $apiKey, $isCurrent, $updatedAt);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
            command.Parameters.AddWithValue("$sellerId", sellerId);
            command.Parameters.AddWithValue("$apiKey", apiKey);
            command.Parameters.AddWithValue("$isCurrent", setCurrent ? 1 : 0);
            command.Parameters.AddWithValue("$updatedAt", now.ToString("O"));
            command.ExecuteNonQuery();
        }

        if (setCurrent)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                UPDATE Accounts
                SET IsCurrent = CASE WHEN Id = $id THEN 1 ELSE 0 END,
                    UpdatedAt = CASE WHEN Id = $id THEN $updatedAt ELSE UpdatedAt END;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$updatedAt", now.ToString("O"));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return id;
    }

    public void Delete(string id)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Accounts WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void SetCurrent(string id)
    {
        var now = DateTimeOffset.UtcNow;
        using var connection = _database.OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                """
                UPDATE Accounts
                SET IsCurrent = CASE WHEN Id = $id THEN 1 ELSE 0 END,
                    UpdatedAt = CASE WHEN Id = $id THEN $updatedAt ELSE UpdatedAt END;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$updatedAt", now.ToString("O"));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
