using KnowledgeBase.Domain.Entities;
using Microsoft.Data.SqlTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace KnowledgeBase.Persistence.Configurations;

public sealed class DocumentChunkConfiguration : IEntityTypeConfiguration<DocumentChunk>
{
    public void Configure(EntityTypeBuilder<DocumentChunk> builder)
    {
        builder.ToTable("DocumentChunks");
        builder.HasKey(chunk => chunk.Id);
        builder.Property(chunk => chunk.Content).IsRequired();
        builder.HasIndex(chunk => chunk.ProjectId);

        var embeddingConverter = new ValueConverter<float[], SqlVector<float>>(
            embedding => new SqlVector<float>(embedding.AsMemory()),
            vector => vector.Memory.ToArray());

        builder.Property(chunk => chunk.Embedding)
            .HasConversion(embeddingConverter)
            .HasColumnType("vector(768)")
            .IsRequired();

        builder.HasOne(chunk => chunk.Document)
            .WithMany(document => document.Chunks)
            .HasForeignKey(chunk => chunk.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(chunk => chunk.Project)
            .WithMany()
            .HasForeignKey(chunk => chunk.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
