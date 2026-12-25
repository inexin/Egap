using MimeKit;

namespace Egap.Documents.Html;

/// <summary>
/// MimeKit's parser, stopped at <see cref="DocumentLimits.MaxEntries"/> parts as it meets them, before it has built the rest,
/// and checking the load's cancellation at each.
/// </summary>
internal sealed class LimitedMimeParser(ParserOptions options, Stream stream, DocumentLimits limits, int counted)
    : MimeParser(options, stream, MimeFormat.Entity, MimeContentStorage.Source)
{
    private int entities = counted;

    protected override void OnMimePartBegin(ContentType contentType, long beginOffset, int beginLineNumber, CancellationToken cancellationToken)
    {
        Count();
        base.OnMimePartBegin(contentType, beginOffset, beginLineNumber, cancellationToken);
    }

    protected override void OnMessagePartBegin(ContentType contentType, long beginOffset, int beginLineNumber, CancellationToken cancellationToken)
    {
        Count();
        base.OnMessagePartBegin(contentType, beginOffset, beginLineNumber, cancellationToken);
    }

    protected override void OnMultipartBegin(ContentType contentType, long beginOffset, int beginLineNumber, CancellationToken cancellationToken)
    {
        Count();
        base.OnMultipartBegin(contentType, beginOffset, beginLineNumber, cancellationToken);
    }

    private void Count()
    {
        limits.Cancellation.ThrowIfCancellationRequested();
        if (++entities > limits.MaxEntries)
        {
            throw new DocumentLimitException($"The message has more than the limit of {limits.MaxEntries} parts.");
        }
    }
}
