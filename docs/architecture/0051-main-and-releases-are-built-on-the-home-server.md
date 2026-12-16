# 0051 — Pushes to `main` and releases are built on the home server

- **Status:** Accepted
- **Date:** 2026-12-16

## Context

Every workflow ran on GitHub's own machines. The owner already runs a self-hosted runner on a Debian
home server for another repository, VitalSync, and wants Thessera's pushes to `main` and its
releases built there as well.

A version tag also started two complete builds. `build.yml` ran on the tag, and `release.yml`
restored, built, tested and packed a second time before publishing. The package pushed to nuget.org
was therefore not the package the first run had tested, and on a single runner the two runs would
queue behind each other.

A self-hosted runner executes whatever a workflow tells it to. On a public repository that is a
risk the GitHub documentation names: "Security hardening for GitHub Actions" recommends self-hosted
runners for private repositories only, because a pull request can change the workflow it triggers.

## Decision

Pull requests build on GitHub, on `ubuntu-latest`. Pushes to `main` and version tags build, test and
pack on a self-hosted runner on the home server, and a release is published from that runner.

- **The runner is chosen by the event.** `build.yml` picks `[self-hosted, linux, thessera]` for a
  `push` and `ubuntu-latest` for anything else. The label `thessera` belongs to the runner registered
  for this repository; the runner of another repository on the same server cannot serve it. When
  `release.yml` calls `build.yml`, `github.event_name` is still the caller's `push`.
- **A tag builds once.** `build.yml` no longer runs on tags and can be called by another workflow,
  to which it returns the resolved package version. `release.yml` calls it as job `build` and then
  runs job `release`, which checks the tag and the public surface, downloads the `packages` artifact
  that job `build` tested, and publishes exactly those files. The steps of `release.yml` keep their
  names, because [ADR 0025](0025-a-stable-release-promotes-the-public-surface.md) refers to one.
- **The server refuses anything else.** A job-started hook on the runner,
  `ACTIONS_RUNNER_HOOK_JOB_STARTED`, lets a job through only for a `push` to `refs/heads/main` or to
  `refs/tags/v*`. The hook lives on the server outside the runner's folder, so no change to a
  workflow can alter it.
- **The repository's Actions settings close the other ways in.** Workflows of outside contributors
  need the owner's approval, only actions created by GitHub and `NuGet/login` may run, and the
  default token can only read.
- **A step removes only what its run created.** The tests start their own containers through
  Testcontainers, which removes them and lets Ryuk clean up after a crash; the workflow lists and
  deletes no container, volume or image it did not start, because the server hosts other systems.

The reasoning follows Humble and Farley, *Continuous Delivery*, chapter 5, "Only build your binaries
once": what is released must be the artifact that passed the tests, not a rebuild of the same
commit. Removing the second build also removes duplicated code in the sense of Fowler, *Refactoring*
(2nd ed.), chapter 3, "Duplicated Code". The hook applies the least-privilege principle of Saltzer
and Schroeder, "The Protection of Information in Computer Systems" (Proceedings of the IEEE, 1975):
a runner that serves only pushes to `main` and tags has no reason to accept anything else.

It deliberately departs from GitHub's advice against self-hosted runners on public repositories.
The owner accepts the risk for a repository whose pull requests never reach the runner, which the
event-dependent `runs-on`, the hook and the approval setting enforce together. None of the three
alone would be enough: a pull request can change `runs-on` in the workflow, which is why the hook
sits on the server.

## Consequences

- Without the server there is no build of `main` and no release. A job waits up to 24 hours for a
  runner and is then cancelled; "Re-run jobs" starts it again once the server is back.
- The check named `build` still guards pull requests on GitHub. For a push to `main` it now comes
  from the server. For a tag there is one run, `release`, with the jobs `build / build` and
  `release`.
- A release now fails on a vulnerable dependency, because it runs the same steps as every other
  build; the old `release.yml` did not check for them.
- The release waits for the approval of the environment `release` after the build, not before it, so
  the reviewer approves a package that has already passed the tests.
- Testcontainers publishes its containers' ports on all interfaces, which Docker keeps from the
  host's firewall. While the tests run, the databases and brokers they start are reachable from the
  home network, not from the internet.
  - The server can run a job of Thessera and one of VitalSync at the same time on separate runners,
    and nothing serialises them across repositories. The cleanup of VitalSync's build must therefore
    leave containers labelled `org.testcontainers` alone, as gaweCodes/VitalSync#57 asks.
- [ADR 0010](0010-one-version-from-git-tags.md) stays valid: a release is still one annotated tag,
  and `release.yml` is still the only path to nuget.org.

## Alternatives considered

- **Keep everything on GitHub's machines.** Rejected: it leaves this repository as the one whose
  `main` and releases run elsewhere than the owner's other projects.
- **Run pull requests on the server as well.** Rejected: a pull request can change the workflow that
  runs it, so the server would execute a stranger's code. This is the case GitHub's advice is about.
- **Keep two builds for a tag and let `release.yml` rebuild.** Rejected: the published package would
  not be the tested one, and the duplicated steps would have to be kept in step by hand.
- **Choose the runner with an input of the calling workflow, as VitalSync does.** Rejected: with a
  single caller that passes `true`, the input restates what the event already says, and the
  workflow would have one more parameter to keep right.
- **A manual trigger, `workflow_dispatch`, for a build on GitHub while the server is off.**
  Rejected for now: nothing needs it yet, and "Re-run jobs" covers a run that waited for the server.
- **Serialise the two repositories' jobs.** Rejected: concurrency groups cannot span repositories,
  and a user account has no runner groups; the shared cleanup rule above makes it unnecessary.
