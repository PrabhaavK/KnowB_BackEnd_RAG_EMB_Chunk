using KnowledgeBase.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace KnowledgeBase.Tests.Persistence;

public sealed class CompleteSchemaMigrationTests
{
    [Fact]
    public void Up_PreservesRoleMappingsBeforeDeduplicatingAndDroppingLegacyRoleId()
    {
        var builder = new MigrationBuilder("Microsoft.EntityFrameworkCore.SqlServer");
        new ExposedCompleteSchema().BuildUp(builder);

        var operations = builder.Operations;
        var createRolePermissions = IndexOf(operations, operation =>
            operation is CreateTableOperation { Name: "RolePermissions" });
        var mappingSqlIndex = IndexOf(operations, operation =>
            operation is SqlOperation sql
            && sql.Sql.Contains("INSERT INTO [RolePermissions]", StringComparison.Ordinal));
        var renameColumn = IndexOf(operations, operation =>
            operation is RenameColumnOperation
            {
                Name: "Name",
                Table: "Permissions",
                NewName: "Code"
            });
        var dropRoleId = IndexOf(operations, operation =>
            operation is SqlOperation sql
            && sql.Sql.Contains(
                "ALTER TABLE [Permissions] DROP COLUMN [RoleId]",
                StringComparison.Ordinal));
        var uniqueCodeIndex = IndexOf(operations, operation =>
            operation is CreateIndexOperation
            {
                Name: "IX_Permissions_Code",
                IsUnique: true
            });

        Assert.True(createRolePermissions < mappingSqlIndex);
        Assert.True(mappingSqlIndex < renameColumn);
        Assert.True(renameColumn < dropRoleId);
        Assert.True(dropRoleId < uniqueCodeIndex);

        var mappingSql = Assert.IsType<SqlOperation>(operations[mappingSqlIndex]).Sql;
        var insertIndex = mappingSql.IndexOf("INSERT INTO [RolePermissions]", StringComparison.Ordinal);
        var deduplicateIndex = mappingSql.IndexOf("DELETE [duplicate]", StringComparison.Ordinal);

        Assert.Contains("SELECT DISTINCT [permission].[RoleId]", mappingSql);
        Assert.Contains("[permission].[Name]", mappingSql);
        Assert.Contains("MIN([Id]) AS [PermissionId]", mappingSql);
        Assert.True(insertIndex >= 0);
        Assert.True(deduplicateIndex > insertIndex);
    }

    [Fact]
    public void Down_RebuildsRoleSpecificPermissionsBeforeDroppingJoinTable()
    {
        var builder = new MigrationBuilder("Microsoft.EntityFrameworkCore.SqlServer");
        new ExposedCompleteSchema().BuildDown(builder);

        var operations = builder.Operations;
        var restoreSqlIndex = IndexOf(operations, operation =>
            operation is SqlOperation sql
            && sql.Sql.Contains("INSERT INTO [Permissions] ([RoleId], [Code], [Description])",
                StringComparison.Ordinal));
        var dropRolePermissions = IndexOf(operations, operation =>
            operation is DropTableOperation { Name: "RolePermissions" });

        Assert.True(restoreSqlIndex >= 0);
        Assert.True(restoreSqlIndex < dropRolePermissions);
        Assert.DoesNotContain(
            operations.OfType<InsertDataOperation>(),
            operation => operation.Table == "Permissions");
    }

    private static int IndexOf(
        IReadOnlyList<MigrationOperation> operations,
        Func<MigrationOperation, bool> predicate)
    {
        for (var index = 0; index < operations.Count; index++)
        {
            if (predicate(operations[index]))
            {
                return index;
            }
        }

        return -1;
    }

    private sealed class ExposedCompleteSchema : CompleteSchema
    {
        public void BuildUp(MigrationBuilder builder) => Up(builder);
        public void BuildDown(MigrationBuilder builder) => Down(builder);
    }
}
