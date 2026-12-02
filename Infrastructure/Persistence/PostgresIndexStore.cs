using Npgsql;
using NpgsqlTypes;
using Indexer.Core.Abstractions;
using Indexer.Core.Entities;

namespace Indexer.Infrastructure.Persistence;

/// <summary>
/// Stores documents, words and occurrences in PostgreSQL (see <see cref="SearchDatabase"/>).
/// Recreates the schema on construction, so every run starts from an empty index. SearchAPI
/// reads the same tables back.
/// </summary>
public sealed class PostgresIndexStore : IIndexStore, IDisposable
{
    private readonly NpgsqlConnection _connection;

    public PostgresIndexStore(string connectionString)
    {
        _connection = new NpgsqlConnection(connectionString);
        _connection.Open();

        IndexSchema.Recreate(_connection);
    }

    // Binary COPY sends all rows in one stream instead of one round trip per row.
    public void InsertAllWords(Dictionary<string, int> res)
    {
        if (res.Count == 0)
            return;

        using var writer = _connection.BeginBinaryImport("COPY word(id, name) FROM STDIN (FORMAT BINARY)");
        foreach (var p in res)
        {
            writer.StartRow();
            writer.Write((long)p.Value, NpgsqlDbType.Bigint);
            writer.Write(p.Key, NpgsqlDbType.Text);
        }
        writer.Complete();
    }

    public void InsertAllOccurrences(int docId, ISet<int> wordIds)
    {
        if (wordIds.Count == 0)
            return;

        using var writer = _connection.BeginBinaryImport("COPY occ(wordId, docId) FROM STDIN (FORMAT BINARY)");
        foreach (var wordId in wordIds)
        {
            writer.StartRow();
            writer.Write((long)wordId, NpgsqlDbType.Bigint);
            writer.Write(docId, NpgsqlDbType.Integer);
        }
        writer.Complete();
    }

    public void InsertDocument(IndexedDocument doc)
    {
        using var insertCmd = new NpgsqlCommand(
            "INSERT INTO document(id, url, idxTime, creationTime) VALUES(@id,@url,@idxTime,@creationTime)",
            _connection);

        insertCmd.Parameters.AddWithValue("id", doc.Id);
        insertCmd.Parameters.AddWithValue("url", doc.Url);
        insertCmd.Parameters.AddWithValue("idxTime", doc.IndexedAt);
        insertCmd.Parameters.AddWithValue("creationTime", doc.CreatedAt);

        insertCmd.ExecuteNonQuery();
    }

    public Dictionary<string, int> GetAllWords()
    {
        var res = new Dictionary<string, int>();

        using var selectCmd = new NpgsqlCommand("SELECT id, name FROM word", _connection);
        using var reader = selectCmd.ExecuteReader();
        while (reader.Read())
        {
            var id = (int)reader.GetInt64(0);
            var w = reader.GetString(1);
            res.Add(w, id);
        }

        return res;
    }

    public int DocumentCount
    {
        get
        {
            using var selectCmd = new NpgsqlCommand("SELECT count(*)::int FROM document", _connection);
            return (int)selectCmd.ExecuteScalar()!;
        }
    }

    public void Dispose() => _connection.Dispose();
}
