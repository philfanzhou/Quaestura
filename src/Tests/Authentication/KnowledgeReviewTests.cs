using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Xunit;

namespace Quaestura.Tests.Authentication;

public sealed class KnowledgeReviewTests
{
    private const string Queue = "/admin/knowledge-change-requests";

    [Fact]
    public async Task ChangesStayPendingUntilApproved_AndEarlierSnapshotCannotOverwriteTheDecision()
    {
        using var host = new HostedLoginHarness();
        using var scope = host.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var point = new Knowledge { Name = "Triangel", Description = "Original", Subject = 1, Grade = 7, IsReferenced = true };
        var question = new Question { Subject = 1, Grade = 7 };
        db.Add(new QuestionKnowledge { Question = question, Knowledge = point });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var path = $"/admin/knowledges/{point.Id}/change-requests";
        using var direct = await host.Bearer(HttpMethod.Post, "/admin/knowledges", "teacher", new { point.Id, name = "Bypass" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, direct.StatusCode);
        foreach (var invalid in new object[] { new { grade = 9, name = "Other" }, new { description = "Original" }, new { name = " " } })
        {
            using var response = await host.Bearer(HttpMethod.Post, path, "student", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var old = await Submit(host, path, new { name = "Earlier" });
        var newer = await Submit(host, path, new { name = "Triangle", description = (string?)null });
        Assert.Equal("Triangel", (await db.Knowledges.AsNoTracking().SingleAsync()).Name);
        using var own = await host.Bearer(HttpMethod.Get, newer, "student", subject: "another-subject", clientId: "school");
        Assert.Equal("pending", (await Data(own)).GetProperty("status").GetString());
        using var other = await host.Bearer(HttpMethod.Get, newer, "student", clientId: "other-school");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);

        using var denied = await host.Bearer(HttpMethod.Get, Queue, "student");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var bearerAdmin = await host.Bearer(HttpMethod.Post, newer + "/approve", "admin");
        Assert.Equal(HttpStatusCode.Forbidden, bearerAdmin.StatusCode);
        var admin = await host.SignedIn();
        using var missingCsrf = await host.Send(HttpMethod.Post, newer + "/approve", new BrowserSession(admin.Cookie, null));
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        using var before = await host.Send(HttpMethod.Get, Queue, admin);
        var list = await Data(before);
        Assert.Equal(2, list.GetArrayLength());
        Assert.All(list.EnumerateArray(), item =>
        {
            Assert.Equal(1, item.GetProperty("referenceCount").GetInt32());
            Assert.False(item.GetProperty("isStale").GetBoolean());
            Assert.Equal("Triangel", item.GetProperty("currentName").GetString());
        });
        using var approval = await host.Send(HttpMethod.Post, newer + "/approve", admin);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        using var after = await host.Send(HttpMethod.Get, Queue, admin);
        var remaining = Assert.Single((await Data(after)).EnumerateArray());
        Assert.True(remaining.GetProperty("isStale").GetBoolean());
        Assert.Equal("Triangle", remaining.GetProperty("currentName").GetString());
        using var stale = await host.Send(HttpMethod.Post, old + "/approve", admin);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var status = await host.Bearer(HttpMethod.Get, old, "student", clientId: "school");
        Assert.Equal("stale", (await Data(status)).GetProperty("status").GetString());
        using var approved = await host.Bearer(HttpMethod.Get, newer, "student", clientId: "school");
        Assert.Equal("approved", (await Data(approved)).GetProperty("status").GetString());
        using var replay = await host.Send(HttpMethod.Post, newer + "/reject", admin, new { reason = "Late" });
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        var saved = await db.Knowledges.AsNoTracking().SingleAsync();
        Assert.Equal((point.Id, "Triangle", (string?)null, 1, 7, true),
            (saved.Id, saved.Name, saved.Description, saved.Subject, saved.Grade, saved.IsReferenced));
        Assert.Equal(point.Id, (await db.QuestionKnowledges.SingleAsync()).KnowledgeId);
    }

    [Fact]
    public async Task UnusedPointsRemainEditable_AndRejectingAProposalPreservesThePoint()
    {
        using var host = new HostedLoginHarness();
        using var scope = host.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var point = new Knowledge { Name = "Geometry", Description = "First" };
        db.Add(point);
        await db.SaveChangesAsync();
        var path = $"/admin/knowledges/{point.Id}/change-requests";
        using var unused = await host.Bearer(HttpMethod.Post, path, "student", new { description = "Second" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unused.StatusCode);
        using var direct = await host.Bearer(HttpMethod.Post, "/admin/knowledges", "student",
            new { point.Id, name = "Angles", description = "Second", subject = 2, grade = 6 });
        Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        db.ChangeTracker.Clear();
        var current = await db.Knowledges.SingleAsync();
        current.IsReferenced = true;
        db.Add(new QuestionKnowledge { Knowledge = current, Question = new Question { Subject = 2, Grade = 6 } });
        await db.SaveChangesAsync();
        var request = await Submit(host, path, new { description = "Third" });
        var admin = await host.SignedIn();
        using var missingReason = await host.Send(HttpMethod.Post, request + "/reject", admin, new { reason = " " });
        Assert.Equal(HttpStatusCode.BadRequest, missingReason.StatusCode);
        using var reject = await host.Send(HttpMethod.Post, request + "/reject", admin, new { reason = "Already explained." });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        using var receipt = await host.Bearer(HttpMethod.Get, request, "student", clientId: "school");
        var data = await Data(receipt);
        Assert.Equal("rejected", data.GetProperty("status").GetString());
        Assert.Equal("Already explained.", data.GetProperty("reviewNote").GetString());
        Assert.Equal("Angles", data.GetProperty("proposedName").GetString());
        Assert.Equal("Second", (await db.Knowledges.AsNoTracking().SingleAsync()).Description);
    }

    [Fact]
    public async Task DirectEditsAfterUnbindingInvalidateTheSnapshotEvenWhenTheTextIsRestored()
    {
        using var host = new HostedLoginHarness();
        using var scope = host.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var point = new Knowledge { Name = "Angles", IsReferenced = true };
        var relation = new QuestionKnowledge { Knowledge = point, Question = new Question() };
        db.Add(relation);
        await db.SaveChangesAsync();
        var request = await Submit(host, $"/admin/knowledges/{point.Id}/change-requests", new { description = "Old proposal" });
        using var unbind = await host.Bearer(HttpMethod.Delete, $"/admin/question-knowledges?questionId={relation.QuestionId}", "teacher");
        Assert.Equal(HttpStatusCode.OK, unbind.StatusCode);
        foreach (var name in new[] { "Geometry", "Angles" })
        {
            using var direct = await host.Bearer(HttpMethod.Post, "/admin/knowledges", "teacher", new { point.Id, name });
            Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        }
        var admin = await host.SignedIn();
        using var approve = await host.Send(HttpMethod.Post, request + "/approve", admin);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        using var status = await host.Bearer(HttpMethod.Get, request, "student", clientId: "school");
        Assert.Equal("stale", (await Data(status)).GetProperty("status").GetString());
        var current = await db.Knowledges.AsNoTracking().SingleAsync();
        Assert.Equal("Angles", current.Name);
        Assert.Null(current.Description);
    }

    private static async Task<string> Submit(HostedLoginHarness host, string path, object body)
    {
        using var response = await host.Bearer(HttpMethod.Post, path, "student", body, clientId: "school");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await Data(response)).GetProperty("id").GetGuid();
        Assert.Equal($"{Queue}/{id}", response.Headers.Location!.OriginalString);
        return $"{Queue}/{id}";
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }
}
