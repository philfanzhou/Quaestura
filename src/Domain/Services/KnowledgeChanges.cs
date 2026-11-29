using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Quaestura.Database;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

public enum ChangeResult { Saved, NotFound, NotReferenced, NoChanges, Conflict, Stale, DuplicateName }

public sealed record PendingChange(KnowledgeChange Request, string? CurrentName, string? CurrentDescription,
    int ReferenceCount, bool IsStale);

public sealed class KnowledgeChanges(QuaesturaDbContext db)
{
    public async Task<(ChangeResult Result, KnowledgeChange? Request)> SubmitAsync(Guid id, string ownerKey,
        string submittedBy, string? name, bool hasDescription, string? description)
    {
        var point = await db.Knowledges.AsNoTracking().SingleOrDefaultAsync(k => k.Id == id);
        if (point == null) return (ChangeResult.NotFound, null);
        if (!point.IsReferenced) return (ChangeResult.NotReferenced, null);

        var proposal = new KnowledgeChange
        {
            KnowledgeId = id, BaseUpdatedAt = point.UpdatedAt,
            OriginalName = point.Name, OriginalDescription = point.Description,
            ProposedName = name ?? point.Name, ProposedDescription = hasDescription ? description : point.Description,
            OwnerKey = ownerKey, SubmittedBy = submittedBy
        };
        if (proposal.OriginalName == proposal.ProposedName && proposal.OriginalDescription == proposal.ProposedDescription)
            return (ChangeResult.NoChanges, null);

        db.KnowledgeChanges.Add(proposal);
        await db.SaveChangesAsync();
        return (ChangeResult.Saved, proposal);
    }

    public Task<KnowledgeChange?> GetOwnAsync(Guid id, string ownerKey) =>
        db.KnowledgeChanges.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.OwnerKey == ownerKey);

    public Task<List<PendingChange>> PendingAsync(int offset, int limit) =>
        (from change in db.KnowledgeChanges.AsNoTracking()
         where change.Status == "pending"
         join point in db.Knowledges on change.KnowledgeId equals point.Id into points
         from current in points.DefaultIfEmpty()
         orderby change.SubmittedAt, change.Id
         select new PendingChange(change, current == null ? null : current.Name,
             current == null ? null : current.Description,
             db.QuestionKnowledges.Count(r => r.KnowledgeId == change.KnowledgeId),
             current == null || current.UpdatedAt != change.BaseUpdatedAt ||
             current.Name != change.OriginalName || current.Description != change.OriginalDescription))
        .Skip(offset).Take(limit).ToListAsync();

    public async Task<ChangeResult> ReviewAsync(Guid id, bool approve, string reviewer, string? note)
    {
        var request = await db.KnowledgeChanges.SingleOrDefaultAsync(c => c.Id == id);
        if (request == null) return ChangeResult.NotFound;
        if (request.Status != "pending") return ChangeResult.Conflict;

        await using var transaction = approve && db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync() : null;
        if (approve)
        {
            var point = await KnowledgeReferences.FindForUpdateAsync(db, request.KnowledgeId);
            if (point == null || point.UpdatedAt != request.BaseUpdatedAt ||
                point.Name != request.OriginalName || point.Description != request.OriginalDescription)
            {
                request.Status = "stale";
            }
            else
            {
                if (point.Name != request.ProposedName && await db.Knowledges.AnyAsync(k => k.Id != point.Id &&
                    k.Subject == point.Subject && k.Grade == point.Grade && k.Name == request.ProposedName))
                    return ChangeResult.DuplicateName;
                point.Name = request.ProposedName;
                point.Description = request.ProposedDescription;
                // The legacy attribution column is limited to 36 characters; the review retains the full subject.
                point.UpdatedBy = reviewer.Length <= 36 ? reviewer : null;
                point.UpdatedAt = DateTimeOffset.UtcNow;
                request.Status = "approved";
            }
        }
        else
        {
            request.Status = "rejected";
        }
        request.ReviewedBy = reviewer;
        request.ReviewedAt = DateTimeOffset.UtcNow;
        request.ReviewNote = note;
        try
        {
            // UpdatedAt and Status are concurrency tokens. Both updates commit together.
            await db.SaveChangesAsync();
            if (transaction != null) await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return ChangeResult.Conflict;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_knowledge_subject_grade_name" })
        {
            return ChangeResult.DuplicateName;
        }
        return request.Status == "stale" ? ChangeResult.Stale : ChangeResult.Saved;
    }
}
