using System.Reflection;
using System.Text;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Infrastructure.AI;
using KnowledgeBase.Infrastructure.Documents;
using KnowledgeBase.Infrastructure.Rag;
using KnowledgeBase.Infrastructure.Worker;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace KnowledgeBase.Tests.Infrastructure;

[TestFixture]
public sealed class ChunkerTests
{
    private static HeadingAwareChunker Chunker(int target = 120, int overlap = 20) =>
        new(Options.Create(new ChunkingOptions { TargetTokens = target, OverlapTokens = overlap, MinTokens = 10 }));

    [Test]
    public void Chunks_carry_heading_and_page_provenance()
    {
        var blocks = new List<TextBlock>
        {
            new("Authentication", HeadingPath: "Authentication", IsHeading: true),
            new(string.Join(" ", Enumerable.Repeat("The API validates JWT access tokens.", 40)), Page: 4, HeadingPath: "Authentication"),
            new("Deployment", HeadingPath: "Deployment", IsHeading: true),
            new("Deploy with the pipeline.", Page: 7, HeadingPath: "Deployment")
        };
        var chunks = Chunker().Chunk(blocks);
        Assert.That(chunks.Count, Is.GreaterThan(1));
        Assert.That(chunks[0].Text, Does.StartWith("Section: Authentication"));
        Assert.That(chunks[0].SourceLocatorJson, Does.Contain("\"pages\":[4]"));
        Assert.That(chunks.Last().Text, Does.Contain("Deployment"));
        Assert.That(chunks.Select(c => c.Ordinal), Is.EqualTo(Enumerable.Range(0, chunks.Count)));
    }

    [Test]
    public void Long_text_is_split_with_overlap()
    {
        var text = string.Join(". ", Enumerable.Range(1, 200).Select(i => $"Sentence number {i}"));
        var chunks = Chunker(100, 20).Chunk([new TextBlock(text)]);
        Assert.That(chunks.Count, Is.GreaterThan(3));
        Assert.That(chunks.All(c => c.TokenCount <= 140), Is.True);
    }
}

[TestFixture]
public sealed class ExtractorTests
{
    private readonly DocumentExtractor _extractor = new();

    [Test]
    public void Rejects_bad_signatures_and_unsupported_types()
    {
        Assert.Throws<UnsupportedDocumentException>(() => _extractor.Validate("a.pdf", "PK\u0003\u0004"u8, 10));
        Assert.Throws<UnsupportedDocumentException>(() => _extractor.Validate("a.exe", "MZ"u8, 10));
        Assert.Throws<UnsupportedDocumentException>(() => _extractor.Validate("a.txt", new byte[] { 65, 0, 66 }, 3));
        Assert.That(_extractor.Validate("a.pdf", "%PDF-1.7"u8, 10).Kind, Is.EqualTo("pdf"));
        Assert.That(_extractor.Validate("Program.cs", "using System;"u8, 10).Kind, Is.EqualTo("code"));
    }

    [Test]
    public async Task Markdown_headings_become_heading_paths()
    {
        var md = "# Guide\n\nIntro paragraph with enough words to count.\n\n## Setup\n\nRun dotnet restore and dotnet run for the API.\n";
        var doc = await _extractor.ExtractAsync(new MemoryStream(Encoding.UTF8.GetBytes(md)), "guide.md", "text/markdown", CancellationToken.None);
        Assert.That(doc.Blocks.Any(b => b.IsHeading && b.HeadingPath == "Guide > Setup"), Is.True);
        Assert.That(doc.Blocks.First(b => b.Text.StartsWith("Run dotnet")).StartLine, Is.EqualTo(7));
    }

    [Test]
    public void Empty_documents_are_not_silently_accepted() =>
        Assert.ThrowsAsync<UnsupportedDocumentException>(() =>
            _extractor.ExtractAsync(new MemoryStream(Encoding.UTF8.GetBytes("   ")), "a.txt", "text/plain", CancellationToken.None));
}

[TestFixture]
public sealed class EmbeddingAndIndexTests
{
    [Test]
    public void Local_embeddings_are_deterministic_and_similar_for_related_text()
    {
        var p = new LocalHashingEmbeddingProvider(256);
        var a = EmbeddingService.Normalize(p.Embed("JWT access token validation in the API"), 256);
        var b = EmbeddingService.Normalize(p.Embed("How does the API validate JWT tokens"), 256);
        var c = EmbeddingService.Normalize(p.Embed("Quarterly marketing budget spreadsheet"), 256);
        Assert.That(Dot(a, b), Is.GreaterThan(Dot(a, c)));
        Assert.That(EmbeddingService.Normalize(p.Embed("same"), 256), Is.EqualTo(EmbeddingService.Normalize(p.Embed("same"), 256)));
    }

    [Test]
    public void Vector_codec_and_point_ids_are_stable()
    {
        var v = new[] { 0.5f, -1.25f, 3f };
        Assert.That(VectorCodec.FromBytes(VectorCodec.ToBytes(v)), Is.EqualTo(v));
        Assert.That(VectorCodec.PointId(1, 99), Is.EqualTo(VectorCodec.PointId(1, 99)));
        Assert.That(VectorCodec.PointId(1, 99), Is.Not.EqualTo(VectorCodec.PointId(2, 99)));
    }

    [Test]
    public void Structured_output_parser_tolerates_fences()
    {
        Assert.That(StructuredOutputParser.TryParse<Holder>("```json\n{\"name\":\"x\"}\n```", out var h, out _), Is.True);
        Assert.That(h!.Name, Is.EqualTo("x"));
        Assert.That(StructuredOutputParser.TryParse<Holder>("not json", out _, out var err), Is.False);
        Assert.That(err, Is.Not.Null);
    }

    [Test]
    public void Invalid_input_is_not_retried()
    {
        Assert.That(JobProcessorService.Classify(new UnsupportedDocumentException("bad", "x")).Retryable, Is.False);
        Assert.That(JobProcessorService.Classify(new KnowledgeBase.Application.Abstractions.AI.AiProviderException("ai_rate_limited", "x", true)).Retryable, Is.True);
    }

    private sealed record Holder(string Name);

    private static double Dot(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();
}

[TestFixture]
public sealed class ArchitectureTests
{
    [Test]
    public void Domain_has_no_outward_dependencies()
    {
        var refs = typeof(KnowledgeBase.Domain.Common.IDomainEvent).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.That(refs.Any(r => r.StartsWith("KnowledgeBase.") || r.StartsWith("Microsoft.EntityFrameworkCore") || r.StartsWith("Microsoft.AspNetCore")), Is.False);
    }

    [Test]
    public void Application_does_not_reference_adapters()
    {
        var refs = typeof(KnowledgeBase.Application.DependencyInjection).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.That(refs, Does.Not.Contain("KnowledgeBase.Infrastructure"));
        Assert.That(refs, Does.Not.Contain("KnowledgeBase.Persistence"));
        Assert.That(refs.Any(r => r.Contains("SqlServer") || r.StartsWith("Microsoft.AspNetCore")), Is.False);
    }

    [Test]
    public void Domain_types_have_no_persistence_attributes()
    {
        var domainTypes = typeof(KnowledgeBase.Domain.Common.IDomainEvent).Assembly.GetTypes();
        var attributeNamespaces = domainTypes.SelectMany(t => t.GetCustomAttributes(true)).Select(a => a.GetType().Namespace ?? "");
        Assert.That(attributeNamespaces.Any(n => n.StartsWith("System.ComponentModel.DataAnnotations")), Is.False);
    }
}
