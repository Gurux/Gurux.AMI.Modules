// --------------------------------------------------------------------------
// Gurux Ltd
//
// Copyright (c) Gurux Ltd.
//
// This file is part of Gurux Device Framework.
//
// Commit: $Format:%H$
// Date:   $Format:%cI$
//
// This software is available under either of the following licenses:
//
// 1. GNU General Public License, version 2 only (GPL-2.0-only).
//    See the LICENSE file included with this distribution.
//
// 2. A commercial license granted by Gurux Ltd under a separate written
//    agreement. Use under this option requires a valid commercial license
//    and is governed by the terms of that agreement.
//
// If you have not obtained a commercial license from Gurux Ltd,
// use of this software is governed by GPL-2.0-only.
//
// Commercial licensing: https://www.gurux.fi/
//
// SPDX-License-Identifier: GPL-2.0-only OR LicenseRef-Gurux-Commercial
// --------------------------------------------------------------------------

using Bunit;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Gurux.AMI.ScriptManagement;
using Gurux.DLMS.AMI.Module;
using Xunit;

/// <summary>Verifies encrypted configuration and permission-aware, paged script review behavior.</summary>
public class ScriptUiTests
{
    /// <summary>Avoids a typed media-type getter that can be removed from the dynamically loaded browser host.</summary>
    [Fact]
    public void ModuleDoesNotRequireTypedMediaTypeGetter()
    {
        using var stream = File.OpenRead(typeof(Gurux.AMI.ScriptManagement.ScriptManagement).Assembly.Location);
        using var executable = new PEReader(stream);
        var metadata = executable.GetMetadataReader();
        foreach (var handle in metadata.MemberReferences)
        {
            var reference = metadata.GetMemberReference(handle);
            Assert.NotEqual("get_MediaType", metadata.GetString(reference.Name));
        }
    }

