namespace Glacier.Showcase.Tests;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Xunit;

[Trait("Category", "E2E")]
public class GlacierShowcaseWebE2ETests
{
    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task AssertNoOverflowOrClippedControlsAsync(IPage page, string route, int width, int height, params string[] selectors)
    {
        string overflowInfo = await page.EvaluateAsync<string>(@"() => {
            const sw = document.documentElement.scrollWidth;
            const cw = document.documentElement.clientWidth;
            if (sw <= cw) return '';
            const offenders = [];
            for (const el of document.querySelectorAll('*')) {
                const r = el.getBoundingClientRect();
                if (r.width > 0 && r.right > cw + 1) {
                    offenders.push(`${el.tagName}.${el.className}(${Math.round(r.left)}..${Math.round(r.right)})`);
                    if (offenders.length >= 5) break;
                }
            }
            return `scrollWidth=${sw} > clientWidth=${cw}; offenders=[${offenders.join(', ')}]`;
        }");
        Assert.True(string.IsNullOrEmpty(overflowInfo), $"Horizontal overflow detected on '{route}' at {width}x{height}: {overflowInfo}");

        foreach (string selector in selectors)
        {
            var locator = page.Locator(selector);
            int count = await locator.CountAsync();
            for (int i = 0; i < count; i++)
            {
                var el = locator.Nth(i);
                if (!await el.IsVisibleAsync())
                {
                    continue;
                }

                var box = await el.BoundingBoxAsync();
                Assert.NotNull(box);
                Assert.True(box!.Width > 0 && box.Height > 0, $"Control '{selector}[{i}]' collapsed on '{route}' at {width}x{height}.");
                Assert.True(box.X >= -1.0, $"Control '{selector}[{i}]' clipped on left (X={box.X}) on '{route}' at {width}x{height}.");
                Assert.True(box.X + box.Width <= width + 1.0, $"Control '{selector}[{i}]' clipped on right (Right={box.X + box.Width} > {width}) on '{route}' at {width}x{height}.");
            }
        }
    }

