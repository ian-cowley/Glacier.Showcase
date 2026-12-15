# Changelog

All notable changes to `Glacier.Showcase` are documented in this file.

## Unreleased

- **Dependency Alignment:** Aligned `Glacier.Gpu`, `Glacier.Graphics`, `Glacier.ML`, `Glacier.Plot`, `Glacier.Tensor`, and `Glacier.Vector` package dependencies to `2.0.0`.

## v1.2.7 (2026-12-10)

- **Dependency Alignment:** Aligned `Glacier.Agent` (`1.9.0`) and `Glacier.Serve` (`1.9.9`) dependencies.

## v1.2.6 (2026-12-09)

- **Dependency Alignment:** Aligned `Glacier.Inference` (`1.13.1`), `Glacier.Rag` (`1.5.1`), `Glacier.Tune` (`1.8.1`), and `Glacier.Serve` (`1.9.8`) dependencies.

## v1.2.4

- **Dependency Alignment:** Aligned `Glacier.Agent` (`1.7.1`), `Glacier.Inference` (`1.12.0`), `Glacier.Rag` (`1.4.6`), `Glacier.Serve` (`1.9.5`), and `Glacier.Tune` (`1.7.3`) dependencies.

## [1.2.3]

- **Dependency Alignment:** Updated `Glacier.Agent` (`1.7.0`), `Glacier.ML` (`1.2.0`), `Glacier.Plot` (`1.2.4`), `Glacier.Serve` (`1.9.4`), `Glacier.Tensor` (`1.2.0`), and `Glacier.Tune` (`1.7.2`).

## [1.2.2]

- **Dependency Alignment:** Updated `Glacier.Agent` (`1.6.0`), `Glacier.Clavier` (`1.2.2`), `Glacier.DocTree` (`1.3.2`), `Glacier.Gpu` (`1.3.0`), `Glacier.Graph` (`1.3.0`), `Glacier.Inference` (`1.11.0`), `Glacier.ML` (`1.1.2`), `Glacier.Plot` (`1.2.3`), `Glacier.Polaris` (`1.2.7`), `Glacier.Rag` (`1.4.5`), `Glacier.Serve` (`1.9.3`), `Glacier.Tensor` (`1.1.4`), `Glacier.Tune` (`1.7.1`), and `Glacier.Vector` (`1.4.0`).

## [1.2.0]

- Standardized documentation (`README.md`, `docs/manual.md`, `docs/architecture.md`) and aligned filename casing (`docs/architecture.md`).
- Integrated all 15 Glacier ecosystem packages across `/` (`AgentService`, `ShowcaseIntentRouter`), `/mission-control` (`MissionControlService` with `PagedBlockPool` and `GraphStore`), and `/gpu` (`GpuAccelerationBenchmarkService`).
- Verified 46 unit and integration tests in Release (`Category!=Hardware` filter supported for headless Linux CI runners).
