# Releasing Egap

This is the checklist for maintainers. A release is a tag: pushing it runs
[.github/workflows/release.yml](.github/workflows/release.yml), which tests, packs and pushes to nuget.org once a maintainer
approves the run. A published version cannot be replaced, so do everything else before you tag.

## Versions and tags

Every Egap package shares one version, `EgapVersion` in `Directory.Build.props`. Never set a version in a project file.

- `v<version>` publishes all of them: Egap.Pdf, Egap.Documents, Egap.Documents.Html, Egap.Documents.Markdown,
  Egap.Documents.Email, Egap.Spreadsheets, Egap.Presentations, Egap.Preview and Egap.Cli. It also makes the GitHub release.
  This is the normal way to release.
- `<package>-v<version>`, for example `Egap.Pdf-v2.1.0`, publishes that one package at `EgapVersion`. The Egap packages it
  depends on must be on nuget.org at the same version.

A version already on nuget.org is skipped. Egap.Pdf.Conversion is retired and is never published again. A version with a
suffix, such as `2.5.0-preview.1`, is a preview.

## 1. Release Egami first if needed

Egap builds against the Egami packages on nuget.org, at the versions in `Directory.Packages.props`.

- [ ] Every Egami fix or API that Egap needs is in a published Egami release
      ([how to release Egami](https://github.com/inexin/Egami/blob/main/RELEASING.md)).
- [ ] `Directory.Packages.props` names those versions, never a local build from `tools/pack-egami.py`.

## 2. Prepare the release pull request

- [ ] Raise `EgapVersion`.
- [ ] Set the version, in both places, in `src/Egap.Cli/.mcp/server.json`. No test checks it.
- [ ] For a stable version, move the lines of `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt` in each package. Keep
      the `#nullable enable` line in both. For a `*REMOVED*` line, delete that member from the shipped file and drop the line.
      A removed or changed member is a breaking change and needs the maintainer's agreement. Previews keep their API in the
      unshipped file.
- [ ] Update the docs that name versions, packages or preview status: the package table in `README.md`,
      [docs/articles/packages.md](docs/articles/packages.md) and the package READMEs.
      `git grep -n "<old version>" -- ':!CHANGELOG.md'` finds most of them.
- [ ] Do not edit `CHANGELOG.md`. Release notes come from pull request titles.

## 3. Check

On the release branch:

```sh
dotnet build Egap.slnx -c Release
dotnet format Egap.slnx --verify-no-changes
python tools/run-tests.py
python tools/run-tests.py --timing        # on a quiet machine
python tools/check-doc-snippets.py
python tools/make-llms-txt.py --check
docfx docs/docfx.json
```

- [ ] All of the above pass.
- [ ] Speed and allocations are no worse than at the last release tag (the projects in `benchmarks/`, on a quiet machine).
- [ ] Each package packs, and the dependency versions in its `.nuspec` are the ones you expect:
      `dotnet pack src/<package> -c Release -o artifacts/nuget`

## 4. Merge and tag

- [ ] Merge the release pull request, and wait for CI on `main` to pass. A push to `main` runs the platforms that pull
      requests skip.
- [ ] Label merged pull requests that lack a label (`enhancement`, `bug`, `documentation`, `dependencies`). The labels group
      the release notes.
- [ ] Create an annotated tag on the merge commit and push it. If you push more than one tag, give each its own `git push`:
      GitHub starts no workflow when more than three tags arrive in one push.

```sh
git fetch origin
git tag -a v1.2.3 -m "Egap 1.2.3" <merge commit>
git push origin v1.2.3
```

- [ ] Approve the run: **Actions → Release → Review deployments → nuget**.

### If a run fails

- A flaky test or a runner problem: re-run the failed jobs. The `nuget` job asks for approval again.
- A real fault before the **Publish** step: nothing is on nuget.org yet. Fix it in a pull request, delete the tag
  (`git push origin :refs/tags/v1.2.3`, then `git tag -d v1.2.3`) and tag the new merge commit.
- A push that stopped halfway: re-run. Packages already there are skipped.
- A fault after a package is on nuget.org: leave the tag where it is and release a new patch version.
- The GitHub release failed after the NuGet push: re-run the failed job only.

## 5. After the release

- [ ] All nine packages show the new version on nuget.org (indexing takes a few minutes).
- [ ] The GitHub release is there. Its notes are the pull request titles since the previous stable `v` tag. Add any behavior
      change that users must act on; the titles may not say it. A preview is marked as a pre-release.
- [ ] The tool installs and reports the version: `dotnet tool update -g Egap.Cli --version <version>`, then
      `egap --version`.

The documentation site is built from `main`, so merging the release pull request updates it; the tag does not.

## Setup

This is done once. The repository holds no NuGet API key: nuget.org trusted publishing gives the run a short-lived one.

- A trusted publishing policy on nuget.org names this repository, `release.yml` and the `nuget` environment.
- The GitHub `nuget` environment requires a maintainer's approval.
- The repository secret `NUGET_USER` holds the nuget.org account name.

For a new package, add it to the package list in `release.yml` and its header comment, and give it `tests/<package>.Tests`, a
README and an icon (`branding/nuget/<package>.png`).
