# Thessera Development Instructions

This file is the single entry point for both Claude Code and the GitHub Copilot app, whichever
model the latter runs. Keep every assistant instruction here: do not add
`.github/copilot-instructions.md` or any other instruction file alongside it — the Copilot app reads
this file too and would load the guidance twice. The one exception is a procedure with several
steps: it becomes a skill under `.claude/skills/`, which both load only when it is needed.

## What Thessera is

Tactical DDD, CQRS and selective event sourcing building blocks for .NET. The same domain model
runs either state-stored (EF Core) or event-stored (Marten) — switching is a wiring decision, not
a rewrite. [`README.md`](../README.md) lists our packages;
[`docs/architecture/README.md`](../docs/architecture/README.md) describes the shape they form and
how a command travels through it.

## Build, test

```bash
dotnet build Thessera.slnx -v q -nologo -tl:off
dotnet test --solution Thessera.slnx
```

Keep the build quiet as shown: errors and warnings still appear, the per-project lines do not. While
working, run only the affected test project with `dotnet test --project <path to .csproj>`; run the
whole solution once, at the end.

Name the solution in both commands: two `.slnx` files sit in the repository root, and tests run on
the Microsoft.Testing.Platform mode of `dotnet test`, which takes the solution as a named argument
([ADR 0013](../docs/architecture/0013-tests-run-on-mtp-mode.md)). Set
`THESSERA_REQUIRE_CONTAINERS=1` to make the Testcontainers-backed tests fail rather than skip when
no Docker daemon is reachable; the workflows always set it.

Pushes to `main` and version tags build on a self-hosted runner on the owner's home server; pull
requests build on GitHub ([ADR 0051](../docs/architecture/0051-main-and-releases-are-built-on-the-home-server.md),
[`docs/continuous-integration.md`](../docs/continuous-integration.md)). A workflow step there must
not print, list or remove anything it did not create, since the server hosts other systems.

Every dependency version lives in `Directory.Packages.props` — a `.csproj` writes
`<PackageReference Include="..." />` with no `Version`. Only the SDK pin in `global.json` sits
elsewhere. `Examples/` deliberately opts out: its projects pin the Thessera family to
`ThesseraVersion` in `Examples/Directory.Build.props` and write every third-party version literally.

The build is strict: warnings are errors and analysis runs at the highest level
(`Directory.Build.props` is authoritative); how a rule may be relaxed is under "Conventions in
force". MSBuild, SourceLink and MinVer warnings become errors only on CI, so a green local build
does not guarantee a green CI build. Code under `tests/` never calls `ConfigureAwait`.

## Repository map

The layout is visible in the file tree; what is not:

- `src/` holds one directory per package, each with its own `README.md`.
  `GaWeCodes.Thessera.Analyzers` targets `netstandard2.0`, not `net10.0` — it is a Roslyn analyzer.
- `tests/` holds one `GaWeCodes.Thessera.<Package>.Tests` project per package, plus
  `Tests.PackageConventions` (naming and packaging conventions), `Tests.Containers`
  (Testcontainers-backed tests), `Tests.EfCore` and `Tests.Support` (shared test infrastructure).
  `MatrixHosts/` are minimal hosts for the persistence/broker test matrix; `ExternalAssemblies/` are
  fixtures referenced from outside the assembly under test.
- `docs/` is for maintainers and ships in no package: `architecture/` holds the ADRs, `glossary.md`
  the shared vocabulary.

`Examples/` is a consumer-facing adoption ladder, described in
[`Examples/README.md`](../Examples/README.md). Two things about it are not visible from there: it
deliberately does not participate in the main solution — it has its own `Examples.slnx` — and it
resets MSBuild strictness with its
own `Examples/Directory.Build.props`. The examples consume Thessera through `PackageReference`s
from a local folder feed, never through project references, and each one owns its domain model and
tests only its own code.

## Comment style

