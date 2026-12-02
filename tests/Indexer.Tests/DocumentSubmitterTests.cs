using Indexer.Application;
using Indexer.Core.Messages;

namespace Indexer.Tests;

public class DocumentSubmitterTests
{
    [Fact]
    public async Task An_existing_file_is_published_once_without_resetting_the_index()
    {
        var source = new FakeSource();
        source.Files["/docs/a.txt"] = "x";
        var queue = new FakeQueue();
        var writer = new FakeWriter();

        var outcome = await new DocumentSubmitter(source, queue, writer).SubmitAsync("/docs/a.txt", default);

        Assert.Equal(SubmitOutcome.Queued, outcome);
        var (name, message) = Assert.Single(queue.Published);
        Assert.Equal(Queues.Discovered, name);
        Assert.Equal(new DocumentDiscovered("/docs/a.txt", "2026-01-01"), message);
        Assert.DoesNotContain(queue.Calls, c => c.StartsWith("purge"));
        Assert.Empty(writer.Calls);
    }

    [Fact]
    public async Task A_deleted_file_is_removed_from_the_index_and_nothing_is_published()
    {
        var queue = new FakeQueue();
        var writer = new FakeWriter { Indexed = { Path.GetFullPath("/docs/gone.txt") } };

        var outcome = await new DocumentSubmitter(new FakeSource(), queue, writer).SubmitAsync("/docs/gone.txt", default);

        Assert.Equal(SubmitOutcome.Removed, outcome);
        Assert.Empty(queue.Published);
    }

    [Fact]
    public async Task A_missing_file_that_was_never_indexed_is_reported_as_nothing_to_do()
    {
        var outcome = await new DocumentSubmitter(new FakeSource(), new FakeQueue(), new FakeWriter())
            .SubmitAsync("/docs/never.txt", default);

        Assert.Equal(SubmitOutcome.NothingToDo, outcome);
    }
}
