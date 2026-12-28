using KnowledgeBase.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KnowledgeBase.Persistence.Migrations;

internal static class RbacMigrationModel
{
    internal static void Build(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasAnnotation("ProductVersion", "10.0.9")
            .HasAnnotation("Relational:MaxIdentifierLength", 128);

        SqlServerModelBuilderExtensions.UseIdentityColumns(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.Property(user => user.Id).ValueGeneratedOnAdd();
            SqlServerPropertyBuilderExtensions.UseIdentityColumn(entity.Property(user => user.Id));
            entity.Property(user => user.Username).HasMaxLength(100).IsRequired();
            entity.Property(user => user.Email).HasMaxLength(256).IsRequired();
            entity.Property(user => user.PasswordHash).HasMaxLength(500).IsRequired();
            entity.Property(user => user.Contact).HasMaxLength(50).IsRequired();
            entity.Property(user => user.Designation).HasMaxLength(100).IsRequired();
            entity.Property(user => user.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.Property(user => user.ModifiedAtUtc);
            entity.HasKey(user => user.Id);
            entity.HasIndex(user => user.CreatedByUserId);
            entity.HasIndex(user => user.ModifiedByUserId);
            entity.ToTable("Users");
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.Property(role => role.Id).ValueGeneratedOnAdd();
            SqlServerPropertyBuilderExtensions.UseIdentityColumn(entity.Property(role => role.Id));
            entity.Property(role => role.Name).HasMaxLength(50).IsRequired();
            entity.Property(role => role.Description).HasMaxLength(250).IsRequired();
            entity.HasKey(role => role.Id);
            entity.HasIndex(role => role.Name).IsUnique();
            entity.ToTable("Roles");
            entity.HasData(
                new Role { Id = 1, Name = "Admin", Description = "System administrator" },
                new Role { Id = 2, Name = "Customer", Description = "Knowledge base customer" },
                new Role { Id = 3, Name = "Operator", Description = "Knowledge base operator" },
                new Role { Id = 4, Name = "Employee", Description = "Knowledge base employee" });
        });

        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.Property(userRole => userRole.AssignedAtUtc)
                .HasDefaultValueSql("SYSUTCDATETIME()");
            entity.HasKey(userRole => new { userRole.UserId, userRole.RoleId });
            entity.HasIndex(userRole => userRole.RoleId);
            entity.ToTable("UserRoles");
        });

        modelBuilder.Entity<Permission>(entity =>
        {
            entity.Property(permission => permission.Id).ValueGeneratedOnAdd();
            SqlServerPropertyBuilderExtensions.UseIdentityColumn(
                entity.Property(permission => permission.Id));
            entity.Property(permission => permission.Name).HasMaxLength(100).IsRequired();
            entity.Property(permission => permission.Description).HasMaxLength(250).IsRequired();
            entity.HasKey(permission => permission.Id);
            entity.HasIndex(permission => new { permission.RoleId, permission.Name })
                .IsUnique();
            entity.ToTable("Permissions");
            entity.HasData(
                new Permission { Id = 1, RoleId = 1, Name = "Users.Read", Description = "Read user records" },
                new Permission { Id = 2, RoleId = 1, Name = "Users.Create", Description = "Create user records" },
                new Permission { Id = 3, RoleId = 1, Name = "Users.Update", Description = "Update user records" },
                new Permission { Id = 4, RoleId = 1, Name = "Users.Delete", Description = "Delete user records" },
                new Permission { Id = 5, RoleId = 1, Name = "Roles.Read", Description = "Read roles" },
                new Permission { Id = 6, RoleId = 1, Name = "Roles.Create", Description = "Create roles" },
                new Permission { Id = 7, RoleId = 1, Name = "Roles.Update", Description = "Update roles" },
                new Permission { Id = 8, RoleId = 1, Name = "Roles.Delete", Description = "Delete roles" },
                new Permission { Id = 9, RoleId = 1, Name = "Permissions.Read", Description = "Read permissions" },
                new Permission { Id = 10, RoleId = 1, Name = "Permissions.Create", Description = "Create permissions" },
                new Permission { Id = 11, RoleId = 1, Name = "Permissions.Update", Description = "Update permissions" },
                new Permission { Id = 12, RoleId = 1, Name = "Permissions.Delete", Description = "Delete permissions" },
                new Permission { Id = 13, RoleId = 1, Name = "KnowledgeBase.Read", Description = "Read knowledge base articles" },
                new Permission { Id = 14, RoleId = 1, Name = "KnowledgeBase.Create", Description = "Create knowledge base articles" },
                new Permission { Id = 15, RoleId = 1, Name = "KnowledgeBase.Update", Description = "Update knowledge base articles" },
                new Permission { Id = 16, RoleId = 1, Name = "KnowledgeBase.Delete", Description = "Delete knowledge base articles" },
                new Permission { Id = 17, RoleId = 2, Name = "KnowledgeBase.Read", Description = "Read knowledge base articles" },
                new Permission { Id = 18, RoleId = 3, Name = "KnowledgeBase.Read", Description = "Read knowledge base articles" },
                new Permission { Id = 19, RoleId = 3, Name = "KnowledgeBase.Create", Description = "Create knowledge base articles" },
                new Permission { Id = 20, RoleId = 3, Name = "KnowledgeBase.Update", Description = "Update knowledge base articles" },
                new Permission { Id = 21, RoleId = 4, Name = "KnowledgeBase.Read", Description = "Read knowledge base articles" });
        });

        modelBuilder.Entity<User>()
            .HasOne(user => user.CreatedByUser)
            .WithMany()
            .HasForeignKey(user => user.CreatedByUserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<User>()
            .HasOne(user => user.ModifiedByUser)
            .WithMany()
            .HasForeignKey(user => user.ModifiedByUserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<UserRole>()
            .HasOne(userRole => userRole.User)
            .WithMany(user => user.UserRoles)
            .HasForeignKey(userRole => userRole.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserRole>()
            .HasOne(userRole => userRole.Role)
            .WithMany(role => role.UserRoles)
            .HasForeignKey(userRole => userRole.RoleId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Permission>()
            .HasOne(permission => permission.Role)
            .WithMany(role => role.Permissions)
            .HasForeignKey(permission => permission.RoleId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
