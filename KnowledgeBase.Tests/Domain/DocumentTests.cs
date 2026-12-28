using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Tests.Domain;

public class DocumentTests
{
    [Fact]
    public void MarkProcessing_UpdatesStatusAndClearsError()
    {
        var document = new Document
        {
            Status = DocumentStatus.Failed,
            ErrorMessage = "Previous failure"
        };

        document.MarkProcessing();

        Assert.Equal(DocumentStatus.Processing, document.Status);
        Assert.Null(document.ErrorMessage);
        Assert.NotNull(document.UpdatedAt);
    }

    [Fact]
    public void MarkReady_SetsReadyStatusChunkCountAndIndexedAt()
    {
        var indexedAt = new DateTime(2026, 12, 8, 13, 0, 0, DateTimeKind.Utc);
        var document = new Document();

        document.MarkReady(12, indexedAt);

        Assert.Equal(DocumentStatus.Ready, document.Status);
        Assert.Equal(12, document.ChunkCount);
        Assert.Equal(indexedAt, document.IndexedAt);
        Assert.Equal(indexedAt, document.UpdatedAt);
        Assert.Null(document.ErrorMessage);
    }

    [Fact]
    public void MarkReady_NegativeChunkCount_ThrowsArgumentOutOfRangeException()
    {
        var document = new Document();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => document.MarkReady(-1, DateTime.UtcNow));
    }

    [Fact]
    public void MarkFailed_SetsFailedStatusAndError()
    {
        var document = new Document();

        document.MarkFailed("Embedding service unavailable");

        Assert.Equal(DocumentStatus.Failed, document.Status);
        Assert.Equal("Embedding service unavailable", document.ErrorMessage);
        Assert.NotNull(document.UpdatedAt);
    }

    [Fact]
    public void MarkFailed_WhitespaceError_ThrowsArgumentException()
    {
        var document = new Document();

        Assert.Throws<ArgumentException>(() => document.MarkFailed(" "));
    }
}
