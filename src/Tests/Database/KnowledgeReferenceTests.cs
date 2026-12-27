using Microsoft.EntityFrameworkCore;
using Npgsql;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Quaestura.Service.Endpoints;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Quaestura.Tests.Database;

[Collection(MigrationIntegrationCollection.Name)]
public sealed class KnowledgeReferenceTests(PostgreSqlMigrationFixture fixture)
{
    [Theory]
    [InlineData("replace")]
    [InlineData("delete")]
    [InlineData("disconnect")]
    [InlineData("change-content")]
    [InlineData("change-classification")]
    public async Task StagedPicturesRevalidateAgainstTheLatestCommit(string action)
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            static string Key() => $"questions/2026/01/05/{Guid.NewGuid():N}/0_qv2_{Guid.NewGuid():N}.png";
            var old = Key();
            var staged = Key();
            var next = Key();
            await using var setup = fixture.CreateContext(database);
            await setup.Database.MigrateAsync();
            var (item, _) = await new QuestionService(setup).AddAsync("fixture", new Question(), null, [old], 2, 7);
            Question Edit() => new() { Id = item.Id, Grade = 7, Subject = 2 };
            await using var first = fixture.CreateContext(database);
            await using var second = fixture.CreateContext(database);
            using var request = new CancellationTokenSource();
            var discarded = new List<string>();
            var uploads = 0;
            var other = new QuestionService(second);
            async Task<List<string>?> UploadAsync()
            {
                uploads++;
                Assert.Null(first.Database.CurrentTransaction);
                Assert.Equal(System.Data.ConnectionState.Closed, first.Database.GetDbConnection().State);
                // This writer can finish before the first storage call returns.
                if (action == "disconnect") request.Cancel();
                else if (action == "delete")
                {
                    Assert.True(await other.DeleteAsync(item.Id));
                }
                else if (action == "change-classification")
                {
                    var move = Edit();
                    move.Grade = 8;
                    Assert.True((await other.UpdateWithPicturesAsync(move, null,
                        () => Task.FromResult<List<string>?>(null))).Updated);
                    var point = new Knowledge { Name = "Angles", Subject = 2, Grade = 8 };
                    second.Add(point);
                    await second.SaveChangesAsync();
                    Assert.Equal(1, await new QuestionKnowledgeService(second)
                        .BindKnowledgePointsAsync(item.Id, [(point.Id, 1)], 2, 8));
                }
                else
                {
                    var content = action == "change-content"
                        ? new QuestionContent { ContentFormat = "rich", Content = "[[image:2]]" }
                        : null;
                    var result = await other.UpdateWithPicturesAsync(Edit(), content,
                        () => Task.FromResult<List<string>?>([next, Key()]), 2);
                    Assert.Equal(old, Assert.Single(result.RetiredPictures));
                }
                return [staged];
            }

            var pending = new QuestionService(first).UpdateWithPicturesAsync(Edit(), null,
                UploadAsync, 1, discardStagedAsync: paths =>
                {
                    discarded.AddRange(paths);
                    return Task.CompletedTask;
                }, ct: request.Token);
            if (action == "disconnect")
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            else if (action == "change-content")
                await Assert.ThrowsAsync<InvalidQuestionPresentation>(() => pending);
            else if (action == "change-classification")
                await Assert.ThrowsAsync<QuestionClassificationConflict>(() => pending);
            else if (action == "delete")
                Assert.False((await pending).Updated);
            else
                Assert.Contains(next, (await pending).RetiredPictures);

