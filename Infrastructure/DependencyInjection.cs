using Microsoft.Extensions.DependencyInjection;
using Indexer.Core.Abstractions;
using Indexer.Infrastructure.Persistence;

namespace Indexer.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers the concrete adapters behind the Core ports.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton(new IndexerOptions());
        services.AddSingleton<IDocumentSource, FileSystemDocumentSource>();

        // Writes the inverted index to the PostgreSQL database that SearchAPI reads. Swap for
        // InMemoryIndexStore to run a crawl without a database.
        // The batch indexer writes one database; it refuses to run against several shards, where the pipeline is needed.
        services.AddSingleton<IIndexStore>(_ => SearchDatabase.ConnectionStrings.Count > 1
            ? throw new InvalidOperationException("The batch indexer does not support sharding; run the pipeline roles instead.")
            : new PostgresIndexStore(SearchDatabase.ConnectionString));

        // The pipeline: a message bus between the stages and a writer that lets the database assign ids.
        services.AddSingleton(new RabbitMqOptions());
        services.AddSingleton<IMessageQueue, RabbitMqQueue>();
        // One PostgreSQL database per shard (a single one unless SEARCH_DB_SHARD_HOSTS is set).
        services.AddSingleton<IDocumentWriter>(_ => new ShardedDocumentWriter(
            SearchDatabase.ConnectionStrings.Select(c => new PostgresDocumentWriter(c)).ToList()));
        return services;
    }
}
