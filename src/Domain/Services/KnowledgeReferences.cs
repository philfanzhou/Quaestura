using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;

namespace Quaestura.Domain.Services;

internal static class KnowledgeReferences
{
    // Call inside the edit/approval transaction. Bindings take this same row lock.
    public static async Task<Knowledge?> FindForUpdateAsync(QuaesturaDbContext db, Guid id)
    {
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM knowledge WHERE id = {id} FOR UPDATE");
        }
        var tracked = db.Knowledges.Local.FirstOrDefault(k => k.Id == id);
        if (tracked != null) await db.Entry(tracked).ReloadAsync();
        return await db.Knowledges.FindAsync(id);
    }

    public static async Task<T> ChangeAsync<T>(QuaesturaDbContext db, Guid questionId,
        Guid[] knowledgeIds, Func<Task<T>> change, CancellationToken ct = default)
    {
        if (!db.Database.IsNpgsql()) return await change();

        return await InTransactionAsync(db, async () =>
        {
            // Stabilize this question's bindings first. Different questions can share points;
            // lock those points in the same order before checking for remaining references.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM question WHERE id = {questionId} FOR UPDATE", ct);
            await LockPointsAsync(db, knowledgeIds);
            ct.ThrowIfCancellationRequested();
            return await change();
        }, ct);
    }

    public static async Task<T> InTransactionAsync<T>(QuaesturaDbContext db, Func<Task<T>> change, CancellationToken ct = default)
    {
        await using var transaction = db.Database.IsNpgsql() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var result = await change();
        if (transaction != null) await transaction.CommitAsync();
        return result;
    }

    private static async Task LockPointsAsync(QuaesturaDbContext db, Guid[] ids)
    {
        if (ids.Length > 0 && db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM knowledge WHERE id = ANY({ids}) ORDER BY id FOR UPDATE");
    }

    public static async Task RemoveBindingsAsync(QuaesturaDbContext db, Guid questionId)
    {
        var relations = await db.QuestionKnowledges.Where(r => r.QuestionId == questionId).ToListAsync();
        if (relations.Count == 0) return;

        var ids = relations.Select(r => r.KnowledgeId).ToArray();
        // The caller already holds the question lock. Reuse the bindings read for
        // deletion and keep the ordered point locks before checking other references.
        await LockPointsAsync(db, ids);
        var unused = await db.Knowledges.Where(k => ids.Contains(k.Id)
            && !k.QuestionKnowledges.Any(r => r.QuestionId != questionId)).ToListAsync();
        foreach (var knowledge in unused) SetReferenced(db, knowledge, false);
        db.QuestionKnowledges.RemoveRange(relations);
    }

    public static void SetReferenced(QuaesturaDbContext db, Knowledge knowledge, bool value)
    {
        knowledge.IsReferenced = value;
        // A batch can reuse a tracked point across transactions. Persist the value even if
        // it matches the tracked original but another request changed it in the meantime.
        db.Entry(knowledge).Property(k => k.IsReferenced).IsModified = true;
    }
}