    /// <summary>Shows bounded JSON problem details for metadata failures while keeping HTML and invalid JSON out of the page.</summary>
    /// <param name="contentType">Raw response content type, or null when absent.</param>
    /// <param name="body">Server response content.</param>
    /// <param name="showsDetail">Whether the body contains an accepted JSON detail.</param>
    [Theory]
    [InlineData("Application/Problem+Json; charset=utf-8", "{\"detail\":\"Storage <script>unsafe</script> unavailable.\"}", true)]
    [InlineData("application/json; charset=utf-8", "{\"detail\":\"Storage <script>unsafe</script> unavailable.\"}", true)]
    [InlineData("text/html", "<script>unsafe</script>", false)]
    [InlineData("application/problem+json", "invalid JSON", false)]
    [InlineData(null, "{\"detail\":\"Storage <script>unsafe</script> unavailable.\"}", false)]
    public void MetadataFailureShowsSafeHttpProblem(string? contentType, string body, bool showsDetail)
    {
        using var context = CreateContext(true, out var handler);
        handler.MetadataFailureBody = body;
        handler.MetadataFailureContentType = contentType;
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Contains("503", component.Find("[role=alert]").TextContent));
        Assert.Equal(showsDetail, component.Find("[role=alert]").TextContent.Contains("Storage <script>unsafe</script> unavailable.", StringComparison.Ordinal));
        Assert.Empty(component.FindAll("[role=alert] script"));
    }

    /// <summary>Verifies a blank replacement token preserves existing encrypted credentials.</summary>
    /// <returns>A task completing when the credential round-trip assertions have finished.</returns>
    [Fact]
    public async Task BlankTokenPreservesCiphertextWithoutEncryptingAgain()
    {
        var crypto = new RecordingCrypto();
        var component = CreateConfiguration(crypto);
        component.Initialize();
        Assert.Null(_inputToken.GetValue(component));
        Assert.True(await component.SaveAsync());
        Assert.Equal("saved-ciphertext", component.Settings.GitHubToken);
        Assert.Equal(0, crypto.Calls);
    }

    /// <summary>Verifies replacement credentials are encrypted once and cleared from the editor.</summary>
    /// <returns>A task completing when the credential round-trip assertions have finished.</returns>
    [Fact]
    public async Task ReplacementTokenIsEncryptedOnceAndPlaintextCleared()
    {
        var crypto = new RecordingCrypto();
        var component = CreateConfiguration(crypto);
        component.Initialize();
        _inputToken.SetValue(component, "new-secret");
        Assert.True(await component.SaveAsync());
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3 }), component.Settings.GitHubToken);
        Assert.Null(_inputToken.GetValue(component));
        Assert.Equal("new-secret", crypto.Plaintext);
        Assert.True(await component.SaveAsync());
        Assert.Equal(1, crypto.Calls);
    }

    /// <summary>Verifies configuration payloads round-trip through the published SDK schema.</summary>
    /// <param name="replaceToken">Whether the editor receives a replacement plaintext credential.</param>
    /// <returns>A task completing when the credential round-trip assertions have finished.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfigurationRoundtripWorksWithPublishedSdkWithoutAmiHostFix(bool replaceToken)
    {
        var builder = new AmiModuleBuilder("Gurux.AMI.ScriptManagement",
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), new PublishedSettings());
        new GXScriptManagementModule().Configure(builder);
        var original = builder.SettingsSchema!.Normalize("{\"GitHubUserName\":\"publisher\",\"GitHubToken\":\"saved-ciphertext\"}");
        var crypto = new RecordingCrypto();
        var component = CreateConfiguration(crypto);
        IGXAmiModuleSettings editor = component;
        await editor.InitializeAsync(original);
        component.Settings.GitHubUserName = "updated-publisher";
        if (replaceToken)
        {
            _inputToken.SetValue(component, "new-secret");
        }
        // Feed the editor payload directly into the published SDK schema, without
        // any of the new host-side metadata preservation helpers.
        var saved = await editor.SaveAsync();
        Assert.NotNull(saved);
        var normalized = builder.SettingsSchema.Normalize(saved);
        var value = System.Text.Json.Nodes.JsonNode.Parse(normalized)!;
        string expectedToken = replaceToken ? Convert.ToBase64String(new byte[] { 1, 2, 3 }) : "saved-ciphertext";
        Assert.Equal(1, value["$schemaVersion"]!.GetValue<int>());
        Assert.Equal("updated-publisher", value["GitHubUserName"]!.GetValue<string>());
        Assert.Equal(expectedToken, value["GitHubToken"]!.GetValue<string>());
        Assert.Equal(replaceToken ? 1 : 0, crypto.Calls);

        var next = CreateConfiguration(crypto);
        IGXAmiModuleSettings nextEditor = next;
        await nextEditor.InitializeAsync(normalized);
        next.Settings.GitHubUserName = "second-save";
        var repeated = System.Text.Json.Nodes.JsonNode.Parse(builder.SettingsSchema.Normalize(await nextEditor.SaveAsync()))!;
        Assert.Equal("second-save", repeated["GitHubUserName"]!.GetValue<string>());
        Assert.Equal(expectedToken, repeated["GitHubToken"]!.GetValue<string>());
        Assert.Equal(replaceToken ? 1 : 0, crypto.Calls);
    }

    /// <summary>Provides the published settings snapshot contract without host-side extensions.</summary>
    private sealed class PublishedSettings : IGXAmiModuleSettingsSnapshot
    {

        /// <summary>Returns no persisted settings for this schema fixture.</summary>
        public string? Value => null;

        /// <summary>Creates default settings for schema initialization.</summary>
        /// <typeparam name="T">Settings type created with its default constructor.</typeparam>
        /// <returns>Default settings for schema verification.</returns>
        public T Read<T>() where T : new() => new();

        /// <summary>Returns default state without external persistence.</summary>
        /// <typeparam name="T">State type created with its default constructor.</typeparam>
        /// <param name="cancellationToken">Cancellation token for the unused persistence contract.</param>
        /// <returns>Default state for schema verification.</returns>
        public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new() => Task.FromResult(new T());

        /// <summary>Rejects state writes that are unnecessary for schema verification.</summary>
        /// <typeparam name="T">State type requested by the caller.</typeparam>
        /// <param name="update">State mutation that this fixture does not support.</param>
        /// <param name="cancellationToken">Cancellation token for the unused persistence contract.</param>
        /// <returns>This fixture always throws.</returns>
        /// <exception cref="NotSupportedException">State writes are not part of this fixture.</exception>
        public Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new() => throw new NotSupportedException();
    }

    /// <summary>Verifies review actions require the edit policy and a loaded selected source.</summary>
    /// <param name="administrator">Whether the authenticated user has the module edit policy.</param>
    /// <param name="command">Expected explicit review endpoint, or empty when review is unauthorized.</param>
    [Theory]
    [InlineData(true, "approve")]
    [InlineData(true, "reject")]
    [InlineData(false, "")]
    public void ReviewCommandsRespectPolicyAndExecuteForSelectedRow(bool administrator, string command)
    {
        using var context = CreateContext(administrator, out var handler);
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        component.FindAll("tbody tr")[0].Click();
        if (!administrator)
        {
            Assert.DoesNotContain(component.FindAll("button"), button => button.TextContent.Contains("Approve and publish") || button.TextContent.Trim() == "Reject");
            Assert.Empty(handler.Commands);
            return;
        }
        component.WaitForAssertion(() => Assert.Contains(component.FindAll("button"), button => button.TextContent.Contains("Approve and publish") && !button.HasAttribute("disabled")));
        var label = command == "approve" ? "Approve and publish" : "Reject";
        component.FindAll("button").First(button => button.TextContent.Contains(label)).Click();
        component.WaitForAssertion(() => Assert.Equal(new[] { command }, handler.Commands));
    }

    /// <summary>Verifies source remains encoded and published version metadata initializes updates.</summary>
    [Fact]
    public void SourcePreviewIsEncodedAndRowsDistinguishNewFromUpdate()
    {
        using var context = CreateContext(false, out _);
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        Assert.Contains("New", component.FindAll("tbody tr")[0].TextContent);
        Assert.Contains("Update", component.FindAll("tbody tr")[1].TextContent);
        Assert.Contains("4.1.0", component.FindAll("tbody tr")[1].TextContent);
        component.FindAll("tbody tr")[0].Click();
        component.WaitForAssertion(() => Assert.Equal("<script>alert('unsafe')</script>", component.Find("pre code").TextContent));
        Assert.Empty(component.FindAll("pre script"));
        Assert.Contains("&lt;script&gt;", component.Find("pre").InnerHtml);
        component.Find("#script-existing").Change("published");
        Assert.Equal("published", component.Find("#script-id").GetAttribute("value"));
        Assert.Contains("Update based on version 4.1.0", component.Markup);
    }

    /// <summary>Verifies catalog failures do not prevent reviewing pending submissions.</summary>
    [Fact]
    public void PendingSubmissionsCanBeRejectedDuringCatalogOutage()
    {
        using var context = CreateContext(true, out var handler);
        handler.CatalogUnavailable = true;
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        Assert.Contains("catalog is unavailable", component.Find("[role=alert]").TextContent);
        component.FindAll("tbody tr")[0].Click();
        component.WaitForAssertion(() => Assert.Contains(component.FindAll("button"), button => button.TextContent.Trim() == "Reject" && !button.HasAttribute("disabled")));
        component.FindAll("button").First(button => button.TextContent.Trim() == "Reject").Click();
        component.WaitForAssertion(() => Assert.Contains("reject", handler.Commands));
    }

    /// <summary>Verifies bounded server problem details are displayed as encoded text.</summary>
    [Fact]
    public void ReviewFailureShowsEncodedActionableProblemDetail()
    {
        using var context = CreateContext(true, out var handler);
        handler.Problem = "The base version changed. Refresh <script>unsafe</script> and resubmit.";
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        component.FindAll("tbody tr")[0].Click();
        component.WaitForAssertion(() => Assert.Contains(component.FindAll("button"), button => button.TextContent.Contains("Approve and publish") && !button.HasAttribute("disabled")));
        component.FindAll("button").First(button => button.TextContent.Contains("Approve and publish")).Click();
        component.WaitForAssertion(() => Assert.Contains(handler.Problem, component.Find("[role=alert]").TextContent));
        Assert.Empty(component.FindAll("[role=alert] script"));
    }

    /// <summary>Verifies metadata uses bounded server queries and source is fetched only on selection.</summary>
    [Fact]
    public void MetadataSearchUsesServerPagingAndDefersSourceUntilSelection()
    {
        using var context = CreateContext(true, out var handler);
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        Assert.Empty(handler.SourceRequests);
        Assert.All(handler.MetadataRequests, uri =>
        {
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("0", query["offset"].ToString());
            Assert.InRange(int.Parse(query["limit"]!, System.Globalization.CultureInfo.InvariantCulture), 1, 200);
        });
        component.Find("#script-search").Input("published");
        component.WaitForAssertion(() => Assert.Single(component.FindAll("tbody tr")));
        Assert.Contains(handler.MetadataRequests, uri => uri.Query.Contains("search=published"));
        Assert.Empty(handler.SourceRequests);
        component.Find("tbody tr").Click();
        component.WaitForAssertion(() => Assert.Single(handler.SourceRequests));
    }

    /// <summary>Verifies a queue of thousands requests only a visible page and resets paging for search.</summary>
    [Fact]
    public void LargeQueuePagesOnServerAndSearchReturnsToFirstPage()
    {
        using var context = CreateContext(true, out var handler);
        handler.ExtraRows = 5000;
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(50, component.FindAll("tbody tr").Count));
        Assert.Single(handler.MetadataRequests);
        Assert.Contains("offset=0&limit=50", handler.MetadataRequests[0].Query);
        Assert.Empty(handler.SourceRequests);
        component.FindAll(".pagination .page-item").Single(item => item.TextContent.Trim() == "2").Click();
        component.WaitForAssertion(() => Assert.Contains("offset=50&limit=50", handler.MetadataRequests.Last().Query));
        Assert.Equal(50, component.FindAll("tbody tr").Count);
        component.Find("#script-search").Input("script-4999");
        component.WaitForAssertion(() => Assert.Single(component.FindAll("tbody tr")));
        Assert.Contains("offset=0&limit=50", handler.MetadataRequests.Last().Query);
        Assert.Contains("search=script-4999", handler.MetadataRequests.Last().Query);
        Assert.Empty(handler.SourceRequests);
    }

    /// <summary>Verifies pending source requests cannot enable decisions and can be cancelled without stale preview.</summary>
    /// <returns>A task completing after the pending selection observes cancellation.</returns>
    [Fact]
    public async Task PendingSourceLoadDisablesReviewAndSupportsCancellation()
    {
        using var context = CreateContext(true, out var handler);
        handler.SourceGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        var selection = component.FindAll("tbody tr")[0].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        component.WaitForAssertion(() => Assert.Single(handler.SourceRequests));
        Assert.DoesNotContain(component.FindAll("button"), button =>
            (button.TextContent.Contains("Approve and publish") || button.TextContent.Trim() == "Reject")
            && !button.HasAttribute("disabled"));
        Assert.Empty(component.FindAll("pre code"));
        await component.FindAll("tbody tr")[1].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        component.FindAll("button").Single(button => button.TextContent.Trim() == "Cancel operation").Click();
        await selection;
        component.WaitForAssertion(() => Assert.Contains("Operation cancelled", component.Find("[role=status]").TextContent));
        Assert.Single(handler.SourceRequests);
        Assert.Empty(handler.Commands);
        Assert.Empty(component.FindAll("pre code"));
    }

    /// <summary>Verifies selecting a second row while the first source is pending eventually loads and reviews only the latest row.</summary>
    /// <returns>A task completing after the delayed source requests and review assertion finish.</returns>
    [Fact]
    public async Task SelectionDuringPendingSourceLoadsLatestRowWithoutReselection()
    {
        using var context = CreateContext(true, out var handler);
        handler.SourceGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        var firstSelection = component.FindAll("tbody tr")[0].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        component.WaitForAssertion(() => Assert.Single(handler.SourceRequests));
        var latestSelection = component.FindAll("tbody tr")[1].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.Empty(component.FindAll("pre code"));
        Assert.DoesNotContain(component.FindAll("button"), button => button.TextContent.Contains("Approve and publish") && !button.HasAttribute("disabled"));
        handler.SourceGate.SetResult(true);
        await Task.WhenAll(firstSelection, latestSelection);
        component.WaitForAssertion(() => Assert.Equal(2, handler.SourceRequests.Count));
        Assert.NotEqual(handler.SourceRequests[0], handler.SourceRequests[1]);
        Assert.Contains("Source preview: published.cs", component.Markup);
        Assert.DoesNotContain("alert('unsafe')", component.Find("pre code").TextContent);
        component.FindAll("button").First(button => button.TextContent.Contains("Approve and publish")).Click();
        component.WaitForAssertion(() => Assert.Equal(handler.SourceRequests[1], Assert.Single(handler.Reviews).Id));
        Assert.Equal(handler.LatestRevision, handler.Reviews[0].Revision);
    }

    /// <summary>Verifies changing rows during an approval queues source loading without cancelling the publication request.</summary>
    /// <returns>A task completing after the publication and queued selection finish.</returns>
    [Fact]
    public async Task SelectionDuringPublicationDoesNotCancelReviewAndLoadsLatestRow()
    {
        using var context = CreateContext(true, out var handler);
        handler.ReviewGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        await component.FindAll("tbody tr")[0].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        var publication = component.FindAll("button").First(button => button.TextContent.Contains("Approve and publish"))
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        component.WaitForAssertion(() => Assert.Single(handler.Reviews));
        var selection = component.FindAll("tbody tr")[1].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        await selection;
        Assert.False(handler.ReviewCancellation.IsCancellationRequested);
        Assert.Single(handler.SourceRequests);
        Assert.Empty(component.FindAll("pre code"));
        handler.ReviewGate.SetResult(true);
        await publication;
        component.WaitForAssertion(() => Assert.Equal(2, handler.SourceRequests.Count));
        Assert.False(handler.ReviewCancellation.IsCancellationRequested);
        Assert.Equal(handler.SourceRequests[0], Assert.Single(handler.Reviews).Id);
        Assert.Contains("Source preview: published.cs", component.Markup);
        Assert.Equal(new[] { "approve" }, handler.Commands);
    }

    /// <summary>Verifies failed detail requests cannot enable decisions or show stale source.</summary>
    [Fact]
    public void FailedSourceLoadKeepsReviewDisabled()
    {
        using var context = CreateContext(true, out var handler);
        handler.SourceUnavailable = true;
        var component = context.Render<Gurux.AMI.ScriptManagement.ScriptManagement>();
        component.WaitForAssertion(() => Assert.Equal(2, component.FindAll("tbody tr").Count));
        component.FindAll("tbody tr")[0].Click();
        component.WaitForAssertion(() => Assert.Single(handler.SourceRequests));
        component.WaitForAssertion(() => Assert.NotEmpty(component.FindAll("[role=alert]")));
        Assert.DoesNotContain(component.FindAll("button"), button =>
            (button.TextContent.Contains("Approve and publish") || button.TextContent.Trim() == "Reject")
            && !button.HasAttribute("disabled"));
        Assert.Empty(handler.Commands);
        Assert.Empty(component.FindAll("pre code"));
    }

    /// <summary>Creates an authenticated component fixture with the requested review policy.</summary>
    /// <param name="administrator">Whether the authenticated user has the module edit policy.</param>
    /// <param name="handler">Receives the recording HTTP fixture.</param>
    /// <returns>A disposable component fixture with the recording HTTP service.</returns>
    private static BunitContext CreateContext(bool administrator, out UiHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<Gurux.UI.Components.IGXLocalStorage>(new GXLocalStorage(null, null));
        var authorization = context.AddAuthorization();
        authorization.SetAuthorized("reviewer");
        authorization.SetPolicies(administrator ? new[] { "module.edit" } : new[] { "module.view" });
        handler = new UiHandler();
        context.Services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://ami.test/") });
        return context;
    }

    /// <summary>Simulates paged metadata, selected source and review HTTP endpoints.</summary>
    private sealed class UiHandler : HttpMessageHandler
    {

        /// <summary>Records review commands sent by the component.</summary>
        public List<string> Commands { get; } = [];

        /// <summary>Review request identities and revisions sent after loading source.</summary>
        public List<ReviewScriptRequest> Reviews { get; } = [];

        /// <summary>Revision of the second fixture used to detect stale review submissions.</summary>
        public string LatestRevision => _rows[1].Revision;

        /// <summary>Optional gate keeping an approval pending to verify row selections do not cancel publication.</summary>
        public TaskCompletionSource<bool>? ReviewGate { get; set; }

        /// <summary>Cancellation token observed by the current review command.</summary>
        public CancellationToken ReviewCancellation { get; private set; }

        /// <summary>Records metadata requests for checking server paging and search.</summary>
        public List<Uri> MetadataRequests { get; } = [];

        /// <summary>Records selected identifiers requested from the source detail endpoint.</summary>
        public List<Guid> SourceRequests { get; } = [];

        /// <summary>Whether detail requests return a missing-source response.</summary>
        public bool SourceUnavailable { get; set; }

        /// <summary>Optional gate keeping source detail requests pending until released or cancelled.</summary>
        public TaskCompletionSource<bool>? SourceGate { get; set; }

        /// <summary>Additional metadata-only fixtures used to exercise multi-page queues.</summary>
        public int ExtraRows { get; set; }

        /// <summary>Stable source fixtures whose metadata pages omit source text.</summary>
        private readonly ScriptProposal[] _rows =
        [
            new() { ScriptId = "new-script", FileName = "new.cs", Source = "<script>alert('unsafe')</script>" },
            new() { ScriptId = "published", FileName = "published.cs", BaseVersion = "4.1.0" }
        ];

        /// <summary>Problem detail returned for a failed review command.</summary>
        public string? Problem { get; set; }

        /// <summary>Whether catalog metadata requests simulate a service outage.</summary>
        public bool CatalogUnavailable { get; set; }

        /// <summary>Optional response body for a simulated metadata storage failure.</summary>
        public string? MetadataFailureBody { get; set; }

        /// <summary>Raw content type for a simulated metadata failure, or null for a missing header.</summary>
        public string? MetadataFailureContentType { get; set; }

        /// <summary>Returns bounded metadata or a single source and records explicit review commands.</summary>
        /// <param name="request">Outgoing component HTTP request.</param>
        /// <param name="token">Cancellation token supplied by the component.</param>
        /// <returns>The simulated HTTP response for the requested endpoint.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string action = request.RequestUri!.Segments.Last();
            if (action == "catalog" && CatalogUnavailable)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            if (request.Method == HttpMethod.Post)
            {
                Commands.Add(action);
                return ReviewResponseAsync(request, token);
            }
            if (Guid.TryParse(action, out var id))
            {
                SourceRequests.Add(id);
                return ReadSourceAsync(id, token);
            }
            if (action == "catalog")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new ScriptManifest[]
                    {
                        new() { Id = "published", Version = "4.1.0", FileName = "published.cs" }
                    })
                });
            }
            MetadataRequests.Add(request.RequestUri);
            if (MetadataFailureBody != null)
            {
                var failure = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent(MetadataFailureBody)
                };
                failure.Content.Headers.Remove("Content-Type");
                if (MetadataFailureContentType != null)
                {
                    failure.Content.Headers.TryAddWithoutValidation("Content-Type", MetadataFailureContentType);
                }
                return Task.FromResult(failure);
            }
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            int offset = int.Parse(query["offset"]!, System.Globalization.CultureInfo.InvariantCulture);
            int limit = int.Parse(query["limit"]!, System.Globalization.CultureInfo.InvariantCulture);
            string search = query["search"].ToString();
            var matches = _rows.Concat(Enumerable.Range(0, ExtraRows).Select(index => new ScriptProposal
            {
                ScriptId = "script-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), FileName = "script.cs"
            })).Where(row => row.ScriptId.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            var metadata = matches.Skip(offset).Take(limit).Select(row => new ScriptProposal
            {
                Id = row.Id, Revision = row.Revision, ScriptId = row.ScriptId,
                FileName = row.FileName, BaseVersion = row.BaseVersion, Source = ""
            }).ToArray();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(metadata) };
            response.Headers.Add("X-Total-Count", matches.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return Task.FromResult(response);
        }

        /// <summary>Records the full reviewed revision and returns the configured command result.</summary>
        /// <param name="request">Outgoing review command containing its inspected source revision.</param>
        /// <param name="token">Cancellation token for the review operation.</param>
        /// <returns>The configured success or problem response.</returns>
        private async Task<HttpResponseMessage> ReviewResponseAsync(HttpRequestMessage request, CancellationToken token)
        {
            ReviewCancellation = token;
            Reviews.Add((await request.Content!.ReadFromJsonAsync<ReviewScriptRequest>(token))!);
            if (ReviewGate != null)
            {
                await ReviewGate.Task.WaitAsync(token);
            }
            return Problem == null ? new HttpResponseMessage(HttpStatusCode.NoContent) :
                new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { detail = Problem }) };
        }

        /// <summary>Optionally delays detail loading and observes cancellation before returning a single full source.</summary>
        /// <param name="id">Requested stable source identity.</param>
        /// <param name="token">Cancellation token supplied by the selected-source operation.</param>
        /// <returns>A single full source or the simulated missing-source response.</returns>
        private async Task<HttpResponseMessage> ReadSourceAsync(Guid id, CancellationToken token)
        {
            if (SourceGate != null)
            {
                await SourceGate.Task.WaitAsync(token);
            }
            return SourceUnavailable
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_rows.Single(row => row.Id == id)) };
        }
    }

    /// <summary>Accesses the private replacement-token editor without exposing saved ciphertext.</summary>
    private static readonly FieldInfo _inputToken = typeof(Configuration).GetField("_inputToken", BindingFlags.Instance | BindingFlags.NonPublic)!;

    /// <summary>Creates a credential editor with persisted ciphertext and a recording crypto service.</summary>
    /// <param name="crypto">Recording encryption service injected into the editor.</param>
    /// <returns>The editor using saved ciphertext and the supplied encryption service.</returns>
    private static Configuration CreateConfiguration(RecordingCrypto crypto)
    {
        var component = new Configuration
        {
            Settings = new ScriptManagementOptions { GitHubUserName = "publisher", GitHubToken = "saved-ciphertext" }
        };
        typeof(Configuration).GetProperty("CryptoService", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(component, crypto);
        return component;
    }

    /// <summary>Records plaintext encryption while rejecting operations not used by the editor.</summary>
    private sealed class RecordingCrypto : IGXAmiCryptoService
    {

        /// <summary>Number of encryption requests made by the credential editor.</summary>
        public int Calls { get; private set; }

        /// <summary>Last replacement credential passed to encryption.</summary>
        public string? Plaintext { get; private set; }

        /// <summary>Records string encryption or rejects unsupported binary encryption.</summary>
        /// <param name="plainText">Replacement credential to encrypt.</param>
        /// <returns>Fixed encrypted bytes used to verify ciphertext preservation.</returns>
        public Task<byte[]> EncryptAsync(string plainText)
        {
            ++Calls;
            Plaintext = plainText;
            return Task.FromResult(new byte[] { 1, 2, 3 });
        }

        /// <summary>Records string encryption or rejects unsupported binary encryption.</summary>
        /// <param name="plainText">Replacement credential to encrypt.</param>
        /// <returns>This fixture always throws for unsupported binary encryption or decryption.</returns>
        public Task<byte[]> EncryptAsync(byte[] plainText) => throw new NotSupportedException();

        /// <summary>Rejects decryption because the credential editor must preserve ciphertext.</summary>
        /// <param name="encrypted">Encrypted credential that the editor must never decrypt.</param>
        /// <returns>This fixture always throws for unsupported binary encryption or decryption.</returns>
        public Task<byte[]> DecryptAsync(byte[] encrypted) => throw new NotSupportedException();

        /// <summary>Rejects decryption because the credential editor must preserve ciphertext.</summary>
        /// <param name="encrypted">Encrypted credential that the editor must never decrypt.</param>
        /// <returns>This fixture always throws for unsupported binary encryption or decryption.</returns>
        public Task<byte[]> DecryptAsync(string encrypted) => throw new NotSupportedException();
    }
}
