# Approved packages

Egap.Pdf and Egap.Documents reference only Egami's packages, .NET's own packages and build-time analyzers. A format add-on
(`Egap.Documents.<Format>`) may also reference one of the packages below. Each is managed code under a permissive licence and
was approved by name by the maintainer. Versions are minimums, set in `Directory.Packages.props`; raise one on purpose, with a
full test run.

| Package | Licence | Minimum version | Used by |
| --- | --- | --- | --- |
| [AngleSharp](https://github.com/AngleSharp/AngleSharp) | MIT | 1.9.1 | Egap.Documents.Html (HTML parsing) |
| [Markdig](https://github.com/xoofx/markdig) | BSD-2-Clause | 1.5.1 | Egap.Documents.Markdown (Markdown parsing) |
| [MimeKit.Core](https://github.com/jstedfast/MimeKit) | MIT | 5.0.0 | Egap.Documents.Html (MHTML), Egap.Documents.Email (e-mail messages): MIME parsing |
| [System.CommandLine](https://github.com/dotnet/command-line-api) | MIT | 2.0.14 | Egap.Cli (the egap command line, as in egami) |
| [ModelContextProtocol.Core](https://github.com/modelcontextprotocol/csharp-sdk) | MIT | 2.3.0 | Egap.Cli (egap mcp, as in egami mcp; from 2.5.0 it also brings System.Diagnostics.DiagnosticSource, MIT) |

Egap.Cli, the egap tool, is the one package with references outside the family besides the add-ons; it also compiles in
Egami.Cli.Host, egami's command host as source.

All of them ship as their own NuGet packages, so their licences travel with them; THIRD-PARTY-NOTICES.md lists only code copied
into this repository.

Egami's packages and .NET's own packages need no entry here. Egap.Pdf uses Microsoft's System.Security.Cryptography.Pkcs
(MIT) for signatures.

# Reference implementations

Code in these permissively licensed projects may be read for its structure, and translated closely where that helps. A
file translated closely carries the project's notice in THIRD-PARTY-NOTICES.md, added in the same change.

| Project | Licence | Used for |
| --- | --- | --- |
| [craft-ps](https://github.com/storytold/craft-libs/tree/main/crates/ps) (`read` feature), from craft-libs | MIT (we take the MIT option of MIT OR Apache-2.0) | Egap.Pdf's PostScript interpreter: the structure of the execution loop, the step and memory accounting. It says it was written from the PostScript Language Reference, the EPS specification and Adobe's font specifications, with no GPL code. |
