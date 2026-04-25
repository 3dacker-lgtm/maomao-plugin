using Microsoft.Data.Sqlite;

namespace MaomaoApp.Core.Storage;

public sealed class Database
{
    private const string DbFileName = "ozon.db";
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
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                PRAGMA temp_store=MEMORY;
                PRAGMA cache_size=-131072;
                PRAGMA busy_timeout=10000;
                """;
            command.ExecuteNonQuery();
        }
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
            CREATE TABLE IF NOT EXISTS LocalCacheDocuments (
                Key TEXT PRIMARY KEY,
                JsonText TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS LocalTranslations (
                Source TEXT PRIMARY KEY,
                Zh TEXT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_LocalTranslations_Zh
            ON LocalTranslations (Zh);
            CREATE TABLE IF NOT EXISTS OzonCategoryNodes (
                CategoryId INTEGER PRIMARY KEY,
                ParentCategoryId INTEGER NULL,
                CategoryName TEXT NOT NULL,
                CategoryNameZh TEXT NULL,
                Disabled INTEGER NOT NULL DEFAULT 0,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_OzonCategoryNodes_Parent
            ON OzonCategoryNodes (ParentCategoryId);
            CREATE TABLE IF NOT EXISTS OzonTypeNodes (
                TypeId INTEGER PRIMARY KEY,
                CategoryId INTEGER NOT NULL,
                TypeName TEXT NOT NULL,
                TypeNameZh TEXT NULL,
                Disabled INTEGER NOT NULL DEFAULT 0,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_OzonTypeNodes_Category
            ON OzonTypeNodes (CategoryId);
            CREATE TABLE IF NOT EXISTS OzonCategoryAttributes (
                CategoryId INTEGER NOT NULL,
                TypeId INTEGER NOT NULL,
                AttributeId INTEGER NOT NULL,
                Name TEXT NOT NULL,
                NameZh TEXT NULL,
                IsRequired INTEGER NOT NULL DEFAULT 0,
                IsCollection INTEGER NOT NULL DEFAULT 0,
                IsDictionary INTEGER NOT NULL DEFAULT 0,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (CategoryId, TypeId, AttributeId)
            );
            CREATE INDEX IF NOT EXISTS IX_OzonCategoryAttributes_Attr
            ON OzonCategoryAttributes (AttributeId);
            CREATE TABLE IF NOT EXISTS OzonAttributeValues (
                AttributeId INTEGER NOT NULL,
                ValueId INTEGER NOT NULL,
                Value TEXT NOT NULL,
                Zh TEXT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (AttributeId, ValueId)
            );
            CREATE INDEX IF NOT EXISTS IX_OzonAttributeValues_Attr
            ON OzonAttributeValues (AttributeId);

            CREATE TABLE IF NOT EXISTS categories (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CategoryId INTEGER NOT NULL,
                ParentCategoryId INTEGER NULL,
                TypeId INTEGER NULL,
                Name TEXT NOT NULL,
                NameZh TEXT NULL,
                Path TEXT NULL,
                IsLeaf INTEGER NOT NULL DEFAULT 0,
                IsDisabled INTEGER NOT NULL DEFAULT 0,
                UpdatedAt TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS UX_categories_category_type
            ON categories (CategoryId, TypeId);
            CREATE INDEX IF NOT EXISTS IX_categories_parent
            ON categories (ParentCategoryId);
            CREATE INDEX IF NOT EXISTS IX_categories_type
            ON categories (TypeId);
            CREATE INDEX IF NOT EXISTS IX_categories_leaf
            ON categories (IsLeaf);

            CREATE TABLE IF NOT EXISTS attributes (
                AttributeId INTEGER PRIMARY KEY,
                Name TEXT NOT NULL,
                NameZh TEXT NULL,
                IsDictionary INTEGER NOT NULL DEFAULT 0,
                IsCollection INTEGER NOT NULL DEFAULT 0,
                DataType TEXT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS category_attributes (
                TypeId INTEGER NOT NULL,
                AttributeId INTEGER NOT NULL,
                IsRequired INTEGER NOT NULL DEFAULT 0,
                SyncedAt TEXT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (TypeId, AttributeId)
            );
            CREATE INDEX IF NOT EXISTS IX_category_attributes_attr
            ON category_attributes (AttributeId);

            CREATE TABLE IF NOT EXISTS attribute_values (
                AttributeId INTEGER NOT NULL,
                ValueId INTEGER NOT NULL,
                Value TEXT NOT NULL,
                NameZh TEXT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (AttributeId, ValueId)
            );
            CREATE INDEX IF NOT EXISTS IX_attribute_values_attr
            ON attribute_values (AttributeId);

            CREATE TABLE IF NOT EXISTS category_attribute_values (
                TypeId INTEGER NOT NULL,
                AttributeId INTEGER NOT NULL,
                ValueId INTEGER NOT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (TypeId, AttributeId, ValueId)
            );
            CREATE INDEX IF NOT EXISTS IX_category_attribute_values_attr
            ON category_attribute_values (AttributeId);

            CREATE TABLE IF NOT EXISTS sync_checkpoints (
                TypeId INTEGER PRIMARY KEY,
                AttributesDone INTEGER NOT NULL DEFAULT 0,
                ValuesDone INTEGER NOT NULL DEFAULT 0,
                LastError TEXT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS attribute_value_fetch_stats (
                AttributeId INTEGER PRIMARY KEY,
                SuccessCount INTEGER NOT NULL DEFAULT 0,
                EmptyCount INTEGER NOT NULL DEFAULT 0,
                NotFoundCount INTEGER NOT NULL DEFAULT 0,
                ErrorCount INTEGER NOT NULL DEFAULT 0,
                LastCategoryId INTEGER NULL,
                LastTypeId INTEGER NULL,
                LastStatus TEXT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS attribute_name_zh_map (
                AttributeId INTEGER PRIMARY KEY,
                NameZh TEXT NOT NULL,
                Source TEXT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS draft_type_feedback (
                DraftId TEXT PRIMARY KEY,
                CategoryId INTEGER NOT NULL,
                TypeId INTEGER NOT NULL,
                Title TEXT NULL,
                Description TEXT NULL,
                Tags TEXT NULL,
                CategoryPath TEXT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_draft_type_feedback_type
            ON draft_type_feedback (TypeId);
            """;
        command.ExecuteNonQuery();
    }

    private static string GetDefaultPath()
    {
        var appBaseDir = AppContext.BaseDirectory;
        var portableDataDir = Path.Combine(appBaseDir, "data");
        var portableDbPath = Path.Combine(portableDataDir, DbFileName);

        if (File.Exists(portableDbPath))
        {
            return portableDbPath;
        }

        var legacyDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MaomaoApp");
        var legacyDbPath = Path.Combine(legacyDataDir, DbFileName);

        if (File.Exists(legacyDbPath))
        {
            if (TryCloneDbWithSidecars(legacyDbPath, portableDbPath))
            {
                return portableDbPath;
            }

            // Fallback for restricted folders: keep compatibility with legacy location.
            return legacyDbPath;
        }

        return portableDbPath;
    }

    private static bool TryCloneDbWithSidecars(string sourceDbPath, string targetDbPath)
    {
        try
        {
            var targetDir = Path.GetDirectoryName(targetDbPath);
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                return false;
            }

            Directory.CreateDirectory(targetDir);
            File.Copy(sourceDbPath, targetDbPath, overwrite: true);

            CopyIfExists(sourceDbPath + "-wal", targetDbPath + "-wal");
            CopyIfExists(sourceDbPath + "-shm", targetDbPath + "-shm");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CopyIfExists(string sourcePath, string targetPath)
    {
        if (!File.Exists(sourcePath)) return;
        try
        {
            File.Copy(sourcePath, targetPath, overwrite: true);
        }
        catch
        {
            // Best-effort sidecar copy; primary DB is enough for most cases.
        }
    }
}

