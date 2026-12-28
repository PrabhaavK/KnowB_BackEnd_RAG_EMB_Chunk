using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Persistence;

namespace KnowledgeBase.Application.Abstractions.Agents;

/// <summary>Executes a queued workflow run (KT summary, documentation, onboarding, assessment, gap analysis).</summary>
public interface IWorkflowExecutor
{
    Task ExecuteAsync(ClaimedJob job, IJobProgressReporter progress, CancellationToken ct);
}

/// <summary>Approved prompt templates (ai.PromptVersions) with built-in fallbacks.</summary>
public interface IPromptRegistry
{
    Task<PromptTemplate> GetAsync(string name, CancellationToken ct);
}

public sealed record PromptTemplate(long? VersionId, string Name, string Template);
