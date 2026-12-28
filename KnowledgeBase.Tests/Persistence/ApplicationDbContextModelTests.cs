using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KnowledgeBase.Tests.Persistence;

public class ApplicationDbContextModelTests
{
    [Fact]
    public void Model_ContainsCompleteEntitySet()
    {
        using var context = CreateContext();
        var types = context.Model.GetEntityTypes()
            .Select(type => type.ClrType)
            .ToHashSet();

        Assert.Contains(typeof(User), types);
        Assert.Contains(typeof(UserRole), types);
        Assert.Contains(typeof(Role), types);
        Assert.Contains(typeof(Permission), types);
        Assert.Contains(typeof(RolePermission), types);
        Assert.Contains(typeof(RefreshToken), types);
        Assert.Contains(typeof(Project), types);
        Assert.Contains(typeof(ProjectMember), types);
        Assert.Contains(typeof(Document), types);
        Assert.Contains(typeof(DocumentChunk), types);
        Assert.Contains(typeof(ChatSession), types);
        Assert.Contains(typeof(ChatMessage), types);
        Assert.Contains(typeof(BackgroundJob), types);
    }

    [Fact]
    public void Model_HasRequiredIndexesAndLengths()
    {
        using var context = CreateContext();
        var model = context.Model;

        AssertUniqueIndex(model, typeof(User), "Email");
        AssertUniqueIndex(model, typeof(Role), "Name");
        AssertUniqueIndex(model, typeof(Permission), "Code");
        AssertUniqueIndex(model, typeof(Project), "Name");
        AssertUniqueIndex(model, typeof(RefreshToken), "TokenHash");

        AssertIndex(model, typeof(Document), "ProjectId", "Status");
        AssertIndex(model, typeof(DocumentChunk), "ProjectId");
        AssertIndex(model, typeof(ChatSession), "UserId", "ProjectId", "UpdatedAt");
        AssertIndex(model, typeof(ChatMessage), "SessionId", "CreatedAt");
        AssertIndex(model, typeof(BackgroundJob), "Status", "AvailableAtUtc");
        AssertIndex(model, typeof(BackgroundJob), "Status", "LeaseExpiresAtUtc");

        AssertMaxLength(model, typeof(User), "FullName", 150);
        AssertMaxLength(model, typeof(User), "Email", 256);
        AssertMaxLength(model, typeof(Project), "Name", 150);
        AssertMaxLength(model, typeof(Document), "FileName", 260);
        AssertMaxLength(model, typeof(Document), "StoredPath", 500);
        AssertMaxLength(model, typeof(ChatSession), "Title", 200);
    }

    [Fact]
    public void Model_HasCompositeKeysAndRequiredCascadeRules()
    {
        using var context = CreateContext();
        var model = context.Model;

        AssertCompositeKey(model, typeof(UserRole), "UserId", "RoleId");
        AssertCompositeKey(model, typeof(RolePermission), "RoleId", "PermissionId");
        AssertCompositeKey(model, typeof(ProjectMember), "ProjectId", "UserId");

        AssertCascade(model, typeof(DocumentChunk), typeof(Document),
            DeleteBehavior.Cascade);
        AssertCascade(model, typeof(ChatMessage), typeof(ChatSession),
            DeleteBehavior.Cascade);
        AssertCascade(model, typeof(ProjectMember), typeof(Project),
            DeleteBehavior.Cascade);

        AssertCascade(model, typeof(Document), typeof(Project),
            DeleteBehavior.Restrict);
        AssertCascade(model, typeof(RefreshToken), typeof(User),
            DeleteBehavior.Restrict);
    }

    [Fact]
    public void Embedding_IsMappedToVector768()
    {
        using var context = CreateContext();
        var property = context.Model
            .FindEntityType(typeof(DocumentChunk))!
            .FindProperty(nameof(DocumentChunk.Embedding))!;

        Assert.Equal("vector(768)", property.GetColumnType());
    }

    [Fact]
    public void Enums_AreStoredAsStrings()
    {
        using var context = CreateContext();
        var model = context.Model;

        AssertConverterString(model, typeof(Document),
            nameof(Document.Status));
        AssertConverterString(model, typeof(ChatMessage),
            nameof(ChatMessage.Role));
        AssertConverterString(model, typeof(BackgroundJob),
            nameof(BackgroundJob.Status));
    }

    private static ApplicationDbContext CreateContext()
    {
        return new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=ModelOnly")
                .Options);
    }

    private static void AssertUniqueIndex(
        IModel model,
        Type entityType,
        params string[] propertyNames)
    {
        var entity = model.FindEntityType(entityType)!;
        Assert.Contains(entity.GetIndexes(), index =>
            index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(propertyNames));
    }

    private static void AssertIndex(
        IModel model,
        Type entityType,
        params string[] propertyNames)
    {
        var entity = model.FindEntityType(entityType)!;
        Assert.Contains(entity.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(propertyNames));
    }

    private static void AssertMaxLength(
        IModel model,
        Type entityType,
        string propertyName,
        int maxLength)
    {
        var property = model.FindEntityType(entityType)!
            .FindProperty(propertyName)!;
        Assert.Equal(maxLength, property.GetMaxLength());
    }

    private static void AssertCompositeKey(
        IModel model,
        Type entityType,
        params string[] propertyNames)
    {
        var entity = model.FindEntityType(entityType)!;
        Assert.True(entity.FindPrimaryKey()!.Properties
            .Select(property => property.Name)
            .SequenceEqual(propertyNames));
    }

    private static void AssertCascade(
        IModel model,
        Type dependentType,
        Type principalType,
        DeleteBehavior deleteBehavior)
    {
        var foreignKey = model.FindEntityType(dependentType)!
            .GetForeignKeys()
            .Single(key => key.PrincipalEntityType.ClrType == principalType);
        Assert.Equal(deleteBehavior, foreignKey.DeleteBehavior);
    }

    private static void AssertConverterString(
        IModel model,
        Type entityType,
        string propertyName)
    {
        var property = model.FindEntityType(entityType)!
            .FindProperty(propertyName)!;
        Assert.Equal(typeof(string), property.GetProviderClrType());
    }
}
