namespace KnowledgeBase.Domain.Entities;

public class Permission
{
    public int Id { get; set; }

    public int RoleId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

    public Role Role { get; set; } = null!;

    public ICollection<RolePermission> RolePermissions { get; set; } = [];
}
