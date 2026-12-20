using System.Net;

namespace Workbench.Core.Tests;

/// <summary>Reading an item into a form, and writing back what was changed on it.</summary>
public class EditTests
{
    private static readonly WorkItem Item = new()
    {
        Id = 412, Key = "FAB-412", Type = "User Story", Title = "Old", State = "New",
        AssignedTo = "Dana Levi", IsOpen = true,
    };

    private static Dictionary<string, string> Change(params (string Id, string Value)[] changes) =>
        changes.ToDictionary(c => c.Id, c => c.Value);

    private static EditableField Field(WorkItemForm form, string id) => form.Fields.Single(f => f.Id == id);

    // ---- Azure DevOps -----------------------------------------------------------------------

    private const string AzureItem =
        """
        {"id":412,"rev":7,"fields":{"System.Title":"Old","System.State":"New","System.WorkItemType":"Bug",
         "System.AssignedTo":{"displayName":"Dana Levi","uniqueName":"dana@x"},"System.CreatedBy":{"displayName":"Noa Cohen"},
         "Custom.Plain":"one<br>two","Custom.Rich":"<b>bold</b> text"}}
        """;

    private const string AzureOffered =
        """
        {"value":[{"referenceName":"System.Title","name":"Title","alwaysRequired":true},
         {"referenceName":"System.State","name":"State","allowedValues":["New","Active"]},
         {"referenceName":"System.AssignedTo","name":"Assigned To"},
         {"referenceName":"Custom.Effort","name":"Effort"},
         {"referenceName":"Custom.Plain","name":"Plain"},{"referenceName":"Custom.Rich","name":"Rich"},
         {"referenceName":"System.ChangedDate","name":"Changed Date"}]}
        """;

    private const string AzureTypes =
        """
        {"value":[{"referenceName":"System.Title","type":"string"},{"referenceName":"System.State","type":"string"},
         {"referenceName":"System.AssignedTo","type":"string","isIdentity":true},{"referenceName":"Custom.Effort","type":"double"},
         {"referenceName":"Custom.Plain","type":"html"},{"referenceName":"Custom.Rich","type":"html"},
         {"referenceName":"System.ChangedDate","type":"dateTime","readOnly":true}]}
        """;

    private static StubTransport Azure() => new StubTransport().Json(AzureItem).Json(AzureOffered).Json(AzureTypes);

    [Fact]
    public async Task AzureFieldsAreOfferedByWhatTheyHold()
    {
        var form = await Azure().Client().OpenAsync(Item);

        Assert.Equal("7", form.Version);
        Assert.Equal("Noa Cohen", form.Item.Reporter);
        Assert.Equal(FieldKind.Choice, Field(form, "System.State").Kind);
        Assert.Equal((FieldKind.Person, "Dana Levi"),
            (Field(form, "System.AssignedTo").Kind, Field(form, "System.AssignedTo").Value));
        Assert.Equal(FieldKind.Number, Field(form, "Custom.Effort").Kind);
        Assert.Equal((FieldKind.MultiLine, "one\ntwo"), (Field(form, "Custom.Plain").Kind, Field(form, "Custom.Plain").Value));
        Assert.Equal(FieldKind.ReadOnly, Field(form, "Custom.Rich").Kind);
        Assert.DoesNotContain(form.Fields, f => f.Id == "System.ChangedDate");
    }

    [Fact]
    public async Task AzureIsSentOnlyWhatChangedAndTheRevisionItWasReadAt()
    {
        var stub = Azure().Json(AzureItem);
        var client = stub.Client();
        var form = await client.OpenAsync(Item);

        await client.SaveAsync(form, Change(
            ("System.Title", "New title"), ("System.AssignedTo", ""), ("Custom.Effort", "2.5"), ("Custom.Plain", "a < b\nc")));

        var request = stub.Requests[^1];
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_apis/wit/workitems/412?api-version=7.1",
            request.RequestUri!.AbsoluteUri);
        Assert.Equal("application/json-patch+json", request.Content!.Headers.ContentType!.MediaType);

