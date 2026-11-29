using Microsoft.EntityFrameworkCore;
using Npgsql;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Xunit;

namespace Quaestura.Tests.Database;

[Collection(MigrationIntegrationCollection.Name)]
public sealed class TagBindingTests(PostgreSqlMigrationFixture fixture)
{
    [Fact]
    public async Task DeletingQuestionsChangesLiveUsageFromTwoToOneToZero()
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var seed = fixture.CreateContext(database);
            await seed.Database.MigrateAsync();
            var first = new Question();
            var second = new Question();
            var tag = new Tag { Name = "Review", UsageCount = 0 };
            var unused = new Tag { Name = "Old", UsageCount = 90 };
            seed.AddRange(first, second, tag, unused);
            await seed.SaveChangesAsync();
            var bindings = new QuestionTagService(seed);
            Assert.Equal(1, await bindings.TagAsync(first.Id, [tag.Id]));
            Assert.Equal(1, await bindings.TagAsync(second.Id, [tag.Id]));
            Assert.Equal(0, await bindings.TagAsync(second.Id, [tag.Id]));

            await using var read = fixture.CreateContext(database);
            var tags = new TagService(read);
            Assert.Equal(2, (await tags.GetAsync(tag.Id))!.UsageCount);
            var (items, _, _) = await tags.ListAsync(1, 1, null, "usageCount");
            var top = Assert.Single(items);
            Assert.Equal((tag.Id, 2), (top.Id, top.UsageCount));
            Assert.Equal((false, true), await tags.DeleteAsync(tag.Id));
            Assert.Equal(0, (await tags.GetAsync(unused.Id))!.UsageCount);
            Assert.Equal((true, false), await tags.DeleteAsync(unused.Id));

            // Use independent edit contexts so the database cascades the bindings.
            foreach (var (id, remaining) in new[] { (first.Id, 1), (second.Id, 0) })
            {
                await using var edit = fixture.CreateContext(database);
                Assert.True(await new QuestionService(edit).DeleteAsync(id));
                Assert.Equal(remaining, (await tags.GetAsync(tag.Id))!.UsageCount);
                var (page, _, _) = await tags.ListAsync(1, 10, null, "usageCount");
                Assert.Equal(remaining, Assert.Single(page).UsageCount);
                Assert.Equal((remaining == 0, remaining > 0), await tags.DeleteAsync(tag.Id));
            }
            Assert.Null(await tags.GetAsync(tag.Id));
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentTaggingAndDeletionRespectTheWinner(bool bindFirst)
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            await using var observer = fixture.CreateContext(database);
            await observer.Database.MigrateAsync();
            var tag = new Tag { Name = "Review" };
            var question = new Question();
            observer.AddRange(tag, question);
            await observer.SaveChangesAsync();

            await using var first = fixture.CreateContext(database);
            await using var second = fixture.CreateContext(database);
            await second.Database.OpenConnectionAsync();
            var waiter = ((NpgsqlConnection)second.Database.GetDbConnection()).ProcessID;
            await using var transaction = await first.Database.BeginTransactionAsync();
            async Task CommitWhenBlocked()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (await observer.Database.SqlQuery<int>(
                    $"SELECT cardinality(pg_blocking_pids({waiter})) AS \"Value\"").SingleAsync(timeout.Token) == 0)
                    await Task.Delay(20, timeout.Token);
                await transaction.CommitAsync();
            }

            if (bindFirst)
            {
                Assert.Equal(1, await new QuestionTagService(first).TagAsync(question.Id, [tag.Id]));
                var deletion = new TagService(second).DeleteAsync(tag.Id);
                await CommitWhenBlocked();
                Assert.Equal((false, true), await deletion);
            }
            else
            {
                Assert.Equal((true, false), await new TagService(first).DeleteAsync(tag.Id));
                var binding = new QuestionTagService(second).TagAsync(question.Id, [tag.Id]);
                await CommitWhenBlocked();
                Assert.Equal(0, await binding);
            }
            Assert.Equal(bindFirst, await observer.Tags.AnyAsync(t => t.Id == tag.Id));
            Assert.Equal(bindFirst, await observer.QuestionTags.AnyAsync(r => r.TagId == tag.Id && r.QuestionId == question.Id));
        }
        finally
        {
            await fixture.DropDatabaseAsync(database);
        }
    }
}
