using Microsoft.EntityFrameworkCore;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Xunit;

namespace Quaestura.Tests.Database;

[Collection(MigrationIntegrationCollection.Name)]
public sealed class KnowledgeReferenceTests(PostgreSqlMigrationFixture fixture)
{
    [Fact]
    public async Task ConcurrentApprovalsApplyExactlyOneSnapshotAndKeepTheBinding()
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var writer = fixture.CreateContext(database);
            await writer.Database.MigrateAsync();
            var point = new Knowledge { Name = "Lines", IsReferenced = true };
            writer.Add(new QuestionKnowledge { Knowledge = point, Question = new Question() });
            await writer.SaveChangesAsync();
            var service = new KnowledgeChanges(writer);
            var first = (await service.SubmitAsync(point.Id, "owner", "caller", "First", false, null)).Request!;
            var second = (await service.SubmitAsync(point.Id, "owner", "caller", "Second", false, null)).Request!;
            Assert.Equal(2, (await service.PendingAsync(0, 20)).Count);

            await using var left = fixture.CreateContext(database);
            await using var right = fixture.CreateContext(database);
            var results = await Task.WhenAll(
                new KnowledgeChanges(left).ReviewAsync(first.Id, true, "admin", null),
                new KnowledgeChanges(right).ReviewAsync(second.Id, true, "admin", null));
            Assert.Single(results, result => result == ChangeResult.Saved);
            Assert.Single(results, result => result == ChangeResult.Stale);
            var winner = results[0] == ChangeResult.Saved ? first : second;
            var loser = winner == first ? second : first;
            writer.ChangeTracker.Clear();
            Assert.Equal(winner.ProposedName, await writer.Knowledges.Select(k => k.Name).SingleAsync());
            Assert.Equal(point.Id, await writer.QuestionKnowledges.Select(r => r.KnowledgeId).SingleAsync());
            Assert.Equal("approved", (await service.GetOwnAsync(winner.Id, "owner"))!.Status);
            Assert.Equal("stale", (await service.GetOwnAsync(loser.Id, "owner"))!.Status);
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }

    [Fact]
    public async Task ConcurrentDeletesOfSharedQuestions_ReleaseThePointAndAllowRebinding()
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var writer = fixture.CreateContext(database);
            await writer.Database.MigrateAsync();
            var first = new Question { Grade = 7, Subject = 2 };
            var second = new Question { Grade = 7, Subject = 2 };
            var third = new Question { Grade = 7, Subject = 2 };
            var point = new Knowledge { Name = "Geometry", Grade = 7, Subject = 2 };
            writer.AddRange(first, second, third, point);
            await writer.SaveChangesAsync();
            var bindings = new QuestionKnowledgeService(writer);
            Assert.Equal(1, await bindings.TagAsync(first.Id, [(point.Id, 1)], 2, 7));
            Assert.Equal(1, await bindings.TagAsync(second.Id, [(point.Id, 1)], 2, 7));

            await using var left = fixture.CreateContext(database);
            await using var right = fixture.CreateContext(database);
            var deletions = await Task.WhenAll(
                new QuestionService(left).DeleteAsync(first.Id),
                new QuestionService(right).DeleteAsync(second.Id));
            Assert.All(deletions, deleted => Assert.True(deleted));
            Assert.False(await writer.Knowledges.Select(k => k.IsReferenced).SingleAsync());
            Assert.False(await writer.QuestionKnowledges.AnyAsync());

            // This context still tracks the point from before the two deletions.
            Assert.Equal(1, await bindings.TagAsync(third.Id, [(point.Id, 1)], 2, 7));
            Assert.True(await writer.Knowledges.Select(k => k.IsReferenced).SingleAsync());
            Assert.True(await bindings.RemoveAllTagsAsync(third.Id));
            Assert.False(await writer.Knowledges.Select(k => k.IsReferenced).SingleAsync());
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }
}
