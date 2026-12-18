using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Gurux.AMI.ScriptManagement;
using Xunit;

public class GitHubPublisherTests
{
    [Fact]
    public async Task CredentialsMustMatchBeforeWriting()
    {
        using var handler = new RepositoryHandler { Login = "other" };
        var publisher = new GitHubCatalogPublisher(new HttpClient(handler));
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(Proposal(), Options(), default));
        Assert.Equal(0, handler.Writes);
    }

    [Fact]
    public async Task PublicationUsesAtomicNonForcedCommitAndExactSource()
    {
        using var handler = new RepositoryHandler();
        var publisher = new GitHubCatalogPublisher(new HttpClient(handler));
        var proposal = Proposal();
        var result = await publisher.PublishAsync(proposal, Options(), default);
        Assert.StartsWith("4.1.", result.Version);
        Assert.False(handler.Forced);
        Assert.Equal("head", handler.Parent);
        Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(proposal.Source)), handler.Blobs);
        Assert.Equal(1, handler.RefWrites);
    }

    [Fact]
    public async Task IdenticalRetryDoesNotCommitAndStaleUpdateFails()
    {
        using var handler = new RepositoryHandler();
        var publisher = new GitHubCatalogPublisher(new HttpClient(handler));
        var proposal = Proposal();
        await publisher.PublishAsync(proposal, Options(), default);
        var writes = handler.Writes;
        var retry = await publisher.PublishAsync(proposal, Options(), default);
        Assert.True(retry.AlreadyPublished);
        Assert.Equal(writes, handler.Writes);
        proposal.Source += "# changed";
        proposal.BaseVersion = "1.0";
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(proposal, Options(), default));
        Assert.Equal(writes, handler.Writes);
    }

    [Fact]
    public async Task ApiErrorsDoNotExposeResponseOrCredentials()
    {
        using var handler = new RepositoryHandler { Fail = true };
        var publisher = new GitHubCatalogPublisher(new HttpClient(handler));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.GetCatalogAsync(Options(), default));
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public async Task NonFastForwardConflictRebuildsAgainstTheCurrentHead()
    {
        using var handler = new RepositoryHandler { ConflictOnce = true };
        var publisher = new GitHubCatalogPublisher(new HttpClient(handler));
        var result = await publisher.PublishAsync(Proposal(), Options(), default);
        Assert.False(result.AlreadyPublished);
        Assert.Equal(2, handler.RefWrites);
        Assert.False(handler.Forced);
    }

    [Fact]
    public async Task PublicCatalogDoesNotRequireCredentials()
    {
        using var handler = new RepositoryHandler();
        var publisher = new GitHubCatalogPublisher(new HttpClient(handler));
        Assert.Empty(await publisher.GetCatalogAsync(new(), default));
    }

    [Fact]
    public async Task IndexLargerThanContentsLimitIsReadThroughItsImmutableBlob()
    {
        using var handler = new RepositoryHandler { LargeIndex = true };
        handler.Seed(new JsonObject { ["schemaVersion"] = 1, ["items"] = new JsonArray(), ["padding"] = new string('x', 1024 * 1024 + 1) });
        var catalog = await new GitHubCatalogPublisher(new HttpClient(handler)).GetCatalogAsync(new(), default);
        Assert.Empty(catalog);
        Assert.Equal(1, handler.BlobReads);
    }

    [Fact]
    public async Task PublicationCannotMakeIndexLargerThanItsReadLimit()
    {
        using var handler = new RepositoryHandler { LargeIndex = true };
        handler.Seed(new JsonObject { ["schemaVersion"] = 1, ["items"] = new JsonArray(), ["padding"] = new string('x', 4 * 1024 * 1024 - 100) });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GitHubCatalogPublisher(new HttpClient(handler)).PublishAsync(Proposal(), Options(), default));
        Assert.Contains("4 MiB", error.Message);
        Assert.Equal(0, handler.Writes);
    }

    [Fact]
    public async Task LegacyVersionCanBeUpdatedAndUnknownMetadataSurvives()
    {
        using var handler = new RepositoryHandler();
        var proposal = Proposal();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(proposal.Source))).ToLowerInvariant();
        handler.Seed(new JsonObject
        {
            ["schemaVersion"] = 1,
            ["customIndex"] = "preserve",
            ["items"] = new JsonArray(new JsonObject
            {
                ["schemaVersion"] = 1, ["id"] = proposal.ScriptId, ["version"] = "1.0", ["fileName"] = proposal.FileName,
                ["sha256"] = hash, ["size"] = Encoding.UTF8.GetByteCount(proposal.Source),
                ["path"] = $"files/{hash}/{proposal.FileName}", ["customManifest"] = "preserve"
            })
        });
        proposal.BaseVersion = "1.0.0";
        var result = await new GitHubCatalogPublisher(new HttpClient(handler)).PublishAsync(proposal, Options(), default);
        Assert.StartsWith("4.1.", result.Version);
        var index = handler.Index();
        Assert.Equal("preserve", index["customIndex"]!.GetValue<string>());
        Assert.Equal(2, index["items"]!.AsArray().Count);
        Assert.Equal("preserve", index["items"]![1]!["customManifest"]!.GetValue<string>());
    }

    private static ScriptManagementOptions Options() => new() { GitHubUserName = "owner", GitHubToken = "secret" };
    private static ScriptProposal Proposal() => new() { ScriptId = "sample", FileName = "sample.cs", Source = "public string Sample() { return \"ä\"; }\r\n", Description = "Example", Author = "Author", License = "MIT", AmiVersionRange = "[4.1.0,5.0.0)" };

    private sealed class RepositoryHandler : HttpMessageHandler
    {
        public string Login = "owner";
        public bool Fail;
        public bool ConflictOnce;
        public bool LargeIndex;
        public int BlobReads;
        public int Writes;
        public int RefWrites;
        public bool Forced;
        public string? Parent;
        public List<string> Blobs = [];
        private string? index;
        private string? pendingIndex;
        private readonly Dictionary<string, string> blobs = [];
        public void Seed(JsonObject value) { index = Convert.ToBase64String(Encoding.UTF8.GetBytes(value.ToJsonString())); }
        public JsonNode Index() => JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(index!)))!;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (Fail)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("secret") };
            }
            object response;
            if (request.Method == HttpMethod.Get)
            {
                if (path == "/user") { response = new { login = Login }; }
                else if (path.EndsWith("/git/ref/heads/main")) { response = new { @object = new { sha = "head" } }; }
                else if (path.Contains("/git/commits/")) { response = new { tree = new { sha = "tree" } }; }
                else if (path.Contains("/contents/scripts/script-index.json") && index != null)
                {
                    response = LargeIndex ? new { encoding = "none", content = "", sha = new string('a', 40) } : (object)new { encoding = "base64", content = index };
                }
                else if (path.Contains("/git/blobs/") && LargeIndex) { BlobReads++; response = new { encoding = "base64", content = index }; }
                else { return new HttpResponseMessage(HttpStatusCode.NotFound); }
            }
            else
            {
                Writes++;
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                if (path.EndsWith("/git/blobs"))
                {
                    var content = body["content"]!.GetValue<string>();
                    Blobs.Add(content);
                    var sha = "blob" + Blobs.Count;
                    blobs[sha] = content;
                    response = new { sha };
                }
                else if (path.EndsWith("/git/trees"))
                {
                    foreach (var node in body["tree"]!.AsArray())
                    {
                        if (node!["path"]!.GetValue<string>() == "scripts/script-index.json") { pendingIndex = blobs[node["sha"]!.GetValue<string>()]; }
                    }
                    response = new { sha = "newtree" };
                }
                else if (path.EndsWith("/git/commits")) { Parent = body["parents"]![0]!.GetValue<string>(); response = new { sha = "commit" }; }
                else
                {
                    RefWrites++;
                    Forced = body["force"]!.GetValue<bool>();
                    if (ConflictOnce)
                    {
                        ConflictOnce = false;
                        return new HttpResponseMessage(HttpStatusCode.Conflict);
                    }
                    index = pendingIndex;
                    response = new { };
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(response)) };
        }
    }
}
