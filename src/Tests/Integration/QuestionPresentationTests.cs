using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quaestura.Domain.Services;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Integration;

public sealed class QuestionPresentationTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    [Fact]
    public async Task PictureOptionsRoundTripAndEditsPreserveOrExplicitlyClearLists()
    {
        var oss = new Mock<IOssQuestionService>();
        string[] paths = ["stem", "a", "b", "c", "d"];
        oss.Setup(x => x.UploadPicturesAsync(It.IsAny<IEnumerable<(Stream, string, string)>>()))
            .ReturnsAsync(() => paths.ToList());
        oss.Setup(x => x.GetPictureUrls(It.IsAny<IEnumerable<string>>())).ReturnsAsync(() => paths.ToList());
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(oss.Object)));
        using var client = host.CreateTeacherClient();
        string[] options = ["[[image:2]]", "[[image:3]]", "$x^2$ [[image:4]]", "[[image:5]]"];
        string[] sources = ["模拟卷一", "模拟卷二"];
        using var created = await Send(null, new { content = "如图 [[image:1]]", contentFormat = "rich", options, sources }, 5, [80, 30, 35.5m, 40, 45]);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
        using var badCount = await Send(id, new { }, 5, [60]);
        Assert.Equal(HttpStatusCode.BadRequest, badCount.StatusCode);
        using var badWidth = await Send(id, new { }, 5, [1, 2, 3, 4, 183]);
        Assert.Equal(HttpStatusCode.BadRequest, badWidth.StatusCode);
        using var edit = await Send(id, new { correctAnswer = "B" });
        edit.EnsureSuccessStatusCode();
        using var invalid = await Send(id, new { analysis = "rejected" }, 2);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        oss.Verify(x => x.UploadPicturesAsync(It.IsAny<IEnumerable<(Stream, string, string)>>()), Times.Once);

        var question = (await client.GetFromJsonAsync<JsonElement>($"/admin/questions/{id}")).GetProperty("data");
        var pictures = question.GetProperty("pictures").EnumerateArray().ToArray();
        Assert.Equal(paths, pictures.Select(p => p.GetProperty("path").GetString()));
        Assert.Equal(new decimal[] { 80, 30, 35.5m, 40, 45 }, pictures.Select(p => p.GetProperty("printWidthMm").GetDecimal()));
        var endpoint = $"/admin/questions/{id}/picture-widths";
        var widths = pictures.Select(p => new { key = p.GetProperty("key").GetString(), printWidthMm = 55m }).ToArray();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(endpoint, widths.Reverse())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(endpoint,
            widths.Select(w => new { w.key, printWidthMm = 0 }))).StatusCode);
        widths[1] = new { widths[1].key, printWidthMm = 32.5m };
        (await client.PutAsJsonAsync(endpoint, widths)).EnsureSuccessStatusCode();
        var saved = (await client.GetFromJsonAsync<JsonElement>($"/admin/questions/{id}")).GetProperty("data");
        Assert.Equal(widths.Select(w => w.printWidthMm),
            saved.GetProperty("pictures").EnumerateArray().Select(p => p.GetProperty("printWidthMm").GetDecimal()));
        Assert.Equal(5m, question.GetProperty("answerSpaceMm").GetDecimal());
        (await client.PutAsJsonAsync($"/admin/questions/{id}/answer-space", new { answerSpaceMm = 0 })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/admin/questions/{id}/answer-space", new { answerSpaceMm = -1 })).StatusCode);
        var changed = await client.GetFromJsonAsync<JsonElement>($"/admin/questions/{id}");
        Assert.Equal(0m, changed.GetProperty("data").GetProperty("answerSpaceMm").GetDecimal());
        Assert.Equal(options, question.GetProperty("options").Deserialize<string[]>());
        Assert.Equal(sources, question.GetProperty("sources").Deserialize<string[]>());
        Assert.Equal(paths, question.GetProperty("picturePaths").Deserialize<string[]>());
        Assert.Equal("rich", question.GetProperty("contentFormat").GetString());
        Assert.Equal("B", question.GetProperty("correctAnswer").GetString());
        Assert.Equal("", question.GetProperty("analysis").GetString());

        using var cleared = await Send(id, new { options = Array.Empty<string>(), sources = Array.Empty<string>() });
        cleared.EnsureSuccessStatusCode();
        question = (await client.GetFromJsonAsync<JsonElement>($"/admin/questions/{id}")).GetProperty("data");
        Assert.Empty(question.GetProperty("options").EnumerateArray());
        Assert.Empty(question.GetProperty("sources").EnumerateArray());

        // New uploads with the same slot count must never inherit another image's settings.
        paths[1] = "replacement";
        using var replace = await Send(id, new { }, 5);
        replace.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(endpoint, widths)).StatusCode);
        var replaced = (await client.GetFromJsonAsync<JsonElement>($"/admin/questions/{id}")).GetProperty("data");
        Assert.Equal(80m, replaced.GetProperty("pictures")[1].GetProperty("printWidthMm").GetDecimal());

        async Task<HttpResponseMessage> Send(Guid? questionId, object content, int pictureCount = 0, decimal[]? pictureWidthsMm = null)
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent(JsonSerializer.Serialize(new { id = questionId, type = 1, pictureWidthsMm })), "question" },
                { new StringContent(JsonSerializer.Serialize(content)), "content" },
                { new StringContent("2"), "subject" }, { new StringContent("9"), "grade" }
            };
            for (var i = 0; i < pictureCount; ++i)
                form.Add(new ByteArrayContent([137, 80, 78, 71, 13, 10, 26, 10]), "pictures", $"{i}.png");
            return await client.PostAsync("/admin/questions", form);
        }
    }
}
