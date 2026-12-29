---
name: release
description: Prepare a Thessera release - promote the public surface and the analyzer rules, add the changelog section and hand over the commit and tag commands. Use only when a release or prerelease is asked for.
argument-hint: "[version, e.g. 2.1.0 or 2.1.0-rc.1]"
disable-model-invocation: true
---

# Release

Requested version: $ARGUMENTS

`RELEASING.md` holds the full process and the reasons. Read it only when something here does not fit.
The script beside this file does the mechanical part. Never move `PublicAPI` or `AnalyzerReleases`
entries by hand, and do not open those files to check its work; `git diff --stat` is enough.

## 1. See what is pending

```powershell
git fetch --tags
pwsh -NoProfile -File .claude/skills/release/Prepare-Release.ps1
```

Without a version the script changes nothing. It lists the pending entries per package and the
smallest stable version they allow. If no version was requested, propose one with one sentence of
reasoning, then stop and wait.

## 2. Prepare

```powershell
pwsh -NoProfile -File .claude/skills/release/Prepare-Release.ps1 -Version <version>
```

The script refuses a version that is too small, an existing tag, another branch than `main` and
uncommitted changes in `src` or `CHANGELOG.md`. Report a refusal; do not work around it.

- **Prerelease** — only the changelog changes. The unshipped entries stay where they are.
- **Stable release** — the unshipped entries move to the shipped files as well.

## 3. Write the changelog text

Read `CHANGELOG.md` only from the top to the end of the section of the new version.

- **Prerelease** — the entries under `[Unreleased]` are now in the new section. Check that each says
  what a consumer has to do.
- **Stable release after prereleases** — add a summary for someone who upgrades from the previous
  stable release: breaking changes first, then one bullet per feature. The headings of the
  prerelease sections and their bold openings are enough to write it.

## 4. Check

```powershell
dotnet build Thessera.slnx -v q -nologo -tl:off
dotnet test --solution Thessera.slnx
```

## 5. Hand over

Do not commit, tag or push. Stop with a short summary and these commands for the user, with the
version filled in:

```powershell
git add -A src CHANGELOG.md
git commit -m "Prepare release <version>"
git push
```

The tag starts the publishing and a published version can never be deleted, so it comes separately
and only after the build of `main` is green:

```powershell
git tag -a v<version> -m "v<version>"
git push origin v<version>
```

The home server has to be on, and the environment `release` waits for an approval.

## 6. After publishing

Once the user confirms that the packages are on nuget.org, set `ThesseraVersion` in
`Examples/Directory.Build.props` to the new version, build and test `Examples.slnx`, fix what the
release changed for the examples, and hand over the commit `Build the examples against <version>`.
