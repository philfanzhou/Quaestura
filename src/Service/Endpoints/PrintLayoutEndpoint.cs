using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;

namespace Quaestura.Service.Endpoints;

internal static class PrintLayoutEndpoint
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Edit(Guid Id, long? LayoutRevision, decimal? AnswerSpaceMm,
        Dictionary<string, decimal>? PictureWidthsMm);

    internal static async Task<IResult> ApplyAsync([FromBody] Edit[] edits, QuaesturaDbContext db, CancellationToken ct)
    {
        if (edits.Length is < 1 or > 20 || edits.Any(e => e == null || e.Id == Guid.Empty ||
            e.LayoutRevision is null or < 0 || e.AnswerSpaceMm < 0 ||
            (e.AnswerSpaceMm == null && e.PictureWidthsMm is not { Count: > 0 }) ||
            e.PictureWidthsMm?.Any(p => p.Key.Length != 64 || !p.Key.All(char.IsAsciiHexDigit) ||
                p.Value is < 1 or > 182) == true) || edits.DistinctBy(e => e.Id).Count() != edits.Length)
            return Results.BadRequest();

        var ids = edits.Select(e => e.Id).ToArray();
        var questions = await db.Questions.Where(q => ids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, ct);
        var skipped = new List<Guid>();
        foreach (var edit in edits)
        {
            if (!questions.TryGetValue(edit.Id, out var question) ||
                question.UpdatedAt.UtcTicks != edit.LayoutRevision || !TryApply(question, edit))
                skipped.Add(edit.Id);
        }
        // UpdatedAt is an EF concurrency token. A racing update rolls back this batch for retry.
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true, skipped });
    }

    private static bool TryApply(Question question, Edit edit)
    {
        var changed = false;
        if (edit.PictureWidthsMm is { Count: > 0 } widths)
        {
            var pictures = QuestionPicture.Read(question.PicturePaths);
            var keys = pictures.Select((p, i) => p.Key(i)).ToArray();
            if (widths.Keys.Except(keys).Any()) return false;
            var values = pictures.Select((p, i) => widths.GetValueOrDefault(keys[i], p.PrintWidthMm)).ToArray();
            if (!values.SequenceEqual(pictures.Select(p => p.PrintWidthMm)))
            {
                question.PicturePaths = QuestionPicture.Pack(pictures.Select(p => p.Path).ToList(), values);
                changed = true;
            }
        }
        if (edit.AnswerSpaceMm is decimal space && space != (question.AnswerSpaceMm ?? Question.DefaultAnswerSpace(question.Type)))
        {
            question.AnswerSpaceMm = space;
            changed = true;
        }
        if (changed) question.UpdatedAt = DateTimeOffset.UtcNow;
        return true;
    }
}
