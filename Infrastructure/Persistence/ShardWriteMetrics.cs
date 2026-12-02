using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Indexer.Infrastructure.Persistence;

/// <summary>
/// What the sharded writer spends on each shard, for the dashboard: how many documents each shard received and how
/// long a write took, split into the document itself and the words-only write that every other shard needs.
/// The meter has the same name as <c>IndexerMetrics.MeterName</c> (Application cannot be referenced from here),
/// so the one OpenTelemetry registration in <c>Program.cs</c> exports both.
/// </summary>
internal static class ShardWriteMetrics
{
    private static readonly Meter Meter = new("SearchV2.Indexer");

    private static readonly Counter<long> Documents = Meter.CreateCounter<long>(
        "searchv2.indexing.shard.documents", description: "Documents written to a database shard.");

    private static readonly Histogram<double> WriteDuration = Meter.CreateHistogram<double>(
        "searchv2.indexing.shard.write.duration", "s", "Time one write took on a shard: the document with its occurrences, or only its words.",
        advice: new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5],
        });

    /// <summary>Runs <paramref name="write"/> and records its duration under <paramref name="part"/> ("document" or "words").</summary>
    public static void Time(int shard, string part, Action write)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            write();
        }
        finally
        {
            WriteDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds,
                new KeyValuePair<string, object?>("shard", shard.ToString()),
                new KeyValuePair<string, object?>("part", part));
        }
        if (part == "document")
            Documents.Add(1, new KeyValuePair<string, object?>("shard", shard.ToString()));
    }
}
