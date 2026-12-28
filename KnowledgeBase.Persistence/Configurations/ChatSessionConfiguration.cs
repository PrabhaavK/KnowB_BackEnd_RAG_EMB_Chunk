using KnowledgeBase.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

public sealed class ChatSessionConfiguration : IEntityTypeConfiguration<ChatSession>
{
    public void Configure(EntityTypeBuilder<ChatSession> builder)
    {
        builder.ToTable("ChatSessions");
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Title).HasMaxLength(200).IsRequired();
        builder.HasIndex(session => new { session.UserId, session.ProjectId, session.UpdatedAt });
        builder.HasOne(session => session.User)
            .WithMany()
            .HasForeignKey(session => session.UserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(session => session.Project)
            .WithMany(project => project.ChatSessions)
            .HasForeignKey(session => session.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
