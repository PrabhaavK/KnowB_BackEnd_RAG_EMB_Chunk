using KnowledgeBase.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KnowledgeBase.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203163000_AddRbacSchema")]
public partial class AddRbacSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Contact",
            table: "Users",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "Designation",
            table: "Users",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CreatedAtUtc",
            table: "Users",
            type: "datetimeoffset",
            nullable: false,
            defaultValueSql: "SYSUTCDATETIME()");

        migrationBuilder.AddColumn<int>(
            name: "CreatedByUserId",
            table: "Users",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ModifiedAtUtc",
            table: "Users",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ModifiedByUserId",
            table: "Users",
            type: "int",
            nullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Username",
            table: "Users",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)");

        migrationBuilder.AlterColumn<string>(
            name: "Email",
            table: "Users",
            type: "nvarchar(256)",
            maxLength: 256,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)");

        migrationBuilder.AlterColumn<string>(
            name: "PasswordHash",
            table: "Users",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)");

        migrationBuilder.CreateTable(
            name: "Roles",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Description = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Roles", role => role.Id));

        migrationBuilder.CreateTable(
            name: "UserRoles",
            columns: table => new
            {
                UserId = table.Column<int>(type: "int", nullable: false),
                RoleId = table.Column<int>(type: "int", nullable: false),
                AssignedAtUtc = table.Column<DateTimeOffset>(
                    type: "datetimeoffset",
                    nullable: false,
                    defaultValueSql: "SYSUTCDATETIME()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserRoles", userRole => new { userRole.UserId, userRole.RoleId });
                table.ForeignKey(
                    name: "FK_UserRoles_Roles_RoleId",
                    column: userRole => userRole.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_UserRoles_Users_UserId",
                    column: userRole => userRole.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Permissions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RoleId = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Permissions", permission => permission.Id);
                table.ForeignKey(
                    name: "FK_Permissions_Roles_RoleId",
                    column: permission => permission.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "Roles",
            columns: new[] { "Id", "Description", "Name" },
            values: new object[,]
            {
                { 1, "System administrator", "Admin" },
                { 2, "Knowledge base customer", "Customer" },
                { 3, "Knowledge base operator", "Operator" },
                { 4, "Knowledge base employee", "Employee" }
            });

        migrationBuilder.InsertData(
            table: "Permissions",
            columns: new[] { "Id", "RoleId", "Name", "Description" },
            values: new object[,]
            {
                { 1, 1, "Users.Read", "Read user records" },
                { 2, 1, "Users.Create", "Create user records" },
                { 3, 1, "Users.Update", "Update user records" },
                { 4, 1, "Users.Delete", "Delete user records" },
                { 5, 1, "Roles.Read", "Read roles" },
                { 6, 1, "Roles.Create", "Create roles" },
                { 7, 1, "Roles.Update", "Update roles" },
                { 8, 1, "Roles.Delete", "Delete roles" },
                { 9, 1, "Permissions.Read", "Read permissions" },
                { 10, 1, "Permissions.Create", "Create permissions" },
                { 11, 1, "Permissions.Update", "Update permissions" },
                { 12, 1, "Permissions.Delete", "Delete permissions" },
                { 13, 1, "KnowledgeBase.Read", "Read knowledge base articles" },
                { 14, 1, "KnowledgeBase.Create", "Create knowledge base articles" },
                { 15, 1, "KnowledgeBase.Update", "Update knowledge base articles" },
                { 16, 1, "KnowledgeBase.Delete", "Delete knowledge base articles" },
                { 17, 2, "KnowledgeBase.Read", "Read knowledge base articles" },
                { 18, 3, "KnowledgeBase.Read", "Read knowledge base articles" },
                { 19, 3, "KnowledgeBase.Create", "Create knowledge base articles" },
                { 20, 3, "KnowledgeBase.Update", "Update knowledge base articles" },
                { 21, 4, "KnowledgeBase.Read", "Read knowledge base articles" }
            });

        migrationBuilder.Sql(
            """
            INSERT INTO [UserRoles] ([UserId], [RoleId])
            SELECT [u].[Id],
                   CASE UPPER([u].[Role])
                       WHEN N'ADMIN' THEN 1
                       WHEN N'OPERATOR' THEN 3
                       WHEN N'EMPLOYEE' THEN 4
                       ELSE 2
                   END
            FROM [Users] AS [u];
            """);

        migrationBuilder.DropColumn(
            name: "Role",
            table: "Users");

        migrationBuilder.CreateIndex(
            name: "IX_Roles_Name",
            table: "Roles",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Permissions_RoleId_Name",
            table: "Permissions",
            columns: new[] { "RoleId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_UserRoles_RoleId",
            table: "UserRoles",
            column: "RoleId");

        migrationBuilder.CreateIndex(
            name: "IX_Users_CreatedByUserId",
            table: "Users",
            column: "CreatedByUserId");

        migrationBuilder.CreateIndex(
            name: "IX_Users_ModifiedByUserId",
            table: "Users",
            column: "ModifiedByUserId");

        migrationBuilder.AddForeignKey(
            name: "FK_Users_Users_CreatedByUserId",
            table: "Users",
            column: "CreatedByUserId",
            principalTable: "Users",
            principalColumn: "Id");

        migrationBuilder.AddForeignKey(
            name: "FK_Users_Users_ModifiedByUserId",
            table: "Users",
            column: "ModifiedByUserId",
            principalTable: "Users",
            principalColumn: "Id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Role",
            table: "Users",
            type: "nvarchar(max)",
            nullable: false,
            defaultValue: "Customer");

        migrationBuilder.Sql(
            """
            UPDATE [u]
            SET [Role] = [r].[Name]
            FROM [Users] AS [u]
            INNER JOIN [UserRoles] AS [ur] ON [ur].[UserId] = [u].[Id]
            INNER JOIN [Roles] AS [r] ON [r].[Id] = [ur].[RoleId]
            WHERE [ur].[RoleId] = (
                SELECT MIN([ur2].[RoleId])
                FROM [UserRoles] AS [ur2]
                WHERE [ur2].[UserId] = [u].[Id]
            );
            """);

        migrationBuilder.DropForeignKey("FK_Users_Users_CreatedByUserId", "Users");
        migrationBuilder.DropForeignKey("FK_Users_Users_ModifiedByUserId", "Users");
        migrationBuilder.DropTable("Permissions");
        migrationBuilder.DropTable("UserRoles");
        migrationBuilder.DropTable("Roles");

        migrationBuilder.DropIndex("IX_Users_CreatedByUserId", "Users");
        migrationBuilder.DropIndex("IX_Users_ModifiedByUserId", "Users");

        migrationBuilder.DropColumn("Contact", "Users");
        migrationBuilder.DropColumn("Designation", "Users");
        migrationBuilder.DropColumn("CreatedAtUtc", "Users");
        migrationBuilder.DropColumn("CreatedByUserId", "Users");
        migrationBuilder.DropColumn("ModifiedAtUtc", "Users");
        migrationBuilder.DropColumn("ModifiedByUserId", "Users");

        migrationBuilder.AlterColumn<string>(
            name: "Username",
            table: "Users",
            type: "nvarchar(max)",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(100)",
            oldMaxLength: 100);

        migrationBuilder.AlterColumn<string>(
            name: "Email",
            table: "Users",
            type: "nvarchar(max)",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(256)",
            oldMaxLength: 256);

        migrationBuilder.AlterColumn<string>(
            name: "PasswordHash",
            table: "Users",
            type: "nvarchar(max)",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(500)",
            oldMaxLength: 500);
    }
}
