using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Integration;

public sealed class KnowledgeHierarchyTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    [Fact]
    public async Task MalformedParentOnCreateReturnsBadRequestWithoutAddingAPoint()
    {
        using var client = CreateClient();
        var before = await client.GetFromJsonAsync<JsonObject>("/admin/knowledges");

        using var response = await client.PostAsJsonAsync("/admin/knowledges",
            new { name = "Uncreated point", parentId = "bad-parent" });
        await AssertInvalidParentAsync(response);

        var after = await client.GetFromJsonAsync<JsonObject>("/admin/knowledges");
        Assert.Equal((int)before!["total"]!, (int)after!["total"]!);
    }

    [Fact]
    public async Task MalformedParentOnEditPreservesTheOriginalParentAndFields()
    {
        using var client = CreateClient();
        var parent = await CreateAsync(client, "Fractions");
        var child = await CreateAsync(client, "Proper fractions", parent);
        var before = await ReadAsync(client, child);
        Assert.Equal(parent.ToString(), (string?)before["parentId"]);

        using var response = await client.PostAsJsonAsync("/admin/knowledges", new
        {
            id = child, parentId = parent.ToString()[..^1], name = "Rejected",
            description = "Rejected description", subject = 3, grade = 8
        });
        await AssertInvalidParentAsync(response);
        Assert.True(JsonNode.DeepEquals(before, await ReadAsync(client, child)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankParentMovesAnExistingChildToRoot(string parentId)
    {
        using var client = CreateClient();
        var parent = await CreateAsync(client, $"Parent-{Guid.NewGuid()}");
        var child = await CreateAsync(client, $"Child-{Guid.NewGuid()}", parent);

        using var response = await client.PostAsJsonAsync("/admin/knowledges",
            new { id = child, parentId, name = $"Moved to root {Guid.NewGuid():N}" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await ReadAsync(client, child))["parentId"]);
    }

    [Fact]
    public async Task MovingUnderSelfOrAnyDescendantRejectsTheEntireEdit()
    {
        using var client = CreateClient();
        var root = await CreateAsync(client, "Geometry");
        var child = await CreateAsync(client, "Shapes", root);
        var grandchild = await CreateAsync(client, "Triangles", child);
        var leaf = await CreateAsync(client, "Right triangles", grandchild);
        var before = await ReadAsync(client, root);

        foreach (var parent in new[] { root, child, grandchild, leaf })
        {
            using var response = await EditAsync(client, root, parent);
            await AssertCycleAsync(response);
            Assert.True(JsonNode.DeepEquals(before, await ReadAsync(client, root)));
        }
    }

    [Fact]
    public async Task BranchCanMoveToAnotherParentAndBackToRootWithItsChildren()
    {
        using var client = CreateClient();
        var oldParent = await CreateAsync(client, "Arithmetic");
        var newParent = await CreateAsync(client, "Algebra");
        var branch = await CreateAsync(client, "Operations", oldParent);
        var leaf = await CreateAsync(client, "Addition", branch);

        foreach (var destination in new Guid?[] { newParent, null })
        {
            using var response = await EditAsync(client, branch, destination);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var saved = await ReadAsync(client, branch);
            Assert.Equal(destination?.ToString(), (string?)saved["parentId"]);
            Assert.Equal("Revised", (string?)saved["name"]);
            Assert.Equal(branch.ToString(), (string?)(await ReadAsync(client, leaf))["parentId"]);
        }
    }

    [Fact]
    public async Task ExistingCycleRejectsNewAttachmentsAndAllowsEditsThatKeepTheParent()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var a = new Knowledge { Name = "Legacy A" };
        var b = new Knowledge { Name = "Legacy B", ParentId = a.Id };
        db.AddRange(a, b);
        await db.SaveChangesAsync();
        a.ParentId = b.Id;
        await db.SaveChangesAsync();

        using var client = CreateClient();
        var outside = await CreateAsync(client, "Independent");
        var before = await ReadAsync(client, outside);
        using var rejected = await EditAsync(client, outside, a.Id);
        await AssertCycleAsync(rejected);
        Assert.True(JsonNode.DeepEquals(before, await ReadAsync(client, outside)));

        using var renamed = await EditAsync(client, a.Id, b.Id, "Revised legacy");
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var edited = await ReadAsync(client, a.Id);
        Assert.Equal("Revised legacy", (string?)edited["name"]);
        Assert.Equal(b.Id.ToString(), (string?)edited["parentId"]);
        Assert.Equal(a.Id.ToString(), (string?)(await ReadAsync(client, b.Id))["parentId"]);
    }

    [Fact]
    public async Task MalformedParentFilterOnTheListReturnsBadRequest()
    {
        using var client = CreateClient();
        using var response = await client.GetAsync("/admin/knowledges?parentId=not-a-uuid");
        await AssertInvalidParentAsync(response);
    }

    [Fact]
    public async Task RenamingAnUnreferencedPointOntoAnExistingSubjectGradeNameAnswers409AndKeepsTheOriginal()
    {
        using var client = CreateClient();
        var firstName = $"First-{Guid.NewGuid():N}";
        var first = await CreateAsync(client, firstName);
        var second = await CreateAsync(client, $"Second-{Guid.NewGuid():N}");
        var before = await ReadAsync(client, second);

        using var response = await client.PostAsJsonAsync("/admin/knowledges",
            new { id = second, name = firstName, subject = 2, grade = 7, description = "Changed" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("QUAESTURA_KNOWLEDGE_DUPLICATE", (string?)problem!["quaesturaErrorCode"]);
        Assert.True(JsonNode.DeepEquals(before, await ReadAsync(client, second)));
    }

    private HttpClient CreateClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            QuaesturaApiFactory.CreateToken("https://identity.test.ruoyu.study", "teacher"));
        return client;
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string name, Guid? parentId = null)
    {
        using var response = await client.PostAsJsonAsync("/admin/knowledges",
            new { name, parentId, subject = 2, grade = 7, description = "Original" });
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonObject>();
        return Guid.Parse((string)result!["data"]!["id"]!);
    }

    private static Task<HttpResponseMessage> EditAsync(HttpClient client, Guid id, Guid? parentId, string name = "Revised") =>
        client.PostAsJsonAsync("/admin/knowledges",
            new { id, parentId, name, subject = 3, grade = 8, description = "Changed" });

    private static async Task<JsonObject> ReadAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<JsonObject>($"/admin/knowledges/{id}"))!["data"]!.AsObject();

    private static async Task AssertCycleAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("QUAESTURA_KNOWLEDGE_CYCLE", (string?)problem!["quaesturaErrorCode"]);
    }

    private static async Task AssertInvalidParentAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("QUAESTURA_VALIDATION_FAILED", (string?)problem!["quaesturaErrorCode"]);
        Assert.Equal("parentId must be a valid UUID", (string?)problem["quaesturaValidationErrors"]);
    }
}