- **No inline (`//`) comments**, anywhere in `src` or `tests`. 
- **No comments in `.csproj` files.**
- **XML documentation comments are added only where the build requires them** — a public member
  under `src`, where `CS1591` turns a missing one into a build error.
  - **As short as possible, as long as necessary.** A required XML comment states what a reader
  cannot already get from the member's name, its signature, or a glance at the code — not what a
  quick read already tells them. Prefer one clear sentence over a paragraph.

## Conventions in force in this repository

Each of these is decided in an ADR; [`docs/architecture/README.md`](../docs/architecture/README.md)
indexes them under "How the repository is kept honest" and says why each one was chosen. What
follows is only what you have to *do*.

- **Project naming.** A project under `src` carries the family prefix `GaWeCodes.Thessera.<Name>`
  and its `.csproj` name matches its directory. A test project is named either
  `GaWeCodes.Thessera.<Package>.Tests` (mirrors exactly one package) or
  `GaWeCodes.Thessera.Tests.<X>` (mirrors none, e.g. `Tests.PackageConventions`). Fixtures under
  `tests/ExternalAssemblies/`, hosts under `tests/MatrixHosts/` and the projects under `Examples/`
  intentionally do **not** carry the family prefix. A test enforces all of this
  ([ADR 0009](../docs/architecture/0009-project-names-are-tested.md)).
- **The public surface is tracked.** Every package under `src` carries `PublicAPI.Shipped.txt` and
  `PublicAPI.Unshipped.txt`; a new public member goes into `PublicAPI.Unshipped.txt` in the same
  change, and a removed or changed one becomes a `*REMOVED*` line there — never edit
  `PublicAPI.Shipped.txt` between releases. A new or changed analyzer rule goes into
  `AnalyzerReleases.Unshipped.md`. Only a stable release promotes the unshipped files into the
  shipped ones, and `release.yml` refuses a stable tag whose number does not fit what changed — a
  new or raised analyzer rule of severity `Error` counts as breaking.
  ([ADR 0008](../docs/architecture/0008-public-surface-is-a-tracked-file.md),
  [ADR 0025](../docs/architecture/0025-a-stable-release-promotes-the-public-surface.md))
- **A relaxed rule is scoped to its cause, and never relaxed silently.** Fix the hit if you can.
  Never suppress an analyzer or compiler rule — `SuppressMessage`, `#pragma warning disable`, a
  `.editorconfig` severity of `none`/`silent`, or `NoWarn` — without first asking the user or
  recommending that the exception be recorded as an ADR. If the reason holds for every file of a
  scope, relax the rule in that scope's `.editorconfig`, never through `NoWarn`. If it holds for
  specific members, suppress it on them with a `Justification`. The existing exceptions are listed
  in the ADR; they are not a pattern to follow.
  ([ADR 0026](../docs/architecture/0026-a-relaxed-rule-is-scoped-to-its-cause.md))
- **No `InternalsVisibleTo`.** Tests assert through the public surface only.
  ([ADR 0007](../docs/architecture/0007-no-internals-visible-to.md))
- **No assertion library.** Test projects use xUnit v3 built-in asserts.
  ([ADR 0012](../docs/architecture/0012-xunit-built-in-asserts.md))
- **Tests run on Microsoft.Testing.Platform.** A test project sets
  `UseMicrosoftTestingPlatformRunner` and must **not** set `TestingPlatformDotnetTestSupport` — that
  property re-enables the removed VSTest bridge and breaks the run. The three xUnit packages share
  one major version. ([ADR 0013](../docs/architecture/0013-tests-run-on-mtp-mode.md))
- **Central package management**, transitive pinning included.
  ([ADR 0011](../docs/architecture/0011-central-package-management.md))
- **.NET-aligned dependencies follow LTS releases only.** `Microsoft.Extensions.*`, EF Core,
  Npgsql and SourceLink stay on the current LTS major; Dependabot ignores their major updates, and
  the step to the next LTS is made by hand.
  ([ADR 0023](../docs/architecture/0023-dotnet-aligned-dependencies-follow-lts-only.md))