    [Fact]
    public async Task WebApp_Playwright_WalksHomeMissionControlGpuAndNotFound()
    {
        if (Environment.GetEnvironmentVariable("GLACIER_RUN_E2E") != "1")
        {
            return;
        }

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        int port = GetFreePort();
        string baseUrl = $"http://127.0.0.1:{port}";

        string appDll = Path.Combine(repoRoot, "bin", "Release", "net10.0", "Glacier.Showcase.dll");
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = File.Exists(appDll)
                ? $"\"{appDll}\" --urls {baseUrl}"
                : $"run --project \"{Path.Combine(repoRoot, "Glacier.Showcase.csproj")}\" --no-build -c Release --urls {baseUrl}",
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";

        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        using var proc = Process.Start(psi);
        Assert.NotNull(proc);
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        try
        {
            bool ready = false;
            string lastProbe = "";
            using var probe = new HttpClient(new HttpClientHandler { UseProxy = false });
            for (int i = 0; i < 80; i++)
            {
                if (proc.HasExited)
                {
                    throw new InvalidOperationException($"Glacier.Showcase process exited prematurely with code {proc.ExitCode}. Stderr: {stderr}");
                }

                try
                {
                    var resp = await probe.GetAsync(baseUrl);
                    lastProbe = $"HTTP {(int)resp.StatusCode}";
                    if (resp.IsSuccessStatusCode)
                    {
                        ready = true;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    lastProbe = ex.Message;
                }
                await Task.Delay(250);
            }
            Assert.True(ready, $"Glacier.Showcase process did not become ready within 20s ({lastProbe}). Stdout: {stdout} | Stderr: {stderr}");

            var consoleErrors = new List<string>();
            var pageErrors = new List<string>();

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Channel = OperatingSystem.IsWindows() ? "msedge" : null,
                Args = ["--proxy-bypass-list=<-loopback>"]
            });

            foreach (var (width, height) in new[] { (1280, 800), (1480, 940) })
            {
                await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
                {
                    ViewportSize = new ViewportSize { Width = width, Height = height }
                });
                var page = await context.NewPageAsync();
                page.Console += (_, msg) =>
                {
                    if (string.Equals(msg.Type, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        consoleErrors.Add($"[{width}x{height}] {msg.Text}");
                    }
                };
                page.PageError += (_, err) => pageErrors.Add($"[{width}x{height}] {err}");

                // 1. Home page: wait for Blazor InteractiveServer circuit, then verify chips, typing, auto-advance toggle, all 6 tabs, agent inspector
                await page.GotoAsync(baseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
                await page.WaitForSelectorAsync("#chatTextarea");
                await AssertNoOverflowOrClippedControlsAsync(page, "/", width, height,
                    "button.tab-btn", "button.auto-advance-toggle", "button.send-btn", "select.history-dropdown");

                Assert.True(await page.Locator("button.send-btn").IsDisabledAsync());
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    await page.Locator("button.prompt-chip").First.ClickAsync();
                    if (await page.Locator("button.send-btn").IsEnabledAsync())
                    {
                        break;
                    }
                    await Task.Delay(250);
                }
                await Assertions.Expect(page.Locator("button.send-btn")).ToBeEnabledAsync();

                await page.Locator("#chatTextarea").FillAsync("");
                await Assertions.Expect(page.Locator("button.send-btn")).ToBeDisabledAsync();
                await page.Locator("#chatTextarea").FillAsync("Westminster cottage under 150");
                await Assertions.Expect(page.Locator("button.send-btn")).ToBeEnabledAsync();

                await page.Locator("button.auto-advance-toggle").ClickAsync();
                await page.Locator("button.auto-advance-toggle").ClickAsync();

                int homeTabs = await page.Locator("button.tab-btn").CountAsync();
                Assert.Equal(6, homeTabs);
                for (int i = 0; i < homeTabs; i++)
                {
                    await page.Locator("button.tab-btn").Nth(i).ClickAsync();
                    await AssertNoOverflowOrClippedControlsAsync(page, $"/?tab={i}", width, height, "button.tab-btn");
                }

                await page.Locator("button.tab-btn").First.ClickAsync();
                await page.Locator("g.svg-node").Nth(1).ClickAsync();
                await Assertions.Expect(page.Locator("div.inspector-panel.open")).ToBeVisibleAsync();
                await page.Locator("button.inspector-close-btn").ClickAsync();

                // 2. Mission Control: all 6 tabs + interactive graph node + loss reset + layout checks
                await page.GotoAsync($"{baseUrl}/mission-control", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
                await page.WaitForSelectorAsync("button.mc-tab");
                await AssertNoOverflowOrClippedControlsAsync(page, "/mission-control", width, height,
                    "button.mc-tab", ".hud-badge", "button.mc-btn-primary");

                int mcTabs = await page.Locator("button.mc-tab").CountAsync();
                Assert.Equal(6, mcTabs);
                for (int i = 0; i < mcTabs; i++)
                {
                    await page.Locator("button.mc-tab").Nth(i).ClickAsync();
                    await AssertNoOverflowOrClippedControlsAsync(page, $"/mission-control?tab={i}", width, height, "button.mc-tab");
                }

                await page.Locator("button.mc-tab").Nth(1).ClickAsync();
                await page.Locator("button.mc-btn-sm").ClickAsync();

                await page.Locator("button.mc-tab").Nth(2).ClickAsync();
                var graphNodes = page.Locator("g.graph-node-g");
                if (await graphNodes.CountAsync() > 0)
                {
                    await graphNodes.First.ClickAsync();
                }

                // 3. GPU Showcase: verify layout and run benchmarks once on 1280x800
                await page.GotoAsync($"{baseUrl}/gpu", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
                await page.WaitForSelectorAsync("button.btn.btn-primary");
                await AssertNoOverflowOrClippedControlsAsync(page, "/gpu", width, height, "button.btn.btn-primary");

                if (width == 1280)
                {
                    await page.Locator("button.btn.btn-primary").ClickAsync();
                    await page.WaitForSelectorAsync("table.table tbody tr", new PageWaitForSelectorOptions { Timeout = 15000 });
                    await AssertNoOverflowOrClippedControlsAsync(page, "/gpu?benchmarked=1", width, height, "button.btn.btn-primary");
                }

                // Assert zero console/page errors on all valid routes (/, /mission-control, /gpu)
                Assert.Empty(consoleErrors);
                Assert.Empty(pageErrors);

                // 4. Not Found route (browser logs the expected 404 for the document itself)
                bool sawNotFound404 = false;
                page.Response += (_, resp) =>
                {
                    if (resp.Status == 404 && resp.Url.EndsWith("/does-not-exist-404", StringComparison.Ordinal))
                    {
                        sawNotFound404 = true;
                    }
                };
                await page.GotoAsync($"{baseUrl}/does-not-exist-404", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
                string content = await page.ContentAsync();
                Assert.Contains("Not Found", content, StringComparison.OrdinalIgnoreCase);
                Assert.True(sawNotFound404, "Expected HTTP 404 status on /does-not-exist-404.");
                await AssertNoOverflowOrClippedControlsAsync(page, "/does-not-exist-404", width, height);

                // Only the expected 404 document load message may appear on /does-not-exist-404
                Assert.All(consoleErrors, err => Assert.Contains("404", err));
                consoleErrors.Clear();
            }

            Assert.Empty(consoleErrors);
            Assert.Empty(pageErrors);
        }
        finally
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await proc.WaitForExitAsync();
                }
            }
            catch { }
        }
    }
}
