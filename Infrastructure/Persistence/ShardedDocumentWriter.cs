using Shared;
using Indexer.Core.Abstractions;

namespace Indexer.Infrastructure.Persistence;

/// <summary>
/// An <see cref="IDocumentWriter"/> over several PostgreSQL shards (the z-axis split, see k8s/DATABASE-SCALING.md).
/// A document, with all its occurrences, lives on the one shard that <see cref="ShardRouter"/> picks from its url,
/// so writing, replacing or removing a document is still one transaction on one shard. The word dictionary is the
/// same on every shard, so a search can take the word ids of its query from any shard.
/// </summary>
public sealed class ShardedDocumentWriter : IDocumentWriter, IDisposable
{
    private readonly IReadOnlyList<PostgresDocumentWriter> _shards;

    public ShardedDocumentWriter(IReadOnlyList<PostgresDocumentWriter> shards)
    {
        if (shards.Count == 0)
            throw new ArgumentException("At least one shard is needed.", nameof(shards));
        _shards = shards;
    }

    public void ResetSchema()
    {
        foreach (var shard in _shards)
            shard.ResetSchema();
    }

    public int DocumentCount => _shards.Sum(shard => shard.DocumentCount);

    public IReadOnlyList<int> DocumentCountPerShard => _shards.Select(shard => shard.DocumentCount).ToList();

    public void Write(string url, string createdAt, IReadOnlyCollection<string> words)
    {
        var owner = ShardRouter.ShardFor(url, _shards.Count);

        // The other shards only need the words. Doing this first, each in its own short transaction, means no
        // transaction ever waits on another shard while holding locks; the inserts are idempotent.
        for (var i = 0; i < _shards.Count; i++)
            if (i != owner)
            {
                var other = _shards[i];
                ShardWriteMetrics.Time(i, "words", () => other.EnsureWords(words));
            }

        ShardWriteMetrics.Time(owner, "document", () => _shards[owner].Write(url, createdAt, words));
    }

    public bool Remove(string url) => _shards[ShardRouter.ShardFor(url, _shards.Count)].Remove(url);

    public void Dispose()
    {
        foreach (var shard in _shards)
            shard.Dispose();
    }
}
