# Tutorial: Getting Started with Glacier.Showcase

This tutorial walks through running the `Glacier.Showcase` Blazor InteractiveServer web cockpit locally and exploring its three live pages.

## Prerequisites

- **.NET 10 SDK** installed on Windows, Linux, or macOS.
- Optional: set `GEMINI_API_KEY`, `GLACIER_MODELS_DIR`, `GLACIER_LISTINGS_CSV`, or `GLACIER_NPU_ENDPOINT` via environment variables or an untracked `appsettings.Development.json` copied from [`appsettings.template.json`](../../appsettings.template.json). All offline routes run cleanly without an API key.

## Step 1: Run Tests and Start the Web Server

From the `Glacier.Showcase` root directory:

```powershell
dotnet test tests/Glacier.Showcase.Tests/Glacier.Showcase.Tests.csproj -c Release
dotnet run -c Release
```

Kestrel prints the local `http://localhost:<port>` address in the terminal. Open it in your browser.

## Step 2: Explore the Three Cockpit Views

1. **`/` (Multi-Agent Investment Advisor):** Enter a query or pick an action (`Full Prospectus`, `Budget Filter`, `Vibe Search`, `Neighborhood Audit`). Watch `ShowcaseIntentRouter` (`Glacier.Clavier`) classify intent while `AgentOrchestratorState` streams telemetry logs on the right.
2. **`/mission-control` (Hardware & Telemetry):** Inspect detected compute adapters (`Glacier.Gpu`), local `.gguf` models, the 64-block `PagedBlockPool` KV-cache simulator (`Glacier.Inference`), `GraphStore` path queries (`Glacier.Graph`), and the 8x8 vector similarity heatmap (`Glacier.Vector`).
3. **`/gpu` (Bare-Metal Benchmarks):** Run live CPU vs GPU comparisons across `Glacier.Polaris`, `Glacier.ML`, `Glacier.Tensor`, and `Glacier.Vector`, rendered inline with `Glacier.Plot`.

## Step 3: Next Stops

- Read [`docs/manual.md`](../manual.md) for environment variables and headless CI test filters (`--filter "Category!=Hardware"`).
- Read [`docs/architecture.md`](../architecture.md) for the service layout across the 15 integrated Glacier libraries.
