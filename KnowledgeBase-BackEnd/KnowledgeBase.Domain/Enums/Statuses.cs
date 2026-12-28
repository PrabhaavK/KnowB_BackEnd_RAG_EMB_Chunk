namespace KnowledgeBase.Domain.Enums;

// All enums are persisted as stable strings (never ordinal values).

public enum ProjectStatus { Active, Archived }

public enum DocumentStatus { Pending, Processing, Ready, Failed, Revoked }

public enum EmbeddingStatus { Pending, Indexed, Failed, Deleted }

public enum MessageRole { User, Assistant }

public enum MessageStatus { Pending, Completed, Failed, Cancelled }

public enum KtSessionStatus { Draft, Scheduled, Completed, Cancelled }

public enum AttendanceStatus { Invited, Attended, Absent, Declined }

public enum ReviewStatus { Draft, Approved, Rejected }

public enum ArtifactKind { Guide, Summary, TechnicalDoc }

public enum PlanStatus { Draft, Active, Completed, Cancelled }

public enum AssessmentStatus { Draft, Published, Archived }

public enum AttemptStatus { InProgress, Submitted, Scored, Cancelled }

public enum WorkflowStatus { Pending, Running, Succeeded, Failed, Cancelled }

public enum WorkflowKind { KtSummary, TechnicalDoc, OnboardingGuide, Assessment, GapAnalysis }

public enum AgentStepStatus { Running, Succeeded, Failed, Cancelled }

public enum GapSeverity { Low, Medium, High }

public enum GapStatus { Open, InProgress, Resolved, Dismissed }

public enum JobKind { Ingest, Reindex, Cleanup, RunWorkflow }

public enum JobStatus { Pending, Running, RetryScheduled, Succeeded, Failed, Cancelled }

public enum AuditOutcome { Success, Denied, Failed }

public enum AccessRequestStatus { Pending, Approved, Rejected, Cancelled }
