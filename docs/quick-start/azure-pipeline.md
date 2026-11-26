# How to run Azure Pipelines locally.

[ChristopherHX/runner.server](https://github.com/ChristopherHX/runner.server) is a project that allows local development and testing of your pipelines.

This introduction guide will install the tool globally so you can easily use the command from any directory.

## Prerequisites

.Net Sdk 6 or 7


## Getting Started

### Install [ChristopherHX/runner.server](https://github.com/ChristopherHX/runner.server) as a dotnet tool

`dotnet tool install --global Runner.Client`

#### Updating the dotnet tool

`dotnet tool update --global Runner.Client`

### Open a terminal or command prompt in a directory that contains a pipeline.yml file.

`Runner.Client --event azpipelines -W pipeline.yml`

The output of your pipeline should output to your cli.

## Useful commands

### Keep Web UI alive

By the runner server will spawn a web ui however it exits onces all tasks have completed.

To keep the server alive and also watch you directory for live changes run:

add `-w` or `--watch` to the command.

`Runner.Client --event azpipelines -W pipeline.yml --watch`

### Multiple Workers/Parallel Jobs

To simulate multiple runners to use Jobs in parallel use this command.

`--parallel n`

where N is the number of runners.

`Runner.Client --event azpipelines -W ./pipeline.yml --parallel 5`

### Using a specific Azure Pipelines Agent Version and Package Flavor

By default, `Runner.Client --event azpipelines` automatically resolves and downloads the latest stable `5.x` `vsts-agent` release (which includes both Node 20 and Node 24 task runners across all platforms, without auto-upgrading to major `6.x+`).

`--runner-version VERSION`

where VERSION is the tag name of [microsoft/azure-pipelines-agent](https://github.com/microsoft/azure-pipelines-agent/releases) without the `v` prefix (or `latest` to refresh the latest stable `5.x` version check).

`Runner.Client --event azpipelines -W ./pipeline.yml --runner-version 5.283.1`

`--azp-agent-package vsts-agent|pipelines-agent` (or `RUNNER_CLIENT_AZP_AGENT_PACKAGE`)

Selects the agent package flavor:
- `vsts-agent` (default): includes Node 20 and Node 24 across all supported platforms.
- `pipelines-agent`: strict Node 24-only package (not published for `win-x86`, `linux-arm`, or `linux-musl-*`).

V5 agent behavior notes:
- Pass `--var AGENT_RESTRICT_EOL_NODE_VERSIONS=true` or `--var AGENT_WARN_ON_NODE20_TASK=true` to test strict Node 24 enforcement or Node 20 deprecation warnings.
- On Linux container jobs in V5 (`v5.279.0+`), `/var/run/docker.sock` is not mounted by default unless `mapDockerSocket: true` is set on the container resource or `AZP_AGENT_DEFAULT_MAP_DOCKER_SOCKET_TO_FALSE=false` is set.

### Known Issues

See [GitHub Issues](https://github.com/ChristopherHX/runner.server/issues)

## Reference Azure Pipelines:

https://github.com/ChristopherHX/runner.server/tree/main/testworkflows/azpipelines

