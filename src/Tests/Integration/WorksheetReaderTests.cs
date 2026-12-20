using System;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Moq;
using Quaestura.Domain.Services;
using Microsoft.Extensions.DependencyInjection;
using Quaestura.Database;
using Quaestura.Database.Entity;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Integration;

public sealed class WorksheetReaderTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    [Fact]
    public async Task ReaderKeyOnlyOpensCatalogReads()
    {
        var key = Guid.NewGuid().ToString();
        var oss = new Mock<IOssQuestionService>();
        oss.Setup(s => s.GetPictureUrls(It.IsAny<IEnumerable<string>>())).ReturnsAsync(["/signed/a", "/signed/b"]);
        using var host = factory.WithWebHostBuilder(builder => builder
            .ConfigureTestServices(services => services.AddSingleton(oss.Object))
            .ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?> { ["WorksheetCatalog:ReaderKey"] = key })));
        using var client = host.CreateClient();
        const string prefix = "/internal/v1/worksheet-catalog";
        const string search = prefix + "/questions?subject=2&grade=7";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(search)).StatusCode);
        var question = new Question
        {
            Subject = 2, Type = 6, AnswerSpaceMm = 0,
            PicturePaths = QuestionPicture.Pack(["private/a", "private/b"], [71.5m, 42m])
        };
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuaesturaDbContext>();
            db.Add(question);
            await db.SaveChangesAsync();
        }
        var payload = new { ids = new[] { question.Id, Guid.NewGuid() } };
        const string printable = prefix + "/questions/printable";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(printable, payload)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Worksheet-Reader", key);
        var rows = (await (await client.PostAsJsonAsync(printable, payload)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("question").ValueKind);
        var item = rows[0].GetProperty("question");
        Assert.Equal(question.Id, item.GetProperty("id").GetGuid());
        Assert.Equal(0m, item.GetProperty("answerSpaceMm").GetDecimal());
        var pictures = item.GetProperty("pictures");
        Assert.Equal("/signed/a", pictures[0].GetProperty("path").GetString());
        Assert.Equal(71.5m, pictures[0].GetProperty("printWidthMm").GetDecimal());
        Assert.Equal("/signed/b", pictures[1].GetProperty("path").GetString());
        Assert.Equal(42m, pictures[1].GetProperty("printWidthMm").GetDecimal());
        Assert.DoesNotContain("private/", item.GetRawText());
        Assert.False(item.TryGetProperty("answer", out _));
        Assert.False(item.TryGetProperty("solution", out _));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(search)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(prefix + "/tags")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(prefix + "/questions/batch-get", new { ids = new[] { Guid.NewGuid() } })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/admin/questions?subject=2&grade=7")).StatusCode);
    }
}
