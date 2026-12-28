namespace KnowledgeBase.Application.Abstractions.Documents;

/// <summary>Private original-file storage. Keys are opaque; files are never served as static content.</summary>
public interface IFileStore
{
    Task<StoredFile> SaveAsync(Stream content, long maxBytes, CancellationToken ct);
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct);
    Task DeleteAsync(string storageKey, CancellationToken ct);
    Task<bool> ExistsAsync(string storageKey, CancellationToken ct);
}

public sealed record StoredFile(string StorageKey, long ByteLength, byte[] Sha256);

/// <summary>Turns a validated file into normalized, traceable text blocks.</summary>
public interface IDocumentExtractor
{
    /// <summary>Validates signature/type/size. Throws UnsupportedDocumentException for rejected input.</summary>
    FileValidationResult Validate(string fileName, ReadOnlySpan<byte> header, long byteLength);

    Task<ExtractedDocument> ExtractAsync(Stream content, string fileName, string mimeType, CancellationToken ct);
}

public sealed record FileValidationResult(string MimeType, string Kind);

public sealed record ExtractedDocument(string ExtractorVersion, IReadOnlyList<TextBlock> Blocks, IReadOnlyList<string> Warnings)
{
    public int TotalCharacters => Blocks.Sum(b => b.Text.Length);
}

/// <summary>One normalized block with source mapping (page, heading path, line range).</summary>
public sealed record TextBlock(string Text, int? Page = null, string? HeadingPath = null, int? StartLine = null, int? EndLine = null, bool IsHeading = false);

public interface IChunker
{
    string Version { get; }
    IReadOnlyList<ChunkDraft> Chunk(IReadOnlyList<TextBlock> blocks);
}

public sealed record ChunkDraft(int Ordinal, string Text, int TokenCount, string SourceLocatorJson);

/// <summary>Exports approved artifacts. Generated markup is treated as untrusted text.</summary>
public interface IArtifactExporter
{
    byte[] ToDocx(string title, string markdown, string footer);
    byte[] ToMarkdown(string title, string markdown, string footer);
}

/// <summary>Rejected input (bad signature, unsupported type, empty/scanned content). Not retried.</summary>
public sealed class UnsupportedDocumentException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
