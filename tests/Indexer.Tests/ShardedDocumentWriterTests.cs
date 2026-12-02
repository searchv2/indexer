using Npgsql;
using Shared;
using Indexer.Infrastructure.Persistence;

namespace Indexer.Tests;

public class ShardedDocumentWriterTests
{
    [Fact]
    public void The_same_url_always_goes_to_the_same_shard_and_urls_spread_over_all_of_them()
    {
        var urls = Enumerable.Range(0, 400).Select(i => $"/docs/folder{i % 7}/{i}.txt").ToList();

        var owners = urls.Select(u => ShardRouter.ShardFor(u, 3)).ToList();

        Assert.Equal(owners, urls.Select(u => ShardRouter.ShardFor(u, 3)).ToList());
        Assert.All(Enumerable.Range(0, 3), shard => Assert.InRange(owners.Count(o => o == shard), 90, 180));
        Assert.All(urls, u => Assert.Equal(0, ShardRouter.ShardFor(u, 1)));
    }

    [Fact]
    public void A_word_has_the_same_id_everywhere_and_different_words_have_different_ids()
    {
        Assert.Equal(WordId.For("apple"), WordId.For("apple"));
        Assert.NotEqual(WordId.For("apple"), WordId.For("apples"));
        Assert.True(WordId.For("apple") >= 0);
    }

    [Fact]
    public void A_tagged_document_id_keeps_its_shard_and_local_id()
    {
        Assert.Equal(5, ShardRouter.TagDocumentId(0, 5)); // one shard: ids are unchanged
        var tagged = ShardRouter.TagDocumentId(2, 12345);
        Assert.Equal((2, 12345), ShardRouter.SplitDocumentId(tagged));
        Assert.NotEqual(ShardRouter.TagDocumentId(1, 1), ShardRouter.TagDocumentId(2, 1));
    }

    [PostgresFact]
    public async Task A_document_lives_on_one_shard_every_shard_has_every_word_with_the_same_id_and_updates_stay_on_the_shard()
    {
        var admin = Environment.GetEnvironmentVariable("SEARCH_DB_TEST_CONNECTION")!;
        var schemas = Enumerable.Range(0, 3).Select(_ => "indexer_test_" + Guid.NewGuid().ToString("N")).ToArray();
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        foreach (var schema in schemas)
            await Run(connection, $"CREATE SCHEMA {schema}");
        try
        {
            using var writer = new ShardedDocumentWriter(schemas
                .Select(s => new PostgresDocumentWriter(new NpgsqlConnectionStringBuilder(admin) { SearchPath = s }.ConnectionString))
                .ToList());
            writer.ResetSchema();

            var docs = Enumerable.Range(0, 60).Select(i => (Url: $"/docs/{i}.txt", Words: new[] { "common", $"own{i}", $"group{i % 5}" })).ToList();
            foreach (var d in docs)
                writer.Write(d.Url, "2026-01-01", d.Words);

            Assert.Equal(60, writer.DocumentCount);
            // Each document is on exactly the shard the router names, and nowhere else.
            foreach (var d in docs)
                for (var s = 0; s < schemas.Length; s++)
                    Assert.Equal(ShardRouter.ShardFor(d.Url, 3) == s ? 1L : 0L,
                        await Scalar(connection, $"SELECT count(*) FROM {schemas[s]}.document WHERE url = '{d.Url}'"));
            foreach (var schema in schemas)
                Assert.True(await Scalar(connection, $"SELECT count(*) FROM {schema}.document") > 5);

            // Every shard knows every word, under the id derived from the word.
            var distinctWords = docs.SelectMany(d => d.Words).Distinct().Count();
            foreach (var schema in schemas)
            {
                Assert.Equal((long)distinctWords, await Scalar(connection, $"SELECT count(*) FROM {schema}.word"));
                Assert.Equal(WordId.For("common"), await Scalar(connection, $"SELECT id FROM {schema}.word WHERE name = 'common'"));
            }

            // Editing a document replaces its occurrences on its own shard; removing it leaves none.
            var changed = docs[7];
            writer.Write(changed.Url, "2026-01-01", new[] { "common", "edited" });
            var owner = schemas[ShardRouter.ShardFor(changed.Url, 3)];
            Assert.Equal(2L, await Scalar(connection,
                $"SELECT count(*) FROM {owner}.occ o JOIN {owner}.document d ON d.id = o.docId WHERE d.url = '{changed.Url}'"));
            Assert.Equal(60, writer.DocumentCount);

            Assert.True(writer.Remove(changed.Url));
            Assert.False(writer.Remove(changed.Url));
            Assert.Equal(59, writer.DocumentCount);
        }
        finally
        {
            foreach (var schema in schemas)
                await Run(connection, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    private static async Task Run(NpgsqlConnection connection, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> Scalar(NpgsqlConnection connection, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }
}
