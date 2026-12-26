using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Database;

public sealed class PoolReuseTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    [Fact]
    public async Task ReturningAContextClearsPendingRowsAndRequestSpecificSettings()
    {
        var question = new Question { Subject = 2, Grade = 7 };
        var detail = new QuestionContent { QuestionId = question.Id, Content = "Pending" };
        Guid instance;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
            instance = db.ContextId.InstanceId;
            db.Questions.Add(question);
            db.QuestionContents.Add(detail);
            var pending = await new QuestionService(db).GetAsync(question.Id);
            Assert.Same(question, pending?.question);
            Assert.Same(detail, pending?.content);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        }

        await using var next = factory.Services.CreateAsyncScope();
        var reused = next.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        Assert.Equal(instance, reused.ContextId.InstanceId);
        Assert.Empty(reused.ChangeTracker.Entries());
        Assert.True(reused.ChangeTracker.AutoDetectChangesEnabled);
        Assert.Equal(QueryTrackingBehavior.TrackAll, reused.ChangeTracker.QueryTrackingBehavior);
        Assert.Null(await new QuestionService(reused).GetAsync(question.Id));
    }
}
