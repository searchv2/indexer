using Indexer.Core.Abstractions;
using Indexer.Core.Messages;

namespace Indexer.Application;

public enum SubmitOutcome
{
    /// <summary>The file exists; a <see cref="DocumentDiscovered"/> message was published for it.</summary>
    Queued,

    /// <summary>The file is gone and its document was deleted from the index.</summary>
    Removed,

    /// <summary>The file is gone and was never indexed.</summary>
    NothingToDo,
}

/// <summary>
/// Updates the index for one document without a full reindex. An existing file goes through the normal
/// pipeline (the writer replaces the document by its url, so a new, a changed and an unchanged file are
/// handled alike); a deleted file is removed directly, since that is one cheap statement.
/// </summary>
public sealed class DocumentSubmitter
{
    private readonly IDocumentSource _source;
    private readonly IMessageQueue _queue;
    private readonly IDocumentWriter _writer;

    public DocumentSubmitter(IDocumentSource source, IMessageQueue queue, IDocumentWriter writer)
    {
        _source = source;
        _queue = queue;
        _writer = writer;
    }

    public async Task<SubmitOutcome> SubmitAsync(string path, CancellationToken cancellationToken)
    {
        var reference = _source.Reference(path);
        if (reference is null)
            return _writer.Remove(Path.GetFullPath(path)) ? SubmitOutcome.Removed : SubmitOutcome.NothingToDo;

        await _queue.DeclareAsync(cancellationToken);
        await _queue.PublishAsync(Queues.Discovered, new DocumentDiscovered(reference.Url, reference.CreatedAt), cancellationToken);
        return SubmitOutcome.Queued;
    }
}
