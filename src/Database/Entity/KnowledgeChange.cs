using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Quaestura.Database.Entity;

// Keep the review record readable even if the point is later unbound and deleted.
[Table("knowledge_change")]
[Index(nameof(Status), nameof(SubmittedAt), nameof(Id))]
public sealed class KnowledgeChange
{
    [Column("id")] public Guid Id { get; set; } = Guid.NewGuid();
    [Column("knowledge_id")] public Guid KnowledgeId { get; set; }
    [Column("original_name")] public string OriginalName { get; set; } = "";
    [Column("original_description")] public string? OriginalDescription { get; set; }
    [Column("proposed_name")] public string ProposedName { get; set; } = "";
    [Column("proposed_description")] public string? ProposedDescription { get; set; }
    [Column("base_updated_at")] public DateTimeOffset? BaseUpdatedAt { get; set; }
    [Column("submitted_at")] public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;
    [Column("submitted_by")] public string SubmittedBy { get; set; } = "";
    [Column("owner_key")] public string OwnerKey { get; set; } = "";
    [Column("status"), ConcurrencyCheck] public string Status { get; set; } = "pending";
    [Column("reviewed_at")] public DateTimeOffset? ReviewedAt { get; set; }
    [Column("reviewed_by")] public string? ReviewedBy { get; set; }
    [Column("review_note")] public string? ReviewNote { get; set; }
}
