namespace Glacier.Showcase.Tests;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Bunit;
using Glacier.Agent.Llm;
using Glacier.Agent.Tools;
using Glacier.Inference.Hardware;
using Glacier.Showcase.Components.Layout;
using Glacier.Showcase.Components.Pages;
using Glacier.Showcase.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

[Trait("Category", "Unit")]
public sealed class ShowcaseComprehensiveCoverageTests
{
    private sealed class EmbeddingAndTelemetryHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? "";
            if (path.EndsWith("/v1/models", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, """{"data":[{"id":"embeddinggemma"}]}"""));
            }
            if (path.EndsWith("/v1/embeddings", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, """{"data":[{"index":0,"embedding":[0.6,0.8,0.0,0.0]}]}"""));
            }
            if (path.EndsWith(":embedContent", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, """{"embedding":{"values":[0.6,0.8,0.0,0.0]}}"""));
            }
            return Task.FromResult(Json(HttpStatusCode.NotFound, "{}"));
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
            new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeLlmService : ILlmService
    {
        private readonly Func<LlmRequest, int, LlmResponse> _responder;
        private int _callCount;

        public FakeLlmService(Func<LlmRequest, int, LlmResponse> responder)
        {
            _responder = responder;
        }

        public Task<LlmResponse> GenerateContentAsync(LlmRequest request)
        {
            int seq = Interlocked.Increment(ref _callCount);
            return Task.FromResult(_responder(request, seq));
        }

        public async IAsyncEnumerable<LlmResponse> StreamGenerateContentAsync(LlmRequest request)
        {
            int seq = Interlocked.Increment(ref _callCount);
            await Task.Yield();
            yield return _responder(request, seq);
        }
    }

    private static string CreateTempCsv(string suffix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"glacier_listings_{suffix}_{Guid.NewGuid():N}.csv");
        string csv = string.Join(Environment.NewLine,
            "id,name,description,neighbourhood_cleansed,price,number_of_reviews,review_scores_rating",
            "101,Cozy Westminster Cottage,Quiet cottage with courtyard garden,Westminster,$120.00,45,4.9",
            "102,Camden Loft Studio,Artistic loft near Camden Market,Camden,$95.00,30,4.7",
            "103,Luxury Penthouse,Expensive central flat,Westminster,\"$1,250.00\",12,4.8",
            "104,Low Review Room,Minimal reviews,Hackney,$80.00,2,4.2");
        File.WriteAllText(path, csv, Encoding.UTF8);
        return path;
    }

    private static (TestContext Ctx, string CsvPath, string ReportsDir) CreateFullContext(ILlmService? fakeLlm = null)
    {
        string csvPath = CreateTempCsv("ctx");
        string reportsDir = Path.Combine(Path.GetTempPath(), $"glacier_reports_{Guid.NewGuid():N}");
        Directory.CreateDirectory(reportsDir);

        var ctx = new TestContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var http = new HttpClient(new EmbeddingAndTelemetryHandler(), disposeHandler: false);
        var embedClient = new GeminiEmbeddingClient(http, apiKey: "", npuEndpoint: "http://127.0.0.1:52625", npuEmbedModel: "embeddinggemma");
        var dataService = new AirbnbDataService(embedClient, csvPath);
        var assessmentService = new NeighborhoodAssessmentService();
        var pdfService = new PdfReportService(reportsDir);
        var state = new AgentOrchestratorState();
        var agentService = fakeLlm != null
            ? new AgentService(dataService, assessmentService, pdfService, state, fakeLlm)
            : new AgentService(dataService, assessmentService, pdfService, state, new ConfigurationBuilder().Build());

        ctx.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        ctx.Services.AddSingleton(embedClient);
        ctx.Services.AddSingleton(dataService);
        ctx.Services.AddSingleton(assessmentService);
        ctx.Services.AddSingleton(pdfService);
        ctx.Services.AddSingleton<GpuAccelerationBenchmarkService>();
        ctx.Services.AddSingleton(new MissionControlService(new MissionControlTelemetryOptions
        {
            HttpClient = http,
            ServeHealthUrl = "http://127.0.0.1:11435/health",
            NpuCandidates = [("http://127.0.0.1:52625", NpuSidecarRuntime.FastFlowLM)]
        }));
        ctx.Services.AddSingleton(state);
        ctx.Services.AddSingleton(agentService);

        return (ctx, csvPath, reportsDir);
    }

    [Fact]
    public void MainLayout_And_ErrorPage_WithRequestId_RenderAllBranches()
    {
        var (ctx, csvPath, reportsDir) = CreateFullContext();
        try
        {
            using (ctx)
            {
                var layout = ctx.RenderComponent<MainLayout>(p => p
                    .Add(x => x.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p>BodyContent</p>"))));
                Assert.Contains("BodyContent", layout.Markup);
                Assert.NotNull(layout.Find("#blazor-error-ui"));

                var httpCtx = new DefaultHttpContext { TraceIdentifier = "trace-req-9988" };
                var error = ctx.RenderComponent<Error>(p => p
                    .AddCascadingValue(httpCtx));
                Assert.Contains("trace-req-9988", error.Markup);
                Assert.Contains("Request ID:", error.Markup);
            }
        }
        finally
        {
            try { File.Delete(csvPath); } catch { }
            try { Directory.Delete(reportsDir, true); } catch { }
        }
    }

    [Fact]
    public void ShowcaseIntentRouter_CoversAllIntentsRegexesAndDispose()
    {
        using var router = new ShowcaseIntentRouter();

        var prospectus = router.Route("Build full investment prospectus for Westminster under $200 with at least 25 reviews");
        Assert.Equal(ShowcaseSearchIntent.FullProspectus, prospectus.Intent);
        Assert.Equal(200.0, prospectus.Parameters.MaxPrice);
        Assert.Equal(25, prospectus.Parameters.MinReviews);
        Assert.Equal("Westminster", prospectus.Parameters.Neighborhood);

        var audit = router.Route("Neighborhood safety and transit audit for Notting Hill");
        Assert.Equal(ShowcaseSearchIntent.NeighborhoodAudit, audit.Intent);
        Assert.Equal("Kensington and Chelsea", audit.Parameters.Neighborhood);

        var vibe = router.Route("Cozy cottage in Shoreditch £140/nt with 40+ reviews");
        Assert.Equal(140.0, vibe.Parameters.MaxPrice);
        Assert.Equal(40, vibe.Parameters.MinReviews);
        Assert.Equal("Hackney", vibe.Parameters.Neighborhood);
        Assert.Contains("cozy", vibe.Parameters.Vibe);

        var extracted = router.ExtractParameters("Charming retreat in Bath below 175");
        Assert.Equal("Bath", extracted.Neighborhood);
        Assert.Equal(175.0, extracted.MaxPrice);
        Assert.Equal("Charming retreat", extracted.Vibe);

        var empty = router.Route("   ");
        Assert.Equal("cozy", empty.Parameters.Vibe);
        Assert.Equal(150.0, empty.Parameters.MaxPrice);

        router.Dispose();
        Assert.Throws<ObjectDisposedException>(() => router.Route("test"));
    }

    [Fact]
    public void NeighborhoodAssessmentService_CoversInnerOuterAliasesAndFallbacks()
    {
        var svc = new NeighborhoodAssessmentService();

        string[] inputs =
        [
            "Westminster", "Notting Hill", "Kensington", "Chelsea", "Camden", "Islington",
            "Shoreditch", "Dalston", "Stoke Newington", "Hackney", "Bethnal Green", "Canary Wharf",
            "Poplar", "Brick Lane", "Tower Hamlets", "Borough", "Peckham", "Bermondsey",
            "Southwark", "Brixton", "Stockwell", "Clapham", "Lambeth", "Hammersmith",
            "Fulham", "Shepherd's Bush", "City of London", "Battersea", "Tooting", "Wandsworth",
            "Greenwich", "Lewisham", "Brockley", "Stratford", "West Ham", "Newham",
            "Walthamstow", "Waltham Forest", "Haringey", "Wood Green", "Barnet", "Hampstead",
            "Wembley", "Brent", "Richmond", "Twickenham", "Kew", "", "Unknown Borough"
        ];

        foreach (string input in inputs)
        {
            var route = svc.GetTransitRouteToCentral(input);
            Assert.NotEmpty(route.Path);
            Assert.True(route.Hops >= 0);

            var profile = svc.GetNeighborhoodProfile(input);
            Assert.False(string.IsNullOrWhiteSpace(profile.Name));
            Assert.False(string.IsNullOrWhiteSpace(profile.SafetyScore));
        }

        // Fresh directory initialization covers CSR graph compilation & DocTree serialization
        string freshRoot = Path.Combine(Path.GetTempPath(), $"glacier_neigh_{Guid.NewGuid():N}");
        try
        {
            var freshSvc = new NeighborhoodAssessmentService(
                Path.Combine(freshRoot, "doctree"),
                Path.Combine(freshRoot, "graph", "transit.bin"),
                Path.Combine(freshRoot, "graph", "transit.csr"));
            var freshRoute = freshSvc.GetTransitRouteToCentral("Richmond");
            Assert.Equal("Richmond", freshRoute.Path[0]);
            Assert.Equal("City of London", freshRoute.Path[^1]);
            var freshProfile = freshSvc.GetNeighborhoodProfile("Richmond");
            Assert.Equal("Richmond", freshProfile.Name);
        }
        finally
        {
            try { Directory.Delete(freshRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task AirbnbDataService_CoversCsvFilteringCacheHitsEvictionAndDispose()
    {
        NpuSidecarDiscovery.InvalidateCache();
        string csvPath = CreateTempCsv("airbnb");
        try
        {
            using var http = new HttpClient(new EmbeddingAndTelemetryHandler());
            using var embedClient = new GeminiEmbeddingClient(http, "", "http://127.0.0.1:52625", "embeddinggemma");
            using var svc = new AirbnbDataService(embedClient, csvPath);

            var westminster = await svc.FilterPropertiesAsync(maxPrice: 200, minReviews: 10, neighborhood: "Westminster", limit: 10);
            Assert.Single(westminster);
            Assert.Equal("101", westminster[0].Id);
            Assert.Equal(120.0, westminster[0].Price);

            var allUnder200 = await svc.FilterPropertiesAsync(maxPrice: 200, minReviews: 10);
            Assert.Equal(2, allUnder200.Count);

            var camden = await svc.GetPropertiesInNeighborhoodAsync("Camden", limit: 10);
            Assert.Single(camden);
            Assert.Equal("102", camden[0].Id);

            // First SemanticSearch builds index; second with identical candidates hits cache
            var first = await svc.SemanticSearchAsync(allUnder200, "cozy garden", topK: 2);
            Assert.Equal(2, first.Count);
            Assert.Equal(1, svc.IndexRebuildCount);
            Assert.True(svc.CachedEmbeddingCount > 0);

            var second = await svc.SemanticSearchAsync(allUnder200, "cozy garden", topK: 2);
            Assert.Equal(2, second.Count);
            Assert.Equal(1, svc.IndexRebuildCount);

            // Empty / invalid inputs
            Assert.Empty(await svc.SemanticSearchAsync(allUnder200, "  ", topK: 2));
            Assert.Empty(await svc.SemanticSearchAsync(allUnder200, "cozy", topK: 0));

            // Missing CSV raises FileNotFoundException
            using var missingSvc = new AirbnbDataService(embedClient, Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.csv"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => missingSvc.FilterPropertiesAsync(150, 5));

            svc.Dispose();
            svc.Dispose(); // idempotent
            await Assert.ThrowsAsync<ObjectDisposedException>(() => svc.FilterPropertiesAsync(100, 1));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => svc.GetPropertiesInNeighborhoodAsync("Camden"));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => svc.SemanticSearchAsync(allUnder200, "cozy"));
        }
        finally
        {
            try { File.Delete(csvPath); } catch { }
        }
    }

    [Fact]
    public void PdfReportService_GeneratesFullReportWithProfileRouteUnderwritingAndGuardsArgs()
    {
        Assert.Throws<ArgumentException>(() => new PdfReportService("   "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfReportService(Path.GetTempPath(), retention: TimeSpan.FromSeconds(-1)));

        string tempDir = Path.Combine(Path.GetTempPath(), $"glacier_pdf_full_{Guid.NewGuid():N}");
        try
        {
            var svc = new PdfReportService(tempDir);
            string longRationale = string.Join(" ", Enumerable.Range(1, 260).Select(i => $"word{i}"));
            var props = new List<PropertyMatch>
            {
                new()
                {
                    Id = "p1",
                    Name = new string('A', 75),
                    Neighbourhood = "Westminster",
                    Description = "Spacious cottage near the river.",
                    Price = 150,
                    ReviewScore = 4.9,
                    ReviewsCount = 55,
                    VibeMatchScore = 0.94f
                }
            };
            var profile = new NeighborhoodProfile
            {
                Name = "Westminster",
                SafetyScore = "9/10",
                CrimeRate = "Low",
                Vibe = "Historical & Busy",
                Attractions = "Big Ben, Westminster Abbey"
            };
            var route = new TransitRoute { Path = ["Westminster", "City of London"] };
            var underwriting = new List<PropertyUnderwriting>
            {
                new()
                {
                    PropertyId = "p1",
                    PropertyName = "Long Property",
                    EstimatedValue = 480000,
                    OccupancyRate = 0.82,
                    GrossAnnualRevenue = 44895,
                    NetAnnualIncome = 26181,
                    RentalYield = 0.0545,
                    CashOnCashReturn = 0.044
                }
            };

            string url = svc.GenerateInvestmentProspectus(props, longRationale, route, profile, underwriting);
            Assert.StartsWith("/reports/prospectus_", url);
            string file = Path.Combine(tempDir, Path.GetFileName(url));
            Assert.True(File.Exists(file));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task AgentService_And_AllTools_RunEndToEndWithFakeLlm_AndHandleErrors()
    {
        NpuSidecarDiscovery.InvalidateCache();
        string csvPath = CreateTempCsv("agent");
        string reportsDir = Path.Combine(Path.GetTempPath(), $"glacier_agent_reports_{Guid.NewGuid():N}");
        Directory.CreateDirectory(reportsDir);

        try
        {
            using var http = new HttpClient(new EmbeddingAndTelemetryHandler());
            using var embedClient = new GeminiEmbeddingClient(http, "", "http://127.0.0.1:52625", "embeddinggemma");
            using var dataService = new AirbnbDataService(embedClient, csvPath);
            var assessmentService = new NeighborhoodAssessmentService();
            var pdfService = new PdfReportService(reportsDir);
            var state = new AgentOrchestratorState();

            // 1. State helpers + invalid PersistRunHistory
            state.SetActiveAgents(["Polaris Analyst", "Risk Auditor"]);
            state.SetAgentStatus("Unknown Agent", "Idle");
            state.AddStepLog("Custom Agent", "Info", "Custom log");
            Assert.Equal(string.Empty, state.PersistRunHistory("bad\0path"));

            // 2. Direct tool execution + error paths
            var filterTool = new FilterPropertiesTool(dataService, state);
            Assert.NotNull(filterTool.GetParametersSchema());
            Assert.Contains("Found", await filterTool.ExecuteAsync("""{"maxPrice":200,"minReviews":10,"neighborhood":"Westminster"}"""));
            Assert.Contains("Error", await filterTool.ExecuteAsync("{bad json"));

            var semanticTool = new SemanticSearchTool(dataService, state);
            Assert.NotNull(semanticTool.GetParametersSchema());
            Assert.Contains("Vector search complete", await semanticTool.ExecuteAsync("""{"vibe":"cozy"}"""));
            Assert.Contains("Error", await semanticTool.ExecuteAsync("{bad json"));

            var auditTool = new AuditNeighborhoodTool(assessmentService, state);
            Assert.NotNull(auditTool.GetParametersSchema());
            Assert.Contains("Westminster", await auditTool.ExecuteAsync("""{"neighborhood":"Westminster"}"""));
            Assert.Contains("Error", await auditTool.ExecuteAsync("{bad json"));

            var uwTool = new UnderwritePropertiesTool(state);
            Assert.NotNull(uwTool.GetParametersSchema());
            Assert.Contains("Underwriting complete", await uwTool.ExecuteAsync("{}"));

            var reportTool = new GenerateReportTool(pdfService, state);
            Assert.NotNull(reportTool.GetParametersSchema());
            Assert.Contains("SUCCESS:", await reportTool.ExecuteAsync("""{"rationale":"Strong yield."}"""));

            state.FinalMatches.Clear();
            Assert.Contains("Error: No final matches", await reportTool.ExecuteAsync("""{"rationale":"Empty."}"""));

            // 3. DelegateTool with null LLM throws
            var dummyTelemetry = new TelemetryAgent("Test", "gemini-2.5-flash", "desc", "inst", [], state);
            await dummyTelemetry.OnAfterModelInvokeAsync(new LlmResponse
            {
                FunctionCalls = [new LlmFunctionCall { Name = "TestFn", Args = JsonNode.Parse("""{"a":1}""") }]
            });
            var nullDelegate = new DelegateTool("Del", "desc", dummyTelemetry, null, JsonNode.Parse("{}")!);
            Assert.NotNull(nullDelegate.GetParametersSchema());
            await Assert.ThrowsAsync<InvalidOperationException>(() => nullDelegate.ExecuteAsync("{}"));

            // 4. Full AgentService.RunAsync pipeline with deterministic FakeLlmService
            var fakeLlm = new FakeLlmService((req, seq) =>
            {
                string promptText = req.Contents.LastOrDefault()?.Parts.FirstOrDefault()?.Text ?? "";
                if (req.Tools.Count == 1)
                {
                    var tool = req.Tools[0];
                    if (tool.Name == "FilterProperties" && !req.Contents.Any(c => c.Parts.Any(p => p.FunctionResponse != null)))
                    {
                        return new LlmResponse
                        {
                            FunctionCalls = [new LlmFunctionCall { Id = $"c{seq}", Name = "FilterProperties", Args = JsonNode.Parse("""{"maxPrice":200,"minReviews":10,"neighborhood":"Westminster"}""") }]
                        };
                    }
                    if (tool.Name == "SemanticSearch" && !req.Contents.Any(c => c.Parts.Any(p => p.FunctionResponse != null)))
                    {
                        return new LlmResponse
                        {
                            FunctionCalls = [new LlmFunctionCall { Id = $"c{seq}", Name = "SemanticSearch", Args = JsonNode.Parse("""{"vibe":"cozy","neighborhood":"Westminster"}""") }]
                        };
                    }
                    if (tool.Name == "AuditNeighborhood" && !req.Contents.Any(c => c.Parts.Any(p => p.FunctionResponse != null)))
                    {
                        return new LlmResponse
                        {
                            FunctionCalls = [new LlmFunctionCall { Id = $"c{seq}", Name = "AuditNeighborhood", Args = JsonNode.Parse("""{"neighborhood":"Westminster"}""") }]
                        };
                    }
                    if (tool.Name == "UnderwriteProperties" && !req.Contents.Any(c => c.Parts.Any(p => p.FunctionResponse != null)))
                    {
                        return new LlmResponse
                        {
                            FunctionCalls = [new LlmFunctionCall { Id = $"c{seq}", Name = "UnderwriteProperties", Args = JsonNode.Parse("{}") }]
                        };
                    }
                    if (tool.Name == "GenerateReport" && !req.Contents.Any(c => c.Parts.Any(p => p.FunctionResponse != null)))
                    {
                        return new LlmResponse
                        {
                            FunctionCalls = [new LlmFunctionCall { Id = $"c{seq}", Name = "GenerateReport", Args = JsonNode.Parse("""{"rationale":"Verified Westminster yield."}""") }]
                        };
                    }
                }
                else if (req.Tools.Count > 1 && !req.Contents.Any(c => c.Parts.Any(p => p.FunctionResponse != null)))
                {
                    return new LlmResponse
                    {
                        FunctionCalls = [new LlmFunctionCall { Id = $"c{seq}", Name = "DelegateToProspectusDesigner", Args = JsonNode.Parse("""{"rationale":"Verified Westminster yield."}""") }]
                    };
                }

                return new LlmResponse { Content = $"Completed stage for: {promptText[..Math.Min(24, promptText.Length)]}" };
            });

            using var agentService = new AgentService(dataService, assessmentService, pdfService, state, fakeLlm);
            string runSummary = await agentService.RunAsync("Cozy flat in Westminster under $200 with at least 10 reviews");
            Assert.Contains("Completed stage", runSummary);
            Assert.Equal("Finished", state.ExecutionPhase);
            Assert.NotNull(state.ProspectusPdfPath);
            Assert.NotEmpty(state.UnderwrittenProperties);
            Assert.NotNull(state.ActiveNeighborhoodProfile);
            Assert.NotNull(state.ActiveTransitRoute);

            // Cleanup persisted run file created by AgentService.RunAsync
            string runsDir = AgentOrchestratorState.GetRunsDirectory();
            if (Directory.Exists(runsDir))
            {
                foreach (string f in Directory.GetFiles(runsDir, "run_*.json"))
                {
                    var info = new FileInfo(f);
                    if (info.CreationTimeUtc > DateTime.UtcNow.AddMinutes(-2))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }

            // Missing API key returns friendly orchestration failure message
            using var noKeyAgent = new AgentService(dataService, assessmentService, pdfService, state, new ConfigurationBuilder().Build());
            string missingKeyResult = await noKeyAgent.RunAsync("test missing key");
            Assert.Contains("GEMINI_API_KEY", missingKeyResult);

            // Cancelled RunAsync throws OperationCanceledException
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => agentService.RunAsync("cancelled", cts.Token));

            agentService.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => agentService.RunAsync("disposed"));
        }
        finally
        {
            try { File.Delete(csvPath); } catch { }
            try { Directory.Delete(reportsDir, true); } catch { }
        }
    }

    [Fact]
    public async Task HomePage_AllDataPopulated_RunDropdown_And_SendPrompt_Work()
    {
        string runsDir = AgentOrchestratorState.GetRunsDirectory();
        Directory.CreateDirectory(runsDir);
        string testRunFile = $"run_test_{Guid.NewGuid():N}.json";
        string testRunPath = Path.Combine(runsDir, testRunFile);

        var (ctx, csvPath, reportsDir) = CreateFullContext();
        try
        {
            var runReport = new ShowcaseRunReport
            {
                ExecutionPhase = "Finished",
                ProspectusPdfPath = "/reports/test.pdf",
                FilteredProperties =
                [
                    new PropertyMatch { Id = "1", Name = "Westminster Flat", Neighbourhood = "Westminster", Price = 150, ReviewsCount = 20, ReviewScore = 4.8 }
                ],
                FinalMatches =
                [
                    new PropertyMatch { Id = "1", Name = "Westminster Flat", Neighbourhood = "Westminster", Description = new string('X', 150), Price = 150, ReviewsCount = 20, ReviewScore = 4.8, VibeMatchScore = 0.91f }
                ],
                UnderwrittenProperties =
                [
                    new PropertyUnderwriting { PropertyId = "1", PropertyName = new string('P', 45), EstimatedValue = 450000, OccupancyRate = 0.80, GrossAnnualRevenue = 43800, NetAnnualIncome = 25000, RentalYield = 0.055, CashOnCashReturn = -0.01 }
                ],
                ChatHistory =
                [
                    new ChatMessage { Sender = "Client", Content = "Find flat", Vibe = "Normal" },
                    new ChatMessage { Sender = "Acquisition Manager", Content = "Error note", Vibe = "Error" }
                ],
                ExecutionLogs =
                [
                    new AgentLogEntry { AgentName = "Risk Auditor", Action = "Tool Return", Description = "Audited", RawContent = """{"Profile":{"Name":"Westminster","SafetyScore":"9/10","CrimeRate":"Low","Vibe":"Historic","Attractions":"Big Ben"},"Route":{"Path":["Westminster","City of London"]}}""" },
                    new AgentLogEntry { AgentName = "Acquisition Manager", Action = "Tool Call", Description = "Called", RawContent = "{}" },
                    new AgentLogEntry { AgentName = "Acquisition Manager", Action = "Model Output (Response)", Description = "Done", RawContent = "" }
                ]
            };
            File.WriteAllText(testRunPath, JsonSerializer.Serialize(runReport, ShowcaseIndentedJsonContext.Default.ShowcaseRunReport));

            using (ctx)
            {
                var state = ctx.Services.GetRequiredService<AgentOrchestratorState>();
                var cut = ctx.RenderComponent<Home>();

                // Select historical run JSON from dropdown (exercises OnRunSelected + legacy Risk Auditor log reconstruction)
                cut.Find("select.history-dropdown").Change(testRunFile);
                Assert.Single(state.FilteredProperties);
                Assert.NotNull(state.ActiveNeighborhoodProfile);
                Assert.NotNull(state.ActiveTransitRoute);

                // Render Candidates, Matches, Location Audit, Underwriting, Prospectus tabs with data
                for (int i = 0; i < 6; i++)
                {
                    cut.FindAll("button.tab-btn")[i].Click();
                }

                // Open inspector on Acquisition Manager to render Tool Call & Model Output logs
                cut.FindAll("button.tab-btn")[0].Click();
                cut.FindAll("g.svg-node")[1].Click();
                Assert.Contains("log-step-card", cut.Markup);
                cut.Find("button.inspector-close-btn").Click();

                // Active / Executing Tool node state branches
                state.SetActiveAgent("Polaris Analyst");
                state.SetAgentStatus("Polaris Analyst", "Executing Tool");
                state.SetExecutionPhase("Filtering");

                // Test path traversal rejection and reset
                cut.Find("select.history-dropdown").Change("../bad.json");
                cut.Find("select.history-dropdown").Change("");
                Assert.Empty(state.FilteredProperties);

                // Send prompt via Enter key (triggers SendPrompt -> AgentService -> JSInterop resetChatLayout)
                var textarea = cut.Find("#chatTextarea");
                textarea.Input("Cozy flat in Westminster");
                textarea.KeyUp(new KeyboardEventArgs { Key = "Enter" });
                cut.WaitForAssertion(() =>
                {
                    Assert.Contains("GEMINI_API_KEY", cut.Markup);
                    Assert.Contains(ctx.JSInterop.Invocations, inv => inv.Identifier == "glacierShowcase.resetChatLayout");
                }, TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            try { File.Delete(testRunPath); } catch { }
            try { File.Delete(csvPath); } catch { }
            try { Directory.Delete(reportsDir, true); } catch { }
        }
    }

    [Fact]
    public async Task MissionControlPage_InferenceError_Vector_And_Architecture_Tabs_Work()
    {
        var (ctx, csvPath, reportsDir) = CreateFullContext();
        try
        {
            using (ctx)
            {
                var mcSvc = ctx.Services.GetRequiredService<MissionControlService>();
                mcSvc.SetModelsForTesting([new ModelOption("Missing-Test-Model", "Qwen", "nonexistent_test_weights.gguf", false)]);
                mcSvc.AddTrainingStep(new TrainingPoint(11, 9.5f, 1e-4f, 52.0));
                Assert.Equal(11, mcSvc.TrainingHistory.Count);

                var cut = ctx.RenderComponent<MissionControl>();

                // Trigger Run Live Inference when weights are missing -> status-banner error + Diagnostic Feedback
                var runBtn = cut.Find("button.mc-btn-primary");
                await cut.InvokeAsync(() => runBtn.Click());
                cut.WaitForAssertion(() => Assert.Contains("Diagnostic Feedback", cut.Markup), TimeSpan.FromSeconds(5));
                Assert.NotNull(cut.Find("div.status-banner.error"));

                // Reset Empirical Log resets back to 10 baseline points
                cut.FindAll("button.mc-tab")[1].Click();
                cut.Find("button.mc-btn-sm").Click();
                Assert.Equal(10, mcSvc.TrainingHistory.Count);

                // Verify Vector Heatmap & Architecture tabs
                cut.FindAll("button.mc-tab")[3].Click();
                Assert.Contains("heatmap-table", cut.Markup);

                cut.FindAll("button.mc-tab")[5].Click();
                Assert.Contains("Glacier Unified In-Process Architecture Blueprint", cut.Markup);
            }
        }
        finally
        {
            try { File.Delete(csvPath); } catch { }
            try { Directory.Delete(reportsDir, true); } catch { }
        }
    }

    [Fact]
    public async Task GeminiEmbeddingClient_ErrorResponses_And_ModelSelectionFallbacks_Work()
    {
        Assert.Equal("custom-chat", GeminiEmbeddingClient.SelectEmbeddingModelId(null, ["", "custom-chat"]));
        Assert.Equal("embeddinggemma", GeminiEmbeddingClient.SelectEmbeddingModelId(null, []));
        Assert.Equal("explicit-id", GeminiEmbeddingClient.SelectEmbeddingModelId(" explicit-id ", ["bge-m3"]));

        using var badHttp = new HttpClient(new StaticStatusHandler(HttpStatusCode.BadGateway, "upstream fail"));
        using var geminiBad = new GeminiEmbeddingClient(badHttp, "fake-key");
        var err = await Assert.ThrowsAsync<InvalidOperationException>(() => geminiBad.GetEmbeddingAsync("hi"));
        Assert.Contains("BadGateway", err.Message);

        using var emptyPayloadHttp = new HttpClient(new StaticStatusHandler(HttpStatusCode.OK, "{}"));
        using var geminiEmpty = new GeminiEmbeddingClient(emptyPayloadHttp, "fake-key");
        await Assert.ThrowsAsync<InvalidOperationException>(() => geminiEmpty.GetEmbeddingAsync("hi"));

        using var npuUnreachable = new GeminiEmbeddingClient(badHttp, "", "http://127.0.0.1:59999");
        await Assert.ThrowsAsync<InvalidOperationException>(() => npuUnreachable.GetEmbeddingAsync("hi"));
    }

    [Fact]
    public async Task HomePage_AutoAdvancePhases_IsThinkingSpinner_And_CorruptRunJson_Work()
    {
        var gate = new TaskCompletionSource<LlmResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowLlm = new AsyncFakeLlmService((_, _) => gate.Task);
        var (ctx, csvPath, reportsDir) = CreateFullContext(slowLlm);
        string runsDir = AgentOrchestratorState.GetRunsDirectory();
        Directory.CreateDirectory(runsDir);
        string badRunFile = $"run_corrupt_{Guid.NewGuid():N}.json";
        string badRunPath = Path.Combine(runsDir, badRunFile);
        File.WriteAllText(badRunPath, "{ not valid json");

        try
        {
            using (ctx)
            {
                var state = ctx.Services.GetRequiredService<AgentOrchestratorState>();
                state.SelectAgentForInspection("Polaris Analyst");

                var cut = ctx.RenderComponent<Home>();

                // Auto-advance phase transitions
                state.SetExecutionPhase("Filtering");
                state.SetExecutionPhase("Parallel Search");
                state.SetExecutionPhase("Underwriting Projections");
                cut.FindAll("button.tab-btn")[0].Click();

                // Corrupt run file triggers friendly error message
                cut.Find("select.history-dropdown").Change(badRunFile);
                Assert.Contains("Error loading historical log file", cut.Markup);

                // Modal backdrop click closes property modal
                state.FinalMatches.Add(new PropertyMatch { Id = "m1", Name = "Modal Prop", Neighbourhood = "Camden", Price = 100 });
                cut.FindAll("button.tab-btn")[2].Click();
                cut.Find("div.glass-card[style*='cursor: pointer']").Click();
                cut.Find("div.modal-overlay").Click();
                Assert.Empty(cut.FindAll("div.modal-overlay"));

                // Start prompt so IsThinking spinner renders, then release gate
                cut.Find("#chatTextarea").Input("Cozy Camden flat");
                cut.Find("button.send-btn").Click();
                cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("div.typing-indicator")), TimeSpan.FromSeconds(5));
                gate.SetResult(new LlmResponse { Content = "Done" });
                cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.typing-indicator")), TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            gate.TrySetCanceled();
            try { File.Delete(badRunPath); } catch { }
            try { File.Delete(csvPath); } catch { }
            try { Directory.Delete(reportsDir, true); } catch { }
        }
    }

    private sealed class StaticStatusHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }

    private sealed class AsyncFakeLlmService(Func<LlmRequest, int, Task<LlmResponse>> responder) : ILlmService
    {
        private int _callCount;
        public Task<LlmResponse> GenerateContentAsync(LlmRequest request)
            => responder(request, Interlocked.Increment(ref _callCount));

        public async IAsyncEnumerable<LlmResponse> StreamGenerateContentAsync(LlmRequest request)
        {
            yield return await responder(request, Interlocked.Increment(ref _callCount)).ConfigureAwait(false);
        }
    }
}
