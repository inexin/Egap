# Contributing to Egap

Thanks for helping build Egap, a fully managed, MIT-licensed family of document libraries for .NET.

## The three rules

1. **Only clean sources.** Write your own code from specifications (ISO 32000 and the specs it references), textbooks and
   papers, and permissively licensed libraries. Never copy, port, translate or paraphrase GPL, LGPL or AGPL code, or code
   without a license. If you translate permissively licensed code closely, add its license notice to
   `THIRD-PARTY-NOTICES.md` in the same PR.
2. **No wrapped native code.** Egap is C# all the way: no P/Invoke, no native binaries, no wrappers around C or C++
   libraries. Using .NET's own APIs (for example `System.IO.Compression.ZLibStream`) is fine.
3. **Every contributed commit is signed off.** Add `Signed-off-by: Your Name <you@example.com>` to each commit in a pull
   request (`git commit -s`). This is the [Developer Certificate of Origin](https://developercertificate.org/): you certify
   that you wrote the change or have the right to contribute it under the MIT license. The maintainer's own commits and
   Dependabot's version bumps are exempt.

Comparisons with other PDF libraries (output, speed, conformance) do not belong in this repository.

## Building and testing

You need the .NET 10 SDK, version 10.0.403 or later (`global.json` sets the minimum). Older SDKs bring a .NET runtime
and Native AOT compiler with known security advisories, and restore fails on them (NU1903) because warnings are errors.
Egap draws, decodes images and reads fonts through [Egami](https://github.com/inexin/Egami),
whose packages come from nuget.org.

```
dotnet build -c Release
python tools/run-tests.py
```

`tools/run-tests.py` runs every test project with xUnit v3's own runner (`dotnet exec` on each built test assembly), as CI
does; `-p <project>` runs one project, and runner filters go after `--`. CI does not use `dotnet test`: its VSTest adapter
(xunit.runner.visualstudio 4.0.1) silently drops a failed test whose message holds U+0000-U+0008, U+000B, U+000E-U+001F,
a lone surrogate or U+FFFE (Word field characters, for example), and exits 0 when those are the only failures. `dotnet test`
is fine while you work, but use `tools/run-tests.py` when you need exact results.

Tests that assert how long something takes by the wall clock, such as a hang guard that a hostile input finishes within some
seconds, carry `[Trait("Category", "Timing")]`, because a busy machine makes them fail. `tools/run-tests.py` leaves them out
unless you pass `--timing`, so CI and the release workflow skip them; run them on a quiet machine, and before a pull request
that touches the code they guard. With `dotnet test`, leave them out with `--filter "Category!=Timing"`.

To try an unreleased Egami commit, `python tools/pack-egami.py --update` packs an Egami checkout next to this one into
`../egami-feed` and points `Directory.Packages.props` at it; then build with
`dotnet build -p:RestoreAdditionalProjectSources=../egami-feed`.

Benchmarks: `dotnet run -c Release --project benchmarks/Egap.Pdf.Benchmarks -- --filter "*"` for PDF, and
`benchmarks/Egap.Documents.Benchmarks` the same way for loading HTML and Markdown.

Fuzzing: see [tests/Egap.Pdf.Fuzz/README.md](tests/Egap.Pdf.Fuzz/README.md).

## Pull requests

- One topic per PR. Fill in the PR template, including the provenance section.
- The PR title is the release note: write it as one line that says what users get (for example `Egap.Pdf: smaller files for
  palette pictures`). Do not edit `CHANGELOG.md`: a release's notes are generated from the merged pull request titles, grouped
  by label with `.github/release.yml`. Give a pull request the `enhancement`, `bug`, `documentation` or `dependencies` label
  when it fits one.
- Format with `dotnet format Egap.slnx` before committing; the build treats warnings as errors.
- New public API needs XML docs and an entry in `PublicAPI.Unshipped.txt`. `PublicAPI.Shipped.txt` holds released API:
  changing or removing anything in it is a breaking change and needs a maintainer's agreement first.
- Egap.Pdf and Egap.Documents take no package references except build-time analyzers, Egami's own packages and .NET's own
  packages. A format add-on (`Egap.Documents.<Format>`) may also use a managed MIT, BSD or Apache-2.0 package the maintainer
  approved by name, listed in [docs/references.md](docs/references.md). Propose any new one in an issue first.
- Changes to hot code (parsing, filters, rendering) need benchmark results. They must not be slower or allocate more than
  `main`.
- New test files must have a clear license.

Claude reviews each pull request that is ready, and again after each push. It reads every changed line for bugs and posts what holds
up on a second look as comments on the code; fix a comment or answer it, and the next run resolves it. The "Claude review" check
fails only when the review did not get through the whole change: run the job again. Its instructions are in `.github/claude-review`
and come from `main`, so a change to them works from the next pull request on.

## Releases

Only maintainers tag releases. All Egap packages share one version and release together; the checklist is in
[RELEASING.md](RELEASING.md). Pull requests do not change the version.
