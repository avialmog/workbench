namespace Workbench.Core.Tests;

/// <summary>The sprint is in a custom field whose id differs between sites.</summary>
public class JiraSprintTests
{
    private const string Fields = """
        [{"id":"summary","schema":{"type":"string"}},{"id":"noschema"},
         {"id":"customfield_777","schema":{"custom":"com.pyxis.greenhopper.jira:gh-sprint"}}]
        """;

    [Theory]
    [InlineData("""[{"name":"S1","state":"closed"},{"name":"S2","state":"active"},{"name":"S3","state":"future"}]""", "S2")]
    [InlineData("""[{"name":"S1","state":"closed"},{"name":"S2","state":"closed"}]""", "S2")]
    [InlineData("[]", "")]
    [InlineData("null", "")]
    public async Task TheRunningSprintIsReadFromWhicheverFieldTheSiteUses(string value, string expected)
    {
        var stub = new StubTransport().Json(Fields).Json(
            """{"issues":[{"id":"1","key":"FAB-1","fields":{"customfield_777":VALUE}}]}""".Replace("VALUE", value));
        var client = stub.Jira();

        await client.PrepareAsync();
        var item = Assert.Single(await client.GetWorkItemsAsync(new WorkItemQuery()));

        Assert.Equal(expected, item.Sprint);
        Assert.Contains("customfield_777", stub.Bodies[1]);
    }
}
