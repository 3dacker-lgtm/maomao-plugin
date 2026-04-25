using Microsoft.Data.Sqlite;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MaomaoApp.Core.Storage;

public sealed class LocalCacheRepository
{
    private static readonly Regex ChineseTextRegex = new(@"[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]", RegexOptions.Compiled);
    private readonly Database _database;

    public LocalCacheRepository(Database database)
    {
        _database = database;
    }

    public string? GetDocument(string key)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT JsonText FROM LocalCacheDocuments WHERE Key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        var value = command.ExecuteScalar();
        return value is DBNull or null ? null : Convert.ToString(value);
    }

    public void UpsertDocument(string key, string jsonText)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO LocalCacheDocuments (Key, JsonText, UpdatedAt)
            VALUES ($key, $jsonText, $updatedAt)
            ON CONFLICT(Key) DO UPDATE SET
                JsonText = excluded.JsonText,
                UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$jsonText", jsonText);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public bool DocumentExists(string key)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM LocalCacheDocuments WHERE Key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        var value = command.ExecuteScalar();
        return value is not null && value is not DBNull;
    }

    public void UpsertTranslations(IReadOnlyDictionary<string, string> items)
    {
        if (items.Count == 0) return;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            INSERT INTO LocalTranslations (Source, Zh, UpdatedAt)
            VALUES ($source, $zh, $updatedAt)
            ON CONFLICT(Source) DO UPDATE SET
                Zh = excluded.Zh,
                UpdatedAt = excluded.UpdatedAt;
            """;
        var sourceParam = command.CreateParameter();
        sourceParam.ParameterName = "$source";
        command.Parameters.Add(sourceParam);
        var zhParam = command.CreateParameter();
        zhParam.ParameterName = "$zh";
        command.Parameters.Add(zhParam);
        var updatedParam = command.CreateParameter();
        updatedParam.ParameterName = "$updatedAt";
        command.Parameters.Add(updatedParam);
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var (sourceRaw, zhRaw) in items)
        {
            var source = string.IsNullOrWhiteSpace(sourceRaw) ? string.Empty : sourceRaw.Trim();
            var zh = string.IsNullOrWhiteSpace(zhRaw) ? string.Empty : zhRaw.Trim();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
            sourceParam.Value = source;
            zhParam.Value = zh;
            updatedParam.Value = now;
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public Dictionary<string, string> GetAllTranslations()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Source, Zh FROM LocalTranslations WHERE Zh IS NOT NULL AND LENGTH(TRIM(Zh)) > 0;";
        using var reader = command.ExecuteReader();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var source = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
            var zh = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
            map[source] = zh;
        }
        return map;
    }


    public Dictionary<string, string> GetTranslationsBySources(IReadOnlyList<string> sources)
    {
        var keys = (sources ?? Array.Empty<string>())
            .Select(x => (x ?? string.Empty).Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (keys.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        var inParams = new List<string>();
        for (var i = 0; i < keys.Count; i++)
        {
            var p = $"$k{i}";
            inParams.Add(p);
            command.Parameters.AddWithValue(p, keys[i]);
        }

        command.CommandText =
            $"""
            SELECT Source, Zh
            FROM LocalTranslations
            WHERE Source IN ({string.Join(", ", inParams)})
              AND Zh IS NOT NULL
              AND LENGTH(TRIM(Zh)) > 0;
            """;

        using var reader = command.ExecuteReader();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var source = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
            var zh = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
            map[source] = zh;
        }

        return map;
    }

    public void UpsertCategoryNode(long categoryId, long? parentCategoryId, string categoryName, string? categoryNameZh, bool disabled)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO OzonCategoryNodes (CategoryId, ParentCategoryId, CategoryName, CategoryNameZh, Disabled, UpdatedAt)
            VALUES ($id, $parent, $name, $zh, $disabled, $updatedAt)
            ON CONFLICT(CategoryId) DO UPDATE SET
                ParentCategoryId = excluded.ParentCategoryId,
                CategoryName = excluded.CategoryName,
                CategoryNameZh = CASE
                    WHEN OzonCategoryNodes.CategoryNameZh IS NULL OR LENGTH(TRIM(OzonCategoryNodes.CategoryNameZh)) = 0 OR OzonCategoryNodes.CategoryNameZh = OzonCategoryNodes.CategoryName
                    THEN excluded.CategoryNameZh
                    ELSE OzonCategoryNodes.CategoryNameZh
                END,
                Disabled = excluded.Disabled,
                UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$id", categoryId);
        command.Parameters.AddWithValue("$parent", parentCategoryId.HasValue ? parentCategoryId.Value : DBNull.Value);
        command.Parameters.AddWithValue("$name", categoryName);
        command.Parameters.AddWithValue("$zh", string.IsNullOrWhiteSpace(categoryNameZh) ? DBNull.Value : categoryNameZh.Trim());
        command.Parameters.AddWithValue("$disabled", disabled ? 1 : 0);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void UpsertTypeNode(long typeId, long categoryId, string typeName, string? typeNameZh, bool disabled)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO OzonTypeNodes (TypeId, CategoryId, TypeName, TypeNameZh, Disabled, UpdatedAt)
            VALUES ($id, $categoryId, $name, $zh, $disabled, $updatedAt)
            ON CONFLICT(TypeId) DO UPDATE SET
                CategoryId = excluded.CategoryId,
                TypeName = excluded.TypeName,
                TypeNameZh = CASE
                    WHEN OzonTypeNodes.TypeNameZh IS NULL OR LENGTH(TRIM(OzonTypeNodes.TypeNameZh)) = 0 OR OzonTypeNodes.TypeNameZh = OzonTypeNodes.TypeName
                    THEN excluded.TypeNameZh
                    ELSE OzonTypeNodes.TypeNameZh
                END,
                Disabled = excluded.Disabled,
                UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$id", typeId);
        command.Parameters.AddWithValue("$categoryId", categoryId);
        command.Parameters.AddWithValue("$name", typeName);
        command.Parameters.AddWithValue("$zh", string.IsNullOrWhiteSpace(typeNameZh) ? DBNull.Value : typeNameZh.Trim());
        command.Parameters.AddWithValue("$disabled", disabled ? 1 : 0);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void UpsertCategoryAttributes(long categoryId, long typeId, IReadOnlyList<(long AttributeId, string Name, string? NameZh, bool IsRequired, bool IsCollection, bool IsDictionary)> attrs)
    {
        if (attrs.Count == 0) return;
        var keyCategoryId = categoryId;
        var keyTypeId = typeId > 0 ? typeId : 0L;
        var deduped = attrs
            .Where(x => x.AttributeId > 0)
            .GroupBy(x => x.AttributeId)
            .Select(g =>
            {
                var first = g.First();
                var zh = g.Select(x => x.NameZh).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                return (
                    AttributeId: first.AttributeId,
                    Name: first.Name,
                    NameZh: zh,
                    IsRequired: g.Any(x => x.IsRequired),
                    IsCollection: g.Any(x => x.IsCollection),
                    IsDictionary: g.Any(x => x.IsDictionary));
            })
            .ToList();
        if (deduped.Count == 0) return;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            INSERT INTO OzonCategoryAttributes (CategoryId, TypeId, AttributeId, Name, NameZh, IsRequired, IsCollection, IsDictionary, UpdatedAt)
            VALUES ($categoryId, $typeId, $attributeId, $name, $nameZh, $isRequired, $isCollection, $isDictionary, $updatedAt)
            ON CONFLICT(CategoryId, TypeId, AttributeId) DO UPDATE SET
                Name = excluded.Name,
                NameZh = CASE
                    WHEN OzonCategoryAttributes.NameZh IS NULL OR LENGTH(TRIM(OzonCategoryAttributes.NameZh)) = 0 OR OzonCategoryAttributes.NameZh = OzonCategoryAttributes.Name
                    THEN excluded.NameZh
                    ELSE OzonCategoryAttributes.NameZh
                END,
                IsRequired = excluded.IsRequired,
                IsCollection = excluded.IsCollection,
                IsDictionary = excluded.IsDictionary,
                UpdatedAt = excluded.UpdatedAt;
            """;
        var pCategoryId = command.CreateParameter(); pCategoryId.ParameterName = "$categoryId"; command.Parameters.Add(pCategoryId);
        var pTypeId = command.CreateParameter(); pTypeId.ParameterName = "$typeId"; command.Parameters.Add(pTypeId);
        var pAttributeId = command.CreateParameter(); pAttributeId.ParameterName = "$attributeId"; command.Parameters.Add(pAttributeId);
        var pName = command.CreateParameter(); pName.ParameterName = "$name"; command.Parameters.Add(pName);
        var pNameZh = command.CreateParameter(); pNameZh.ParameterName = "$nameZh"; command.Parameters.Add(pNameZh);
        var pReq = command.CreateParameter(); pReq.ParameterName = "$isRequired"; command.Parameters.Add(pReq);
        var pCol = command.CreateParameter(); pCol.ParameterName = "$isCollection"; command.Parameters.Add(pCol);
        var pDict = command.CreateParameter(); pDict.ParameterName = "$isDictionary"; command.Parameters.Add(pDict);
        var pUpdated = command.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; command.Parameters.Add(pUpdated);
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var row in deduped)
        {
            pCategoryId.Value = keyCategoryId;
            pTypeId.Value = keyTypeId;
            pAttributeId.Value = row.AttributeId;
            pName.Value = row.Name;
            pNameZh.Value = string.IsNullOrWhiteSpace(row.NameZh) ? DBNull.Value : row.NameZh!.Trim();
            pReq.Value = row.IsRequired ? 1 : 0;
            pCol.Value = row.IsCollection ? 1 : 0;
            pDict.Value = row.IsDictionary ? 1 : 0;
            pUpdated.Value = now;
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<Dictionary<string, object?>> GetCategoryAttributes(long categoryId, long typeId)
    {
        using var connection = _database.OpenConnection();
        var list = new List<Dictionary<string, object?>>();

        void FillList(SqliteCommand cmd)
        {
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Dictionary<string, object?>
                {
                    ["id"] = reader.GetInt64(0),
                    ["name"] = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    ["nameZh"] = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ["isRequired"] = !reader.IsDBNull(3) && reader.GetInt64(3) != 0,
                    ["isCollection"] = !reader.IsDBNull(4) && reader.GetInt64(4) != 0,
                    ["isDictionary"] = !reader.IsDBNull(5) && reader.GetInt64(5) != 0,
                    ["values"] = new List<object>()
                });
            }
        }

        if (typeId > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT AttributeId,
                       COALESCE(MIN(Name), '') AS Name,
                       COALESCE(MAX(NULLIF(TRIM(NameZh), '')), MIN(NameZh), '') AS NameZh,
                       MAX(IsRequired) AS IsRequired,
                       MAX(IsCollection) AS IsCollection,
                       MAX(IsDictionary) AS IsDictionary
                FROM OzonCategoryAttributes
                WHERE TypeId = $typeId
                GROUP BY AttributeId
                ORDER BY MAX(IsRequired) DESC, COALESCE(MIN(Name), '') ASC;
                """;
            command.Parameters.AddWithValue("$typeId", typeId);
            FillList(command);
            return list;
        }
        else
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT AttributeId, Name, NameZh, IsRequired, IsCollection, IsDictionary
                FROM OzonCategoryAttributes
                WHERE CategoryId = $categoryId AND TypeId = 0
                ORDER BY IsRequired DESC, Name ASC;
                """;
            command.Parameters.AddWithValue("$categoryId", categoryId);
            FillList(command);
        }

        return list;
    }

    public bool HasCategoryAttributes(long categoryId, long typeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        if (typeId > 0)
        {
            command.CommandText = "SELECT 1 FROM OzonCategoryAttributes WHERE TypeId = $typeId LIMIT 1;";
            command.Parameters.AddWithValue("$typeId", typeId);
        }
        else
        {
            command.CommandText = "SELECT 1 FROM OzonCategoryAttributes WHERE CategoryId = $categoryId AND TypeId = 0 LIMIT 1;";
            command.Parameters.AddWithValue("$categoryId", categoryId);
        }
        return command.ExecuteScalar() is not null;
    }

    public void UpsertAttributeValues(long attributeId, IReadOnlyList<(long ValueId, string Value, string? Zh)> values)
    {
        if (values.Count == 0) return;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            INSERT INTO OzonAttributeValues (AttributeId, ValueId, Value, Zh, UpdatedAt)
            VALUES ($attributeId, $valueId, $value, $zh, $updatedAt)
            ON CONFLICT(AttributeId, ValueId) DO UPDATE SET
                Value = excluded.Value,
                Zh = CASE
                    WHEN OzonAttributeValues.Zh IS NULL OR LENGTH(TRIM(OzonAttributeValues.Zh)) = 0 OR OzonAttributeValues.Zh = OzonAttributeValues.Value
                    THEN excluded.Zh
                    ELSE OzonAttributeValues.Zh
                END,
                UpdatedAt = excluded.UpdatedAt;
            """;
        var pAttr = command.CreateParameter(); pAttr.ParameterName = "$attributeId"; command.Parameters.Add(pAttr);
        var pId = command.CreateParameter(); pId.ParameterName = "$valueId"; command.Parameters.Add(pId);
        var pValue = command.CreateParameter(); pValue.ParameterName = "$value"; command.Parameters.Add(pValue);
        var pZh = command.CreateParameter(); pZh.ParameterName = "$zh"; command.Parameters.Add(pZh);
        var pUpdated = command.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; command.Parameters.Add(pUpdated);
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var row in values)
        {
            pAttr.Value = attributeId;
            pId.Value = row.ValueId;
            pValue.Value = row.Value;
            pZh.Value = string.IsNullOrWhiteSpace(row.Zh) ? DBNull.Value : row.Zh!.Trim();
            pUpdated.Value = now;
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<(long ValueId, string Value, string Zh)> GetAttributeValues(long attributeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT ValueId, Value, COALESCE(Zh, '')
            FROM OzonAttributeValues
            WHERE AttributeId = $attributeId
            ORDER BY Value ASC;
            """;
        command.Parameters.AddWithValue("$attributeId", attributeId);
        using var reader = command.ExecuteReader();
        var list = new List<(long ValueId, string Value, string Zh)>();
        while (reader.Read())
        {
            list.Add((reader.GetInt64(0), reader.IsDBNull(1) ? "" : reader.GetString(1), reader.IsDBNull(2) ? "" : reader.GetString(2)));
        }
        return list;
    }

    public List<string> GetMissingCategoryTerms()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT DISTINCT CategoryName
            FROM OzonCategoryNodes
            WHERE CategoryName IS NOT NULL
              AND LENGTH(TRIM(CategoryName)) > 0
              AND (CategoryNameZh IS NULL OR LENGTH(TRIM(CategoryNameZh)) = 0 OR TRIM(CategoryNameZh) = TRIM(CategoryName))
            UNION
            SELECT DISTINCT TypeName
            FROM OzonTypeNodes
            WHERE TypeName IS NOT NULL
              AND LENGTH(TRIM(TypeName)) > 0
              AND (TypeNameZh IS NULL OR LENGTH(TRIM(TypeNameZh)) = 0 OR TRIM(TypeNameZh) = TRIM(TypeName))
            UNION
            SELECT DISTINCT Name
            FROM categories
            WHERE Name IS NOT NULL
              AND LENGTH(TRIM(Name)) > 0
              AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
            """;
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var text = reader.GetString(0).Trim();
            if (!string.IsNullOrWhiteSpace(text)) list.Add(text);
        }
        return list;
    }

    public int FillMissingCategoryZh(IReadOnlyDictionary<string, string> translatedMap)
    {
        if (translatedMap.Count == 0) return 0;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        var updated = 0;
        foreach (var (sourceRaw, zhRaw) in translatedMap)
        {
            var source = string.IsNullOrWhiteSpace(sourceRaw) ? string.Empty : sourceRaw.Trim();
            var zh = string.IsNullOrWhiteSpace(zhRaw) ? string.Empty : zhRaw.Trim();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
            using var c1 = connection.CreateCommand();
            c1.Transaction = tx;
            c1.CommandText =
                """
                UPDATE OzonCategoryNodes
                SET CategoryNameZh = $zh, UpdatedAt = $updatedAt
                WHERE CategoryName = $source
                  AND (CategoryNameZh IS NULL OR LENGTH(TRIM(CategoryNameZh)) = 0 OR TRIM(CategoryNameZh) = TRIM(CategoryName));
                """;
            c1.Parameters.AddWithValue("$zh", zh);
            c1.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            c1.Parameters.AddWithValue("$source", source);
            updated += c1.ExecuteNonQuery();

            using var c2 = connection.CreateCommand();
            c2.Transaction = tx;
            c2.CommandText =
                """
                UPDATE OzonTypeNodes
                SET TypeNameZh = $zh, UpdatedAt = $updatedAt
                WHERE TypeName = $source
                  AND (TypeNameZh IS NULL OR LENGTH(TRIM(TypeNameZh)) = 0 OR TRIM(TypeNameZh) = TRIM(TypeName));
                """;
            c2.Parameters.AddWithValue("$zh", zh);
            c2.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            c2.Parameters.AddWithValue("$source", source);
            updated += c2.ExecuteNonQuery();

            using var c3 = connection.CreateCommand();
            c3.Transaction = tx;
            c3.CommandText =
                """
                UPDATE categories
                SET NameZh = $zh, UpdatedAt = $updatedAt
                WHERE Name = $source
                  AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
                """;
            c3.Parameters.AddWithValue("$zh", zh);
            c3.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            c3.Parameters.AddWithValue("$source", source);
            updated += c3.ExecuteNonQuery();
        }
        tx.Commit();
        return updated;
    }

    public (int CategoryUpdated, int AttributeUpdated, int AttributeMapUpserted) ApplyStoredTranslationsToCategoryAndAttributeZh()
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToString("O");
        var categoryUpdated = 0;
        var attributeUpdated = 0;
        var attributeMapUpserted = 0;

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE categories
                SET NameZh = (
                        SELECT lt.Zh
                        FROM LocalTranslations lt
                        WHERE lt.Source = categories.Name
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name))
                  AND EXISTS (
                        SELECT 1
                        FROM LocalTranslations lt
                        WHERE lt.Source = categories.Name
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            categoryUpdated += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE OzonCategoryNodes
                SET CategoryNameZh = (
                        SELECT lt.Zh
                        FROM LocalTranslations lt
                        WHERE lt.Source = OzonCategoryNodes.CategoryName
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (CategoryNameZh IS NULL OR LENGTH(TRIM(CategoryNameZh)) = 0 OR TRIM(CategoryNameZh) = TRIM(CategoryName))
                  AND EXISTS (
                        SELECT 1
                        FROM LocalTranslations lt
                        WHERE lt.Source = OzonCategoryNodes.CategoryName
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            categoryUpdated += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE OzonTypeNodes
                SET TypeNameZh = (
                        SELECT lt.Zh
                        FROM LocalTranslations lt
                        WHERE lt.Source = OzonTypeNodes.TypeName
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (TypeNameZh IS NULL OR LENGTH(TRIM(TypeNameZh)) = 0 OR TRIM(TypeNameZh) = TRIM(TypeName))
                  AND EXISTS (
                        SELECT 1
                        FROM LocalTranslations lt
                        WHERE lt.Source = OzonTypeNodes.TypeName
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            categoryUpdated += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE attributes
                SET NameZh = (
                        SELECT lt.Zh
                        FROM LocalTranslations lt
                        WHERE lt.Source = attributes.Name
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name))
                  AND EXISTS (
                        SELECT 1
                        FROM LocalTranslations lt
                        WHERE lt.Source = attributes.Name
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            attributeUpdated += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE OzonCategoryAttributes
                SET NameZh = (
                        SELECT lt.Zh
                        FROM LocalTranslations lt
                        WHERE lt.Source = OzonCategoryAttributes.Name
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name))
                  AND EXISTS (
                        SELECT 1
                        FROM LocalTranslations lt
                        WHERE lt.Source = OzonCategoryAttributes.Name
                          AND lt.Zh IS NOT NULL
                          AND LENGTH(TRIM(lt.Zh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            attributeUpdated += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO attribute_name_zh_map (AttributeId, NameZh, Source, UpdatedAt)
                SELECT a.AttributeId, a.NameZh, 'local-translations', $updatedAt
                FROM attributes a
                WHERE a.AttributeId > 0
                  AND a.NameZh IS NOT NULL
                  AND LENGTH(TRIM(a.NameZh)) > 0
                ON CONFLICT(AttributeId) DO UPDATE SET
                    NameZh = excluded.NameZh,
                    Source = excluded.Source,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            attributeMapUpserted += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE attributes
                SET NameZh = (
                        SELECT m.NameZh
                        FROM attribute_name_zh_map m
                        WHERE m.AttributeId = attributes.AttributeId
                          AND m.NameZh IS NOT NULL
                          AND LENGTH(TRIM(m.NameZh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name))
                  AND EXISTS (
                        SELECT 1
                        FROM attribute_name_zh_map m
                        WHERE m.AttributeId = attributes.AttributeId
                          AND m.NameZh IS NOT NULL
                          AND LENGTH(TRIM(m.NameZh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            attributeUpdated += cmd.ExecuteNonQuery();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE OzonCategoryAttributes
                SET NameZh = (
                        SELECT m.NameZh
                        FROM attribute_name_zh_map m
                        WHERE m.AttributeId = OzonCategoryAttributes.AttributeId
                          AND m.NameZh IS NOT NULL
                          AND LENGTH(TRIM(m.NameZh)) > 0
                        LIMIT 1
                    ),
                    UpdatedAt = $updatedAt
                WHERE (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name))
                  AND EXISTS (
                        SELECT 1
                        FROM attribute_name_zh_map m
                        WHERE m.AttributeId = OzonCategoryAttributes.AttributeId
                          AND m.NameZh IS NOT NULL
                          AND LENGTH(TRIM(m.NameZh)) > 0
                    );
                """;
            cmd.Parameters.AddWithValue("$updatedAt", now);
            attributeUpdated += cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return (categoryUpdated, attributeUpdated, attributeMapUpserted);
    }

    public List<string> GetMissingAttributeNameTerms()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT DISTINCT Name
            FROM OzonCategoryAttributes
            WHERE Name IS NOT NULL
              AND LENGTH(TRIM(Name)) > 0
              AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
            UNION
            SELECT DISTINCT Name
            FROM attributes
            WHERE Name IS NOT NULL
              AND LENGTH(TRIM(Name)) > 0
              AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
            """;
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var text = reader.GetString(0).Trim();
            if (!string.IsNullOrWhiteSpace(text)) list.Add(text);
        }
        return list;
    }

    public List<(long AttributeId, string Name)> GetMissingAttributeNameByIdTerms()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT a.AttributeId, a.Name
            FROM attributes a
            WHERE a.AttributeId > 0
              AND a.Name IS NOT NULL
              AND LENGTH(TRIM(a.Name)) > 0
              AND (a.NameZh IS NULL OR LENGTH(TRIM(a.NameZh)) = 0 OR TRIM(a.NameZh) = TRIM(a.Name))
            ORDER BY a.AttributeId ASC;
            """;
        using var reader = command.ExecuteReader();
        var list = new List<(long AttributeId, string Name)>();
        while (reader.Read())
        {
            var attrId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
            var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (attrId <= 0 || string.IsNullOrWhiteSpace(name)) continue;
            list.Add((attrId, name));
        }
        return list;
    }

    public List<(long AttributeId, string Name)> GetMissingMappedAttributeNameByIdTerms()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT a.AttributeId, a.Name
            FROM attributes a
            WHERE a.AttributeId > 0
              AND a.Name IS NOT NULL
              AND LENGTH(TRIM(a.Name)) > 0
              AND (a.NameZh IS NULL OR LENGTH(TRIM(a.NameZh)) = 0 OR TRIM(a.NameZh) = TRIM(a.Name))
              AND EXISTS (
                  SELECT 1
                  FROM category_attributes ca
                  WHERE ca.AttributeId = a.AttributeId
              )
            ORDER BY a.AttributeId ASC;
            """;
        using var reader = command.ExecuteReader();
        var list = new List<(long AttributeId, string Name)>();
        while (reader.Read())
        {
            var attrId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
            var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (attrId <= 0 || string.IsNullOrWhiteSpace(name)) continue;
            list.Add((attrId, name));
        }
        return list;
    }

    public List<(long AttributeId, string Name)> GetMissingAttributeNameByIdTermsAfter(long afterAttributeId, int limit)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT a.AttributeId, a.Name
            FROM attributes a
            WHERE a.AttributeId > $afterAttributeId
              AND a.Name IS NOT NULL
              AND LENGTH(TRIM(a.Name)) > 0
              AND (a.NameZh IS NULL OR LENGTH(TRIM(a.NameZh)) = 0 OR TRIM(a.NameZh) = TRIM(a.Name))
            ORDER BY a.AttributeId ASC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$afterAttributeId", afterAttributeId);
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        using var reader = command.ExecuteReader();
        var list = new List<(long AttributeId, string Name)>();
        while (reader.Read())
        {
            var attrId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
            var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (attrId <= 0 || string.IsNullOrWhiteSpace(name)) continue;
            list.Add((attrId, name));
        }
        return list;
    }

    public int FillMissingAttributeNameZh(IReadOnlyDictionary<string, string> translatedMap)
    {
        if (translatedMap.Count == 0) return 0;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        var updated = 0;
        foreach (var (sourceRaw, zhRaw) in translatedMap)
        {
            var source = string.IsNullOrWhiteSpace(sourceRaw) ? string.Empty : sourceRaw.Trim();
            var zh = string.IsNullOrWhiteSpace(zhRaw) ? string.Empty : zhRaw.Trim();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                UPDATE OzonCategoryAttributes
                SET NameZh = $zh, UpdatedAt = $updatedAt
                WHERE Name = $source
                  AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
                """;
            command.Parameters.AddWithValue("$zh", zh);
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$source", source);
            updated += command.ExecuteNonQuery();

            using var command2 = connection.CreateCommand();
            command2.Transaction = tx;
            command2.CommandText =
                """
                UPDATE attributes
                SET NameZh = $zh, UpdatedAt = $updatedAt
                WHERE Name = $source
                  AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
                """;
            command2.Parameters.AddWithValue("$zh", zh);
            command2.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command2.Parameters.AddWithValue("$source", source);
            updated += command2.ExecuteNonQuery();
        }
        tx.Commit();
        return updated;
    }

    public int FillMissingAttributeNameZhById(IReadOnlyDictionary<long, string> translatedById)
    {
        if (translatedById.Count == 0) return 0;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        var updated = 0;
        foreach (var (attributeId, zhRaw) in translatedById)
        {
            var zh = string.IsNullOrWhiteSpace(zhRaw) ? string.Empty : zhRaw.Trim();
            if (attributeId <= 0 || string.IsNullOrWhiteSpace(zh)) continue;

            using var mapCommand = connection.CreateCommand();
            mapCommand.Transaction = tx;
            mapCommand.CommandText =
                """
                INSERT INTO attribute_name_zh_map (AttributeId, NameZh, Source, UpdatedAt)
                VALUES ($attributeId, $zh, $source, $updatedAt)
                ON CONFLICT(AttributeId) DO UPDATE SET
                    NameZh = excluded.NameZh,
                    Source = excluded.Source,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            mapCommand.Parameters.AddWithValue("$attributeId", attributeId);
            mapCommand.Parameters.AddWithValue("$zh", zh);
            mapCommand.Parameters.AddWithValue("$source", "zh-backfill");
            mapCommand.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            mapCommand.ExecuteNonQuery();

            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                UPDATE attributes
                SET NameZh = $zh, UpdatedAt = $updatedAt
                WHERE AttributeId = $attributeId
                  AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
                """;
            command.Parameters.AddWithValue("$zh", zh);
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$attributeId", attributeId);
            updated += command.ExecuteNonQuery();

            using var command2 = connection.CreateCommand();
            command2.Transaction = tx;
            command2.CommandText =
                """
                UPDATE OzonCategoryAttributes
                SET NameZh = $zh, UpdatedAt = $updatedAt
                WHERE AttributeId = $attributeId
                  AND (NameZh IS NULL OR LENGTH(TRIM(NameZh)) = 0 OR TRIM(NameZh) = TRIM(Name));
                """;
            command2.Parameters.AddWithValue("$zh", zh);
            command2.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command2.Parameters.AddWithValue("$attributeId", attributeId);
            updated += command2.ExecuteNonQuery();
        }
        tx.Commit();
        return updated;
    }

    public (int DirtyAttributeCount, int AttributeMapDeleted, int AttributeZhCleared, int CategoryAttributeZhCleared, int LocalTranslationDeleted) CleanDirtyAttributeZhMappings()
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();

        var dirtyAttributeIds = new HashSet<long>();
        var dirtyMapIds = new HashSet<long>();
        var dirtyCategoryAttributeRows = new HashSet<(long CategoryId, long TypeId, long AttributeId)>();
        var dirtySources = new HashSet<string>(StringComparer.Ordinal);

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                """
                SELECT AttributeId, Name, NameZh
                FROM attributes
                WHERE NameZh IS NOT NULL
                  AND LENGTH(TRIM(NameZh)) > 0;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var attributeId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
                var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                var nameZh = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
                if (attributeId <= 0 || !IsDirtyAttributeZhText(nameZh)) continue;
                dirtyAttributeIds.Add(attributeId);
                if (!string.IsNullOrWhiteSpace(name)) dirtySources.Add(name);
            }
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                """
                SELECT m.AttributeId, COALESCE(a.Name, ''), m.NameZh
                FROM attribute_name_zh_map m
                LEFT JOIN attributes a ON a.AttributeId = m.AttributeId
                WHERE m.NameZh IS NOT NULL
                  AND LENGTH(TRIM(m.NameZh)) > 0;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var attributeId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
                var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                var nameZh = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
                if (attributeId <= 0 || !IsDirtyAttributeZhText(nameZh)) continue;
                dirtyMapIds.Add(attributeId);
                if (!string.IsNullOrWhiteSpace(name)) dirtySources.Add(name);
            }
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                """
                SELECT CategoryId, TypeId, AttributeId, Name, NameZh
                FROM OzonCategoryAttributes
                WHERE NameZh IS NOT NULL
                  AND LENGTH(TRIM(NameZh)) > 0;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var categoryId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
                var typeId = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
                var attributeId = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
                var name = reader.IsDBNull(3) ? string.Empty : reader.GetString(3).Trim();
                var nameZh = reader.IsDBNull(4) ? string.Empty : reader.GetString(4).Trim();
                if (categoryId <= 0 || typeId <= 0 || attributeId <= 0 || !IsDirtyAttributeZhText(nameZh)) continue;
                dirtyCategoryAttributeRows.Add((categoryId, typeId, attributeId));
                if (!string.IsNullOrWhiteSpace(name)) dirtySources.Add(name);
            }
        }

        var dirtyLocalTranslationSources = new HashSet<string>(StringComparer.Ordinal);
        if (dirtySources.Count > 0)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                SELECT Source, Zh
                FROM LocalTranslations
                WHERE Zh IS NOT NULL
                  AND LENGTH(TRIM(Zh)) > 0;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var source = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
                var zh = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                if (string.IsNullOrWhiteSpace(source) || !dirtySources.Contains(source)) continue;
                if (!IsDirtyAttributeZhText(zh)) continue;
                dirtyLocalTranslationSources.Add(source);
            }
        }

        var dirtyAttributeUnion = new HashSet<long>(dirtyAttributeIds);
        dirtyAttributeUnion.UnionWith(dirtyMapIds);
        foreach (var row in dirtyCategoryAttributeRows)
        {
            dirtyAttributeUnion.Add(row.AttributeId);
        }

        var attributeMapDeleted = 0;
        if (dirtyMapIds.Count > 0)
        {
            CreateTempDirtyAttributeIdTable(connection, tx, "temp_dirty_attr_map_ids", dirtyMapIds);
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                DELETE FROM attribute_name_zh_map
                WHERE AttributeId IN (SELECT AttributeId FROM temp_dirty_attr_map_ids);
                """;
            attributeMapDeleted = command.ExecuteNonQuery();
        }

        var attributeZhCleared = 0;
        if (dirtyAttributeIds.Count > 0)
        {
            CreateTempDirtyAttributeIdTable(connection, tx, "temp_dirty_attr_namezh_ids", dirtyAttributeIds);
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                UPDATE attributes
                SET NameZh = NULL,
                    UpdatedAt = $updatedAt
                WHERE AttributeId IN (SELECT AttributeId FROM temp_dirty_attr_namezh_ids);
                """;
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            attributeZhCleared = command.ExecuteNonQuery();
        }

        var categoryAttributeZhCleared = 0;
        if (dirtyCategoryAttributeRows.Count > 0)
        {
            CreateTempDirtyCategoryAttributeRowTable(connection, tx, dirtyCategoryAttributeRows);
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                UPDATE OzonCategoryAttributes
                SET NameZh = NULL,
                    UpdatedAt = $updatedAt
                WHERE EXISTS (
                    SELECT 1
                    FROM temp_dirty_category_attr_rows t
                    WHERE t.CategoryId = OzonCategoryAttributes.CategoryId
                      AND t.TypeId = OzonCategoryAttributes.TypeId
                      AND t.AttributeId = OzonCategoryAttributes.AttributeId
                );
                """;
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            categoryAttributeZhCleared = command.ExecuteNonQuery();
        }

        var localTranslationDeleted = 0;
        if (dirtyLocalTranslationSources.Count > 0)
        {
            CreateTempDirtySourceTable(connection, tx, "temp_dirty_attr_zh_sources", dirtyLocalTranslationSources);
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                DELETE FROM LocalTranslations
                WHERE Source IN (SELECT Source FROM temp_dirty_attr_zh_sources);
                """;
            localTranslationDeleted = command.ExecuteNonQuery();
        }

        tx.Commit();
        return (
            DirtyAttributeCount: dirtyAttributeUnion.Count,
            AttributeMapDeleted: attributeMapDeleted,
            AttributeZhCleared: attributeZhCleared,
            CategoryAttributeZhCleared: categoryAttributeZhCleared,
            LocalTranslationDeleted: localTranslationDeleted);
    }

    public Dictionary<long, string> GetAttributeZhMapByIds(IReadOnlyList<long> attributeIds)
    {
        var ids = attributeIds
            .Where(x => x > 0)
            .Distinct()
            .ToList();
        if (ids.Count == 0) return new Dictionary<long, string>();

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        var inParams = new List<string>();
        for (var i = 0; i < ids.Count; i++)
        {
            var p = $"$id{i}";
            inParams.Add(p);
            command.Parameters.AddWithValue(p, ids[i]);
        }
        command.CommandText =
            $"""
            SELECT AttributeId, NameZh
            FROM attribute_name_zh_map
            WHERE AttributeId IN ({string.Join(", ", inParams)})
              AND NameZh IS NOT NULL
              AND LENGTH(TRIM(NameZh)) > 0;
            """;
        using var reader = command.ExecuteReader();
        var result = new Dictionary<long, string>();
        while (reader.Read())
        {
            var attrId = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
            var zh = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (attrId <= 0 || string.IsNullOrWhiteSpace(zh)) continue;
            result[attrId] = zh;
        }
        return result;
    }

    public List<string> GetMissingAttributeValueTerms()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT DISTINCT Value
            FROM OzonAttributeValues
            WHERE Value IS NOT NULL
              AND LENGTH(TRIM(Value)) > 0
              AND (Zh IS NULL OR LENGTH(TRIM(Zh)) = 0 OR TRIM(Zh) = TRIM(Value));
            """;
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var text = reader.GetString(0).Trim();
            if (!string.IsNullOrWhiteSpace(text)) list.Add(text);
        }
        return list;
    }

    public int FillMissingAttributeValueZh(IReadOnlyDictionary<string, string> translatedMap)
    {
        if (translatedMap.Count == 0) return 0;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        var updated = 0;
        foreach (var (sourceRaw, zhRaw) in translatedMap)
        {
            var source = string.IsNullOrWhiteSpace(sourceRaw) ? string.Empty : sourceRaw.Trim();
            var zh = string.IsNullOrWhiteSpace(zhRaw) ? string.Empty : zhRaw.Trim();
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(zh)) continue;
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                """
                UPDATE OzonAttributeValues
                SET Zh = $zh, UpdatedAt = $updatedAt
                WHERE Value = $source
                  AND (Zh IS NULL OR LENGTH(TRIM(Zh)) = 0 OR TRIM(Zh) = TRIM(Value));
                """;
            command.Parameters.AddWithValue("$zh", zh);
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$source", source);
            updated += command.ExecuteNonQuery();
        }
        tx.Commit();
        return updated;
    }

    public JsonObject? BuildCategoryTreeDocument()
    {
        using var connection = _database.OpenConnection();
        var categories = new List<(long Id, long? ParentId, string Name, string? NameZh, bool Disabled)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT CategoryId, ParentCategoryId, CategoryName, CategoryNameZh, Disabled
                FROM OzonCategoryNodes
                ORDER BY CategoryId ASC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                categories.Add((
                    reader.GetInt64(0),
                    reader.IsDBNull(1) ? null : reader.GetInt64(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    !reader.IsDBNull(4) && reader.GetInt64(4) != 0));
            }
        }

        if (categories.Count == 0) return null;

        var typesByCategory = new Dictionary<long, List<(long TypeId, string Name, string? NameZh, bool Disabled)>>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT TypeId, CategoryId, TypeName, TypeNameZh, Disabled
                FROM OzonTypeNodes
                ORDER BY TypeId ASC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = (
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    !reader.IsDBNull(4) && reader.GetInt64(4) != 0);
                if (!typesByCategory.TryGetValue(row.Item2, out var list))
                {
                    list = new List<(long TypeId, string Name, string? NameZh, bool Disabled)>();
                    typesByCategory[row.Item2] = list;
                }
                list.Add((row.Item1, row.Item3, row.Item4, row.Item5));
            }
        }

        var nodes = new Dictionary<long, JsonObject>();
        foreach (var c in categories)
        {
            var node = new JsonObject
            {
                ["description_category_id"] = c.Id,
                ["category_name"] = c.Name,
                ["disabled"] = c.Disabled,
                ["children"] = new JsonArray()
            };
            if (!string.IsNullOrWhiteSpace(c.NameZh))
            {
                node["category_name_zh"] = c.NameZh;
            }
            nodes[c.Id] = node;
        }

        foreach (var c in categories)
        {
            if (!typesByCategory.TryGetValue(c.Id, out var types)) continue;
            var children = nodes[c.Id]["children"] as JsonArray ?? new JsonArray();
            nodes[c.Id]["children"] = children;
            foreach (var t in types)
            {
                var typeNode = new JsonObject
                {
                    ["type_id"] = t.TypeId,
                    ["type_name"] = t.Name,
                    ["disabled"] = t.Disabled,
                    ["children"] = new JsonArray()
                };
                if (!string.IsNullOrWhiteSpace(t.NameZh))
                {
                    typeNode["type_name_zh"] = t.NameZh;
                }
                children.Add(typeNode);
            }
        }

        var roots = new JsonArray();
        foreach (var c in categories)
        {
            var node = nodes[c.Id];
            if (c.ParentId.HasValue && nodes.TryGetValue(c.ParentId.Value, out var parent))
            {
                var parentChildren = parent["children"] as JsonArray ?? new JsonArray();
                parent["children"] = parentChildren;
                parentChildren.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }

        return new JsonObject { ["result"] = roots };
    }

    public (int Scanned, int Upserted, int Deleted) NormalizeTypeAttributeMapping()
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();

        var rows = new List<(long CategoryId, long TypeId, long AttributeId, string Name, string? NameZh, bool IsRequired, bool IsCollection, bool IsDictionary)>();
        using (var scan = connection.CreateCommand())
        {
            scan.Transaction = tx;
            scan.CommandText =
                """
                SELECT CategoryId, TypeId, AttributeId, Name, NameZh, IsRequired, IsCollection, IsDictionary
                FROM OzonCategoryAttributes
                WHERE TypeId > 0;
                """;
            using var reader = scan.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    !reader.IsDBNull(5) && reader.GetInt64(5) != 0,
                    !reader.IsDBNull(6) && reader.GetInt64(6) != 0,
                    !reader.IsDBNull(7) && reader.GetInt64(7) != 0));
            }
        }

        var typeCategoryMap = new Dictionary<long, long>();
        using (var mapCmd = connection.CreateCommand())
        {
            mapCmd.Transaction = tx;
            mapCmd.CommandText = "SELECT TypeId, CategoryId FROM OzonTypeNodes;";
            using var reader = mapCmd.ExecuteReader();
            while (reader.Read())
            {
                var typeId = reader.GetInt64(0);
                var categoryId = reader.GetInt64(1);
                if (typeId > 0 && categoryId > 0 && !typeCategoryMap.ContainsKey(typeId))
                {
                    typeCategoryMap[typeId] = categoryId;
                }
            }
        }

        var normalized = rows
            .Where(x => x.TypeId > 0 && x.AttributeId > 0)
            .GroupBy(x => (x.TypeId, x.AttributeId))
            .Select(g =>
            {
                var first = g.First();
                var mappedCategory = typeCategoryMap.TryGetValue(first.TypeId, out var cid)
                    ? cid
                    : g.Select(x => x.CategoryId).FirstOrDefault(x => x > 0);
                if (mappedCategory <= 0) mappedCategory = first.CategoryId > 0 ? first.CategoryId : 0;
                var zh = g.Select(x => x.NameZh).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                return (
                    CategoryId: mappedCategory,
                    TypeId: first.TypeId,
                    AttributeId: first.AttributeId,
                    Name: first.Name,
                    NameZh: zh,
                    IsRequired: g.Any(x => x.IsRequired),
                    IsCollection: g.Any(x => x.IsCollection),
                    IsDictionary: g.Any(x => x.IsDictionary));
            })
            .ToList();

        var deleted = 0;
        using (var del = connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM OzonCategoryAttributes WHERE TypeId > 0;";
            deleted = del.ExecuteNonQuery();
        }

        var upserted = 0;
        using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = tx;
            upsert.CommandText =
                """
                INSERT INTO OzonCategoryAttributes (CategoryId, TypeId, AttributeId, Name, NameZh, IsRequired, IsCollection, IsDictionary, UpdatedAt)
                VALUES ($categoryId, $typeId, $attributeId, $name, $nameZh, $isRequired, $isCollection, $isDictionary, $updatedAt)
                ON CONFLICT(CategoryId, TypeId, AttributeId) DO UPDATE SET
                    Name = excluded.Name,
                    NameZh = CASE
                        WHEN OzonCategoryAttributes.NameZh IS NULL OR LENGTH(TRIM(OzonCategoryAttributes.NameZh)) = 0 OR OzonCategoryAttributes.NameZh = OzonCategoryAttributes.Name
                        THEN excluded.NameZh
                        ELSE OzonCategoryAttributes.NameZh
                    END,
                    IsRequired = excluded.IsRequired,
                    IsCollection = excluded.IsCollection,
                    IsDictionary = excluded.IsDictionary,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            var pCategory = upsert.CreateParameter(); pCategory.ParameterName = "$categoryId"; upsert.Parameters.Add(pCategory);
            var pType = upsert.CreateParameter(); pType.ParameterName = "$typeId"; upsert.Parameters.Add(pType);
            var pAttr = upsert.CreateParameter(); pAttr.ParameterName = "$attributeId"; upsert.Parameters.Add(pAttr);
            var pName = upsert.CreateParameter(); pName.ParameterName = "$name"; upsert.Parameters.Add(pName);
            var pNameZh = upsert.CreateParameter(); pNameZh.ParameterName = "$nameZh"; upsert.Parameters.Add(pNameZh);
            var pReq = upsert.CreateParameter(); pReq.ParameterName = "$isRequired"; upsert.Parameters.Add(pReq);
            var pCol = upsert.CreateParameter(); pCol.ParameterName = "$isCollection"; upsert.Parameters.Add(pCol);
            var pDict = upsert.CreateParameter(); pDict.ParameterName = "$isDictionary"; upsert.Parameters.Add(pDict);
            var pUpdated = upsert.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; upsert.Parameters.Add(pUpdated);

            var now = DateTimeOffset.UtcNow.ToString("O");
            foreach (var row in normalized)
            {
                pCategory.Value = row.CategoryId;
                pType.Value = row.TypeId;
                pAttr.Value = row.AttributeId;
                pName.Value = row.Name;
                pNameZh.Value = string.IsNullOrWhiteSpace(row.NameZh) ? DBNull.Value : row.NameZh!.Trim();
                pReq.Value = row.IsRequired ? 1 : 0;
                pCol.Value = row.IsCollection ? 1 : 0;
                pDict.Value = row.IsDictionary ? 1 : 0;
                pUpdated.Value = now;
                upsert.ExecuteNonQuery();
                upserted++;
            }
        }

        tx.Commit();
        return (rows.Count, upserted, deleted);
    }

    public void ResetCatalogWarehouseData(bool clearLegacy)
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            DELETE FROM category_attribute_values;
            DELETE FROM attribute_values;
            DELETE FROM category_attributes;
            DELETE FROM attributes;
            DELETE FROM categories;
            DELETE FROM sync_checkpoints;
            """;
        command.ExecuteNonQuery();

        if (clearLegacy)
        {
            using var legacy = connection.CreateCommand();
            legacy.Transaction = tx;
            legacy.CommandText =
                """
                DELETE FROM OzonAttributeValues;
                DELETE FROM OzonCategoryAttributes;
                DELETE FROM OzonTypeNodes;
                DELETE FROM OzonCategoryNodes;
                DELETE FROM LocalCacheDocuments;
                """;
            legacy.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void ResetCatalogWarehouseValueSyncPhase()
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();

        using (var clearValues = connection.CreateCommand())
        {
            clearValues.Transaction = tx;
            clearValues.CommandText =
                """
                DELETE FROM category_attribute_values;
                DELETE FROM attribute_values;
                DELETE FROM attribute_value_fetch_stats;
                """;
            clearValues.ExecuteNonQuery();
        }

        using (var resetCheckpoints = connection.CreateCommand())
        {
            resetCheckpoints.Transaction = tx;
            resetCheckpoints.CommandText =
                """
                UPDATE sync_checkpoints
                SET ValuesDone = 0,
                    LastError = NULL,
                    UpdatedAt = $updatedAt
                WHERE AttributesDone = 1;
                """;
            resetCheckpoints.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            resetCheckpoints.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void UpsertCategoryTreeWarehouse(
        IReadOnlyList<(long CategoryId, long? ParentCategoryId, string Name, string? NameZh, bool Disabled, string Path)> categories,
        IReadOnlyList<(long TypeId, long CategoryId, string Name, string? NameZh, bool Disabled, string Path)> types)
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();

        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "DELETE FROM categories WHERE TypeId IS NULL;";
            clear.ExecuteNonQuery();
            clear.CommandText = "DELETE FROM categories WHERE TypeId IS NOT NULL;";
            clear.ExecuteNonQuery();
        }

        using (var cat = connection.CreateCommand())
        {
            cat.Transaction = tx;
            cat.CommandText =
                """
                INSERT INTO categories (CategoryId, ParentCategoryId, TypeId, Name, NameZh, Path, IsLeaf, IsDisabled, UpdatedAt)
                VALUES ($categoryId, $parentCategoryId, NULL, $name, $nameZh, $path, 0, $disabled, $updatedAt)
                ON CONFLICT(CategoryId, TypeId) DO UPDATE SET
                    ParentCategoryId = excluded.ParentCategoryId,
                    Name = excluded.Name,
                    NameZh = CASE
                        WHEN categories.NameZh IS NULL OR LENGTH(TRIM(categories.NameZh)) = 0 THEN excluded.NameZh
                        ELSE categories.NameZh
                    END,
                    Path = excluded.Path,
                    IsLeaf = 0,
                    IsDisabled = excluded.IsDisabled,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            var pCid = cat.CreateParameter(); pCid.ParameterName = "$categoryId"; cat.Parameters.Add(pCid);
            var pParent = cat.CreateParameter(); pParent.ParameterName = "$parentCategoryId"; cat.Parameters.Add(pParent);
            var pName = cat.CreateParameter(); pName.ParameterName = "$name"; cat.Parameters.Add(pName);
            var pNameZh = cat.CreateParameter(); pNameZh.ParameterName = "$nameZh"; cat.Parameters.Add(pNameZh);
            var pPath = cat.CreateParameter(); pPath.ParameterName = "$path"; cat.Parameters.Add(pPath);
            var pDisabled = cat.CreateParameter(); pDisabled.ParameterName = "$disabled"; cat.Parameters.Add(pDisabled);
            var pUpdated = cat.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; cat.Parameters.Add(pUpdated);

            var now = DateTimeOffset.UtcNow.ToString("O");
            foreach (var row in categories)
            {
                pCid.Value = row.CategoryId;
                pParent.Value = row.ParentCategoryId.HasValue ? row.ParentCategoryId.Value : DBNull.Value;
                pName.Value = row.Name;
                pNameZh.Value = string.IsNullOrWhiteSpace(row.NameZh) ? DBNull.Value : row.NameZh!.Trim();
                pPath.Value = string.IsNullOrWhiteSpace(row.Path) ? DBNull.Value : row.Path.Trim();
                pDisabled.Value = row.Disabled ? 1 : 0;
                pUpdated.Value = now;
                cat.ExecuteNonQuery();
            }
        }

        using (var t = connection.CreateCommand())
        {
            t.Transaction = tx;
            t.CommandText =
                """
                INSERT INTO categories (CategoryId, ParentCategoryId, TypeId, Name, NameZh, Path, IsLeaf, IsDisabled, UpdatedAt)
                VALUES ($categoryId, $parentCategoryId, $typeId, $name, $nameZh, $path, 1, $disabled, $updatedAt)
                ON CONFLICT(CategoryId, TypeId) DO UPDATE SET
                    ParentCategoryId = excluded.ParentCategoryId,
                    Name = excluded.Name,
                    NameZh = CASE
                        WHEN categories.NameZh IS NULL OR LENGTH(TRIM(categories.NameZh)) = 0 THEN excluded.NameZh
                        ELSE categories.NameZh
                    END,
                    Path = excluded.Path,
                    IsLeaf = 1,
                    IsDisabled = excluded.IsDisabled,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            var pType = t.CreateParameter(); pType.ParameterName = "$typeId"; t.Parameters.Add(pType);
            var pCid = t.CreateParameter(); pCid.ParameterName = "$categoryId"; t.Parameters.Add(pCid);
            var pParent = t.CreateParameter(); pParent.ParameterName = "$parentCategoryId"; t.Parameters.Add(pParent);
            var pName = t.CreateParameter(); pName.ParameterName = "$name"; t.Parameters.Add(pName);
            var pNameZh = t.CreateParameter(); pNameZh.ParameterName = "$nameZh"; t.Parameters.Add(pNameZh);
            var pPath = t.CreateParameter(); pPath.ParameterName = "$path"; t.Parameters.Add(pPath);
            var pDisabled = t.CreateParameter(); pDisabled.ParameterName = "$disabled"; t.Parameters.Add(pDisabled);
            var pUpdated = t.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; t.Parameters.Add(pUpdated);

            var now = DateTimeOffset.UtcNow.ToString("O");
            foreach (var row in types)
            {
                pType.Value = row.TypeId;
                pCid.Value = row.CategoryId;
                pParent.Value = row.CategoryId;
                pName.Value = row.Name;
                pNameZh.Value = string.IsNullOrWhiteSpace(row.NameZh) ? DBNull.Value : row.NameZh!.Trim();
                pPath.Value = string.IsNullOrWhiteSpace(row.Path) ? DBNull.Value : row.Path.Trim();
                pDisabled.Value = row.Disabled ? 1 : 0;
                pUpdated.Value = now;
                t.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public List<(long TypeId, long CategoryId, string Path, string Name)> GetLeafTypesForWarehouseSync(bool onlyPending)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = onlyPending
            ? """
              SELECT c.TypeId, c.CategoryId, COALESCE(c.Path, ''), c.Name
              FROM categories c
              LEFT JOIN sync_checkpoints s ON s.TypeId = c.TypeId
              WHERE c.IsLeaf = 1
                AND c.TypeId IS NOT NULL
                AND (s.TypeId IS NULL OR s.AttributesDone = 0 OR s.ValuesDone = 0)
              ORDER BY c.TypeId ASC;
              """
            : """
              SELECT c.TypeId, c.CategoryId, COALESCE(c.Path, ''), c.Name
              FROM categories c
              WHERE c.IsLeaf = 1
                AND c.TypeId IS NOT NULL
              ORDER BY c.TypeId ASC;
              """;
        using var reader = command.ExecuteReader();
        var rows = new List<(long TypeId, long CategoryId, string Path, string Name)>();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? string.Empty : reader.GetString(2), reader.IsDBNull(3) ? string.Empty : reader.GetString(3)));
        }
        return rows;
    }

    public (long TypeId, long CategoryId, string Path, string Name)? GetFirstLeafTypeForWarehouseSync()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT c.TypeId, c.CategoryId, COALESCE(c.Path, ''), c.Name
            FROM categories c
            WHERE c.IsLeaf = 1
              AND c.TypeId IS NOT NULL
            ORDER BY c.TypeId ASC
            LIMIT 1;
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return (
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
            reader.IsDBNull(3) ? string.Empty : reader.GetString(3));
    }

    public List<(long TypeId, long CategoryId, string Name, string? NameZh, string Path)> ListLeafTypeCatalog()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT TypeId,
                   CategoryId,
                   Name,
                   NameZh,
                   COALESCE(Path, '')
            FROM categories
            WHERE IsLeaf = 1
              AND TypeId IS NOT NULL
            ORDER BY TypeId ASC;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<(long TypeId, long CategoryId, string Name, string? NameZh, string Path)>();
        while (reader.Read())
        {
            rows.Add((
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? string.Empty : reader.GetString(4)));
        }
        return rows;
    }

    public (long TypeId, long CategoryId, string Name, string? NameZh, string Path)? GetLeafTypeCatalogEntry(long typeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT TypeId,
                   CategoryId,
                   Name,
                   NameZh,
                   COALESCE(Path, '')
            FROM categories
            WHERE IsLeaf = 1
              AND TypeId = $typeId
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$typeId", typeId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return (
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? string.Empty : reader.GetString(4));
    }

    public bool HasTypeAttributeMappings(long typeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM category_attributes WHERE TypeId = $typeId LIMIT 1;";
        command.Parameters.AddWithValue("$typeId", typeId);
        return command.ExecuteScalar() is not null;
    }

    public List<(long TypeId, long CategoryId, string Path, string Name)> GetLeafTypesForAttributeSyncPending()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT c.TypeId, c.CategoryId, COALESCE(c.Path, ''), c.Name
            FROM categories c
            LEFT JOIN sync_checkpoints s ON s.TypeId = c.TypeId
            WHERE c.IsLeaf = 1
              AND c.TypeId IS NOT NULL
              AND (s.TypeId IS NULL OR s.AttributesDone = 0)
            ORDER BY c.TypeId ASC;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<(long TypeId, long CategoryId, string Path, string Name)>();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? string.Empty : reader.GetString(2), reader.IsDBNull(3) ? string.Empty : reader.GetString(3)));
        }
        return rows;
    }

    public List<(long TypeId, long CategoryId, string Path, string Name)> GetLeafTypesForValueSyncPending()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT c.TypeId, c.CategoryId, COALESCE(c.Path, ''), c.Name
            FROM categories c
            LEFT JOIN sync_checkpoints s ON s.TypeId = c.TypeId
            WHERE c.IsLeaf = 1
              AND c.TypeId IS NOT NULL
              AND s.TypeId IS NOT NULL
              AND s.AttributesDone = 1
              AND s.ValuesDone = 0
            ORDER BY c.TypeId ASC;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<(long TypeId, long CategoryId, string Path, string Name)>();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? string.Empty : reader.GetString(2), reader.IsDBNull(3) ? string.Empty : reader.GetString(3)));
        }
        return rows;
    }

    public void UpsertAttributesAndRelations(long typeId, IReadOnlyList<(long AttributeId, string Name, string? NameZh, bool IsRequired, bool IsCollection, bool IsDictionary)> attrs)
    {
        if (typeId <= 0 || attrs.Count == 0) return;
        var deduped = attrs
            .Where(x => x.AttributeId > 0)
            .GroupBy(x => x.AttributeId)
            .Select(g =>
            {
                var first = g.First();
                var zh = g.Select(x => x.NameZh).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                return (
                    AttributeId: first.AttributeId,
                    Name: first.Name,
                    NameZh: zh,
                    IsRequired: g.Any(x => x.IsRequired),
                    IsCollection: g.Any(x => x.IsCollection),
                    IsDictionary: g.Any(x => x.IsDictionary));
            })
            .ToList();
        if (deduped.Count == 0) return;

        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToString("O");

        using (var attr = connection.CreateCommand())
        {
            attr.Transaction = tx;
            attr.CommandText =
                """
                INSERT INTO attributes (AttributeId, Name, NameZh, IsDictionary, IsCollection, DataType, UpdatedAt)
                VALUES ($attributeId, $name, $nameZh, $isDictionary, $isCollection, NULL, $updatedAt)
                ON CONFLICT(AttributeId) DO UPDATE SET
                    Name = excluded.Name,
                    NameZh = CASE
                        WHEN attributes.NameZh IS NULL OR LENGTH(TRIM(attributes.NameZh)) = 0 THEN excluded.NameZh
                        ELSE attributes.NameZh
                    END,
                    IsDictionary = excluded.IsDictionary,
                    IsCollection = excluded.IsCollection,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            var pId = attr.CreateParameter(); pId.ParameterName = "$attributeId"; attr.Parameters.Add(pId);
            var pName = attr.CreateParameter(); pName.ParameterName = "$name"; attr.Parameters.Add(pName);
            var pZh = attr.CreateParameter(); pZh.ParameterName = "$nameZh"; attr.Parameters.Add(pZh);
            var pDict = attr.CreateParameter(); pDict.ParameterName = "$isDictionary"; attr.Parameters.Add(pDict);
            var pCol = attr.CreateParameter(); pCol.ParameterName = "$isCollection"; attr.Parameters.Add(pCol);
            var pUpdated = attr.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; attr.Parameters.Add(pUpdated);

            foreach (var row in deduped)
            {
                pId.Value = row.AttributeId;
                pName.Value = row.Name;
                pZh.Value = string.IsNullOrWhiteSpace(row.NameZh) ? DBNull.Value : row.NameZh!.Trim();
                pDict.Value = row.IsDictionary ? 1 : 0;
                pCol.Value = row.IsCollection ? 1 : 0;
                pUpdated.Value = now;
                attr.ExecuteNonQuery();
            }
        }

        using (var rel = connection.CreateCommand())
        {
            rel.Transaction = tx;
            rel.CommandText =
                """
                INSERT INTO category_attributes (TypeId, AttributeId, IsRequired, SyncedAt, UpdatedAt)
                VALUES ($typeId, $attributeId, $isRequired, $syncedAt, $updatedAt)
                ON CONFLICT(TypeId, AttributeId) DO UPDATE SET
                    IsRequired = excluded.IsRequired,
                    SyncedAt = excluded.SyncedAt,
                    UpdatedAt = excluded.UpdatedAt;
                """;
            var pType = rel.CreateParameter(); pType.ParameterName = "$typeId"; rel.Parameters.Add(pType);
            var pAttr = rel.CreateParameter(); pAttr.ParameterName = "$attributeId"; rel.Parameters.Add(pAttr);
            var pReq = rel.CreateParameter(); pReq.ParameterName = "$isRequired"; rel.Parameters.Add(pReq);
            var pSynced = rel.CreateParameter(); pSynced.ParameterName = "$syncedAt"; rel.Parameters.Add(pSynced);
            var pUpdated = rel.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; rel.Parameters.Add(pUpdated);

            foreach (var row in deduped)
            {
                pType.Value = typeId;
                pAttr.Value = row.AttributeId;
                pReq.Value = row.IsRequired ? 1 : 0;
                pSynced.Value = now;
                pUpdated.Value = now;
                rel.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public List<(long AttributeId, string Name, bool IsDictionary, bool IsCollection)> GetDictionaryLikeAttributesByType(long typeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT ca.AttributeId, a.Name, a.IsDictionary, a.IsCollection
            FROM category_attributes ca
            JOIN attributes a ON a.AttributeId = ca.AttributeId
            WHERE ca.TypeId = $typeId
              AND (a.IsDictionary = 1 OR a.IsCollection = 1)
            ORDER BY ca.AttributeId ASC;
            """;
        command.Parameters.AddWithValue("$typeId", typeId);
        using var reader = command.ExecuteReader();
        var rows = new List<(long AttributeId, string Name, bool IsDictionary, bool IsCollection)>();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.IsDBNull(1) ? string.Empty : reader.GetString(1), !reader.IsDBNull(2) && reader.GetInt64(2) != 0, !reader.IsDBNull(3) && reader.GetInt64(3) != 0));
        }
        return rows;
    }

    public void UpsertAttributeValuesPool(long attributeId, IReadOnlyList<(long ValueId, string Value, string? NameZh)> values)
    {
        if (attributeId <= 0 || values.Count == 0) return;
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            """
            INSERT INTO attribute_values (AttributeId, ValueId, Value, NameZh, UpdatedAt)
            VALUES ($attributeId, $valueId, $value, $nameZh, $updatedAt)
            ON CONFLICT(AttributeId, ValueId) DO UPDATE SET
                Value = excluded.Value,
                NameZh = CASE
                    WHEN attribute_values.NameZh IS NULL OR LENGTH(TRIM(attribute_values.NameZh)) = 0 THEN excluded.NameZh
                    ELSE attribute_values.NameZh
                END,
                UpdatedAt = excluded.UpdatedAt;
            """;
        var pAttr = command.CreateParameter(); pAttr.ParameterName = "$attributeId"; command.Parameters.Add(pAttr);
        var pId = command.CreateParameter(); pId.ParameterName = "$valueId"; command.Parameters.Add(pId);
        var pValue = command.CreateParameter(); pValue.ParameterName = "$value"; command.Parameters.Add(pValue);
        var pZh = command.CreateParameter(); pZh.ParameterName = "$nameZh"; command.Parameters.Add(pZh);
        var pUpdated = command.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; command.Parameters.Add(pUpdated);
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var row in values.Where(x => x.ValueId > 0 && !string.IsNullOrWhiteSpace(x.Value)))
        {
            pAttr.Value = attributeId;
            pId.Value = row.ValueId;
            pValue.Value = row.Value.Trim();
            pZh.Value = string.IsNullOrWhiteSpace(row.NameZh) ? DBNull.Value : row.NameZh!.Trim();
            pUpdated.Value = now;
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void ReplaceCategoryAttributeValueLimits(long typeId, long attributeId, IReadOnlyCollection<long> valueIds)
    {
        using var connection = _database.OpenConnection();
        using var tx = connection.BeginTransaction();
        using (var del = connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM category_attribute_values WHERE TypeId = $typeId AND AttributeId = $attributeId;";
            del.Parameters.AddWithValue("$typeId", typeId);
            del.Parameters.AddWithValue("$attributeId", attributeId);
            del.ExecuteNonQuery();
        }
        if (valueIds.Count > 0)
        {
            using var ins = connection.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText =
                """
                INSERT INTO category_attribute_values (TypeId, AttributeId, ValueId, UpdatedAt)
                VALUES ($typeId, $attributeId, $valueId, $updatedAt)
                ON CONFLICT(TypeId, AttributeId, ValueId) DO UPDATE SET
                    UpdatedAt = excluded.UpdatedAt;
                """;
            var pType = ins.CreateParameter(); pType.ParameterName = "$typeId"; ins.Parameters.Add(pType);
            var pAttr = ins.CreateParameter(); pAttr.ParameterName = "$attributeId"; ins.Parameters.Add(pAttr);
            var pValueId = ins.CreateParameter(); pValueId.ParameterName = "$valueId"; ins.Parameters.Add(pValueId);
            var pUpdated = ins.CreateParameter(); pUpdated.ParameterName = "$updatedAt"; ins.Parameters.Add(pUpdated);
            var now = DateTimeOffset.UtcNow.ToString("O");
            foreach (var valueId in valueIds.Where(x => x > 0))
            {
                pType.Value = typeId;
                pAttr.Value = attributeId;
                pValueId.Value = valueId;
                pUpdated.Value = now;
                ins.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    public bool HasCategorySpecificValueLimits(long attributeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM category_attribute_values WHERE AttributeId = $attributeId LIMIT 1;";
        command.Parameters.AddWithValue("$attributeId", attributeId);
        return command.ExecuteScalar() is not null;
    }

    public void MarkTypeSyncCheckpoint(long typeId, bool attributesDone, bool valuesDone, string? lastError = null)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO sync_checkpoints (TypeId, AttributesDone, ValuesDone, LastError, UpdatedAt)
            VALUES ($typeId, $attributesDone, $valuesDone, $lastError, $updatedAt)
            ON CONFLICT(TypeId) DO UPDATE SET
                AttributesDone = excluded.AttributesDone,
                ValuesDone = excluded.ValuesDone,
                LastError = excluded.LastError,
                UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$typeId", typeId);
        command.Parameters.AddWithValue("$attributesDone", attributesDone ? 1 : 0);
        command.Parameters.AddWithValue("$valuesDone", valuesDone ? 1 : 0);
        command.Parameters.AddWithValue("$lastError", string.IsNullOrWhiteSpace(lastError) ? DBNull.Value : lastError.Trim());
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public List<Dictionary<string, object?>> GetTypeAttributesWithValues(long typeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT ca.AttributeId,
                   COALESCE(a.Name, '') AS Name,
                   a.NameZh,
                   ca.IsRequired,
                   a.IsCollection,
                   a.IsDictionary
            FROM category_attributes ca
            JOIN attributes a ON a.AttributeId = ca.AttributeId
            WHERE ca.TypeId = $typeId
            ORDER BY ca.IsRequired DESC, a.Name ASC;
            """;
        command.Parameters.AddWithValue("$typeId", typeId);
        using var reader = command.ExecuteReader();
        var list = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var attrId = reader.GetInt64(0);
            var values = GetTypeAttributeValues(typeId, attrId);
            list.Add(new Dictionary<string, object?>
            {
                ["id"] = attrId,
                ["name"] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                ["nameZh"] = reader.IsDBNull(2) ? null : reader.GetString(2),
                ["isRequired"] = !reader.IsDBNull(3) && reader.GetInt64(3) != 0,
                ["isCollection"] = !reader.IsDBNull(4) && reader.GetInt64(4) != 0,
                ["isDictionary"] = !reader.IsDBNull(5) && reader.GetInt64(5) != 0,
                ["values"] = values
            });
        }
        return list;
    }

    public List<object> GetTypeAttributeValues(long typeId, long attributeId)
    {
        using var connection = _database.OpenConnection();
        using var limitCommand = connection.CreateCommand();
        limitCommand.CommandText =
            """
            SELECT av.ValueId, av.Value, COALESCE(av.NameZh, '')
            FROM category_attribute_values cav
            JOIN attribute_values av
              ON av.AttributeId = cav.AttributeId
             AND av.ValueId = cav.ValueId
            WHERE cav.TypeId = $typeId
              AND cav.AttributeId = $attributeId
            ORDER BY av.Value ASC;
            """;
        limitCommand.Parameters.AddWithValue("$typeId", typeId);
        limitCommand.Parameters.AddWithValue("$attributeId", attributeId);
        using var limitReader = limitCommand.ExecuteReader();
        var values = new List<object>();
        while (limitReader.Read())
        {
            values.Add(new { id = limitReader.GetInt64(0), value = limitReader.IsDBNull(1) ? string.Empty : limitReader.GetString(1), zh = limitReader.IsDBNull(2) ? string.Empty : limitReader.GetString(2) });
        }
        return values;
    }

    public void UpsertDraftTypeFeedback(
        string draftId,
        long categoryId,
        long typeId,
        string? title,
        string? description,
        string? tags,
        string? categoryPath)
    {
        if (string.IsNullOrWhiteSpace(draftId) || categoryId <= 0 || typeId <= 0) return;

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO draft_type_feedback (
                DraftId, CategoryId, TypeId, Title, Description, Tags, CategoryPath, UpdatedAt)
            VALUES (
                $draftId, $categoryId, $typeId, $title, $description, $tags, $categoryPath, $updatedAt)
            ON CONFLICT(DraftId) DO UPDATE SET
                CategoryId = excluded.CategoryId,
                TypeId = excluded.TypeId,
                Title = excluded.Title,
                Description = excluded.Description,
                Tags = excluded.Tags,
                CategoryPath = excluded.CategoryPath,
                UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$draftId", draftId.Trim());
        command.Parameters.AddWithValue("$categoryId", categoryId);
        command.Parameters.AddWithValue("$typeId", typeId);
        command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(title) ? DBNull.Value : title.Trim());
        command.Parameters.AddWithValue("$description", string.IsNullOrWhiteSpace(description) ? DBNull.Value : description.Trim());
        command.Parameters.AddWithValue("$tags", string.IsNullOrWhiteSpace(tags) ? DBNull.Value : tags.Trim());
        command.Parameters.AddWithValue("$categoryPath", string.IsNullOrWhiteSpace(categoryPath) ? DBNull.Value : categoryPath.Trim());
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public List<(long TypeId, long CategoryId, string Title, string Description, string Tags, string CategoryPath)> ListDraftTypeFeedback()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT TypeId,
                   CategoryId,
                   COALESCE(Title, ''),
                   COALESCE(Description, ''),
                   COALESCE(Tags, ''),
                   COALESCE(CategoryPath, '')
            FROM draft_type_feedback
            ORDER BY datetime(UpdatedAt) DESC;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<(long TypeId, long CategoryId, string Title, string Description, string Tags, string CategoryPath)>();
        while (reader.Read())
        {
            rows.Add((
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                reader.IsDBNull(5) ? string.Empty : reader.GetString(5)));
        }
        return rows;
    }

    public List<long> GetAttributeIdsWithCategoryLimits()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT AttributeId FROM category_attribute_values ORDER BY AttributeId ASC;";
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }
        return ids;
    }

    public List<(long TypeId, HashSet<long> ValueIds)> GetTypeValueSetsByAttribute(long attributeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT TypeId, ValueId
            FROM category_attribute_values
            WHERE AttributeId = $attributeId
            ORDER BY TypeId ASC;
            """;
        command.Parameters.AddWithValue("$attributeId", attributeId);
        using var reader = command.ExecuteReader();
        var map = new Dictionary<long, HashSet<long>>();
        while (reader.Read())
        {
            var typeId = reader.GetInt64(0);
            var valueId = reader.GetInt64(1);
            if (!map.TryGetValue(typeId, out var set))
            {
                set = new HashSet<long>();
                map[typeId] = set;
            }
            set.Add(valueId);
        }
        return map.Select(x => (x.Key, x.Value)).ToList();
    }

    public List<long> GetTypeIdsByAttribute(long attributeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT DISTINCT TypeId
            FROM category_attributes
            WHERE AttributeId = $attributeId
            ORDER BY TypeId ASC;
            """;
        command.Parameters.AddWithValue("$attributeId", attributeId);
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }
        return ids;
    }

    public void ClearCategoryValueLimitsForAttribute(long attributeId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM category_attribute_values WHERE AttributeId = $attributeId;";
        command.Parameters.AddWithValue("$attributeId", attributeId);
        command.ExecuteNonQuery();
    }

    public string GetWarehouseValuesWatermark()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT COALESCE(MAX(ts), '')
            FROM (
                SELECT UpdatedAt AS ts FROM attribute_values
                UNION ALL
                SELECT UpdatedAt AS ts FROM category_attribute_values
            );
            """;
        var scalar = command.ExecuteScalar();
        return scalar is null or DBNull ? string.Empty : Convert.ToString(scalar) ?? string.Empty;
    }

    public Dictionary<string, object?> GetWarehouseStats()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT
                (SELECT COUNT(DISTINCT TypeId) FROM categories WHERE IsLeaf = 1 AND TypeId IS NOT NULL),
                (SELECT COUNT(*) FROM sync_checkpoints),
                (SELECT COUNT(*) FROM sync_checkpoints WHERE AttributesDone = 1),
                (SELECT COUNT(*) FROM sync_checkpoints WHERE ValuesDone = 1),
                (SELECT COUNT(*) FROM sync_checkpoints WHERE LastError IS NOT NULL AND LENGTH(TRIM(LastError)) > 0),
                (SELECT COUNT(*) FROM attributes),
                (SELECT COUNT(*) FROM category_attributes),
                (SELECT COUNT(*) FROM attribute_values),
                (SELECT COUNT(*) FROM category_attribute_values),
                (SELECT COUNT(*) FROM attribute_value_fetch_stats WHERE SuccessCount > 0),
                (SELECT COUNT(*) FROM attribute_value_fetch_stats WHERE NotFoundCount > 0),
                (SELECT COUNT(*) FROM attribute_value_fetch_stats WHERE EmptyCount > 0),
                (SELECT COUNT(*) FROM LocalTranslations WHERE Zh IS NOT NULL AND LENGTH(TRIM(Zh)) > 0),
                (SELECT COUNT(*) FROM attribute_name_zh_map WHERE NameZh IS NOT NULL AND LENGTH(TRIM(NameZh)) > 0),
                (SELECT COUNT(*) FROM categories WHERE NameZh IS NOT NULL AND LENGTH(TRIM(NameZh)) > 0),
                (SELECT COUNT(*) FROM categories),
                (SELECT COUNT(*) FROM attributes WHERE NameZh IS NOT NULL AND LENGTH(TRIM(NameZh)) > 0),
                (SELECT COUNT(*) FROM attributes),
                (SELECT COUNT(*) FROM attribute_values WHERE NameZh IS NOT NULL AND LENGTH(TRIM(NameZh)) > 0),
                (SELECT COUNT(*) FROM attribute_values);
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return new Dictionary<string, object?>();
        }

        return new Dictionary<string, object?>
        {
            ["leafTypes"] = reader.GetInt64(0),
            ["checkpoints"] = reader.GetInt64(1),
            ["attributesDone"] = reader.GetInt64(2),
            ["valuesDone"] = reader.GetInt64(3),
            ["errors"] = reader.GetInt64(4),
            ["attributes"] = reader.GetInt64(5),
            ["typeAttributeMappings"] = reader.GetInt64(6),
            ["attributeValues"] = reader.GetInt64(7),
            ["categoryAttributeValues"] = reader.GetInt64(8),
            ["valueFetchSuccessAttrs"] = reader.GetInt64(9),
            ["valueFetchNotFoundAttrs"] = reader.GetInt64(10),
            ["valueFetchEmptyAttrs"] = reader.GetInt64(11),
            ["translationTerms"] = reader.GetInt64(12),
            ["attributeZhMap"] = reader.GetInt64(13),
            ["categoryZh"] = reader.GetInt64(14),
            ["categoryTotal"] = reader.GetInt64(15),
            ["attributeZh"] = reader.GetInt64(16),
            ["attributeTotal"] = reader.GetInt64(17),
            ["attributeValueZh"] = reader.GetInt64(18),
            ["attributeValueTotal"] = reader.GetInt64(19)
        };
    }

    public void RecordAttributeValueFetchStat(long attributeId, long? categoryId, long? typeId, string status)
    {
        if (attributeId <= 0 || string.IsNullOrWhiteSpace(status)) return;

        var normalized = status.Trim().ToLowerInvariant();
        var success = normalized == "success" ? 1 : 0;
        var empty = normalized == "empty" ? 1 : 0;
        var notFound = normalized == "not_found" ? 1 : 0;
        var error = normalized == "error" ? 1 : 0;

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO attribute_value_fetch_stats (
                AttributeId, SuccessCount, EmptyCount, NotFoundCount, ErrorCount,
                LastCategoryId, LastTypeId, LastStatus, UpdatedAt)
            VALUES (
                $attributeId, $success, $empty, $notFound, $error,
                $categoryId, $typeId, $lastStatus, $updatedAt)
            ON CONFLICT(AttributeId) DO UPDATE SET
                SuccessCount = attribute_value_fetch_stats.SuccessCount + excluded.SuccessCount,
                EmptyCount = attribute_value_fetch_stats.EmptyCount + excluded.EmptyCount,
                NotFoundCount = attribute_value_fetch_stats.NotFoundCount + excluded.NotFoundCount,
                ErrorCount = attribute_value_fetch_stats.ErrorCount + excluded.ErrorCount,
                LastCategoryId = excluded.LastCategoryId,
                LastTypeId = excluded.LastTypeId,
                LastStatus = excluded.LastStatus,
                UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$attributeId", attributeId);
        command.Parameters.AddWithValue("$success", success);
        command.Parameters.AddWithValue("$empty", empty);
        command.Parameters.AddWithValue("$notFound", notFound);
        command.Parameters.AddWithValue("$error", error);
        command.Parameters.AddWithValue("$categoryId", categoryId.HasValue && categoryId.Value > 0 ? categoryId.Value : DBNull.Value);
        command.Parameters.AddWithValue("$typeId", typeId.HasValue && typeId.Value > 0 ? typeId.Value : DBNull.Value);
        command.Parameters.AddWithValue("$lastStatus", normalized);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public bool IsAttributeValueCandidateSuppressed(long attributeId)
    {
        if (attributeId <= 0) return false;

        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT SuccessCount, EmptyCount, NotFoundCount
            FROM attribute_value_fetch_stats
            WHERE AttributeId = $attributeId
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$attributeId", attributeId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return false;
        }

        var success = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
        var empty = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
        var notFound = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
        return success == 0 && (notFound >= 2 || empty >= 5);
    }

    private static bool HasChineseText(string? text)
    {
        var value = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        return value.Length > 0 && ChineseTextRegex.IsMatch(value);
    }

    private static bool IsDirtyAttributeZhText(string? text)
    {
        var value = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        return value.Length > 0 && !HasChineseText(value);
    }

    private static void CreateTempDirtyAttributeIdTable(SqliteConnection connection, SqliteTransaction tx, string tableName, IReadOnlyCollection<long> ids)
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                $"""
                CREATE TEMP TABLE IF NOT EXISTS {tableName} (
                    AttributeId INTEGER PRIMARY KEY
                );
                DELETE FROM {tableName};
                """;
            command.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = $"INSERT OR IGNORE INTO {tableName} (AttributeId) VALUES ($attributeId);";
        var parameter = insert.CreateParameter();
        parameter.ParameterName = "$attributeId";
        insert.Parameters.Add(parameter);
        foreach (var id in ids)
        {
            if (id <= 0) continue;
            parameter.Value = id;
            insert.ExecuteNonQuery();
        }
    }

    private static void CreateTempDirtySourceTable(SqliteConnection connection, SqliteTransaction tx, string tableName, IReadOnlyCollection<string> sources)
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                $"""
                CREATE TEMP TABLE IF NOT EXISTS {tableName} (
                    Source TEXT PRIMARY KEY
                );
                DELETE FROM {tableName};
                """;
            command.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = $"INSERT OR IGNORE INTO {tableName} (Source) VALUES ($source);";
        var parameter = insert.CreateParameter();
        parameter.ParameterName = "$source";
        insert.Parameters.Add(parameter);
        foreach (var source in sources)
        {
            var value = string.IsNullOrWhiteSpace(source) ? string.Empty : source.Trim();
            if (value.Length == 0) continue;
            parameter.Value = value;
            insert.ExecuteNonQuery();
        }
    }

    private static void CreateTempDirtyCategoryAttributeRowTable(SqliteConnection connection, SqliteTransaction tx, IReadOnlyCollection<(long CategoryId, long TypeId, long AttributeId)> rows)
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText =
                """
                CREATE TEMP TABLE IF NOT EXISTS temp_dirty_category_attr_rows (
                    CategoryId INTEGER NOT NULL,
                    TypeId INTEGER NOT NULL,
                    AttributeId INTEGER NOT NULL,
                    PRIMARY KEY (CategoryId, TypeId, AttributeId)
                );
                DELETE FROM temp_dirty_category_attr_rows;
                """;
            command.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText =
            """
            INSERT OR IGNORE INTO temp_dirty_category_attr_rows (CategoryId, TypeId, AttributeId)
            VALUES ($categoryId, $typeId, $attributeId);
            """;
        var pCategoryId = insert.CreateParameter();
        pCategoryId.ParameterName = "$categoryId";
        insert.Parameters.Add(pCategoryId);
        var pTypeId = insert.CreateParameter();
        pTypeId.ParameterName = "$typeId";
        insert.Parameters.Add(pTypeId);
        var pAttributeId = insert.CreateParameter();
        pAttributeId.ParameterName = "$attributeId";
        insert.Parameters.Add(pAttributeId);
        foreach (var row in rows)
        {
            if (row.CategoryId <= 0 || row.TypeId <= 0 || row.AttributeId <= 0) continue;
            pCategoryId.Value = row.CategoryId;
            pTypeId.Value = row.TypeId;
            pAttributeId.Value = row.AttributeId;
            insert.ExecuteNonQuery();
        }
    }
}
