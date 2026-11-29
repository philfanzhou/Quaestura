using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;

namespace Quaestura.Domain.Services;

internal static class TagBindings
{
    // Hold the same tag row locks through the reference check and the write. Lock batches
    // in ID order so overlapping batches cannot acquire the same tags in opposite orders.
    public static async Task<T> ChangeAsync<T>(QuaesturaDbContext db, Guid[] tagIds, Func<Task<T>> change,
        Guid? questionId = null)
    {
        if (!db.Database.IsNpgsql()) return await change();
        await using var transaction = db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync() : null;
        if (questionId.HasValue)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM question WHERE id = {questionId.Value} FOR KEY SHARE");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM tag WHERE id = ANY({tagIds}) ORDER BY id FOR UPDATE");
        var result = await change();
        if (transaction != null) await transaction.CommitAsync();
        return result;
    }
}
