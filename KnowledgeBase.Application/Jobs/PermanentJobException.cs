namespace KnowledgeBase.Application.Jobs;

public sealed class PermanentJobException(string safeErrorCode) : Exception(safeErrorCode)
{
    public string SafeErrorCode { get; } = safeErrorCode;
}

public sealed class JobLeaseLostException()
    : InvalidOperationException("The job lease is no longer owned by this worker.");
