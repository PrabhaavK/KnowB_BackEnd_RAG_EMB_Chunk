using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Domain.Constants;
using KnowledgeBase.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using KnowledgeBase.Persistence.DbContexts;

namespace KnowledgeBase.Persistence.Seeding;

public sealed class DbSeeder(
    ApplicationDbContext context,
    IConfiguration configuration,
    ILogger<DbSeeder> logger) : IDbSeeder
{
    public async Task SeedAsync(CancellationToken ct)
    {
        var adminRole = await EnsureRoleAsync(
            RoleNames.Admin, "System administrator", ct);
        var userRole = await EnsureRoleAsync(
            RoleNames.User, "Knowledge base user", ct);

        var permissionDefinitions = new[]
        {
            (PermissionCodes.UsersManage, "Manage users"),
            (PermissionCodes.ProjectsManage, "Manage projects"),
            (PermissionCodes.DocumentsManage, "Manage documents"),
            (PermissionCodes.ChatUse, "Use chat"),
            (PermissionCodes.DashboardView, "View dashboard")
        };

        foreach (var (code, description) in permissionDefinitions)
        {
            var permission = await context.Permissions
                .SingleOrDefaultAsync(item => item.Code == code, ct);

            if (permission is null)
            {
                permission = new Permission
                {
                    Code = code,
                    Description = description
                };
                context.Permissions.Add(permission);
                await context.SaveChangesAsync(ct);
            }
            else if (permission.Description != description)
            {
                permission.Description = description;
            }

            var linkRole = code == PermissionCodes.ChatUse
                ? new[] { adminRole, userRole }
                : new[] { adminRole };

            foreach (var role in linkRole)
            {
                var exists = await context.RolePermissions
                    .AnyAsync(item => item.RoleId == role.Id
                        && item.PermissionId == permission.Id, ct);

                if (!exists)
                {
                    context.RolePermissions.Add(new RolePermission
                    {
                        RoleId = role.Id,
                        PermissionId = permission.Id
                    });
                }
            }
        }

        var adminEmail = configuration["Seed:AdminEmail"];
        var adminFullName = configuration["Seed:AdminFullName"];
        var adminPassword = configuration["Seed:AdminPassword"];

        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            logger.LogWarning(
                "Seed admin password is missing; the seed admin account was skipped.");
            await context.SaveChangesAsync(ct);
            return;
        }

        if (string.IsNullOrWhiteSpace(adminEmail))
        {
            logger.LogWarning(
                "Seed admin email is missing; the seed admin account was skipped.");
            await context.SaveChangesAsync(ct);
            return;
        }

        var admin = await context.Users
            .Include(user => user.UserRoles)
            .SingleOrDefaultAsync(user => user.Email == adminEmail, ct);

        if (admin is null)
        {
            admin = new User
            {
                Username = string.IsNullOrWhiteSpace(adminFullName)
                    ? "System Admin"
                    : adminFullName,
                FullName = string.IsNullOrWhiteSpace(adminFullName)
                    ? "System Admin"
                    : adminFullName,
                Email = adminEmail,
                Contact = string.Empty,
                Designation = "Administrator",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            var passwordHasher = new PasswordHasher<User>();
            admin.PasswordHash = passwordHasher.HashPassword(admin, adminPassword);
            context.Users.Add(admin);
            await context.SaveChangesAsync(ct);
        }

        var adminMembershipExists = await context.UserRoles
            .AnyAsync(item => item.UserId == admin.Id
                && item.RoleId == adminRole.Id, ct);

        if (!adminMembershipExists)
        {
            context.UserRoles.Add(new UserRole
            {
                UserId = admin.Id,
                RoleId = adminRole.Id,
                AssignedAtUtc = DateTimeOffset.UtcNow
            });
        }

        await context.SaveChangesAsync(ct);
    }

    private async Task<Role> EnsureRoleAsync(
        string name,
        string description,
        CancellationToken ct)
    {
        var role = await context.Roles
            .SingleOrDefaultAsync(item => item.Name == name, ct);

        if (role is not null)
        {
            role.Description = description;
            return role;
        }

        role = new Role
        {
            Name = name,
            Description = description
        };
        context.Roles.Add(role);
        await context.SaveChangesAsync(ct);
        return role;
    }
}
