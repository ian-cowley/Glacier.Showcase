namespace Glacier.Showcase.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bunit;
using Glacier.Inference.Hardware;
using Glacier.Showcase.Components.Layout;
using Glacier.Showcase.Components.Pages;
using Glacier.Showcase.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

[Trait("Category", "Unit")]
public sealed class UiChromeAndMojibakeAuditTests
{
    private static readonly Regex TodoRegex = new(@"\bTODO\b", RegexOptions.Compiled);
    private static readonly Regex TbdRegex = new(@"\bTBD\b", RegexOptions.Compiled);
    private static readonly Regex PlaceholderTextRegex = new(@"\bPlaceholder\b", RegexOptions.Compiled);

    private static readonly string[] MojibakeMarkers =
    [
        "âš¡",
        "ðŸ",
        "â†",
        "â–",
        "â€¢",
        "â€”",
        "â€“",
        "â€™",
        "â€œ",
        "Ã—",
        "\uFFFD"
    ];

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
    }

    private static string FindShowcaseRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string direct = Path.Combine(dir.FullName, "Glacier.Showcase.csproj");
            if (File.Exists(direct))
            {
                return dir.FullName;
            }

            string nested = Path.Combine(dir.FullName, "Glacier.Showcase", "Glacier.Showcase.csproj");
            if (File.Exists(nested))
            {
                return Path.Combine(dir.FullName, "Glacier.Showcase");
            }
        }

        throw new DirectoryNotFoundException("Could not locate Glacier.Showcase root directory.");
    }

    private static IEnumerable<string> EnumerateUiSourceFiles(string showcaseRoot)
    {
        string[] extensions = [".razor", ".css", ".js"];
        foreach (string path in Directory.EnumerateFiles(showcaseRoot, "*.*", SearchOption.AllDirectories))
        {
            string normalized = path.Replace('\\', '/');
            if (normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/TestResults/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/wwwroot/lib/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }
    }

    private static TestContext CreateAuditContext()
    {
        var ctx = new TestContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var http = new HttpClient(new StubHttpHandler(), disposeHandler: false);
        ctx.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        ctx.Services.AddSingleton(new GeminiEmbeddingClient(http, ""));
        ctx.Services.AddSingleton<AirbnbDataService>();
        ctx.Services.AddSingleton<NeighborhoodAssessmentService>();
        ctx.Services.AddSingleton<PdfReportService>();
        ctx.Services.AddSingleton<GpuAccelerationBenchmarkService>();
        ctx.Services.AddSingleton(new MissionControlService(new MissionControlTelemetryOptions
        {
            HttpClient = http,
            ServeHealthUrl = "http://127.0.0.1:11435/health",
            NpuCandidates = [("http://127.0.0.1:52625", NpuSidecarRuntime.FastFlowLM)]
        }));
        ctx.Services.AddScoped<AgentOrchestratorState>();
        ctx.Services.AddScoped<AgentService>();
        return ctx;
    }

    private static void AssertNoPlaceholdersOrMojibake(string text, string context)
    {
        Assert.False(TodoRegex.IsMatch(text), $"Found 'TODO' in {context}.");
        Assert.False(TbdRegex.IsMatch(text), $"Found 'TBD' in {context}.");
        Assert.DoesNotContain("???", text, StringComparison.Ordinal);

        foreach (string marker in MojibakeMarkers)
        {
            Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShowcaseUiSources_HaveZeroPlaceholdersMojibakeOrJsEval()
    {
        string root = FindShowcaseRoot();
        var files = EnumerateUiSourceFiles(root).ToList();
        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            string rel = Path.GetRelativePath(root, file);
            string content = File.ReadAllText(file, Encoding.UTF8);

            AssertNoPlaceholdersOrMojibake(content, rel);

            // Strip HTML placeholder="..." attributes and .placeholder-text class tokens before checking "Placeholder"
            string stripped = Regex.Replace(content, @"\bplaceholder\s*=", "ph=", RegexOptions.IgnoreCase);
            stripped = stripped.Replace("placeholder-text", "ph-text", StringComparison.OrdinalIgnoreCase);
            Assert.False(PlaceholderTextRegex.IsMatch(stripped), $"Found 'Placeholder' text in {rel}.");

            Assert.DoesNotContain("InvokeVoidAsync(\"eval\"", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("InvokeAsync<", content.Contains("\"eval\"", StringComparison.OrdinalIgnoreCase) ? content : string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("new Function(", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("#3b82f6", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("#2563eb", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("#60a5fa", content, StringComparison.OrdinalIgnoreCase);
            if (file.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string line in content.Split('\n'))
                {
                    if (line.Contains("MarkupString", StringComparison.Ordinal))
                    {
                        // Allow only the audited, HTML-encoded FormatMessage helper in Home.razor.
                        Assert.Contains("FormatMessage(", line, StringComparison.Ordinal);
                    }
                }
            }
            if (file.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            {
                Assert.DoesNotMatch(new Regex(@"\beval\s*\("), content);
                Assert.DoesNotContain("innerHTML", content, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void RenderedComponents_PassChromeMojibakeAndAccessibilityAudits()
    {
        using var ctx = CreateAuditContext();

        // MainLayout landmark check
        var layout = ctx.RenderComponent<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(b =>
        {
            b.AddMarkupContent(0, "<h1>Showcase Content</h1>");
        })));
        Assert.NotNull(layout.Find("main"));
        AssertNoPlaceholdersOrMojibake(layout.Markup, nameof(MainLayout));

        // NavMenu ARIA landmark & label check
        var nav = ctx.RenderComponent<NavMenu>();
        var navEl = nav.Find("nav[aria-label]");
        Assert.False(string.IsNullOrWhiteSpace(navEl.GetAttribute("aria-label")));
        var toggler = nav.Find("input.navbar-toggler[aria-label]");
        Assert.False(string.IsNullOrWhiteSpace(toggler.GetAttribute("aria-label")));
        AssertNoPlaceholdersOrMojibake(nav.Markup, nameof(NavMenu));

        // ReconnectModal, Error, NotFound
        var reconnect = ctx.RenderComponent<ReconnectModal>();
        AssertNoPlaceholdersOrMojibake(reconnect.Markup, nameof(ReconnectModal));
        var error = ctx.RenderComponent<Error>();
        AssertNoPlaceholdersOrMojibake(error.Markup, nameof(Error));
        var notFound = ctx.RenderComponent<NotFound>();
        AssertNoPlaceholdersOrMojibake(notFound.Markup, nameof(NotFound));

        // Home page ARIA & clean text checks
        var state = ctx.Services.GetRequiredService<AgentOrchestratorState>();
        state.FinalMatches.Add(new PropertyMatch
        {
            Id = "audit-1",
            Name = "Audit Loft",
            Description = "Clean description",
            Neighbourhood = "Westminster",
            Price = 125,
            ReviewScore = 4.8,
            ReviewsCount = 19,
            VibeMatchScore = 0.88f
        });
        var home = ctx.RenderComponent<Home>();
        Assert.NotNull(home.Find("select.history-dropdown[aria-label]"));
        Assert.NotNull(home.Find("#chatTextarea[aria-label]"));
        Assert.NotNull(home.Find("button.send-btn[aria-label]"));
        Assert.NotNull(home.Find(".tab-header[role='tablist'][aria-label]"));
        Assert.Equal(6, home.FindAll("button.tab-btn[role='tab'][aria-selected]").Count);
        Assert.NotNull(home.Find("button.inspector-close-btn[aria-label]"));
        AssertNoPlaceholdersOrMojibake(home.Markup, nameof(Home));

        // Open property modal and verify dialog ARIA
        home.FindAll("button.tab-btn")[2].Click();
        home.Find("div.glass-card[style*='cursor: pointer']").Click();
        Assert.NotNull(home.Find("div.modal-overlay[role='dialog'][aria-modal='true'][aria-label]"));
        Assert.NotNull(home.Find("button.modal-close-btn[aria-label]"));

        // MissionControl ARIA & clean text checks across all 6 tabs
        var mc = ctx.RenderComponent<MissionControl>();
        Assert.NotNull(mc.Find("nav.mc-tabs[aria-label]"));
        Assert.NotNull(mc.Find("label[for='mc-model-select']"));
        Assert.NotNull(mc.Find("select#mc-model-select"));
        Assert.NotNull(mc.Find("label[for='mc-device-select']"));
        Assert.NotNull(mc.Find("select#mc-device-select"));
        Assert.NotNull(mc.Find("input.mc-input[aria-label]"));
        int mcTabs = mc.FindAll("button.mc-tab").Count;
        for (int i = 0; i < mcTabs; i++)
        {
            mc.FindAll("button.mc-tab")[i].Click();
            AssertNoPlaceholdersOrMojibake(mc.Markup, $"MissionControl.Tab[{i}]");
            Assert.False(PlaceholderTextRegex.IsMatch(mc.Find("main.mc-content").TextContent), $"Found 'Placeholder' text in MissionControl tab {i}.");
        }

        // GpuShowcase clean text check
        var gpu = ctx.RenderComponent<GpuShowcase>();
        AssertNoPlaceholdersOrMojibake(gpu.Markup, nameof(GpuShowcase));
        Assert.False(PlaceholderTextRegex.IsMatch(gpu.Markup), "Found 'Placeholder' text in GpuShowcase.");
    }
}
