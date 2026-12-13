![Glacier.Showcase Banner](assets/banner.jpg)

# Glacier.Showcase

[![License: MIT](https://img.shields.io/badge/License-MIT-0891b2.svg)](LICENSE)
[![.NET 10+](https://img.shields.io/badge/.NET-10%2B-512bd4.svg)](https://dotnet.microsoft.com/)
[![Build](https://github.com/ian-cowley/Glacier.Showcase/actions/workflows/build.yml/badge.svg)](https://github.com/ian-cowley/Glacier.Showcase/actions/workflows/build.yml)
[![Website](https://img.shields.io/badge/Website-glaciersoftware.dev-06b6d4.svg)](https://glaciersoftware.dev/)
[![Glacier Ecosystem](https://img.shields.io/badge/Glacier-Ecosystem-0891b2.svg)](https://github.com/ian-cowley/Glacier.Ecosystem)

`Glacier.Showcase` (`v1.2.7`) is a Blazor InteractiveServer (`.NET 10+`) web cockpit exercising 15 Glacier libraries inside a single process without Python sidecars. Instead of isolated toy scripts, it wires agent tool calls, GraphRAG retrieval, KV cache inspection, and live CPU vs GPU benchmarks into three browser routes.

Within the broader platform, `Glacier.Showcase` complements the native desktop IDE (`Glacier.Studio`) and the `glacier` CLI (`Glacier.Cli`) as a browser-based mission control surface you can run locally offline or pair with Gemini and local NPU endpoints.

![Glacier.Showcase Overview](assets/overview.jpg)

| Multi-Agent Investment Cockpit (`/`) | Mission Control Telemetry (`/mission-control`) |
| :---: | :---: |
| ![Multi-Agent Investment Cockpit](docs/images/showcase_home_cockpit.png) | ![Glacier Mission Control](docs/images/showcase_mission_control.png) |

| Bare-Metal GPU & SIMD Dashboard (`/gpu`) |
| :---: |
| ![Bare-Metal GPU Acceleration Dashboard](docs/images/showcase_gpu_dashboard.png) |

## Quick Start

Requires the `.NET 10 SDK`. All local intent routing, tabular queries, vector matrices, and GPU/CPU benchmarks work offline without API keys; copy [`appsettings.template.json`](appsettings.template.json) to an untracked `appsettings.Development.json` or set `GEMINI_API_KEY`, `GLACIER_MODELS_DIR`, `GLACIER_LISTINGS_CSV`, or `GLACIER_NPU_ENDPOINT` as needed.

```powershell
git clone https://github.com/ian-cowley/Glacier.Showcase.git
cd Glacier.Showcase
dotnet run -c Release
```

Run the 46 unit and integration tests:

```powershell
dotnet test tests/Glacier.Showcase.Tests/Glacier.Showcase.Tests.csproj -c Release
```

## Key Capabilities

| Route | View | Glacier Subsystems Exercised |
| :--- | :--- | :--- |
| `/` | Multi-Agent Investment Advisor | `Glacier.Agent`, `Glacier.Clavier` (`ShowcaseIntentRouter`), `Glacier.Rag`, `Glacier.Polaris`, `Glacier.Vector`, `Glacier.Plot`, `Glacier.DocTree` |
| `/mission-control` | Live Hardware & Telemetry Cockpit | `Glacier.Gpu`, `Glacier.Graph` (`GraphStore` / `GraphSearch`), `Glacier.Inference` (`PagedBlockPool`), `Glacier.Vector`, `Glacier.Serve` (`/health`), `Glacier.Tune` |
| `/gpu` | Bare-Metal GPU & SIMD Benchmarks | Live CPU vs GPU timing and `Glacier.Plot` charts across `Glacier.Polaris`, `Glacier.ML`, `Glacier.Tensor`, and `Glacier.Vector` |

## Platform & CI

`Glacier.Showcase` targets `.NET 10` Blazor Server (`InteractiveServer`). Headless CI runs (`ubuntu-latest`) filter hardware-only tests with `dotnet test tests/Glacier.Showcase.Tests/Glacier.Showcase.Tests.csproj -c Release --filter "Category!=Hardware"`.

## Go Deeper

- [Tutorial 01: Getting Started](docs/tutorials/01_getting_started.md) — launch Kestrel locally, explore all three routes, and run the test suite
- [User Manual](docs/manual.md) — page reference, environment variables (`GEMINI_API_KEY`, `GLACIER_NPU_ENDPOINT`), and CI test filters
- [Architecture](docs/architecture.md) — dependency topology across 15 Glacier packages, services, and Blazor state flow
- [Changelog](CHANGELOG.md) — release history

## Part of the Glacier Ecosystem

`Glacier.Showcase` demonstrates live in-process interoperability across the [Glacier Ecosystem](https://github.com/ian-cowley/Glacier.Ecosystem):

- [Glacier.Agent](https://github.com/ian-cowley/Glacier.Agent) & [Glacier.Clavier](https://github.com/ian-cowley/Glacier.Clavier) — intent classification and tool-calling agent orchestration
- [Glacier.Rag](https://github.com/ian-cowley/Glacier.Rag), [Glacier.Vector](https://github.com/ian-cowley/Glacier.Vector), & [Glacier.Graph](https://github.com/ian-cowley/Glacier.Graph) — hybrid vector and CSR graph retrieval
- [Glacier.Inference](https://github.com/ian-cowley/Glacier.Inference) & [Glacier.Serve](https://github.com/ian-cowley/Glacier.Serve) — `PagedBlockPool` KV accounting and `/health` server polling
- [Glacier.Gpu](https://github.com/ian-cowley/Glacier.Gpu) & [Glacier.Plot](https://github.com/ian-cowley/Glacier.Plot) — hardware compute kernels and real-time benchmark charts

## Credits & Support

Created by **Ian Cowley** — **[Glacier Software](https://glaciersoftware.dev/)** · MIT License ([LICENSE](LICENSE))  
Developed with Antigravity (Google DeepMind) and Claude.

- **Website & Docs:** [glaciersoftware.dev](https://glaciersoftware.dev/)
- **All Repositories:** [github.com/ian-cowley](https://github.com/ian-cowley)
- **GitHub Sponsors:** [github.com/sponsors/ian-cowley](https://github.com/sponsors/ian-cowley)
- **Buy Me a Coffee:** [buymeacoffee.com/glaciersoftware](https://buymeacoffee.com/glaciersoftware)