            Assert.Equal(1, uploads);
            var current = await setup.Questions.AsNoTracking().SingleOrDefaultAsync();
            if (action == "replace")
            {
                Assert.Empty(discarded);
                Assert.Equal(staged, Assert.Single(QuestionPicture.Read(current!.PicturePaths)).Path);
            }
            else
            {
                Assert.Equal(staged, Assert.Single(discarded));
                if (action == "delete") Assert.Null(current);
                else Assert.Equal(action == "change-content" ? next : old,
                    QuestionPicture.Read(current!.PicturePaths)[0].Path);
            }
        }
        finally { await fixture.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task FreshReadAndEditUseOneSnapshotWithOptionalContent()
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var setup = fixture.CreateContext(database);
            await setup.Database.MigrateAsync();
            var question = new Question { Subject = 2, Grade = 7, Level = 1, Type = 1 };
            await new QuestionService(setup).AddAsync("reader", question,
                new QuestionContent { Content = "Original", CorrectAnswer = "A" }, [], 2, 7);
            var commands = 0;
            var options = new DbContextOptionsBuilder<QuaesturaDbContext>()
                .UseNpgsql(fixture.GetConnectionString(database))
                .LogTo(_ => commands++, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted])
                .Options;
            await using var context = new QuaesturaDbContext(options);
            var service = new QuestionService(context);
            var result = await service.GetAsync(question.Id);
            Assert.Equal("Original", result?.content?.Content);
            Assert.Equal(1, commands);

            context.ChangeTracker.Clear();
            commands = 0;
            var edit = await service.UpdateWithPicturesAsync(question,
                new QuestionContent { Content = "Updated" }, () => Task.FromResult<List<string>?>(null));
            Assert.True(edit.Updated);
            // Question lock, snapshot, and one batched write.
            Assert.InRange(commands, 2, 3);
            context.ChangeTracker.Clear();
            var updated = await service.GetAsync(question.Id);
            Assert.Equal("Updated", updated?.content?.Content);
            Assert.Equal("A", updated?.content?.CorrectAnswer);
            context.ChangeTracker.Clear();
            commands = 0;
            Assert.True(await service.DeleteAsync(question.Id));
            Assert.Equal(3, commands);
        }
        finally { await fixture.DropDatabaseAsync(database); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentMovesBetweenTwoBranchesCommitOnlyOne(bool throughChildren)
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var verify = fixture.CreateContext(database);
            await verify.Database.MigrateAsync();
            var a = new Knowledge { Name = "A" };
            var b = new Knowledge { Name = "B" };
            var childA = new Knowledge { Name = "Child A", ParentId = a.Id };
            var childB = new Knowledge { Name = "Child B", ParentId = b.Id };
            verify.AddRange(a, b, childA, childB);
            await verify.SaveChangesAsync();

            await using var first = fixture.CreateContext(database);
            await using var second = fixture.CreateContext(database);
            await second.Database.OpenConnectionAsync();
            var waiter = ((NpgsqlConnection)second.Database.GetDbConnection()).ProcessID;
            await using var transaction = await first.Database.BeginTransactionAsync();
            var moveA = new Knowledge { Id = a.Id, Name = "Moved A", ParentId = throughChildren ? childB.Id : b.Id };
            var moveB = new Knowledge { Id = b.Id, Name = "Moved B", ParentId = throughChildren ? childA.Id : a.Id };
            Assert.Equal((true, false, false, false), await new KnowledgeService(first).UpdateAsync(moveA, "first"));
            var competing = new KnowledgeService(second).UpdateAsync(moveB, "second");
            await WaitForBlockAsync(verify, waiter);
            await transaction.CommitAsync();
            Assert.Equal((false, false, true, false), await competing);

            var points = await verify.Knowledges.AsNoTracking().ToDictionaryAsync(k => k.Id);
            Assert.Equal(moveA.ParentId, points[a.Id].ParentId);
            Assert.Equal("Moved A", points[a.Id].Name);
            Assert.Null(points[b.Id].ParentId);
            Assert.Equal("B", points[b.Id].Name);
            Assert.Null(points[b.Id].UpdatedAt);
            Assert.Equal(a.Id, points[childA.Id].ParentId);
            Assert.Equal(b.Id, points[childB.Id].ParentId);
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReclassificationAndBindingSerializeInEitherOrder(bool bindFirst)
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var verify = fixture.CreateContext(database);
            await verify.Database.MigrateAsync();
            var question = new Question { Subject = 2, Grade = 7 };
            var point = new Knowledge { Name = "Angles", Subject = 2, Grade = 7 };
            verify.AddRange(question, point);
            await verify.SaveChangesAsync();

            await using var first = fixture.CreateContext(database);
            await using var second = fixture.CreateContext(database);
            await second.Database.OpenConnectionAsync();
            var waiter = ((NpgsqlConnection)second.Database.GetDbConnection()).ProcessID;
            await using var transaction = await first.Database.BeginTransactionAsync();
            Task<QuestionEditResult> Edit(QuaesturaDbContext db) => new QuestionService(db).UpdateWithPicturesAsync(
                new Question { Id = question.Id, Subject = 2, Grade = 8 }, new QuestionContent { Content = "Edited" }, () => Task.FromResult<List<string>?>(null));
            Task<int> Bind(QuaesturaDbContext db) => new QuestionKnowledgeService(db).BindKnowledgePointsAsync(question.Id, [(point.Id, 1)], 2, 7);

            if (bindFirst)
            {
                Assert.Equal(1, await Bind(first));
                var edit = Edit(second);
                await WaitForBlockAsync(verify, waiter);
                await transaction.CommitAsync();
                var conflict = await Assert.ThrowsAsync<QuestionClassificationConflict>(() => edit);
                Assert.Equal(point.Id, Assert.Single(conflict.Points).Id);
            }
            else
            {
                Assert.True((await Edit(first)).Updated);
                var bind = Bind(second);
                await WaitForBlockAsync(verify, waiter);
                await transaction.CommitAsync();
                Assert.Equal(0, await bind);
            }
            Assert.Equal(bindFirst ? 7 : 8, await verify.Questions.Select(q => q.Grade).SingleAsync());
            Assert.Equal(bindFirst, await verify.QuestionKnowledges.AnyAsync());
            Assert.Equal(bindFirst, await verify.Knowledges.Select(k => k.IsReferenced).SingleAsync());
            Assert.Equal(!bindFirst, await verify.QuestionContents.AnyAsync());
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PictureEditAndDeletionReadTheReplacementUnderTheQuestionLock(bool delete)
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var observer = fixture.CreateContext(database);
            await observer.Database.MigrateAsync();
            var item = new Question { Subject = 2, Grade = 7, PicturePaths = QuestionPicture.Pack(["old.png"], null) };
            observer.Questions.Add(item);
            await observer.SaveChangesAsync();
            var oldKey = QuestionPicture.Read(item.PicturePaths).Single().Key(0);

            await using var writer = fixture.CreateContext(database);
            await using var reader = fixture.CreateContext(database);
            await reader.Database.OpenConnectionAsync();
            var waiter = ((NpgsqlConnection)reader.Database.GetDbConnection()).ProcessID;
            await using var transaction = await writer.Database.BeginTransactionAsync();
            var replacement = QuestionPicture.Pack(["new.png"], null);
            await writer.Questions.Where(row => row.Id == item.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.PicturePaths, replacement));

            if (delete)
            {
                var pending = new QuestionService(reader).DeleteWithPicturesAsync(item.Id);
                await WaitForBlockAsync(observer, waiter);
                await transaction.CommitAsync();
                Assert.Equal("new.png", Assert.Single((await pending)!));
                Assert.False(await observer.Questions.AnyAsync());
            }
            else
            {
                var pending = QuestionEndpoints.SetPictureWidthsAsync(item.Id, [new(oldKey, 80)], reader, default);
                await WaitForBlockAsync(observer, waiter);
                await transaction.CommitAsync();
                Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await pending).StatusCode);
                Assert.Equal(replacement, await observer.Questions.Select(row => row.PicturePaths).SingleAsync());
            }
        }
        finally { await fixture.DropDatabaseAsync(database); }
    }

    private static async Task WaitForBlockAsync(QuaesturaDbContext observer, int waiter)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (await observer.Database.SqlQuery<int>(
            $"SELECT cardinality(pg_blocking_pids({waiter})) AS \"Value\"").SingleAsync(timeout.Token) == 0)
            await Task.Delay(20, timeout.Token);
    }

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
            Assert.Equal(1, await bindings.BindKnowledgePointsAsync(first.Id, [(point.Id, 1)], 2, 7));
            Assert.Equal(1, await bindings.BindKnowledgePointsAsync(second.Id, [(point.Id, 1)], 2, 7));

            await using var left = fixture.CreateContext(database);
            await using var right = fixture.CreateContext(database);
            var deletions = await Task.WhenAll(
                new QuestionService(left).DeleteAsync(first.Id),
                new QuestionService(right).DeleteAsync(second.Id));
            Assert.All(deletions, deleted => Assert.True(deleted));
            Assert.False(await writer.Knowledges.Select(k => k.IsReferenced).SingleAsync());
            Assert.False(await writer.QuestionKnowledges.AnyAsync());

            // This context still tracks the point from before the two deletions.
            Assert.Equal(1, await bindings.BindKnowledgePointsAsync(third.Id, [(point.Id, 1)], 2, 7));
            Assert.True(await writer.Knowledges.Select(k => k.IsReferenced).SingleAsync());
            Assert.True(await bindings.RemoveAllBindingsAsync(third.Id));
            Assert.False(await writer.Knowledges.Select(k => k.IsReferenced).SingleAsync());
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }
}
