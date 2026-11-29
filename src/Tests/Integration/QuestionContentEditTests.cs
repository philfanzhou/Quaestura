using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Integration;

public sealed class QuestionContentEditTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    [Theory]
    [InlineData("")]
    [InlineData(" \t\n")]
    public async Task ClearingTheOnlyStemRejectsTheEntireEdit(string blank)
    {
        using var client = CreateClient();
        var id = await SeedAsync("Solve 2x + 3 = 11");
        var url = $"/admin/questions/{id}";
        var before = await client.GetFromJsonAsync<JsonObject>(url);
        using var rejected = await EditAsync(client, id,
            new { content = blank, analysis = "Rejected explanation", correctAnswer = "Rejected answer" }, level: 4);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("QUAESTURA_QUESTION_WOULD_BE_EMPTY", (string?)problem!["quaesturaErrorCode"]);
        Assert.True(JsonNode.DeepEquals(before, await client.GetFromJsonAsync<JsonObject>(url)));
    }

    [Fact]
    public async Task EditCanChangeJustTheExplanationOrReplaceTheStem()
    {
        using var client = CreateClient();
        var id = await SeedAsync("Original stem");
        var url = $"/admin/questions/{id}";
        using var explanation = await EditAsync(client, id, new { analysis = "New explanation" });
        explanation.EnsureSuccessStatusCode();
        var first = (await client.GetFromJsonAsync<JsonObject>(url))!["data"]!;
        Assert.Equal("Original stem", (string?)first["content"]);
        Assert.Equal("New explanation", (string?)first["analysis"]);

        using var replacement = await EditAsync(client, id, new { content = "New stem" });
        replacement.EnsureSuccessStatusCode();
        var second = (await client.GetFromJsonAsync<JsonObject>(url))!["data"]!;
        Assert.Equal("New stem", (string?)second["content"]);
        Assert.Equal("Original answer", (string?)second["correctAnswer"]);
        Assert.Equal("New explanation", (string?)second["analysis"]);
    }

    [Fact]
    public async Task PictureOnlyQuestionKeepsItsPictureWhenEditingWithoutAnUpload()
    {
        using var client = CreateClient();
        const string paths = """["questions/geometry.png"]""";
        var id = await SeedAsync(null, paths);
        using var edit = await EditAsync(client, id, new { content = "", analysis = "Read the diagram" });
        edit.EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        Assert.Equal(paths, (await db.Questions.SingleAsync(q => q.Id == id)).PicturePaths);
        var saved = await db.QuestionContents.SingleAsync(c => c.QuestionId == id);
        Assert.Equal("", saved.Content);
        Assert.Equal("Read the diagram", saved.Analysis);
    }

    [Fact]
    public async Task EditingALegacyEmptyQuestionDoesNotRequireBackfillingItsStem()
    {
        using var client = CreateClient();
        var id = await SeedAsync("  ", "[]");
        using var edit = await EditAsync(client, id, new { analysis = "Updated explanation" });
        edit.EnsureSuccessStatusCode();
        var saved = (await client.GetFromJsonAsync<JsonObject>($"/admin/questions/{id}"))!["data"]!;
        Assert.Equal("  ", (string?)saved["content"]);
        Assert.Equal("Updated explanation", (string?)saved["analysis"]);
    }

    private async Task<Guid> SeedAsync(string? stem, string? picturePaths = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var question = new Question { Subject = 2, Grade = 7, PicturePaths = picturePaths, Width = 800, Height = 600 };
        db.Add(question);
        db.Add(new QuestionContent { QuestionId = question.Id, Content = stem, CorrectAnswer = "Original answer", Analysis = "Original explanation" });
        await db.SaveChangesAsync();
        return question.Id;
    }

    private HttpClient CreateClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            QuaesturaApiFactory.CreateToken("https://identity.test.ruoyu.study", "teacher"));
        return client;
    }

    private static async Task<HttpResponseMessage> EditAsync(HttpClient client, Guid id, object content, int level = 0)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { id, level })), "question" },
            { new StringContent(JsonSerializer.Serialize(content)), "content" },
            { new StringContent("2"), "subject" },
            { new StringContent("7"), "grade" }
        };
        return await client.PostAsync("/admin/questions", form);
    }
}
