using KnowledgeBase.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

public sealed class BackgroundJobConfiguration : IEntityTypeConfiguration<BackgroundJob>
{
    public void Configure(EntityTypeBuilder<BackgroundJob> builder)
    {
        builder.ToTable("BackgroundJobs");
        builder.HasKey(job => job.Id);
        builder.Property(job => job.JobType).HasMaxLength(100).IsRequired();
        builder.Property(job => job.Payload).IsRequired();
        builder.Property(job => job.Status)
            .HasConversion<string>()
            .HasMaxLength(24)
            .IsRequired();
        builder.Property(job => job.LastError).HasMaxLength(1000);
        builder.HasIndex(job => new { job.Status, job.AvailableAtUtc });
        builder.HasIndex(job => new { job.Status, job.LeaseExpiresAtUtc });
        builder.HasIndex(job => new { job.ProjectId, job.CreatedAtUtc });
        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(job => job.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(job => job.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
