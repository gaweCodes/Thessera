# Continuous integration

What runs where, and how the server that runs it is set up. The decision behind it is
[ADR 0051](architecture/0051-main-and-releases-are-built-on-the-home-server.md); how a version is
released is in [`RELEASING.md`](../RELEASING.md).

## What runs where

- **A pull request** runs `build.yml` on GitHub, on `ubuntu-latest`. It never reaches the server.
- **A push to `main`** runs `build.yml` on the self-hosted runner on the home server.
- **A push of a `v*` tag** runs `release.yml` on the same runner. Its job `build` calls `build.yml`
  and its job `release` publishes the packages that job tested, after the approval of the
  environment `release`.

`build.yml` chooses the runner from the event: a `push` runs on `[self-hosted, linux, thessera]`,
anything else on `ubuntu-latest`. .NET is installed by the workflow only on GitHub's machines; the
server provides its own SDK, which has to satisfy `global.json`.

`build.yml` switches off the reuse of build processes (`MSBUILDDISABLENODEREUSE`,
`UseSharedCompilation`). MSBuild and the C# compiler otherwise leave processes running that the next
build of the same user takes over, also a build of another repository on the same server, and a
runner ends what its own job started once that job is over. Without the reuse no run loses a process
to another runner's clean-up, at the price of somewhat slower builds.

## The runner

The runner is registered for this repository, not for the account, with the extra label `thessera`.
It runs as a service of the server's owner, from `~/actions-runner-thessera`; another repository's
runner on the same server lives in its own folder and cannot take these jobs.

Setting it up on a Debian server:

1. Check that `dotnet --list-sdks` shows an SDK the `global.json` accepts, that
   `env | grep TESTCONTAINERS` prints nothing, and that `id -nG` lists `docker`. A set
   `TESTCONTAINERS_RYUK_DISABLED` would leave containers behind after a crash.
2. On GitHub open `Settings > Actions > Runners > New self-hosted runner`, choose Linux and x64, and
   run the download steps in a new folder, `~/actions-runner-thessera`.
3. Configure it with the token from that page: `./config.sh --url https://github.com/gaweCodes/Thessera --token <token>`.
   Accept the default runner group and work folder, name the runner `<servername>-thessera`, and add
   the label `thessera`.
4. Create the job-started hook described below.
5. In the runner's folder, add `DOTNET_ROOT=$HOME/.dotnet` and the hook to `.env`, and check that
   `.path` lists `~/.dotnet` and `~/.dotnet/tools` as absolute paths:

   ```bash
   cd ~/actions-runner-thessera
   grep -q '^DOTNET_ROOT=' .env || echo "DOTNET_ROOT=$HOME/.dotnet" >> .env
   grep -q '^ACTIONS_RUNNER_HOOK_JOB_STARTED=' .env || echo "ACTIONS_RUNNER_HOOK_JOB_STARTED=$HOME/runner-hooks/thessera-job-started.sh" >> .env
   cat .env .path
   ```

6. Only now install and start the service, so that it never takes a job without the hook:
   `sudo ./svc.sh install "$USER"`, `sudo ./svc.sh start`, `sudo ./svc.sh status`.
7. Check that the runner shows as **Idle** under `Settings > Actions > Runners`, with the labels
   `self-hosted`, `Linux`, `X64` and `thessera`.

After the server is rebuilt or the runner is set up again, registering it with GitHub does not bring
the hook back: its line is in the runner's `.env`, which a new runner does not have. Without that line
the runner works without any warning but takes jobs from every event. Go through the steps again, in
this order, even if `~/runner-hooks` was restored from a backup.

## The job-started hook

The runner runs `~/runner-hooks/thessera-job-started.sh` before every job and starts the job only if
it exits with 0. It lives outside the runner's folder and the repository, so no pull request or
branch can change it.

Exiting with 1 alone would not be enough: the runner still runs every step the workflow marks with
`if: always()`, and a branch can add such a step. So on a refusal the hook also ends the process
that runs the job, `Runner.Worker`, at once, and no step runs at all. GitHub then shows no log for
the job, so the hook writes the refusal to the server's journal as well.

```bash
#!/usr/bin/env bash
case "${GITHUB_EVENT_NAME:-}:${GITHUB_REF:-}" in
  push:refs/heads/main | push:refs/tags/v*) exit 0 ;;
esac
message="This runner serves only pushes to main and v* tags, not ${GITHUB_EVENT_NAME:-?} on ${GITHUB_REF:-?}."
echo "$message" >&2
logger -t thessera-job-started "$message"
if [ "$(ps -o comm= -p "$PPID")" = Runner.Worker ]; then
  kill -KILL "$PPID"
fi
exit 1
```

Make it executable with `chmod 755`. To test it, run it with
`GITHUB_EVENT_NAME=push GITHUB_REF=refs/heads/main` (exit 0) and with
`GITHUB_EVENT_NAME=pull_request GITHUB_REF=refs/pull/1/merge` (exit 1, and
`journalctl -t thessera-job-started -n 1` shows the refusal). Started from a shell, the hook ends no
process.

## Repository settings

On `Settings > Actions > General`, set by the owner of the repository; each section has its own
**Save** button:

- **Approval for running fork pull request workflows from contributors:** "Require approval for all
  external contributors".
- **Actions permissions:** "Allow gaweCodes, and select non-gaweCodes, actions and reusable
  workflows", with "Allow actions created by GitHub" ticked and `NuGet/login@*` added to the list of
  specified actions. Without that entry, publishing fails.
- **Workflow permissions:** "Read repository contents and packages permissions", with "Allow GitHub
  Actions to create and approve pull requests" unticked.

The environment `release`, the secret `NUGET_USER` and the Trusted Publishing policy on nuget.org
stay as [`RELEASING.md`](../RELEASING.md) describes them; the policy names the file `release.yml`,
so that file keeps its name.

## Troubleshooting

- **A job waits and nothing starts.** The runner is offline or busy. Check
  `sudo ./svc.sh status` in `~/actions-runner-thessera`. A job waits up to a day for a runner and is
  then cancelled; start it again with "Re-run jobs" on the same run.
- **A job fails within seconds, still at "Set up job", with no log.** The hook refused the event
  and ended the job; `journalctl -t thessera-job-started` on the server says why. Only a push to
  `main` or to a `v*` tag may use the runner; a workflow that asks for the label `thessera` on
  another event is a mistake in that workflow.
- **`dotnet` is not found, or the wrong SDK is used.** Check `DOTNET_ROOT` in `.env` and the paths
  in `.path`; both are read when the service starts, so restart it after a change.
- **Containers or volumes are left behind.** The tests start only their own containers, which
  Testcontainers removes. Remove what is left by hand, and look at the cause: a killed run, or
  `TESTCONTAINERS_RYUK_DISABLED` being set.
- **A release did not start after the tag was pushed.** Check the tag starts with `v` and was pushed
  to `origin`, then look at the `release` workflow under `Actions`.
