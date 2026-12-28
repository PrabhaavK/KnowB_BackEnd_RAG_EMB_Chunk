using KnowledgeBase.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

public sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> builder)
    {
        builder.ToTable("Permissions");
        builder.HasKey(permission => permission.Id);
        builder.Property(permission => permission.Code).HasMaxLength(100).IsRequired();
        builder.Property(permission => permission.Description).HasMaxLength(250).IsRequired();
        builder.HasIndex(permission => permission.Code).IsUnique();
        builder.Ignore(permission => permission.RoleId);
        builder.Ignore(permission => permission.Name);
        builder.Ignore(permission => permission.Role);
    }
}
