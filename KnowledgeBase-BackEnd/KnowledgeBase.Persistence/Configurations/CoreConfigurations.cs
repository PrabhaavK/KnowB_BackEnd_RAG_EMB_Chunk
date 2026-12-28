using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.ToTable("Projects", "core");
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(2000);
        b.Property(x => x.Status).HasDefaultValue(ProjectStatus.Active).HasSentinel(ProjectStatus.Active);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Members).WithOne().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.Navigation(x => x.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ProjectMemberConfiguration : IEntityTypeConfiguration<ProjectMember>
{
    public void Configure(EntityTypeBuilder<ProjectMember> b)
    {
        b.ToTable("ProjectMembers", "core");
        b.HasKey(x => new { x.ProjectId, x.UserId });
        b.Property(x => x.RoleCode).HasMaxLength(32).IsRequired();
        b.Property(x => x.IsActive).HasDefaultValue(true).HasSentinel(true);
        b.Property(x => x.JoinedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.UserId, x.IsActive, x.ProjectId }).IncludeProperties(x => x.RoleCode);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ProjectRole>().WithMany().HasForeignKey(x => x.RoleCode).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ProjectAccessRequestConfiguration : IEntityTypeConfiguration<ProjectAccessRequest>
{
    public void Configure(EntityTypeBuilder<ProjectAccessRequest> b)
    {
        b.ToTable("ProjectAccessRequests", "core");
        b.HasKey(x => x.Id);
        b.Property(x => x.RequestedRoleCode).HasMaxLength(32).IsRequired();
        b.Property(x => x.Message).HasMaxLength(1000);
        b.Property(x => x.DecisionNote).HasMaxLength(1000);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        // One open request per user and project; history rows are unrestricted.
        b.HasIndex(x => new { x.ProjectId, x.UserId }).IsUnique().HasFilter("[Status] = 'Pending'")
            .HasDatabaseName("UX_ProjectAccessRequests_Pending");
        b.HasIndex(x => new { x.Status, x.ProjectId, x.CreatedUtc });
        b.HasIndex(x => new { x.UserId, x.CreatedUtc });
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ProjectRole>().WithMany().HasForeignKey(x => x.RequestedRoleCode).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ProjectRoleConfiguration : IEntityTypeConfiguration<ProjectRole>
{
    public void Configure(EntityTypeBuilder<ProjectRole> b)
    {
        b.ToTable("ProjectRoles", "core");
        b.HasKey(x => x.Code);
        b.Property(x => x.Code).HasMaxLength(32);
        b.Property(x => x.Name).HasMaxLength(80).IsRequired();
        b.Property(x => x.Description).HasMaxLength(300).IsRequired();
        b.HasData(
            new { Code = ProjectRoleCodes.Owner, Name = "Owner", Description = "Full control including members, archive and approvals." },
            new { Code = ProjectRoleCodes.Manager, Name = "Manager", Description = "Manage knowledge, members (non-owner), reviews, onboarding and reports." },
            new { Code = ProjectRoleCodes.Contributor, Name = "Contributor", Description = "Upload documents, run KT sessions, generate drafts and assessments." },
            new { Code = ProjectRoleCodes.Learner, Name = "Learner", Description = "Use AI chat, follow onboarding plans and take assessments." },
            new { Code = ProjectRoleCodes.Viewer, Name = "Viewer", Description = "Read project knowledge and use AI chat." });
    }
}

internal sealed class UserPreferenceConfiguration : IEntityTypeConfiguration<UserPreference>
{
    public void Configure(EntityTypeBuilder<UserPreference> b)
    {
        b.ToTable("UserPreferences", "core");
        b.HasKey(x => x.UserId);
        b.Property(x => x.TimeZone).HasMaxLength(80).IsRequired();
        b.Property(x => x.Locale).HasMaxLength(16).IsRequired();
        b.Property(x => x.Theme).HasMaxLength(16).IsRequired();
        b.HasOne<ApplicationUser>().WithOne().HasForeignKey<UserPreference>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
