using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> b)
    {
        b.ToTable("Documents", "kb");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Documents_Project_Id");
        b.Property(x => x.Title).HasMaxLength(250).IsRequired();
        b.Property(x => x.Category).HasMaxLength(60).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.IsRevoked).HasDefaultValue(false);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.ProjectId, x.IsRevoked, x.Title });
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Versions).WithOne(v => v.Document)
            .HasForeignKey(v => new { v.ProjectId, v.DocumentId })
            .HasPrincipalKey(d => new { d.ProjectId, d.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.Navigation(x => x.Versions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class DocumentVersionConfiguration : IEntityTypeConfiguration<DocumentVersion>
{
    public void Configure(EntityTypeBuilder<DocumentVersion> b)
    {
        b.ToTable("DocumentVersions", "kb", t =>
        {
            t.HasCheckConstraint("CK_Versions_VersionNo", "[VersionNo] > 0");
            t.HasCheckConstraint("CK_Versions_ByteLength", "[ByteLength] > 0");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Versions_Project_Id");
        b.HasIndex(x => new { x.ProjectId, x.DocumentId, x.VersionNo }).IsUnique();
        b.HasIndex(x => x.DocumentId).IsUnique().HasFilter("[IsPublished] = 1").HasDatabaseName("UX_Versions_Published");
        b.HasIndex(x => new { x.DocumentId, x.VersionNo }).IsDescending(false, true);
        b.Property(x => x.OriginalFileName).HasMaxLength(255).IsRequired();
        b.Property(x => x.StorageKey).HasMaxLength(450).IsRequired();
        b.HasIndex(x => x.StorageKey).IsUnique();
        b.Property(x => x.MimeType).HasMaxLength(100).IsRequired();
        b.Property(x => x.ContentHash).HasMaxLength(32).IsFixedLength().IsRequired();
        b.Property(x => x.Status).HasDefaultValue(DocumentStatus.Pending).HasSentinel(DocumentStatus.Pending);
        b.Property(x => x.IsPublished).HasDefaultValue(false);
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UploadedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class DocumentChunkConfiguration : IEntityTypeConfiguration<DocumentChunk>
{
    public void Configure(EntityTypeBuilder<DocumentChunk> b)
    {
        b.ToTable("DocumentChunks", "kb", t =>
        {
            t.HasCheckConstraint("CK_Chunks_Ordinal", "[Ordinal] >= 0");
            t.HasCheckConstraint("CK_Chunks_TokenCount", "[TokenCount] > 0");
            t.HasCheckConstraint("CK_Chunks_Locator", "ISJSON([SourceLocatorJson]) = 1");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Chunks_Project_Id");
        b.HasIndex(x => new { x.DocumentVersionId, x.Ordinal }).IsUnique().HasDatabaseName("UQ_Chunks_Version_Ordinal");
        b.Property(x => x.Content).IsRequired();
        b.Property(x => x.ContentHash).HasMaxLength(32).IsFixedLength().IsRequired();
        b.Property(x => x.SourceLocatorJson).IsRequired();
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.HasOne(x => x.DocumentVersion).WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.DocumentVersionId })
            .HasPrincipalKey(v => new { v.ProjectId, v.Id })
            .OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EmbeddingProfileConfiguration : IEntityTypeConfiguration<EmbeddingProfile>
{
    public void Configure(EntityTypeBuilder<EmbeddingProfile> b)
    {
        b.ToTable("EmbeddingProfiles", "kb", t => t.HasCheckConstraint("CK_Profiles_Dimensions", "[Dimensions] > 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.ModelName).HasMaxLength(150).IsRequired();
        b.Property(x => x.ModelRevision).HasMaxLength(100).IsRequired();
        b.Property(x => x.CollectionName).HasMaxLength(120).IsRequired();
        b.Property(x => x.ChunkerVersion).HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.CollectionName).IsUnique();
        b.HasIndex(x => new { x.ModelName, x.ModelRevision, x.Dimensions, x.ChunkerVersion }).IsUnique();
        b.HasIndex(x => x.IsActive).IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("UX_Profiles_Active");
    }
}

internal sealed class ChunkEmbeddingConfiguration : IEntityTypeConfiguration<ChunkEmbedding>
{
    public void Configure(EntityTypeBuilder<ChunkEmbedding> b)
    {
        b.ToTable("ChunkEmbeddings", "kb");
        b.HasKey(x => new { x.ChunkId, x.ProfileId });
        b.HasIndex(x => x.PointId).IsUnique();
        b.Property(x => x.Status).HasMaxLength(20);
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.Vector).HasColumnType("varbinary(max)");
        b.HasIndex(x => new { x.ProfileId, x.Status }).IncludeProperties(x => x.PointId);
        b.HasIndex(x => new { x.ProjectId, x.ProfileId, x.Status });
        b.HasOne<DocumentChunk>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.ChunkId })
            .HasPrincipalKey(c => new { c.ProjectId, c.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasOne<EmbeddingProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.NoAction);
    }
}
