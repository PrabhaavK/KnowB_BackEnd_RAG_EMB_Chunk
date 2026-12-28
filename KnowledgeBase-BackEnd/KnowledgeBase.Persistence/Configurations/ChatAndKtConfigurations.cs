using KnowledgeBase.Domain.Entities.Chat;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.KnowledgeTransfer;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> b)
    {
        b.ToTable("Conversations", "chat");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Conversations_Project_Id");
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.IsArchived).HasDefaultValue(false);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.ProjectId, x.OwnerUserId, x.UpdatedUtc }).IsDescending(false, false, true);
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> b)
    {
        b.ToTable("Messages", "chat", t => t.HasCheckConstraint("CK_Messages_Sequence", "[SequenceNo] > 0"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Messages_Project_Id");
        b.HasIndex(x => new { x.ConversationId, x.SequenceNo }).IsUnique();
        b.HasIndex(x => x.RequestId);
        b.Property(x => x.Content).IsRequired();
        b.Property(x => x.ModelName).HasMaxLength(150);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.HasOne<Conversation>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.ConversationId })
            .HasPrincipalKey(c => new { c.ProjectId, c.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Citations).WithOne()
            .HasForeignKey(c => new { c.ProjectId, c.MessageId })
            .HasPrincipalKey(m => new { m.ProjectId, m.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.Navigation(x => x.Citations).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class MessageCitationConfiguration : IEntityTypeConfiguration<MessageCitation>
{
    public void Configure(EntityTypeBuilder<MessageCitation> b)
    {
        b.ToTable("MessageCitations", "chat", t => t.HasCheckConstraint("CK_Citations_Ordinal", "[Ordinal] > 0"));
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.MessageId, x.Ordinal }).IsUnique();
        b.Property(x => x.RelevanceScore).HasPrecision(9, 6);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.HasOne<DocumentChunk>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.ChunkId })
            .HasPrincipalKey(c => new { c.ProjectId, c.Id })
            .OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class KtSessionConfiguration : IEntityTypeConfiguration<KtSession>
{
    public void Configure(EntityTypeBuilder<KtSession> b)
    {
        b.ToTable("Sessions", "kt", t => t.HasCheckConstraint("CK_Sessions_Times", "[EndUtc] > [StartUtc]"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Sessions_Project_Id");
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasDefaultValue(KtSessionStatus.Draft).HasSentinel(KtSessionStatus.Draft);
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.ProjectId, x.StartUtc });
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.HostUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Participants).WithOne()
            .HasForeignKey(p => new { p.ProjectId, p.SessionId })
            .HasPrincipalKey(s => new { s.ProjectId, s.Id })
            .OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Transcripts).WithOne()
            .HasForeignKey(t => new { t.ProjectId, t.SessionId })
            .HasPrincipalKey(s => new { s.ProjectId, s.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.Navigation(x => x.Participants).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.Transcripts).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class SessionParticipantConfiguration : IEntityTypeConfiguration<SessionParticipant>
{
    public void Configure(EntityTypeBuilder<SessionParticipant> b)
    {
        b.ToTable("SessionParticipants", "kt");
        b.HasKey(x => new { x.SessionId, x.UserId });
        b.Property(x => x.AttendanceStatus).HasDefaultValue(AttendanceStatus.Invited).HasSentinel(AttendanceStatus.Invited);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class TranscriptConfiguration : IEntityTypeConfiguration<Transcript>
{
    public void Configure(EntityTypeBuilder<Transcript> b)
    {
        b.ToTable("Transcripts", "kt", t => t.HasCheckConstraint("CK_Transcripts_Revision", "[RevisionNo] > 0"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Transcripts_Project_Id");
        b.HasIndex(x => new { x.SessionId, x.RevisionNo }).IsUnique();
        b.Property(x => x.Status).HasDefaultValue(ReviewStatus.Draft).HasSentinel(ReviewStatus.Draft);
        b.HasOne<DocumentVersion>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.DocumentVersionId })
            .HasPrincipalKey(v => new { v.ProjectId, v.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}
