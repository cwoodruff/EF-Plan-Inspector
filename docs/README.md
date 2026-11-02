# Documentation

## Using the plugin

- [Getting started](getting-started.md): install the plugin and see your first captured commands.
- [Privacy](privacy.md): what is captured, what leaves your app, and how parameter values are masked.
- [Troubleshooting](troubleshooting.md): what to check when no agent connects or nothing shows up.

## How it works

- [Architecture](architecture.md): the two parts, how they talk, and how failures are contained.
- [Agent](agent.md): the .NET startup hook: loading, capture, call sites, queue and settings.
- [Plugin](plugin.md): the Rider side: launch patching, the socket server, the store and the tool window.
- [Protocol](protocol.md): the wire format between agent and plugin.

## Working on the code

- [Building](building.md): prerequisites, Gradle and dotnet commands, outputs.
- [Testing](testing.md): test suites, single tests, fixtures and the SQL Server integration setup.
- [QueryLab](querylab.md): the sample app and its scenarios.
- [Manual checks](manual-test.md): steps only a person can run in Rider.
- [Overhead](overhead.md): what the agent costs per query, and how it was measured.

## Project

- [Roadmap](roadmap.md): milestones and what each one adds.
- [Plan](plan.md): decisions, and where the build differs from the original brief.
