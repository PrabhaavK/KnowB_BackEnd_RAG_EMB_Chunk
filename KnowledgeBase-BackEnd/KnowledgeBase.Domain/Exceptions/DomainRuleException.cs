namespace KnowledgeBase.Domain.Exceptions;

/// <summary>Business invariant failure. Transport maps this to a safe 422 response.</summary>
public sealed class DomainRuleException(string message) : Exception(message);
