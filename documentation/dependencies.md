# Third-party licenses

Direct runtime and development dependencies are separated below. Versions are those resolved by the checked-in npm lockfiles or declared in project files.

## Web (npm)

| Package | Resolved version | License |
|---|---:|---|
| `@tanstack/react-query` | 5.108.7 | MIT |
| `chart.js` | 4.6.3 | MIT |
| `lucide-react` | 0.562.0 | ISC |
| `react` | 19.3.1 | MIT |
| `react-dom` | 19.3.1 | MIT |
| `react-router-dom` | 7.18.7 | MIT |

### Web build and lint tools

| Package | Resolved version | License |
|---|---:|---|
| `@eslint/js` | 9.39.5 | MIT |
| `@tailwindcss/vite` | 4.3.5 | MIT |
| `@types/node` | 22.20.7 | MIT |
| `@types/react` | 19.3.3 | MIT |
| `@types/react-dom` | 19.3.0 | MIT |
| `@vitejs/plugin-react` | 5.2.0 | MIT |
| `eslint` | 9.39.5 | MIT |
| `eslint-plugin-react-hooks` | 7.1.1 | MIT |
| `globals` | 16.5.0 | MIT |
| `tailwindcss` | 4.3.5 | MIT |
| `typescript` | 5.9.3 | Apache-2.0 |
| `typescript-eslint` | 8.75.0 | MIT |
| `vite` | 7.3.8 | MIT |

## End-to-end tests (npm)

| Package | Resolved version | License |
|---|---:|---|
| `@playwright/test` | 1.65.2 | Apache-2.0 |

## .NET direct package references

| Package | Declared version | License |
|---|---:|---|
| `AngleSharp` | 1.11.1 | MIT |
| `Microsoft.Playwright` | 1.64.1 | MIT |
| `Microsoft.AspNetCore.OpenApi` | 10.0.12 | MIT |
| `Microsoft.AspNetCore.Identity.EntityFrameworkCore` | 10.0.16 | MIT |
| `Microsoft.EntityFrameworkCore.Design` | 10.0.16 | MIT |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | 10.0.3 | PostgreSQL License |
| `OpenTelemetry.Extensions.Hosting` | 1.21.0 | Apache-2.0 |
| `OpenTelemetry.Instrumentation.AspNetCore` | 1.21.0 | Apache-2.0 |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | 1.21.0 | Apache-2.0 |

### .NET test dependencies

| Package | Declared version | License |
|---|---:|---|
| `Microsoft.AspNetCore.Mvc.Testing` | 10.0.12 | MIT |
| `Microsoft.NET.Test.Sdk` | 17.14.1 | MIT |
| `xunit` | 2.9.3 | Apache-2.0 |
| `xunit.runner.visualstudio` | 3.1.4 | Apache-2.0 |

## Verify transitive dependencies

For npm, run `npm ci` in each project and inspect the graph with `npm ls --all --json`. The corresponding `package-lock.json` entries include license metadata. For .NET, restore the solution and inspect each project's `obj/project.assets.json` for the resolved graph. Check each package's `.nuspec` license expression or license URL in the NuGet cache.
