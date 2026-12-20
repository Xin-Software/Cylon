<div align="center">
    <img src=".img/cylon-icon-256.png" alt="" align="center">
</div>

# Cylon
Cylon is a local work management platform for software projects. It gives developers and coding agents one place to plan work, track execution, share project knowledge, and review changes.

Cylon runs a local host and API with a web interface. Its CLI registers Git worktrees, manages plans and work items, and installs project guidance and hooks. Agents can use Cylon records to coordinate implementation, verification, and review.

## Capabilities

- Create plans and break them into trackable work items.
- Record work executions, verification evidence, and independent reviews.
- Store and retrieve structured project knowledge.
- Register Git worktrees and share project state across linked checkouts.
- Use the local web interface and API to inspect and manage project work.


## Preface
⚠️ Cylon is in active development. Some features may be incomplete or change without notice.

Agent tracing is experimental and may produce incomplete data or change as we develop it.


## Get started

Cylon releases support glibc Linux x64, glibc Linux ARM64, and Windows x64.
The Linux installer selects the archive for `x86_64` or `aarch64`.
Git must be available on your `PATH`.
Installers download public GitHub Release assets.
Linux requires `curl`.
Windows requires PowerShell 7.
Use these commands to install the latest release.

```sh
curl -fsSL https://github.com/Xin-Software/Cylon/releases/latest/download/install.sh | bash
```

On Windows, use PowerShell 7:

```powershell
irm https://github.com/Xin-Software/Cylon/releases/latest/download/install.ps1 | iex
```

Then register a named branch in a Git worktree and check its work items:

```sh
cd path/to/your/worktree
cylon init
cylon work list
```

See [Use Cylon locally](docs/repository-local-use.md) for setup details, platform notes, and more commands.

## Documentation

- [Use Cylon locally](docs/repository-local-use.md) — install, start the host, and register checkouts.
- [Use Cylon with coding agents](docs/agent-skills.md) — install skills and run common workflows.
- [Use the Cylon web interface](docs/frontend.md) — browse plans, work items, and project knowledge.
- [Link project checkouts](docs/checkout-links.md) — share records across clones and moved checkouts.
- [Model routing](docs/model-routing.md) — configure models by work item difficulty.
- [Agent tracing (experimental)](docs/telemetry-collector.md) — enable local OpenTelemetry trace collection.
- [Host troubleshooting](docs/host-ownership.md) — restart the API, change `CYLON_HOME`, and diagnose port conflicts.
- [Develop and release Cylon](docs/releasing.md) — CI checks, versioning, and release recovery.

## License

Cylon is licensed under the [Apache License 2.0](LICENSE).


## Acknowledgements

Cylon's engineering skills and workflows are adapted from [Matt Pocock's skills repository](https://github.com/mattpocock/skills).

<span>&nbsp;</span>
<hr>
<span>&nbsp;</span>
<div align="center">
  <a href="https://xin.software"><img src="https://xin.software/brand/mark.webp" alt="Xin Software" height="32" valign="middle"></a>
</div>


