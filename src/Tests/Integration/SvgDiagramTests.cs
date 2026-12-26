using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quaestura.Domain.Services;
using Quaestura.Tests.Authentication;
using Xunit;

namespace Quaestura.Tests.Integration;

public sealed class SvgDiagramTests(QuaesturaApiFactory factory) : IClassFixture<QuaesturaApiFactory>
{
    private const string Header = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 60 30'";
    private const string Shape = "<circle cx='10' cy='10' r='5' stroke='#123456' fill='none'/>";
    private static string Diagram() =>
        Header + " data-heights-mm='20 25 30 40 50'>" +
        string.Concat(new[] { 40, 50, 60, 80, 100 }.Select(w =>
            $"<svg class='size w{w}' width='100%' height='100%' viewBox='0 0 {w} {w/2}'>{Shape}</svg>")) + "</svg>";

    [Fact]
    public async Task StoresCanonicalDiagramsWithOrderedWidthsAndRegeneratedStyles()
    {
        var oss = new Mock<IOssQuestionService>();
        var uploaded = new List<string>();
        oss.Setup(s => s.UploadPicturesAsync(It.IsAny<IEnumerable<(Stream, string, string)>>()))
            .ReturnsAsync((IEnumerable<(Stream stream, string name, string mime)> files) =>
            {
                foreach (var file in files)
                {
                    Assert.EndsWith(".svg", file.name);
                    Assert.Equal("image/svg+xml", file.mime);
                    using var reader = new StreamReader(file.stream);
                    uploaded.Add(reader.ReadToEnd());
                }
                return ["first", "second"];
            });
        oss.Setup(s => s.GetPictureUrls(It.IsAny<IEnumerable<string>>())).ReturnsAsync(["first", "second"]);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(oss.Object)));
        using var client = host.CreateTeacherClient();
        using var response = await UploadAsync(client, Header + ">" + Shape + "</svg>", Diagram());
        response.EnsureSuccessStatusCode();
        Assert.DoesNotContain("<style", uploaded[0]);
        Assert.Contains("@media(min-width:70mm)", uploaded[1]);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id");
        var detail = await client.GetFromJsonAsync<JsonElement>($"/admin/questions/{id}");
        Assert.Equal(new[] { 40, 50 }, detail.GetProperty("data").GetProperty("pictures").EnumerateArray()
            .Select(pic => pic.GetProperty("printWidthMm").GetInt32()));
    }

    [Fact]
    public async Task RejectsUnsafeOrInconsistentDiagramsBeforeStoringAnyFile()
    {
        var oss = new Mock<IOssQuestionService>();
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(oss.Object)));
        using var client = host.CreateTeacherClient();
        string[] invalid = [
            "<!DOCTYPE svg>" + Diagram(), "<?xml-stylesheet href='a'?>" + Diagram(),
            Header + "><script/></svg>", Header + " onload='run()'/>",
            Header + "><foreignObject/></svg>", Header + "><image href='file'/></svg>",
            Header + "><path fill='url(#x)'/></svg>", Header + "><g xmlns='urn:other'/></svg>",
            Diagram().Replace("w60", "w50"), Diagram().Replace("20 25", "20 26"),
            Diagram().Replace(Header, Header + " stroke='black'"),
            Diagram().Replace("<circle", "<circle data-heights-mm='10'"),
            Diagram().Replace("><svg class", "><style>@import 'a';</style><svg class"),
            Diagram().Replace(Shape, "<tspan style='display:none'/>"),
            "<svg", new string('x', 512 * 1024 + 1)
        ];
        foreach (var sample in invalid)
        {
            using var response = await UploadAsync(client, Diagram(), sample);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("quaestura.validation_invalid_image", await response.Content.ReadAsStringAsync());
        }
        oss.Verify(s => s.UploadPicturesAsync(It.IsAny<IEnumerable<(Stream, string, string)>>()), Times.Never);
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string first, string second)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{"type":1,"pictureWidthsMm":[40,50]}"""), "question" },
            { new StringContent("""{"content":"See diagrams"}"""), "content" },
            { new StringContent("2"), "subject" }, { new StringContent("9"), "grade" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(first)), "pictures", "one.SVG" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(second)), "pictures", "two.svg" }
        };
        return await client.PostAsync("/admin/questions", form);
    }
}
