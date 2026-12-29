"""Packs Egami, Egami.Fonts, Egami.Fonts.Substitutes, Egami.Drawing, Egami.Metafiles, Egami.Css, Egami.Svg and Egami.Formats.Extended from an Egami commit into a local NuGet folder feed (Phase 3 design Q2); --projects Egami.Cli.Host packs egap's command host.

Usage: python tools/pack-egami.py [--egami ../Egami] [--commit HEAD] [--feed ../egami-feed] [--update] [--projects Egami.Svg ...]

The revision is resolved once and that commit is exported with git archive, so uncommitted changes in the Egami checkout
never reach a package. Each package keeps its project's version with the commit as a prerelease suffix
(1.0.0-local.g74c5d73), so a build always names the exact Egami it was made against. --projects takes project names from the
exported src directory. Use an Egami revision you trust. --update writes the versions into Directory.Packages.props.
Egap normally builds against Egami from nuget.org. To try an unreleased Egami commit, restore with the local feed added.
dotnet build -p:RestoreAdditionalProjectSources=../egami-feed
"""

import argparse
import io
import pathlib
import re
import subprocess
import sys
import tarfile
import tempfile

PROJECTS = ["Egami", "Egami.Fonts", "Egami.Fonts.Substitutes", "Egami.Drawing", "Egami.Metafiles", "Egami.Css", "Egami.Svg", "Egami.Formats.Extended"]
PROJECT_NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*")
ROOT = pathlib.Path(__file__).resolve().parent.parent


def project_file(source, project):
    csproj = (source / project / f"{project}.csproj").resolve()
    if not csproj.is_relative_to(source) or not csproj.is_file():
        sys.exit(f"Project {project!r} must be a .csproj under the exported src directory.")
    return csproj


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--egami", default=str(ROOT.parent / "Egami"))
    parser.add_argument("--commit", default="HEAD")
    parser.add_argument("--feed", default=str(ROOT.parent / "egami-feed"))
    parser.add_argument("--update", action="store_true")
    parser.add_argument("--projects", nargs="+", default=PROJECTS, help="other Egami projects, such as Egami.Svg for egap-compare")
    args = parser.parse_args()

    for project in args.projects:
        if not PROJECT_NAME.fullmatch(project):
            parser.error(f"invalid project name {project!r}. Use a name such as Egami.Cli.Host.")

    egami = pathlib.Path(args.egami).resolve()
    git = ["git", "-C", str(egami)]
    try:
        commit = subprocess.check_output(
            [*git, "rev-parse", "--verify", "--end-of-options", args.commit + "^{commit}"], text=True,
        ).strip()
    except subprocess.CalledProcessError:
        parser.error("--commit must name a commit in the Egami checkout")
    if not re.fullmatch(r"[0-9a-f]{40}|[0-9a-f]{64}", commit):
        sys.exit("Git did not return a full commit ID.")

    sha = subprocess.check_output(
        [*git, "rev-parse", "--verify", "--short=7", "--end-of-options", commit], text=True,
    ).strip()
    if len(sha) < 7 or not commit.startswith(sha):
        sys.exit("Git did not return an abbreviation of the resolved commit ID.")

    suffix = f"local.g{sha}"
    feed = pathlib.Path(args.feed).resolve()

    paths = ["src", "Directory.Build.props", "Directory.Packages.props", "global.json", ".editorconfig"]
    archive = subprocess.check_output([*git, "archive", "--format=tar", commit, "--", *paths])
    versions = {}
    with tempfile.TemporaryDirectory() as temp:
        with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
            tar.extractall(temp, filter="data")
        source = pathlib.Path(temp).resolve() / "src"
        if source.resolve() != source:
            sys.exit("The exported src directory must be a directory within the archive.")
        projects = {project: project_file(source, project) for project in args.projects}
        feed.mkdir(parents=True, exist_ok=True)
        for project, csproj in projects.items():
            match = re.search(r"<Version>([^<]+)</Version>", csproj.read_text(encoding="utf-8"))
            version = match.group(1) if match else "1.0.0"
            if version == "$(EgamiVersion)":
                # Packages on the Egami train (Egami.Cli.Host) take the train's version from Directory.Build.props.
                train = re.search(r"<EgamiVersion>([^<]+)</EgamiVersion>", pathlib.Path(temp, "Directory.Build.props").read_text(encoding="utf-8"))
                version = train.group(1) if train else "1.0.0"
            versions[project] = f"{version}-{suffix}"
            subprocess.check_call([
                "dotnet", "pack", str(csproj), "-c", "Release", "-o", str(feed), "--nologo", "-v", "q",
                f"-p:EgamiLocalSuffix={suffix}",
                f"-p:CustomAfterMicrosoftCommonTargets={ROOT / 'tools' / 'egami-local.targets'}",
            ])

    for project, version in versions.items():
        if not (feed / f"{project}.{version}.nupkg").exists():
            sys.exit(f"{project} {version} was not written to {feed}")
        print(f"{project} {version}")

    if args.update:
        props = ROOT / "Directory.Packages.props"
        text = props.read_text(encoding="utf-8")
        for project, version in versions.items():
            text = re.sub(rf'(<PackageVersion Include="{re.escape(project)}" Version=")[^"]+(")', rf"\g<1>{version}\g<2>", text)
        props.write_text(text, encoding="utf-8")
        print(f"Updated {props.name}")


if __name__ == "__main__":
    main()
