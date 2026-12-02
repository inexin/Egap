"""Compiles every C# block in docs/ against the Egap projects, so no guide shows code that does not build.

Usage: python tools/check-doc-snippets.py

Each ```csharp block becomes the body of its own method; its using directives move to the top of the file, and the types it
declares at the start of a line (with what follows them) move beside the methods. The blocks are
compiled, not run, so they may name files that do not exist. Prints the errors and exits with 1 when a block does not build.
"""

import pathlib
import re
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
USING = re.compile(r"using [A-Za-z][A-Za-z0-9.]*;")
# A type declared at the start of a line, with the doc comment just above it, ends the block's statements: the type and
# everything after it go beside the methods, as a file's own types follow its top-level statements.
TYPE = re.compile(r"(?:(?:public|internal|sealed|static|abstract|partial|file)\s+)*(?:class|record|struct|interface|enum)\s")


def main() -> int:
    # Pages that use Egap.Spreadsheets build in a file of their own: its Cell would clash with Egap.Documents' Cell in a file
    # that imports both namespaces. A page about both uses neither Cell, and gets a file of its own too.
    groups: dict[str, tuple[set[str], list[str], list[str]]] = {}
    for page in sorted((ROOT / "docs").rglob("*.md")):
        # docs/agents holds copies of blocks from docs/articles (tools/make-llms-txt.py), built where they come from.
        if "_site" in page.parts or page.parent == ROOT / "docs" / "agents":
            continue
        blocks = re.findall(r"```csharp\n(.*?)```", page.read_text(encoding="utf-8"), re.S)
        group = "Spreadsheets" if any("using Egap.Spreadsheets;" in block for block in blocks) else "Snippets"
        if group == "Spreadsheets" and any("using Egap.Documents;" in block for block in blocks):
            group = "SpreadsheetsAndDocuments"
        # Pages about Egap.Presentations build in a file of their own too, so its names stay out of the other pages' files.
        if any("using Egap.Presentations;" in block for block in blocks):
            group = "Presentations"
        usings, methods, types = groups.setdefault(group, (set(), [], []))
        for index, block in enumerate(blocks):
            body = []
            lines = block.splitlines()
            first_type = next((i for i, line in enumerate(lines) if TYPE.match(line)), len(lines))
            while first_type > 0 and first_type < len(lines) and lines[first_type - 1].startswith("///"):
                first_type -= 1
            for line in lines[:first_type]:
                if USING.fullmatch(line.strip()):
                    usings.add(line.strip())
                else:
                    body.append("        " + line)
            types.extend(lines[first_type:])
            name = re.sub(r"\W", "_", str(page.relative_to(ROOT))) + f"_{index}"
            methods.append(f"    // {page.relative_to(ROOT)}, block {index + 1}\n    static async Task {name}()\n    {{\n"
                           "        await Task.Yield();\n" + "\n".join(body) + "\n    }\n")

    sources: dict[str, str] = {}
    for group, (usings, methods, types) in groups.items():
        source = "\n".join(sorted(usings)) + "\n\n#pragma warning disable CS0168, CS0219, CS1998\ninternal static partial class Snippets\n{\n"
        sources[group] = source + "\n".join(methods) + "}\n\n" + "\n".join(types) + "\n"
    with tempfile.TemporaryDirectory() as folder:
        work = pathlib.Path(folder)
        for group, source in sources.items():
            (work / f"{group}.cs").write_text(source, encoding="utf-8")
        (work / "Directory.Build.props").write_text("<Project />\n", encoding="utf-8")
        (work / "Directory.Packages.props").write_text("<Project />\n", encoding="utf-8")
        (work / "Snippets.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk">\n'
            "  <PropertyGroup>\n"
            "    <TargetFramework>net10.0</TargetFramework>\n"
            "    <Nullable>enable</Nullable>\n"
            "    <ImplicitUsings>enable</ImplicitUsings>\n"
            "  </PropertyGroup>\n"
            "  <ItemGroup>\n"
            f'    <ProjectReference Include="{ROOT / "src" / "Egap.Documents" / "Egap.Documents.csproj"}" />\n'
            f'    <ProjectReference Include="{ROOT / "src" / "Egap.Documents.Markdown" / "Egap.Documents.Markdown.csproj"}" />\n'
            f'    <ProjectReference Include="{ROOT / "src" / "Egap.Documents.Html" / "Egap.Documents.Html.csproj"}" />\n'
            f'    <ProjectReference Include="{ROOT / "src" / "Egap.Documents.Email" / "Egap.Documents.Email.csproj"}" />\n'
            f'    <ProjectReference Include="{ROOT / "src" / "Egap.Spreadsheets" / "Egap.Spreadsheets.csproj"}" />\n'
            f'    <ProjectReference Include="{ROOT / "src" / "Egap.Presentations" / "Egap.Presentations.csproj"}" />\n'
            "  </ItemGroup>\n"
            "</Project>\n", encoding="utf-8")
        result = subprocess.run(["dotnet", "build", str(work / "Snippets.csproj"), "-nologo", "-v", "q"],
                                capture_output=True, text=True)
        errors = sorted({line for line in result.stdout.splitlines() if ": error " in line})
        if result.returncode != 0:
            for error in errors:
                match = re.search(r"(\w+)\.cs\((\d+),", error)
                where = ""
                if match and match.group(1) in sources:
                    lines = sources[match.group(1)].splitlines()
                    number = int(match.group(2))
                    where = next((l.strip() for l in reversed(lines[:number]) if l.strip().startswith("// docs")), "")
                print(f"{where}: {error.split(': error ', 1)[1].rsplit(' [', 1)[0]}")
            if not errors:
                print(result.stdout + result.stderr)
            return 1

    print(f"{sum(len(methods) for _, methods, _ in groups.values())} blocks build.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
