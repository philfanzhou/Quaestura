using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quaestura.Database;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Integration;

public sealed class QuestionClassificationTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    [Theory]
    [InlineData(0, 7, "subject")]
    [InlineData(10, 7, "subject")]
    [InlineData(2, 0, "grade")]
    [InlineData(2, 13, "grade")]
    public async Task OutOfRangeCodesRejectSearchAndWritesBeforeUpload(int subject, int grade, string field)
    {
        var pictures = new Mock<IOssQuestionService>(MockBehavior.Strict);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(pictures.Object)));
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var original = new Question { Grade = 7, Subject = 2 };
        db.Add(new QuestionContent { Question = original, Content = "Original", Analysis = "Original explanation" });
        await db.SaveChangesAsync();
        using var client = host.CreateClient();
        Authenticate(client);
        var url = $"/admin/questions/{original.Id}";
        var before = await client.GetFromJsonAsync<JsonObject>(url);
        var count = await db.Questions.CountAsync();
        using var create = await Edit(client, null, subject, grade, withPicture: true);
        await AssertInvalidAsync(create, field);
        using var edit = await Edit(client, original.Id, subject, grade, withPicture: true);
        await AssertInvalidAsync(edit, field);
        using var search = await client.GetAsync($"/admin/questions?subject={subject}&grade={grade}");
        await AssertInvalidAsync(search, field);
        Assert.Equal(count, await db.Questions.CountAsync());
        Assert.True(JsonNode.DeepEquals(before, await client.GetFromJsonAsync<JsonObject>(url)));
        pictures.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(9, 12)]
    public async Task BoundaryCodesCanBeCreatedAndFound(int subject, int grade)
    {
        using var client = factory.CreateClient();
        Authenticate(client);
        using var create = await Edit(client, null, subject, grade, withPicture: false);
        create.EnsureSuccessStatusCode();
        var result = await create.Content.ReadFromJsonAsync<JsonElement>();
        var id = result.GetProperty("data").GetProperty("id").GetGuid();
        var page = await client.GetFromJsonAsync<JsonElement>($"/admin/questions?subject={subject}&grade={grade}");
        Assert.Contains(page.GetProperty("data").EnumerateArray(), q => q.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task LegacyCodesAllowExplanationEditsAndIndependentCorrections()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var question = new Question { Subject = 0, Grade = 18 };
        db.Add(new QuestionContent { Question = question, Content = "Original", Analysis = "Old" });
        await db.SaveChangesAsync();
        using var client = factory.CreateClient();
        Authenticate(client);
        using var edit = await Edit(client, question.Id, 0, 18, false, """{"analysis":"New explanation"}""");
        edit.EnsureSuccessStatusCode();
        var url = $"/admin/questions/{question.Id}";
        var original = await client.GetFromJsonAsync<JsonObject>(url);
        Assert.Equal("New explanation", (string?)original!["data"]!["analysis"]);
        Assert.Equal("Original", (string?)original["data"]!["content"]);
        using var invalid = await Edit(client, question.Id, 0, 19, false);
        await AssertInvalidAsync(invalid, "grade");
        Assert.True(JsonNode.DeepEquals(original, await client.GetFromJsonAsync<JsonObject>(url)));
        foreach (var (subject, grade) in new[] { (2, 18), (2, 8) })
        {
            using var corrected = await Edit(client, question.Id, subject, grade, false);
            corrected.EnsureSuccessStatusCode();
            var saved = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == question.Id);
            Assert.Equal((subject, grade), (saved.Subject, saved.Grade));
        }
    }

    [Theory]
    [InlineData(99, 7, "subject")]
    [InlineData(2, 18, "grade")]
    public async Task InvalidBatchScopeWritesNoBindingsEvenIfTheRowsMatch(int subject, int grade, string field)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var first = new Question { Subject = subject, Grade = grade };
        var second = new Question { Subject = subject, Grade = grade };
        var point = new Knowledge { Name = "Legacy scope", Subject = subject, Grade = grade };
        db.AddRange(first, second, point);
        await db.SaveChangesAsync();
        using var client = factory.CreateClient();
        Authenticate(client);
        using var batch = await client.PostAsJsonAsync("/admin/question-knowledges/batch-tag",
            new { questionIds = new[] { first.Id, second.Id }, knowledgeId = point.Id, subject, grade });
        await AssertInvalidAsync(batch, field);
        Assert.False(await db.QuestionKnowledges.AnyAsync(k => k.KnowledgeId == point.Id));
        Assert.False((await db.Knowledges.AsNoTracking().SingleAsync(k => k.Id == point.Id)).IsReferenced);
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("QUAESTURA_VALIDATION_FAILED", problem.GetProperty("quaesturaErrorCode").GetString());
        Assert.Contains(field, problem.GetProperty("quaesturaValidationErrors").GetString());
    }

    [Theory]
    [InlineData(3, 7)]
    [InlineData(2, 8)]
    public async Task ChangingClassification_ListsEveryConflictAndPreservesTheEntireEdit(int subject, int grade)
    {
        var pictures = new Mock<IOssQuestionService>(MockBehavior.Strict);
        pictures.Setup(s => s.GetPictureUrls(It.IsAny<IEnumerable<string>>())).ReturnsAsync(["/original.png"]);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(pictures.Object)));
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var question = new Question { Subject = 2, Grade = 7, PicturePaths = """["questions/original.png"]""" };
        var points = new[] {
            new Knowledge { Name = "Angles", Subject = 2, Grade = 7, IsReferenced = true },
            new Knowledge { Name = "Legacy", Subject = null, Grade = null, IsReferenced = true },
            new Knowledge { Name = "Destination", Subject = subject, Grade = grade, IsReferenced = true }
        };
        var bindings = points.Select(k => new QuestionKnowledge { Question = question, Knowledge = k }).ToArray();
        db.AddRange(bindings);
        db.Add(new QuestionContent { QuestionId = question.Id, Content = "Original", CorrectAnswer = "A", Analysis = "Original explanation" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        using var client = host.CreateClient();
        Authenticate(client);
        var url = $"/admin/questions/{question.Id}";
        var original = await client.GetFromJsonAsync<JsonObject>(url);
        using var response = await Edit(client, question.Id, subject, grade, withPicture: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("QUAESTURA_QUESTION_CLASSIFICATION_CONFLICT", problem.GetProperty("quaesturaErrorCode").GetString());
        var conflicts = problem.GetProperty("conflictingKnowledgePoints").Deserialize<ConflictingKnowledgePoint[]>(JsonSerializerOptions.Web)!;
        Assert.Equal(points.Take(2).OrderBy(k => k.Id).Select(k => new ConflictingKnowledgePoint(k.Id, k.Name, k.Subject, k.Grade)), conflicts);
        Assert.True(JsonNode.DeepEquals(original, await client.GetFromJsonAsync<JsonObject>(url)));
        var saved = await db.Questions.SingleAsync(q => q.Id == question.Id);
        Assert.Equal(question.PicturePaths, saved.PicturePaths);
        Assert.Equal(question.UpdatedAt, saved.UpdatedAt);
        Assert.Equal(bindings.Select(r => r.Id).Order(), await db.QuestionKnowledges.Where(r => r.QuestionId == question.Id)
            .OrderBy(r => r.Id).Select(r => r.Id).ToListAsync());
        pictures.Verify(s => s.UploadPicturesAsync(It.IsAny<IEnumerable<(Stream, string, string)>>()), Times.Never);
    }

    [Fact]
    public async Task UnchangedClassificationAndCompatibleOrUnboundReclassificationSucceed()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
        var history = new Question { Subject = 2, Grade = 7 };
        var unbound = new Question { Subject = 2, Grade = 7 };
        var point = new Knowledge { Name = "Angles", Subject = 2, Grade = 8, IsReferenced = true };
        var binding = new QuestionKnowledge { Question = history, Knowledge = point };
        db.AddRange(binding, unbound);
        await db.SaveChangesAsync();
        using var client = factory.CreateClient();
        Authenticate(client);
        foreach (var (id, subject, grade) in new[] { (history.Id, 2, 7), (history.Id, 2, 8), (unbound.Id, 1, 9) })
        {
            using var result = await Edit(client, id, subject, grade, withPicture: false);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            var saved = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == id);
            Assert.Equal((subject, grade, 123, 456), (saved.Subject, saved.Grade, saved.Width, saved.Height));
            Assert.Equal("B", (await db.QuestionContents.AsNoTracking().SingleAsync(c => c.QuestionId == id)).CorrectAnswer);
            Assert.Equal(binding.Id, await db.QuestionKnowledges.Where(r => r.QuestionId == history.Id).Select(r => r.Id).SingleAsync());
        }
    }

    private static void Authenticate(HttpClient client) => client.DefaultRequestHeaders.Authorization =
        new AuthenticationHeaderValue("Bearer", QuaesturaApiFactory.CreateToken("https://identity.test.ruoyu.study", "teacher"));

    private static async Task<HttpResponseMessage> Edit(HttpClient client, Guid? id, int subject, int grade, bool withPicture,
        string content = """{"content":"Edited","correctAnswer":"B","analysis":"Edited explanation"}""")
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { id, level = 3, type = 2, width = 123, height = 456, studentId = "updated" })), "question" },
            { new StringContent(content), "content" },
            { new StringContent(subject.ToString()), "subject" },
            { new StringContent(grade.ToString()), "grade" }
        };
        if (withPicture) form.Add(new ByteArrayContent([0xff, 0xd8, 0xff]), "pictures", "replacement.jpg");
        return await client.PostAsync("/admin/questions", form);
    }
}
