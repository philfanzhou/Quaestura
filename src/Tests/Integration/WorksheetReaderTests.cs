using System;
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
    public async Task ReaderKeyOnlyOpensTheThreeCatalogReads()
    {
        var key = Guid.NewGuid().ToString();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["WorksheetCatalog:ReaderKey"] = key })));
        using var client = host.CreateClient();
        const string prefix = "/internal/v1/worksheet-catalog";
        const string search = prefix + "/questions?subject=2&grade=7";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(search)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Worksheet-Reader", key);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(search)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(prefix + "/tags")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(prefix + "/questions/batch-get", new { ids = new[] { Guid.NewGuid() } })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/admin/questions?subject=2&grade=7")).StatusCode);
    }
}
