using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc.Testing;
using Quaestura.Tests.Authentication;

namespace Quaestura.Tests.Integration;

internal static class TeacherTestClient
{
    internal static HttpClient CreateTeacherClient(this WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            QuaesturaApiFactory.CreateToken("https://identity.test.ruoyu.study", "teacher"));
        return client;
    }
}
