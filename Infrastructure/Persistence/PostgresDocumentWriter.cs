using Npgsql;
using Shared;
using Indexer.Core.Abstractions;

namespace Indexer.Infrastructure.Persistence;

/// <summary>
/// Writes one document per transaction to ONE database (one shard), so any number of writer workers can run at the
/// same time. The shard numbers its documents; a word's id is derived from the word, so it is the same on every
/// shard. Does not touch the schema unless <see cref="ResetSchema"/> is called.
/// </summary>
public sealed class PostgresDocumentWriter : IDocumentWriter, IDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgresDocumentWriter(string connectionString) =>
        _dataSource = NpgsqlDataSource.Create(connectionString);

    public void ResetSchema()
    {
        using var connection = _dataSource.OpenConnection();
        IndexSchema.Recreate(connection);
    }

    public int DocumentCount
    {
        get
        {
            using var connection = _dataSource.OpenConnection();
            using var cmd = new NpgsqlCommand("SELECT count(*)::int FROM document", connection);
            return (int)cmd.ExecuteScalar()!;
        }
    }

    public IReadOnlyList<int> DocumentCountPerShard => new[] { DocumentCount };

    public void Write(string url, string createdAt, IReadOnlyCollection<string> words)
    {
        // Sorted so that two writers insert shared words in the same order and cannot deadlock.
        var names = words.Order(StringComparer.Ordinal).ToArray();

        using var connection = _dataSource.OpenConnection();
        using var transaction = connection.BeginTransaction();

        int docId;
        using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO document(url, idxTime, creationTime) VALUES (@url, @idxTime, @creationTime)
            ON CONFLICT (url) DO UPDATE SET idxTime = EXCLUDED.idxTime, creationTime = EXCLUDED.creationTime
            RETURNING id
            """, connection, transaction))
        {
            cmd.Parameters.AddWithValue("url", url);
            cmd.Parameters.AddWithValue("idxTime", DateTime.Now.ToString());
            cmd.Parameters.AddWithValue("creationTime", createdAt);
            docId = (int)cmd.ExecuteScalar()!;
        }

        // A redelivered message finds the document already there: drop its old occurrences first.
        using (var cmd = new NpgsqlCommand("DELETE FROM occ WHERE docId = @docId", connection, transaction))
        {
            cmd.Parameters.AddWithValue("docId", docId);
            cmd.ExecuteNonQuery();
        }

        if (names.Length > 0)
        {
            InsertWords(connection, transaction, names);

            using var cmd = new NpgsqlCommand(
                "INSERT INTO occ(wordId, docId) SELECT unnest(@wordIds), @docId", connection, transaction);
            cmd.Parameters.AddWithValue("docId", docId);
            cmd.Parameters.AddWithValue("wordIds", names.Select(n => WordId.For(n)).ToArray());
            cmd.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Makes sure the words exist on this shard, without writing a document. A sharded index keeps the whole word
    /// dictionary on every shard, so the shards that do not get the document call this.
    /// </summary>
    public void EnsureWords(IReadOnlyCollection<string> words)
    {
        if (words.Count == 0)
            return;
        using var connection = _dataSource.OpenConnection();
        using var transaction = connection.BeginTransaction();
        InsertWords(connection, transaction, words.Order(StringComparer.Ordinal).ToArray());
        transaction.Commit();
    }

    // ON CONFLICT (name) only: a different word that happens to have the same id breaks the primary key and
    // fails loudly, instead of being skipped.
    private static void InsertWords(NpgsqlConnection connection, NpgsqlTransaction transaction, string[] sortedNames)
    {
        using var cmd = new NpgsqlCommand(
            "INSERT INTO word(id, name) SELECT * FROM unnest(@ids, @names) ON CONFLICT (name) DO NOTHING",
            connection, transaction);
        cmd.Parameters.AddWithValue("ids", sortedNames.Select(n => WordId.For(n)).ToArray());
        cmd.Parameters.AddWithValue("names", sortedNames);
        cmd.ExecuteNonQuery();
    }

    public bool Remove(string url)
    {
        using var connection = _dataSource.OpenConnection();
        using var transaction = connection.BeginTransaction();

        // Occurrences reference the document, so they go first.
        using (var cmd = new NpgsqlCommand("DELETE FROM occ WHERE docId = (SELECT id FROM document WHERE url = @url)", connection, transaction))
        {
            cmd.Parameters.AddWithValue("url", url);
            cmd.ExecuteNonQuery();
        }

        int removed;
        using (var cmd = new NpgsqlCommand("DELETE FROM document WHERE url = @url", connection, transaction))
        {
            cmd.Parameters.AddWithValue("url", url);
            removed = cmd.ExecuteNonQuery();
        }

        transaction.Commit();
        return removed > 0;
    }

    public void Dispose() => _dataSource.Dispose();
}