        var patch = System.Text.RegularExpressions.Regex.Unescape(stub.Bodies[^1]);
        Assert.StartsWith("""[{"op":"test","path":"/rev","value":7},""", patch);
        Assert.Contains("""{"op":"add","path":"/fields/System.Title","value":"New title"}""", patch);
        Assert.Contains("""{"op":"add","path":"/fields/System.AssignedTo","value":""}""", patch);
        Assert.Contains("""{"op":"add","path":"/fields/Custom.Effort","value":2.5}""", patch);
        Assert.Contains("a &lt; b", patch);
        Assert.DoesNotContain("System.State", patch);
    }

    [Fact]
    public async Task AnAzureConflictIsReportedAndNotRetried()
    {
        var stub = Azure().Respond(HttpStatusCode.PreconditionFailed, """{"message":"VS403351: changed"}""");
        var client = stub.Client();
        var form = await client.OpenAsync(Item);

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => client.SaveAsync(form, Change(("System.State", "Active"))));

        Assert.Contains("VS403351", error.Message);
        Assert.Equal(4, stub.Requests.Count);
    }

    [Fact]
    public async Task NoChangesSendNothing()
    {
        var stub = new StubTransport();
        var form = new WorkItemForm(Item, [], "7");
        Assert.Same(Item, await stub.Client().SaveAsync(form, Change()));
        Assert.Same(Item, await stub.Jira().SaveAsync(form, Change()));
        Assert.Empty(stub.Requests);
    }

    // ---- Jira -------------------------------------------------------------------------------

    private const string JiraIssue =
        """
        {"id":"412","key":"FAB-412","fields":{"summary":"Old","updated":"2026-12-01T10:00:00.000+0000",
         "status":{"name":"New","statusCategory":{"key":"new"}},"reporter":{"displayName":"Noa Cohen"},
         "assignee":{"accountId":"a9","displayName":"Dana Levi"},"priority":{"id":"3","name":"Medium"},"labels":["x"],
         "description":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[
           {"type":"text","text":"Ask "},{"type":"mention","attrs":{"id":"a1","text":"@Noa"}}]}]}}}
        """;

    private const string JiraMeta =
        """
        {"fields":{
         "summary":{"name":"Summary","required":true,"schema":{"type":"string","system":"summary"}},
         "assignee":{"name":"Assignee","schema":{"type":"user","system":"assignee"}},
         "priority":{"name":"Priority","schema":{"type":"priority"},"allowedValues":[{"id":"2","name":"High"},{"id":"3","name":"Medium"}]},
         "labels":{"name":"Labels","schema":{"type":"array","items":"string","system":"labels"}},
         "description":{"name":"Description","schema":{"type":"string","system":"description"}},
         "customfield_1":{"name":"Team","schema":{"type":"team","custom":"x:team"}},
         "comment":{"name":"Comment","schema":{"type":"comments-page"}}}}
        """;

    private const string Transitions =
        """{"transitions":[{"id":"11","name":"Start","to":{"name":"In Progress"}},{"id":"31","name":"Finish","to":{"name":"Done"}}]}""";

    private const string NotChanged = """{"fields":{"updated":"2026-12-01T10:00:00.000+0000"}}""";

    private const string People =
        """[{"accountId":"a1","displayName":"Noa Cohen"},{"accountId":"a2","displayName":"Noa Cohen-Katz"}]""";

    private static StubTransport JiraStub() => new StubTransport().Json(JiraIssue).Json(JiraMeta).Json(Transitions);

    private static async Task<(JiraClient Client, WorkItemForm Form)> OpenJira(StubTransport stub)
    {
        var client = stub.Jira();
        return (client, await client.OpenAsync(Item));
    }

    [Fact]
    public async Task JiraFieldsAreOfferedByWhatTheyHold()
    {
        var (_, form) = await OpenJira(JiraStub());

        Assert.Equal("Noa Cohen", form.Item.Reporter);
        Assert.Equal(["New", "In Progress", "Done"], Field(form, JiraClient.StatusField).Options.Select(o => o.Name));
        Assert.Equal((FieldKind.Choice, "3"), (Field(form, "priority").Kind, Field(form, "priority").Value));
        Assert.Equal(FieldKind.Person, Field(form, "assignee").Kind);
        Assert.Equal(FieldKind.Tags, Field(form, "labels").Kind);
        Assert.Equal(FieldKind.ReadOnly, Field(form, "customfield_1").Kind);
        Assert.Contains("⟦", Field(form, "description").Value);
        Assert.True(Field(form, "description").HasKeptParts);
        Assert.DoesNotContain(form.Fields, f => f.Id == "comment");
    }

    [Fact]
    public async Task JiraMovesTheIssueByItsTransitionThenSavesTheFields()
    {
        var stub = JiraStub().Json(People).Json(NotChanged)
            .Respond(HttpStatusCode.NoContent, "").Respond(HttpStatusCode.NoContent, "").Json(JiraIssue);
        var (client, form) = await OpenJira(stub);

        await client.SaveAsync(form, Change(
            ("summary", "New title"), (JiraClient.StatusField, "31"), ("assignee", "noa cohen"),
            ("priority", "2"), ("labels", "a b")));

        Assert.Equal(["GET", "GET", "POST", "PUT", "GET"], stub.Requests.Skip(3).Select(r => r.Method.Method));
        Assert.Equal("""{"transition":{"id":"31"}}""", stub.Bodies[5]);
        var put = stub.Bodies[6];
        Assert.Contains("\"summary\":\"New title\"", put);
        Assert.Contains("\"assignee\":{\"accountId\":\"a1\"}", put);
        Assert.Contains("\"priority\":{\"id\":\"2\"}", put);
        Assert.Contains("\"labels\":[\"a\",\"b\"]", put);
        Assert.DoesNotContain("description", put);
    }

    [Fact]
    public async Task AMentionInADescriptionSurvivesTheTextAroundItBeingEdited()
    {
        var stub = JiraStub().Json(NotChanged).Respond(HttpStatusCode.NoContent, "").Json(JiraIssue);
        var (client, form) = await OpenJira(stub);

        await client.SaveAsync(form, Change(
            ("description", Field(form, "description").Value.Replace("Ask", "Please ask"))));

        var put = stub.Bodies[4];
        Assert.Contains("Please ask ", put);
        Assert.Contains("\"type\":\"mention\"", put);
        Assert.Contains("\"id\":\"a1\"", put);
        Assert.DoesNotContain("⟦", System.Text.RegularExpressions.Regex.Unescape(put));
    }

    [Fact]
    public async Task UnassigningInJiraSendsNull()
    {
        var stub = JiraStub().Json(NotChanged).Respond(HttpStatusCode.NoContent, "").Json(JiraIssue);
        var (client, form) = await OpenJira(stub);
        await client.SaveAsync(form, Change(("assignee", "")));
        Assert.Equal("""{"fields":{"assignee":null}}""", stub.Bodies[4]);
    }

    [Fact]
    public async Task AJiraIssueChangedSinceItWasOpenedIsNotWrittenOver()
    {
        var stub = JiraStub().Json("""{"fields":{"updated":"2026-12-02T10:00:00.000+0000"}}""");
        var (client, form) = await OpenJira(stub);

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => client.SaveAsync(form, Change(("summary", "x"), (JiraClient.StatusField, "31"))));

        Assert.Contains("nothing was saved", error.Message);
        Assert.All(stub.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Theory]
    [InlineData("[]", "nobody")]
    [InlineData("""[{"accountId":"a1","displayName":"Noa A"},{"accountId":"a2","displayName":"Noa B"}]""", "Noa A, Noa B")]
    public async Task AnUnclearAssigneeStopsBeforeAnythingIsWritten(string people, string expected)
    {
        var stub = JiraStub().Json(people);
        var (client, form) = await OpenJira(stub);

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => client.SaveAsync(form, Change((JiraClient.StatusField, "31"), ("assignee", "noa"))));

        Assert.Contains(expected, error.Message);
        Assert.All(stub.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task HalfAJiraSaveSaysWhichHalf()
    {
        var stub = JiraStub().Json(NotChanged).Respond(HttpStatusCode.NoContent, "")
            .Respond(HttpStatusCode.BadRequest, """{"errors":{"summary":"too long"}}""");
        var (client, form) = await OpenJira(stub);

        var error = await Assert.ThrowsAsync<TrackerException>(
            () => client.SaveAsync(form, Change(("summary", "x"), (JiraClient.StatusField, "31"))));

        Assert.Contains("status of FAB-412 was changed", error.Message);
        Assert.Contains("too long", error.Message);
    }

    [Fact]
    public async Task FailingToReadBackIsNotFailingToSave()
    {
        var stub = JiraStub().Json(NotChanged).Respond(HttpStatusCode.NoContent, "").Respond(HttpStatusCode.BadGateway, "");
        var (client, form) = await OpenJira(stub);
        Assert.Equal("x", (await client.SaveAsync(form, Change(("summary", "x")))).Title);
    }

    // ---- new items --------------------------------------------------------------------------

    [Fact]
    public async Task ANewAzureItemIsPostedOnceWithOnlyWhatWasFilledIn()
    {
        var stub = new StubTransport()
            .Json("""{"fields":{"System.WorkItemType":"User Story","System.State":"New"}}""")
            .Json(AzureOffered).Json(AzureTypes).Json(AzureItem);
        var client = stub.Client();

        var form = await client.NewAsync("User Story");
        Assert.DoesNotContain(form.Fields, f => f.Id == "System.State");
        var made = await client.CreateAsync(form, Change(("System.Title", "Made")));

        Assert.Equal(412, made.Id);
        Assert.Equal(["GET", "GET", "GET", "POST"], stub.Requests.Select(r => r.Method.Method));
        Assert.Equal("https://dev.azure.com/contoso/Fabrikam/_apis/wit/workitems/$User%20Story?api-version=7.1",
            stub.Requests[3].RequestUri!.AbsoluteUri);
        Assert.Equal("""[{"op":"add","path":"/fields/System.Title","value":"Made"}]""", stub.Bodies[3]);
    }

    [Fact]
    public async Task TypesAzureHidesAreNotOfferedForANewItem()
    {
        var stub = new StubTransport().Json("""{"value":[{"name":"Bug"},{"name":"Test Suite"}]}""")
            .Json("""{"workItemTypes":[{"name":"Test Suite"}]}""");
        Assert.Equal(["Bug"], await stub.Client().ListNewTypesAsync());
    }

    private const string NewTypes = """{"issueTypes":[{"id":"7","name":"Bug"}]}""";

    private const string NewMeta =
        """
        {"fields":[
         {"fieldId":"project","name":"Project","required":true,"schema":{"type":"project"}},
         {"fieldId":"priority","name":"Priority","schema":{"type":"priority"},"defaultValue":{"id":"3"},"allowedValues":[{"id":"2","name":"High"},{"id":"3","name":"Medium"}]},
         {"fieldId":"assignee","name":"Assignee","schema":{"type":"user"}},
         {"fieldId":"parent","name":"Parent","schema":{"type":"issuelink"}},
         {"fieldId":"summary","name":"Summary","required":true,"schema":{"type":"string"}}]}
        """;

    [Fact]
    public async Task ANewJiraIssueIsPostedWithItsProjectAndType()
    {
        var stub = new StubTransport().Json(NewTypes).Json(NewMeta).Json(People)
            .Respond(HttpStatusCode.Created, """{"id":"500","key":"FAB-500"}""").Json(JiraIssue);
        var client = stub.Jira();

        var form = await client.NewAsync("Bug");
        Assert.Equal(["summary", "assignee", "priority", "parent"], form.Fields.Select(f => f.Id));
        Assert.Equal("3", Field(form, "priority").Value);

        await client.CreateAsync(form, Change(("summary", "Made"), ("assignee", "Noa Cohen"), ("parent", "FAB-1")));

        Assert.Contains("project=FAB&", stub.Requests[2].RequestUri!.Query);
        Assert.Equal(
            """{"fields":{"project":{"key":"FAB"},"issuetype":{"id":"7"},"summary":"Made","assignee":{"accountId":"a1"},"parent":{"key":"FAB-1"}}}""",
            stub.Bodies[3]);
    }

    [Fact]
    public async Task AnIssueThatWasMadeButNotReadBackIsStillReportedAsMade()
    {
        var stub = new StubTransport().Json(NewTypes).Json(NewMeta)
            .Respond(HttpStatusCode.Created, """{"id":"500","key":"FAB-500"}""").Respond(HttpStatusCode.BadGateway, "");
        var client = stub.Jira();
        var made = await client.CreateAsync(await client.NewAsync("Bug"), Change(("summary", "Made")));
        Assert.Equal(("FAB-500", "Made"), (made.Key, made.Title));
    }
}
