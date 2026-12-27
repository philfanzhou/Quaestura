using Microsoft.Extensions.Configuration;
using Npgsql;
using Quaestura.Consul;
using Xunit;

namespace Quaestura.Tests.Database;

public sealed class ConnectionBudgetTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplicitBudgetWinsWithoutChangingCredentialOwnership(bool shared)
    {
        var config = new ConfigurationManager
        {
            ["Database:Pool:MaximumSize"] = "6",
            ["Database:Pool:MinimumSize"] = "0",
            ["Database:ApplicationName"] = "questions",
            ["PostgreSql:Host"] = shared ? "primary" : null,
            ["PostgreSql:Username"] = "catalog",
            ["Database:Name"] = "questions"
        };
        var value = SharedPostgreSqlConnectionStringFactory.BuildOrFallback(config,
            "Host=secondary;Username=alternate;MaxPoolSize=15;Timeout=7;Search Path=alternate");
        var settings = new NpgsqlConnectionStringBuilder(value);
        Assert.Equal(shared ? "primary" : "secondary", settings.Host);
        Assert.Equal(shared ? "catalog" : "alternate", settings.Username);
        Assert.Equal(shared ? null : "alternate", settings.SearchPath);
        Assert.Equal(6, settings.MaxPoolSize);
        Assert.Equal(0, settings.MinPoolSize);
        Assert.Equal(7, settings.Timeout);
        Assert.Equal("questions", settings.ApplicationName);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("3", "4")]
    [InlineData("bad", "0")]
    public void InvalidLimitsFailWithoutEchoingConfiguration(string max, string min)
    {
        var config = new ConfigurationManager
        {
            ["Database:Pool:MaximumSize"] = max,
            ["Database:Pool:MinimumSize"] = min
        };
        var error = Assert.Throws<InvalidOperationException>(() =>
            SharedPostgreSqlConnectionStringFactory.BuildOrFallback(config, "Host=do-not-echo"));
        Assert.DoesNotContain("do-not-echo", error.ToString());
    }
}
