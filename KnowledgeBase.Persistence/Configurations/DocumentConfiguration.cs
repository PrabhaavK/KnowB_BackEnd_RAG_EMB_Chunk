using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

public sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        builder.ToTable("Documents");
        builder.HasKey(document => document.Id);
        builder.Property(document => document.FileName).HasMaxLength(260).IsRequired();
        builder.Property(document => document.StoredPath).HasMaxLength(500).IsRequired();
        builder.Property(document => document.ContentType).HasMaxLength(100).IsRequired();
        builder.Property(document => document.ErrorMessage).HasMaxLength(1000);
        builder.Property(document => document.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();
        builder.HasIndex(document => new { document.ProjectId, document.Status });
        builder.HasOne(document => document.Project)
            .WithMany(project => project.Documents)
            .HasForeignKey(document => document.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(document => document.UploadedByUser)
            .WithMany()
            .HasForeignKey(document => document.UploadedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
