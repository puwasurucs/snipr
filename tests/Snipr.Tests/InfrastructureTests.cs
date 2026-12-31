using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Azure.Cosmos;
using Newtonsoft.Json;
using Snipr.Data;
using Xunit;

namespace Snipr.Tests;

public class InfrastructureTests
{
    // The templates cannot read C#, so they read this file. Nothing else would notice when the two differ.
    [Fact]
    public async Task Should_DeployTheContainersTheCodeDefines_When_TemplatesReadTheDataFile()
    {
        var expected = new JsonObject
        {
            ["database"] = LinkDatabase.Name,
            ["containers"] = new JsonArray([.. new[] { LinkDatabase.LinksContainer, LinkDatabase.IdempotencyContainer, LinkDatabase.ClicksContainer }.Select(ToJson)]),
            ["hub"] = Click.HubName,
            ["partitionCount"] = Click.PartitionCount,
        };

        var actual = JsonNode.Parse(await File.ReadAllTextAsync(DataFile(), TestContext.Current.CancellationToken));

        Assert.True(JsonNode.DeepEquals(expected, actual), $"infra/data.json must be:\n{expected.ToJsonString(new JsonSerializerOptions { WriteIndented = true })}");
    }

    private static JsonNode? ToJson(ContainerProperties container) => JsonNode.Parse(JsonConvert.SerializeObject(container));

    private static string DataFile([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "../../infra/data.json");
}
