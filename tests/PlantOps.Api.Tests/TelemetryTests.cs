using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PlantOps.Api.Observability;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Unit")]
public class TelemetryTests
{
    [Test]
    public void DisabledMonitoringRegistersNoExporterEvenWhenAnAmbientConnectionExists()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["APPLICATIONINSIGHTS_CONNECTION_STRING"]="not-used" }).Build();
        Assert.That(PlantOpsTelemetry.AddMonitoring(services, configuration), Is.False);
        Assert.That(services, Is.Empty);
    }

    [Test]
    public void EnabledMonitoringWithoutDestinationFailsBeforeRegisteringAnExporter()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["Monitoring:Enabled"]="true" }).Build();
        Assert.Throws<InvalidOperationException>(() => PlantOpsTelemetry.AddMonitoring(services, configuration));
        Assert.That(services, Is.Empty);
    }

    [Test]
    public void PrivateTelemetryRemovesUrlsHeadersSqlAndIdentityButRetainsUsefulRouteAndStatus()
    {
        using var activity = new Activity("request").Start();
        foreach (var name in new[]{"url.full","url.path","url.query","http.url","http.target","db.statement","db.query.text","user.id","enduser.id","http.request.header.authorization","http.response.header.set-cookie","client.address"})
            activity.SetTag(name,"private-value");
        activity.SetTag("http.route","/api/alerts/{id}").SetTag("http.response.status_code",200);
        new PrivateTelemetryProcessor().OnEnd(activity);
        Assert.That(activity.TagObjects.Any(tag => Equals(tag.Value,"private-value")), Is.False);
        Assert.That(activity.GetTagItem("http.route"), Is.EqualTo("/api/alerts/{id}"));
        Assert.That(activity.GetTagItem("http.response.status_code"), Is.EqualTo(200));
    }

    [Test]
    public void ErrorDescriptionsCannotExportASecretUrl()
    {
        using var activity = new Activity("dependency").Start();
        activity.SetStatus(ActivityStatusCode.Error,"https://receiver.example/private-token");
        new PrivateTelemetryProcessor().OnEnd(activity);
        Assert.That(activity.StatusDescription, Is.Null.Or.Empty);
        Assert.That(activity.Status, Is.EqualTo(ActivityStatusCode.Error));
    }
}
