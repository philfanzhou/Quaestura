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

    private static async Task<HttpResponseMessage> Edit(HttpClient client, Guid id, int subject, int grade, bool withPicture)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(JsonSerializer.Serialize(new { id, level = 3, type = 2, width = 123, height = 456, studentId = "updated" })), "question" },
            { new StringContent("""{"content":"Edited","correctAnswer":"B","analysis":"Edited explanation"}"""), "content" },
            { new StringContent(subject.ToString()), "subject" },
            { new StringContent(grade.ToString()), "grade" }
        };
        if (withPicture) form.Add(new ByteArrayContent([0xff, 0xd8, 0xff]), "pictures", "replacement.jpg");
        return await client.PostAsync("/admin/questions", form);
    }
}
