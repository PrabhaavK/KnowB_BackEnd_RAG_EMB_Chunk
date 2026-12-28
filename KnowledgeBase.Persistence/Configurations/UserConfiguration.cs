using KnowledgeBase.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(user => user.Id);
        builder.Property(user => user.Username).HasMaxLength(100).IsRequired();
        builder.Property(user => user.FullName).HasMaxLength(150).IsRequired();
        builder.Property(user => user.Email).HasMaxLength(256).IsRequired();
        builder.Property(user => user.PasswordHash).HasMaxLength(500).IsRequired();
        builder.Property(user => user.Contact).HasMaxLength(50).IsRequired();
        builder.Property(user => user.Designation).HasMaxLength(100).IsRequired();
        builder.Property(user => user.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.HasIndex(user => user.Email).IsUnique();

        builder.HasOne(user => user.CreatedByUser)
            .WithMany()
            .HasForeignKey(user => user.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(user => user.ModifiedByUser)
            .WithMany()
            .HasForeignKey(user => user.ModifiedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
