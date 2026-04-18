using Microsoft.Data.Sqlite;

namespace MaomaoApp.Core.Storage;

public sealed class Database
{
    private readonly string _dbPath;

    public Database(string? dbPath = null)
    {
        _dbPath = string.IsNullOrWhiteSpace(dbPath) ? GetDefaultPath() : dbPath;
    }

    public string DbPath => _dbPath;

    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }

    public void EnsureCreated()
    {
        var directory = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS Orders (
                Id TEXT PRIMARY KEY,
                Platform TEXT NOT NULL,
                ExternalOrderId TEXT NOT NULL,
                Status TEXT NOT NULL,
                CreatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Products (
                Id TEXT PRIMARY KEY,
                Sku TEXT NOT NULL,
                Name TEXT NOT NULL,
                Platform TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS StockItems (
                Id TEXT PRIMARY KEY,
                Sku TEXT NOT NULL,
                Quantity INTEGER NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS PurchaseLinks (
                Id TEXT PRIMARY KEY,
                Sku TEXT NOT NULL,
                Url TEXT NOT NULL,
                UnitCost REAL NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Accounts (
                Id TEXT PRIMARY KEY,
                Name TEXT NULL,
                SellerId TEXT NOT NULL,
                ApiKey TEXT NOT NULL,
                IsCurrent INTEGER NOT NULL DEFAULT 0,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Drafts (
                Id TEXT PRIMARY KEY,
                Source TEXT NOT NULL,
                Status TEXT NOT NULL,
                PayloadJson TEXT NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS AppSettings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    private static string GetDefaultPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(baseDir, "MaomaoApp", "ozon.db");
    }
}

