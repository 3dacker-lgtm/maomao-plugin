using MaomaoApp.Core.Models;
using Microsoft.Data.Sqlite;

namespace MaomaoApp.Core.Storage;

public sealed class DraftRepository
{
    private readonly Database _database;

    public DraftRepository(Database database)
    {
        _database = database;
    }

    public DraftItem Create(string source, string payloadJson, string status = "draft")
    {
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid().ToString("N");

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO Drafts (Id, Source, Status, PayloadJson, CreatedAt, UpdatedAt)
            VALUES ($id, $source, $status, $payload, $created, $updated);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$payload", payloadJson);
        command.Parameters.AddWithValue("$created", now.ToString("O"));
        command.Parameters.AddWithValue("$updated", now.ToString("O"));
        command.ExecuteNonQuery();

        return new DraftItem
        {
            Id = id,
            Source = source,
            Status = status,
            PayloadJson = payloadJson,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public DraftItem? GetById(string id)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, Source, Status, PayloadJson, CreatedAt, UpdatedAt
            FROM Drafts
            WHERE Id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", id);

        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;

        return Map(reader);
    }

    public IReadOnlyList<DraftItem> List(int limit = 50)
    {
        var result = new List<DraftItem>();
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Id, Source, Status, PayloadJson, CreatedAt, UpdatedAt
            FROM Drafts
            ORDER BY datetime(CreatedAt) DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(Map(reader));
        }

        return result;
    }

    public bool UpdateStatus(string id, string status)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE Drafts
            SET Status = $status,
                UpdatedAt = $updated
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));

        return command.ExecuteNonQuery() > 0;
    }

    public bool UpdatePayload(string id, string payloadJson)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE Drafts
            SET PayloadJson = $payload,
                UpdatedAt = $updated
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$payload", payloadJson);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));

        return command.ExecuteNonQuery() > 0;
    }

    public bool Delete(string id)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            DELETE FROM Drafts
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    private static DraftItem Map(SqliteDataReader reader)
    {
        return new DraftItem
        {
            Id = reader.GetString(0),
            Source = reader.GetString(1),
            Status = reader.GetString(2),
            PayloadJson = reader.GetString(3),
            CreatedAt = DateTimeOffset.Parse(reader.GetString(4)),
            UpdatedAt = DateTimeOffset.Parse(reader.GetString(5))
        };
    }
}