- **Roslyn never outruns the pinned SDK.** The `Microsoft.CodeAnalysis.*` family shares one
  version, never newer than the compiler of the SDK in `global.json`; Dependabot proposes patches
  only, and a minor or major step is made by hand together with the SDK pin. A newer Roslyn does not
  fail the build — the analyzer simply stops loading (`CS9057`).
  ([ADR 0024](../docs/architecture/0024-roslyn-never-outruns-the-pinned-sdk-compiler.md))
- **One version, from Git tags.** No version number is written in the repository; MinVer derives
  it, and `release.yml` is the only path to nuget.org — see [`RELEASING.md`](../RELEASING.md).
  ([ADR 0010](../docs/architecture/0010-one-version-from-git-tags.md))

## When contributing

1. Add or update tests, and make sure they pass.
2. Check the `*.md` files your change affects and update them — including this file,
   `.claude/CLAUDE.md`, whenever you find a gap or an ambiguity in the guidance here, or a change
   makes something in it stale. A new assistant instruction goes into this file or, for a
   procedure, into a skill, never into another new file.
3. When a change turns on a decision rather than on a detail — a new seam, a rule the runtime
   enforces, a format that gets persisted — record it as an ADR in [`docs/architecture/`](../docs/architecture).
   Records in `docs/architecture/` are append-only: supersede, never rewrite. The vocabulary they and the READMEs
   share is defined in [`docs/glossary.md`](../docs/glossary.md).
4. Match existing style; respect `.editorconfig`, `Directory.Build.props`, `Directory.Packages.props`.
5. **Always work on `main`** — never a separate branch, and never ask which branch to use.
6. Never assume anything. If you need more information always **ask a human**!
7. Ask **always** in the chat, as plain prose. Never open a dialog, prompt, or
   multiple-choice picker; do not use a question tool. Write the question and its options as normal
   text in your answer and then stop and wait.
8. **Never answer with a table.** Not in chat, not in plan or notes documents you write. Use a
   heading with a short list underneath instead, and say what each item _means_ rather than only
   what it measures. Existing tables in the repository docs stay as they are.
9. Never commit yourself.
10. **In `*.md` files, never state the count of a growing collection** — packages, examples,
    analyzer rules, ADRs, tests and the like — as a number. Word it counter-neutral instead (e.g.
    "our packages", "the analyzer rules"), so the text does not go stale the next time the count
    changes. This is mandatory, with no exception for a count that looks stable today.
11. **Ground design decisions in recognised literature.** When you write an ADR, or propose a
    decision that needs one (item 3), name the sources it rests on — author, work and, where
    possible, chapter or item (e.g. Evans, Vernon, Young, Fowler, Hohpe/Woolf, the Framework Design
    Guidelines, Bloch) — and say where the solution deliberately departs from them and why. Any
    other change, such as a bug fix, a refactoring or work that follows an existing ADR, needs no
    sources. Cite only what you are sure the source says; if you are not, say so instead of
    paraphrasing from memory.
12. **No hacky implementations, no code smells.** Fix a problem at its cause in the design, never
    with a workaround that only makes the symptom disappear — no swallowed exceptions, no sleeps or
    retries that hide a race, no special cases for tests in production code. Code that carries one
    of the smells catalogued in Fowler, *Refactoring* (2nd ed.), chapter 3 "Bad Smells in Code", is
    not finished.
13. **No reflection without asking first, and never hacky reflection.** Introducing new reflection
    of any kind needs the user's consent beforehand: ask, and say why no typed alternative works
    (Bloch, *Effective Java*, 3rd ed., Item 65 "Prefer interfaces to reflection"). Never use
    reflection to get around a design — no reaching into non-public members to bypass
    encapsulation, no defeating the type system, no resolving types or members from string
    literals. The reflection already in `src` predates this rule and is no precedent.
