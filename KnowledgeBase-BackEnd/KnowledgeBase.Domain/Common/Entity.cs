namespace KnowledgeBase.Domain.Common;

/// <summary>Base identity. No persistence or transport attributes live in Domain.</summary>
public abstract class Entity<TId>
{
    public TId Id { get; protected set; } = default!;
}

/// <summary>Domain change notification. ProjectId scopes outbox delivery.</summary>
public interface IDomainEvent
{
    long ProjectId { get; }
    DateTime OccurredUtc { get; }

    /// <summary>Minimal, ID-only payload. Evaluated after SaveChanges so identity values are populated.</summary>
    object ToPayload();
}

public interface IHasDomainEvents
{
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

/// <summary>Optimistic concurrency token (SQL rowversion).</summary>
public interface IHasRowVersion
{
    byte[] RowVersion { get; }
}

/// <summary>Entity owned by exactly one project.</summary>
public interface IProjectOwned
{
    long ProjectId { get; }
}
