# Building

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.0.100 or a later 10.0 feature band | Pinned by `global.json`; a .NET 11 preview SDK is ignored. Must be on PATH: Gradle calls `dotnet` to build the agent. |
| JDK | none | `plugin/gradlew` downloads JDK 25 to `~/.local/share/gradle-jvm` on first use. |
| Git | any | |

Running QueryLab on net8.0 also needs the .NET 8 and ASP.NET Core 8 runtimes, because QueryLab is a web project.

The first Gradle run downloads Gradle 9.8.2 and the Rider SDK (about 2 GB) into `~/.gradle`.

## Plugin (Gradle)

Run from `plugin/`.

| Command | Result |
|---|---|
| `./gradlew buildPlugin` | `build/distributions/ef-plan-inspector-<version>.zip`, with `lib/` (the plugin jar) and `agent/` (the agent dll and pdb) |
| `./gradlew runIde` | Opens a sandbox Rider with the plugin installed. Environment variables of your shell reach apps started from it. |
| `./gradlew test` | Plugin unit tests |
| `./gradlew verifyPlugin` | Plugin verifier against Rider 2026.2.4. Fails on compatibility problems and on deprecated, internal, experimental, non-extendable or override-only API use. |
| `./gradlew buildAgent` | Builds only the agent into `build/agent/` |
| `./gradlew clean` | Deletes `build/` |

`prepareSandbox`, which `runIde` and `buildPlugin` depend on, runs `buildAgent` first and copies the agent into the plugin's `agent/` folder.

Versions live in `plugin/gradle/libs.versions.toml` and `plugin/gradle.properties`. To move to a newer Rider, change `riderSdk` to a stable version from the [riderRD releases list](https://www.jetbrains.com/intellij-repository/releases/com/jetbrains/intellij/rider/riderRD/maven-metadata.xml) and run `verifyPlugin`.

## .NET (dotnet)

Run from the repository root.

| Command | Result |
|---|---|
| `dotnet build EfPlanInspector.slnx` | Agent, agent tests and QueryLab (both target frameworks) |
| `dotnet build agent/src/EfPlanInspector.Agent -c Release` | The agent alone |

Warnings are errors in every .NET project (`Directory.Build.props`).

## Sandboxed shells

If your shell runs behind a TLS-intercepting proxy, NuGet restores can fail with `NU1301 The SSL connection could not be established`. Run dotnet and Gradle outside that proxy, or trust its certificate.
