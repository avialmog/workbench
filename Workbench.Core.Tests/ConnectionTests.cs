namespace Workbench.Core.Tests;

public class ConnectionTests
{
    [Fact]
    public void TheProjectRootIsTheHostedApiAddress()
    {
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_apis/",
            new Connection("contoso", "Fabrikam").ProjectRoot.ToString());
    }

    [Fact]
    public void AProjectNameWithASpaceIsEscapedIntoThePath()
    {
        // Project names routinely contain spaces. Note which property is asserted: ToString()
        // gives the *unescaped* display form - "contoso/Big Project/_apis/" - while AbsoluteUri
        // gives what actually goes out, and HttpClient sends the latter. Checking ToString() here
        // reads like a missing escape and is not one; believing it would mean "fixing" working
        // code by escaping twice, and %2520 is a 404 on every call.
        var root = new Connection("contoso", "Big Project").ProjectRoot;

        Assert.Equal("https://dev.azure.com/contoso/Big%20Project/_apis/", root.AbsoluteUri);
        Assert.Equal("https://dev.azure.com/contoso/Big Project/_apis/", root.ToString());
        Assert.Equal("https://dev.azure.com/contoso/Big%20Project/_apis/wit/wiql",
            new Uri(root, "wit/wiql").AbsoluteUri);
    }

    [Fact]
    public void AnOnPremisesCollectionKeepsItsPathPrefix()
    {
        // A server address carries a collection path of its own, and the relative URIs the client
        // builds have to resolve underneath it rather than replace it.
        var connection = new Connection("DefaultCollection", "Fabrikam", "https://tfs.contoso.local/tfs");

        Assert.Equal("https://tfs.contoso.local/tfs/DefaultCollection/Fabrikam/_apis/",
            connection.ProjectRoot.ToString());
        Assert.Equal(new Uri("https://tfs.contoso.local/tfs/DefaultCollection/Fabrikam/_apis/build/builds"),
            new Uri(connection.ProjectRoot, "build/builds"));
    }

    [Fact]
    public void ATrailingSlashOnTheServerAddressDoesNotDoubleUp()
    {
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_apis/",
            new Connection("contoso", "Fabrikam", "https://dev.azure.com/").ProjectRoot.ToString());
    }

    [Fact]
    public void TheBrowserAddressesAreNotTheApiAddresses()
    {
        // _workitems/edit and _build/results are web routes with no _apis segment; building them
        // from the API root would open a page that does not exist.
        var connection = new Connection("contoso", "Fabrikam");

        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_workitems/edit/412",
            connection.WorkItemPage(412).ToString());
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_build/results?buildId=88",
            connection.BuildPage(88).ToString());
    }

    [Theory]
    [InlineData("", "Fabrikam", false)]
    [InlineData("contoso", "", false)]
    [InlineData("   ", "Fabrikam", false)]
    [InlineData("contoso", "Fabrikam", true)]
    public void AnIncompleteConnectionKnowsItIsIncomplete(string org, string project, bool configured)
    {
        Assert.Equal(configured, new Connection(org, project).IsConfigured);
    }

    [Fact]
    public void TheApiVersionIsTheOneBothTheServiceAndTheServerAnswer()
    {
        // 7.2 exists only as a preview on the hosted service. Asking a 2022 server for a preview
        // version it does not have is a 400 for every call, not a quiet fall back to 7.1.
        Assert.Equal("7.1", Connection.ApiVersion);
    }
}
