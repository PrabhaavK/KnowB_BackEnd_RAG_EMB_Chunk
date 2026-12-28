namespace KnowledgeBase.Domain.Common;

public abstract class AggregateRoot<TId> : Entity<TId>, IHasDomainEvents
{
    private readonly List<IDomainEvent> _domainEvents = new();

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}

public static class Guard
{
    public static string Required(string? value, string field, int maxLength)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v))
            throw new Exceptions.DomainRuleException($"{field} is required.");
        if (v.Length > maxLength)
            throw new Exceptions.DomainRuleException($"{field} must be at most {maxLength} characters.");
        return v;
    }

    public static string? Optional(string? value, string field, int maxLength)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.Length > maxLength)
            throw new Exceptions.DomainRuleException($"{field} must be at most {maxLength} characters.");
        return v;
    }

    public static void That(bool condition, string message)
    {
        if (!condition) throw new Exceptions.DomainRuleException(message);
    }
}
