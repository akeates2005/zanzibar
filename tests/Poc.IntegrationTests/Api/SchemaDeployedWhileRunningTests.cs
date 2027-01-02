using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Poc.Application.Authorization;
using Poc.Infrastructure.Startup;

namespace Poc.IntegrationTests.Api;

/// <summary>Another team deploys a schema while this API is serving. The API must use it without a restart.</summary>
public sealed class SchemaDeployedWhileRunningTests : ApiTestBase
{
    private const string Query = "type=logistics%2Fparcel&id=p1";

    [Fact]
    public async Task A_type_deployed_while_the_api_runs_can_be_managed_without_a_restart()
    {
        var alice = await AsAsync("alice");
        await (await alice.GetAsync($"/api/access/grants?{Query}")).ExpectProblemAsync(HttpStatusCode.NotFound);

        var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "authz", "schema.zed"), Ct);
        await Host.Services.GetRequiredService<ISchemaWriter>().WriteAsync(schema + NewTeamTypeTests.ParcelDefinition, Ct);
        await Host.Services.GetRequiredService<IRelationshipStore>().WriteAsync(
            [RelationshipUpdate.Touch(new Relationship(new ResourceRef(NewTeamTypeTests.Parcel, "p1"), "parent", new SubjectRef("customer", "acme")))], Ct);

        await EventuallyAsync(async () =>
        {
            using var response = await alice.GetAsync($"/api/access/grants?{Query}");
            return response.StatusCode == HttpStatusCode.OK;
        }, "the API never used the deployed schema");
        await (await alice.PutJsonAsync($"/api/access/grants?{Query}", new { relation = "handler", subject = new { type = "user", id = "dave" } })).ExpectAsync(HttpStatusCode.OK);

        Assert.Equal(1, Host.Services.GetRequiredService<RuntimeState>().StartupCount); // read again, not rebuilt
    }
}
