using Npgsql;

namespace Indexer.Infrastructure.Persistence;

/// <summary>
/// Connection to the PostgreSQL database that holds the index. The indexer writes it;
/// SearchAPI connects to the same database to serve queries.
/// </summary>
/// <remarks>
/// Set <c>SEARCH_DB_CONNECTION</c> to an Npgsql connection string and
/// <c>SEARCH_DB_PASSWORD</c> to the password, so the password can come from a Kubernetes
/// Secret. The default targets a local port-forward to the cluster database. <c>SEARCH_DB_SHARD_HOSTS</c> splits
/// the index over several databases (see <see cref="ConnectionStrings"/>).
/// </remarks>
public static class SearchDatabase
{
    /// <summary>The connection string of the first (or only) database.</summary>
    public static string ConnectionString => ConnectionStrings[0];

    /// <summary>
    /// One connection string per shard. Without <c>SEARCH_DB_SHARD_HOSTS</c> there is one shard, the host in
    /// <c>SEARCH_DB_CONNECTION</c>. With it (comma-separated hosts, in shard order) every shard uses
    /// <c>SEARCH_DB_CONNECTION</c> with its own host. The order defines the shard numbers, so it must be the same
    /// for the indexer and SearchAPI.
    /// </summary>
    public static IReadOnlyList<string> ConnectionStrings
    {
        get
        {
            var baseBuilder = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("SEARCH_DB_CONNECTION")
                ?? "Host=localhost;Port=5432;Database=searchengine;Username=searcher;Gss Encryption Mode=Disable");
            var password = Environment.GetEnvironmentVariable("SEARCH_DB_PASSWORD");
            if (!string.IsNullOrEmpty(password))
                baseBuilder.Password = password;

            var hosts = (Environment.GetEnvironmentVariable("SEARCH_DB_SHARD_HOSTS") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (hosts.Length == 0)
                return new[] { baseBuilder.ConnectionString };

            return hosts.Select(host =>
            {
                var shard = new NpgsqlConnectionStringBuilder(baseBuilder.ConnectionString) { Host = host };
                return shard.ConnectionString;
            }).ToList();
        }
    }
}
