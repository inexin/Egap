using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;

using Egap.Cli.Host;
using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations;
using Egap.Spreadsheets;

namespace Egap.Cli.Commands;

/// <summary>
/// <c>egap convert</c>: every direction Egap.Documents supports, chosen by the output's extension (CLI design Q6). HTML,
/// Markdown, DOCX, DOC, RTF, text, images, DjVu books, PostScript and XPS become PDF through <see cref="PdfConvert"/>, with its options as flags; PDF
/// becomes DOCX, RTF, HTML, Markdown or text through layout analysis; and the flow formats convert to each other. HTML reads its images
/// and style sheets from its own folder only, unless <c>--allow-path</c> or <c>--allow-network</c> says otherwise (Q7).
/// </summary>
internal static class ConvertCommand
{
    /// <summary>The presentation formats convert writes from a deck: a PowerPoint 97-2003 deck becomes PPTX, ODP, OTP or FODP.</summary>
    internal static readonly string[] DeckTargets = ["pptx", "odp", "otp", "fodp"];

    /// <summary>The formats convert writes, by extension.</summary>
    internal static readonly string[] Targets = ["pdf", "docx", "odt", "ott", "fodt", "fott", "rtf", "html", "md", "txt", "xlsx", "ods", "csv", .. WorkbookConvert.Images, "svg", .. DeckTargets];

    /// <summary>The most one remote resource may be (Q7).</summary>
    private const int MaxRemoteBytes = 50 << 20;

    public static Command Create(EgapSession session)
    {
        InputOptions inputs = new("HTML, Markdown, DOCX, DOC, RTF, XSL-FO, text, image, DjVu, PostScript, EPS, XPS, PDF, workbook or PowerPoint files, globs (*, ?, **), or folders with --recursive.");
        OutputOptions output = new(inPlace: false);
        SaveOptions save = new();
        SecretOptions password = new("password", "password that opens encrypted PDF, DOCX, DOC and ODT inputs");
        SecretOptions savePassword = new("save-password", "password that encrypts DOCX, ODT, OTT, PPTX, ODP and OTP outputs");
        Option<string?> to = new("--to") { Description = $"The output format when -o does not say: {string.Join(", ", Targets)}.", HelpName = "format" };
        Option<string?> pageSize = new("--page-size") { Description = "To PDF: the page size, A3, A4, A5, Letter, Legal, Tabloid or WxH such as 210mmx297mm.", HelpName = "size" };
        Option<bool> landscape = new("--landscape") { Description = "To PDF: turn the page size to landscape." };
        Option<string?> margins = new("--margins") { Description = "To PDF: page margins, one length for all sides, two (top and bottom, then the sides) or four (top, right, bottom, left), such as 2cm or 20mm,15mm.", HelpName = "lengths" };
        Option<string?> header = new("--header") { Description = "To PDF: a text header, left|center|right, with {page}, {total-pages}, {label}, {date}, {time}, {title} and {file}.", HelpName = "text" };
        Option<string?> footer = new("--footer") { Description = "To PDF: a text footer, as --header.", HelpName = "text" };
        Option<string?> headerHtml = new("--header-html") { Description = "To PDF: an HTML header styled with the document's own CSS.", HelpName = "html" };
        Option<string?> footerHtml = new("--footer-html") { Description = "To PDF: an HTML footer, as --header-html.", HelpName = "html" };
        Option<string?> toc = new("--toc") { Description = "To PDF: a table of contents at the start, with page numbers (pages) or without (no-pages).", HelpName = "pages|no-pages" };
        Option<string?> pdfa = new("--pdfa") { Description = "To PDF: write PDF/A, one of 1b, 2a, 2b, 2u, 3a, 3b, 3u, 4 and 4f.", HelpName = "level" };
        Option<bool> tagged = new("--tagged") { Description = "To PDF: write a tagged PDF with a structure tree, for accessibility." };
        Option<string[]> set = new("--set")
        {
            Description = "A setting of the format written, as key=value; give it once per setting. PDF: language, links, named-destinations, outline (none, headings, bookmarks), form-fields, ua, resolved-comments, strict. ODT, OTT, FODT and FOTT: version (1.2, 1.3, 1.4), encryption (aes-cbc, aes-gcm), unknown-markup. RTF: unknown-groups. HTML: embed-images, page-setup. Markdown: images (files, data-uris, placeholders, omit), images-folder, figure-dpi, svg-figures, min-image-size, background-images, html-figures, front-matter. Text: headers-footers, notes, newline (lf, crlf).",
            HelpName = "key=value",
            AllowMultipleArgumentsPerToken = false,
        };
        Option<string?> xsl = new("--xsl") { Description = "XML to PDF: an XSLT 1.0 style sheet that turns the input into XSL-FO; its includes and imports are read from its own folder. XML that names its style sheet needs this or --apply-stylesheet-instruction.", HelpName = "style.xsl" };
        Option<bool> applyStylesheet = new("--apply-stylesheet-instruction") { Description = "XML to PDF: run the style sheet the file's xml-stylesheet instruction names, read from the file's folder or --base-dir. A style sheet is a program: use this only for files you trust. Not offered over MCP." };
        Option<string[]> param = new("--param") { Description = "With --xsl or --apply-stylesheet-instruction: a style sheet parameter, as name=value; give it once per parameter.", HelpName = "name=value", AllowMultipleArgumentsPerToken = false };
        Option<string?> baseDir = new("--base-dir") { Description = "HTML and Markdown: the folder images and style sheets are read from; the input's folder by default.", HelpName = "folder" };
        Option<string[]> allowPath = new("--allow-path") { Description = "HTML: a further folder resources may come from; give it once per folder.", HelpName = "folder", AllowMultipleArgumentsPerToken = false };
        Option<bool> allowNetwork = new("--allow-network") { Description = "HTML: fetch http and https resources (10 s and 50 MB each at most)." };
        Option<string?> mode = new("--mode") { Description = "From PDF: flow (reflowing text, the default) or exact (every line where it stands).", HelpName = "flow|exact" };
        Option<string?> comments = new("--comments") { Description = "To PDF: the document's comments left out (none, the default), written as annotations a PDF viewer shows, or printed in a pane beside each page (margin).", HelpName = "none|annotations|margin" };
        Option<bool> noGeo = new("--no-geo") { Description = "An image to PDF: leave out a GeoTIFF's map coordinates, which the PDF otherwise keeps for map viewers." };
        Option<bool> embedSource = new("--embed-source") { Description = "To PDF: embed a DOCX of the document as the PDF's source (a hybrid PDF that converts back to the document); not with PDF/A-1 or 2." };
        Option<double> dpi = new("--dpi") { Description = "A workbook or deck to images: dots per inch; 150 by default.", HelpName = "dpi", DefaultValueFactory = _ => 150 };
        Option<string?> revisions = new("--revisions") { Description = "Documents with tracked changes: write them accepted (final), with the changes marked (markup), accepted with a bar beside each changed line (simple) or rejected (original). PDF, HTML and Markdown show markup coloured; DOCX, RTF and ODT keep the tracked changes.", HelpName = "final|markup|simple|original" };
        Option<string?> balloons = new("--balloons") { Description = "To PDF with --revisions markup: show every change in the text (inline, the default), formatting changes in balloons in a pane beside the page (formatting), or deletions and formatting changes in balloons (revisions), as Word prints markup.", HelpName = "inline|formatting|revisions" };
        Option<string?> slides = new("--slides") { Description = "A deck: the slides to convert, by number, such as 1-3,z or 2-z:even (z is the last slide); all by default.", HelpName = "range" };
        Option<bool> hidden = new("--hidden") { Description = "A deck: convert hidden slides too, which PowerPoint leaves out." };
        Option<string?> print = new("--print") { Description = "A deck to PDF or images: slides (the default), notes pages or handouts.", HelpName = "slides|notes|handouts" };
        Option<int> handoutSlides = new("--handout-slides") { Description = "A deck's handouts: slides to a page, 1, 2, 3, 4, 6 (the default) or 9.", HelpName = "count", DefaultValueFactory = _ => 6 };
        Option<bool> noNotes = new("--no-notes") { Description = "A deck to DOCX, HTML, Markdown, text and the like: leave the speaker notes out." };
        OptimizeOptions optimize = OptimizeOptions.ForConvert();
        PageOption pages = new("To PDF: the pages to write, counted as laid out, or as a PostScript program shows them; from PDF to XLSX, ODS or CSV: the pages to read");
        Option<bool> tablesOnly = new("--tables-only") { Description = "From PDF to XLSX or ODS: only the tables, a sheet each, instead of a sheet per page with all its text; CSV always has a file per table." };
        Option<string?> blankPages = new("--blank-pages") { Description = "To PDF: keep (the default) or omit the blank pages a document gets so a section starts on an odd or even page.", HelpName = "keep|omit" };
        StampOptions stamp = new();
        Option<string?> attachments = new("--attachments") { Description = "An e-mail message: besides listing its attachments in the header, embed them in the PDF (embed; PDF/A-3, 4f or plain PDF only), draw them as pages after the body (draw), or both (embed,draw).", HelpName = "list|embed|draw" };
        Option<bool> ignoreSource = new("--ignore-embedded-source") { Description = "From PDF: analyse the pages even when the PDF carries an embedded source document Egap can use." };
        Option<string?> letterhead = new("--letterhead") { Description = "To PDF: a letterhead behind the text of every page, page 1 of a PDF file; give two files separated by a comma for one on the first page and another on the rest.", HelpName = "first.pdf[,others.pdf]" };
        Option<string[]> appendPdf = new("--append-pdf") { Description = "To PDF: append the pages of a PDF file after the document, each at its own size, its form fields fillable and its links working; file.pdf#1-3 chooses pages. Give it once per file.", HelpName = "file.pdf[#pages]", AllowMultipleArgumentsPerToken = false };
        Command command = new("convert", "Convert between formats by the output's extension: HTML, Markdown, DOCX, DOC, RTF, XSL-FO (or XML with --xsl), text, images, DjVu, PostScript, EPS, XPS and OpenXPS to PDF; PDF to DOCX, RTF, HTML, Markdown or text; decks to PDF, images, SVG, the flow formats and other deck formats (PPTX, ODP, OTP, FODP); and the flow formats to each other.");
        inputs.AddTo(command);
        output.AddTo(command);
        command.Options.Add(to);
        foreach (Option option in (Option[])[dpi, slides, hidden, print, handoutSlides, noNotes, pageSize, landscape, margins, header, footer, headerHtml, footerHtml, toc, letterhead, appendPdf, pdfa, tagged, set, xsl, applyStylesheet, param, baseDir, allowPath, allowNetwork, mode, attachments, embedSource, noGeo, ignoreSource, comments, revisions, balloons, pages.Pages, blankPages, tablesOnly])
        {
            command.Options.Add(option);
        }

        optimize.AddPresetOnly(command);
        stamp.AddTo(command);

        save.AddTo(command, edits: false);
        password.AddTo(command);
        savePassword.AddTo(command);
        command.SetAction(result =>
        {
            Cli.RegisterFormats();
            BatchOptions batch = inputs.Batch(session, result);
            if (stamp.HasBates(result))
            {
                // Bates numbers run on from one file to the next, so the files go one at a time in input order.
                batch = batch with { Jobs = 1 };
            }

            session.Takes = EgapSession.Convertible;
            List<InputFile> files = inputs.Expand(session, result);
            OutputTemplate template = output.Template(session, result, files)!;
            string target = Target(result.GetValue(to), template);
            string? secret = password.Read(session, result);
            string? saveSecret = savePassword.Read(session, result);
            if (saveSecret is not null && target is not ("docx" or "odt" or "ott" or "pptx" or "odp" or "otp"))
            {
                throw new UsageException("--save-password encrypts DOCX, ODT, OTT, PPTX, ODP and OTP outputs; this writes " + target + ".");
            }

            PdfSaveOptions saveOptions = save.Build(result);
            EmailAttachmentOptions? mail = EmailAttachments(result.GetValue(attachments));
            Dictionary<string, string> settings = Settings(result.GetValue(set), target);
            PdfConvertOptions options = new()
            {
                PageSize = PageSize(result.GetValue(pageSize), result.GetValue(landscape)),
                Margins = Margins(result.GetValue(margins)),
                Header = Band(result.GetValue(header), result.GetValue(headerHtml), "--header"),
                Footer = Band(result.GetValue(footer), result.GetValue(footerHtml), "--footer"),
                TableOfContents = Toc(result.GetValue(toc)),
                Conformance = Conformance(result.GetValue(pdfa)),
                Tagged = result.GetValue(tagged),
                EmbedSource = result.GetValue(embedSource),
                KeepGeoReference = !result.GetValue(noGeo),
                BaseDirectory = result.GetValue(baseDir) is { } folder ? session.ResolvePath(folder) : null,
                Export = Export(settings, saveOptions) with { Optimize = optimize.Build(result, presetRequired: true) },
                Password = secret,
                Stylesheet = Stylesheet(session, result.GetValue(xsl)),
                StylesheetParameters = StylesheetParameters(result.GetValue(param)),
                ApplyStylesheetInstruction = result.GetValue(applyStylesheet),
            };
            options = options with
            {
                Letterhead = Letterhead(session, result.GetValue(letterhead)),
                AppendPdfs = Appends(session, result.GetValue(appendPdf) ?? []),
            };
            bool pdfExtras = options.Letterhead is not null || options.AppendPdfs is not null;
            if (pdfExtras && target != "pdf")
            {
                throw new UsageException("--letterhead and --append-pdf apply when converting a document to PDF; this writes " + target + ".");
            }

            if (options.Export?.Optimize is not null && target != "pdf")
            {
                throw new UsageException("--optimize makes PDFs smaller; this writes " + target + ".");
            }

            PdfCommentMode commentMode = result.GetValue(comments) switch
            {
                null or "none" => PdfCommentMode.None,
                "annotations" => PdfCommentMode.Annotations,
                "margin" => PdfCommentMode.Margin,
                string other => throw new UsageException($"--comments '{other}' is not none, annotations or margin."),
            };
            if (commentMode != PdfCommentMode.None)
            {
                options = options with { Export = (options.Export ?? PdfExportOptions.Default) with { Comments = commentMode } };
            }

            if (options.EmbedSource && (options.Conformance != PdfAConformance.None ? options.Conformance : options.Export?.Conformance) is PdfAConformance.PdfA1b or PdfAConformance.PdfA2a or PdfAConformance.PdfA2b or PdfAConformance.PdfA2u)
            {
                throw new UsageException("--embed-source needs PDF/A-3, PDF/A-4f or no PDF/A: PDF/A-1 and 2 do not allow embedded files.");
            }

            RevisionView? view = result.GetValue(revisions) switch
            {
                null => null,
                "final" => RevisionView.Final,
                "markup" => RevisionView.Markup,
                "simple" => RevisionView.Simple,
                "original" => RevisionView.Original,
                string other => throw new UsageException($"--revisions '{other}' is not final, markup, simple or original."),
            };
            if (view is RevisionView.Markup or RevisionView.Simple && target == "txt")
            {
                throw new UsageException($"--revisions {result.GetValue(revisions)} needs a format that shows changes; text has none, so give final or original.");
            }

            if (view is { } shown)
            {
                options = options with { Export = (options.Export ?? PdfExportOptions.Default) with { RevisionView = shown } };
            }

            RevisionBalloons? balloonMode = result.GetValue(balloons) switch
            {
                null => null,
                "inline" => RevisionBalloons.Inline,
                "formatting" => RevisionBalloons.Formatting,
                "revisions" => RevisionBalloons.Revisions,
                string other => throw new UsageException($"--balloons '{other}' is not inline, formatting or revisions."),
            };
            if (balloonMode is RevisionBalloons.Formatting or RevisionBalloons.Revisions)
            {
                if (view != RevisionView.Markup)
                {
                    throw new UsageException("--balloons needs --revisions markup: balloons show the changes markup marks.");
                }

                if (target != "pdf")
                {
                    throw new UsageException("--balloons is for PDF: other formats show the changes in the text or keep them as tracked changes.");
                }

                options = options with { Export = (options.Export ?? PdfExportOptions.Default) with { RevisionBalloons = balloonMode.Value } };
            }

            PdfPageRange? pageRange = pages.Range(result);
            BlankPageMode blank = result.GetValue(blankPages) switch
            {
                null or "keep" => BlankPageMode.Keep,
                "omit" => BlankPageMode.Omit,
                string other => throw new UsageException($"--blank-pages '{other}' is not keep or omit."),
            };
            PdfStamp? stamped = stamp.Build(session, result);
            bool sheetTarget = target is "xlsx" or "ods";
            bool fromPdfToSheets = sheetTarget || target == "csv";
            bool pageOptions = pageRange is not null || blank != BlankPageMode.Keep || stamped is not null;
            bool tables = result.GetValue(tablesOnly);
            if (tables && !fromPdfToSheets)
            {
                throw new UsageException("--tables-only applies when converting to XLSX, ODS or CSV.");
            }

            if (pageOptions && !(target == "pdf" || ((fromPdfToSheets || target == "pptx") && blank == BlankPageMode.Keep && stamped is null)))
            {
                throw new UsageException("--pages, --blank-pages and the stamp options apply when converting to PDF; --pages also when converting a PDF to XLSX, ODS, CSV or PPTX.");
            }

            if (pageOptions && target == "pdf")
            {
                options = options with { Export = (options.Export ?? PdfExportOptions.Default) with { Pages = pageRange, BlankPages = blank, Stamps = stamped is null ? null : [stamped] } };
            }

            EmbeddedSourceMode embedded = result.GetValue(ignoreSource) ? EmbeddedSourceMode.Ignore : EmbeddedSourceMode.Prefer;
            string[] allowed = [.. (result.GetValue(allowPath) ?? []).Select(session.ResolvePath)];
            bool network = result.GetValue(allowNetwork);
            if ((allowed.Length > 0 || network) && (options.Header is not null || options.Footer is not null || options.TableOfContents != TableOfContentsMode.None))
            {
                throw new UsageException("--header, --footer and --toc are not available with --allow-path or --allow-network yet.");
            }

            PdfPageRange? slideRange = PageOption.Parse(result.GetValue(slides), slides.Name);
            bool showHidden = result.GetValue(hidden);
            PresentationPdfContent printed = PresentationConvert.Content(result.GetValue(print));
            int perPage = PresentationConvert.PerPage(result.GetValue(handoutSlides));
            bool withNotes = !result.GetValue(noNotes);
            bool deckOptions = slideRange is not null || showHidden || result.GetValue(print) is not null || result.GetValue(noNotes);
            PdfToDocumentMode fromPdf = result.GetValue(mode) switch
            {
                null or "flow" => PdfToDocumentMode.Flow,
                "exact" => PdfToDocumentMode.Exact,
                string other => throw new UsageException($"--mode '{other}' is not flow or exact."),
            };

            return Batch.Run(session, files, batch, file =>
            {
                if (file.Path is null)
                {
                    throw new UsageException("convert reads files, not standard input; give the file's name.");
                }

                string path = OutputOptions.PathFor(session, template, file, target);

                // A stamp's {file} is this input's name.
                PdfConvertOptions own = stamped is null || target != "pdf" ? options
                    : options with { Export = options.Export! with { Stamps = [StampOptions.ForFile(stamped, file)] } };

                // Before the extensions: an XPS file under another name is still a package of fixed pages.
                if (XpsFiles.IsXps(file.Path))
                {
                    if (target != "pdf" || deckOptions)
                    {
                        throw new UsageException($"{file.Display} is XPS; convert writes PDF from it" + (deckOptions ? ", and --slides, --hidden, --print and --no-notes apply to decks." : $", and {target.ToUpperInvariant()} from that PDF."));
                    }

                    using PdfDocument fixedPages = XpsFiles.ToPdf(session, file, own);
                    SaveOptions.Save(session, fixedPages, path, saveOptions);
                    return [path];
                }

                bool isPdf = Document.Identify(file.Path) == DocumentFormatKind.Pdf;
                bool isWorkbook = WorkbookFiles.IsWorkbook(file.Path);
                if (pageRange is not null && target == "pptx" && !isPdf)
                {
                    throw new UsageException($"{file.Display} is not a PDF; --pages chooses the pages of a PDF converted to PPTX.");
                }

                if (PresentationFiles.IsDeck(file.Path))
                {
                    return FromDeck(file, path, target);
                }

                if (deckOptions)
                {
                    throw new UsageException($"{file.Display} is not a deck; --slides, --hidden, --print and --no-notes apply to decks.");
                }

                if (target == "svg")
                {
                    throw new UsageException($"{file.Display} is not a deck; convert writes SVG from decks.");
                }

                if (isPdf && DeckTargets.Contains(target))
                {
                    // A slide per page: text boxes, pictures and shapes where the page has them.
                    using PdfDocument pdf = PdfInput.Open(session, file, secret);
                    Presentation fromPdf = Presentation.FromPdf(pdf, new PdfToPresentationOptions
                    {
                        Pages = pageRange,
                        OnWarning = warning => session.Warn($"{file.Display}: {warning.Message}"),
                    });
                    PresentationFormat deckFormat = DeckFormat(target);
                    SaveOptions.WriteFile(session, path, target, temporary => fromPdf.Save(temporary, new PresentationSaveOptions { Format = deckFormat, Password = saveSecret }));
                    return [path];
                }

                if (DeckTargets.Contains(target))
                {
                    throw new UsageException($"{file.Display} is not a deck; convert writes {target.ToUpperInvariant()} from decks and PDFs.");
                }

                if (WorkbookConvert.Images.Contains(target))
                {
                    if (!isWorkbook)
                    {
                        throw new UsageException($"{file.Display} is not a workbook; convert writes images from workbooks, and egap render writes them from PDFs.");
                    }

                    return WorkbookConvert.ToImages(session, file, template, target, result.GetValue(dpi), secret);
                }

                if (fromPdfToSheets && pageRange is not null && !isPdf)
                {
                    throw new UsageException($"{file.Display} is not a PDF; --pages chooses the pages of a PDF converted to {target.ToUpperInvariant()}.");
                }

                if (target == "csv")
                {
                    return WorkbookConvert.ToCsv(session, file, path, secret, pageRange);
                }

                if (sheetTarget)
                {
                    WorkbookConvert.ToSheets(session, file, path, target, secret, new WorkbookConvert.FromPdfChoice(tables, pageRange));
                    return [path];
                }

                if (pdfExtras && (isWorkbook || PresentationFiles.IsDeck(file.Path)))
                {
                    throw new UsageException($"{file.Display}: --letterhead and --append-pdf apply to documents, not workbooks or decks.");
                }

                if (target == "pdf" && isWorkbook)
                {
                    if (options.PageSize is not null || options.Margins is not null || options.Header is not null || options.Footer is not null || options.TableOfContents != TableOfContentsMode.None)
                    {
                        session.Warn($"{file.Display}: a workbook prints with its own page setup; --page-size, --margins, --header, --footer and --toc apply to documents.");
                    }

                    WorkbookConvert.ToPdf(session, file, path, secret, new SheetPdfOptions
                    {
                        Tagged = options.Tagged,
                        Conformance = options.Conformance,
                        Pages = pageRange,
                        Stamps = stamped is null ? null : [StampOptions.ForFile(stamped, file)],
                        Optimize = options.Export?.Optimize,
                        OnWarning = warning => session.Warn($"{file.Display}: {warning.Message}"),
                    });
                    return [path];
                }

                if (target == "pdf")
                {
                    if (isPdf)
                    {
                        throw new UsageException($"{file.Display} is a PDF already; egap convert writes PDF from HTML, Markdown, DOCX, DOC, RTF, XSL-FO, text, images, DjVu, PostScript, EPS and XPS.");
                    }

                    if (PostScriptFiles.IsPostScript(file.Path))
                    {
                        using PdfDocument ran = PostScriptFiles.ToPdf(session, file, own);
                        SaveOptions.Save(session, ran, path, saveOptions);
                        return [path];
                    }

                    if (options is { Stylesheet: null, ApplyStylesheetInstruction: false } && Path.GetExtension(file.Path).Equals(".xml", StringComparison.OrdinalIgnoreCase)
                        && XslFoFormat.StylesheetInstruction(File.ReadAllBytes(file.Path)) is { } named)
                    {
                        // The library's message names its options; the command says which of its own to give.
                        throw new DocumentException($"{file.Display} names a style sheet ({named}), which was not run. A style sheet is a program, so run it only if you trust where the file came from: with --apply-stylesheet-instruction on the command line, or with --xsl (the xsl argument over MCP, after asking the user).");
                    }

                    PdfConvertOptions told = WithLayoutWarnings(session, own, file.Display);
                    using PdfDocument pdf = mail is { } drawn && EmailFiles.IsMessage(file.Path)
                        ? PdfConvert.FromDocument(LoadMessage(session, file, drawn), told)
                        : allowed.Length > 0 || network ? FromHtml(session, file.Path, told, allowed, network) : PdfConvert.FromFile(file.Path, told);
                    if (pdf.LastOptimizeReport is { } report)
                    {
                        session.Info($"{file.Display}: {report.BytesAfter.ToString(CultureInfo.InvariantCulture)} bytes, {report.Images.Count} images made smaller, {report.Savings.ImageBytes.ToString(CultureInfo.InvariantCulture)} image bytes saved");
                    }

                    SaveOptions.Save(session, pdf, path, saveOptions);
                    return [path];
                }

                if (!isPdf && PostScriptFiles.IsPostScript(file.Path))
                {
                    throw new UsageException($"{file.Display} is PostScript; convert writes PDF from it, and {target.ToUpperInvariant()} from that PDF.");
                }

                IReadOnlyList<ConversionWarning> read = [];
                Document document = isPdf ? FromPdf(session, file, secret, fromPdf, embedded)
                    : mail is { } shown && EmailFiles.IsMessage(file.Path) ? LoadMessage(session, file, shown)
                    : Document.Load(file.Path, out read, new DocumentLoadOptions { Password = secret });
                foreach (ConversionWarning warning in read)
                {
                    session.Warn($"{file.Display}: {warning.Message}");
                }

                SaveOptions.WriteFile(session, path, target, temporary =>
                {
                    foreach (ConversionWarning warning in Write(session, document, temporary, path, target, settings, saveSecret, view))
                    {
                        session.Warn($"{file.Display}: {warning.Message}");
                    }
                });
                return [path];
            });

            // A deck draws its slides, notes pages or handouts for PDF and images, and becomes a document for the rest.
            List<string> FromDeck(InputFile file, string path, string target)
            {
                if (target is "xlsx" or "ods" or "csv")
                {
                    throw new UsageException($"{file.Display} is a deck; convert puts a document's tables on sheets, so convert the deck to DOCX first.");
                }

                Presentation deck = PresentationFiles.Load(file, secret);
                if (DeckTargets.Contains(target))
                {
                    // Deck to deck (a PowerPoint 97-2003 deck to PPTX, say): every slide, hidden ones too, and the notes.
                    if (deckOptions)
                    {
                        session.Warn($"{file.Display}: --slides, --hidden, --print and --no-notes choose what is drawn; a deck written as {target.ToUpperInvariant()} keeps all its slides and notes.");
                    }

                    PresentationFormat format = DeckFormat(target);
                    SaveOptions.WriteFile(session, path, target, temporary => deck.Save(temporary, new PresentationSaveOptions { Format = format, Password = saveSecret }));
                    return [path];
                }

                List<Slide> chosen = PresentationFiles.Choose(deck, slideRange, showHidden);
                if (WorkbookConvert.Images.Contains(target) || target == "svg")
                {
                    return PresentationConvert.ToImages(session, file, deck, chosen, template, target, printed, perPage, result.GetValue(dpi), null);
                }

                if (target == "pdf")
                {
                    if (options.PageSize is not null || options.Margins is not null || options.Header is not null || options.Footer is not null || options.TableOfContents != TableOfContentsMode.None)
                    {
                        session.Warn($"{file.Display}: a deck prints at its slide size; --page-size, --margins, --header, --footer and --toc apply to documents.");
                    }

                    if (pageOptions)
                    {
                        session.Warn($"{file.Display}: --pages, --blank-pages and the stamp options apply to documents and workbooks; give --slides to choose slides.");
                    }

                    if (options.Export?.Optimize is not null)
                    {
                        session.Warn($"{file.Display}: --optimize applies to documents and workbooks; a deck is written as it is, and egap optimize makes its PDF smaller.");
                    }

                    PresentationConvert.ToPdf(session, deck, path, printed, perPage, options.Tagged, options.Conformance);
                    return [path];
                }

                Document document = deck.ToDocument(out IReadOnlyList<ConversionWarning> found, new PresentationDocumentOptions { IncludeNotes = withNotes });
                foreach (ConversionWarning warning in found)
                {
                    session.Warn($"{file.Display}: {warning.Message}");
                }

                SaveOptions.WriteFile(session, path, target, temporary =>
                {
                    foreach (ConversionWarning warning in Write(session, document, temporary, path, target, settings, saveSecret, view))
                    {
                        session.Warn($"{file.Display}: {warning.Message}");
                    }
                });
                return [path];
            }
        });
        return command;
    }

    /// <summary>The letterhead <c>--letterhead</c> names: page 1 of one file, or of two files separated by a comma; null for none.</summary>
    private static PdfLetterhead? Letterhead(EgapSession session, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string[] files = [.. value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(f => NotEncrypted(session, Checked(session, f, "--letterhead"), f, "--letterhead"))];
        return files.Length switch
        {
            1 => PdfLetterhead.FromFile(files[0]),
            2 => PdfLetterhead.FromFiles(files[0], files[1]),
            _ => throw new UsageException($"--letterhead '{value}' names {files.Length} files; give one, or two separated by a comma."),
        };
    }

    /// <summary>The PDF files <c>--append-pdf</c> names, each with the pages after its <c>#</c>; null for none.</summary>
    private static List<PdfAppendFile>? Appends(EgapSession session, string[] values)
    {
        if (values.Length == 0)
        {
            return null;
        }

        List<PdfAppendFile> appends = [];
        foreach (string value in values)
        {
            string file = value;
            PdfPageRange? range = null;
            int hash = value.LastIndexOf('#');
            if (hash > 0 && !File.Exists(session.ResolvePath(value)))
            {
                file = value[..hash];
                range = PageOption.Parse(value[(hash + 1)..], $"--append-pdf '{value}':");
            }

            appends.Add(new PdfAppendFile(NotEncrypted(session, Checked(session, file, "--append-pdf"), file, "--append-pdf"), new PdfAppendOptions { Pages = range }));
        }

        return appends;
    }

    /// <summary>
    /// The path of a PDF whose pages go into the new one, refused when it is encrypted, with or without a password to open
    /// it: the new PDF would not be (<see cref="EncryptionRule"/>).
    /// </summary>
    private static string NotEncrypted(EgapSession session, string full, string name, string option)
    {
        try
        {
            using PdfDocument document = PdfDocument.Open(full, session.ReadOptions with { Strict = false });
            if (!document.IsEncrypted)
            {
                return full;
            }
        }
        catch (PdfPasswordException)
        {
            // It needs a password to open, so it is encrypted.
        }

        throw EncryptionRule.Refusal($"{option}: {name} is encrypted and the new PDF would not be. Decrypt it first (egap decrypt), then give the decrypted file.");
    }

    /// <summary>The full path of a file an option names, checked against the folders the session may read.</summary>
    private static string Checked(EgapSession session, string path, string option)
    {
        string full = Path.GetFullPath(session.ResolvePath(path));
        session.Paths?.Check(full);
        if (!File.Exists(full))
        {
            throw new UsageException($"{option}: {path} does not exist.");
        }

        return full;
    }

    /// <summary>The options with the layout's warnings (a float laid out in the text, say) written as warnings for <paramref name="input"/>.</summary>
    /// <summary>The style sheet --xsl names, compiled with its includes and imports read from its own folder; null without it.</summary>
    private static XslFoStylesheet? Stylesheet(EgapSession session, string? path)
    {
        if (path is null)
        {
            return null;
        }

        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            throw new UsageException("--xsl needs the .NET tool build of egap: XSLT style sheets are compiled at run time, which native builds cannot do.");
        }

        string full = session.ResolvePath(path);
        if (!File.Exists(full))
        {
            throw new UsageException($"--xsl: {path} does not exist.");
        }

        return XslFoStylesheet.Load(full, XslFoStylesheet.FolderResolver(Path.GetDirectoryName(full)!));
    }

    /// <summary>The --param values by name.</summary>
    private static Dictionary<string, string>? StylesheetParameters(string[]? values)
    {
        if (values is not { Length: > 0 })
        {
            return null;
        }

        Dictionary<string, string> parameters = new(StringComparer.Ordinal);
        foreach (string value in values)
        {
            int equals = value.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new UsageException($"--param {value}: give it as name=value.");
            }

            parameters[value[..equals].Trim()] = value[(equals + 1)..];
        }

        return parameters;
    }

    private static PdfConvertOptions WithLayoutWarnings(EgapSession session, PdfConvertOptions options, string input)
    {
        PdfExportOptions export = options.Export ?? PdfExportOptions.Default;
        LayoutOptions layout = export.Layout ?? new LayoutOptions();
        return options with
        {
            Export = export with
            {
                Layout = new LayoutOptions
                {
                    Fonts = layout.Fonts,
                    Strict = layout.Strict,
                    RevisionView = layout.RevisionView,
                    RevisionBalloons = layout.RevisionBalloons,
                    Hyphenation = layout.Hyphenation,
                    LineFill = layout.LineFill,
                    OnWarning = warning => session.Warn($"{input}: {warning}"),
                },
            },
        };
    }

    /// <summary>The format to write: <c>--to</c>, else the output's extension.</summary>
    private static string Target(string? to, OutputTemplate template)
    {
        string? format = to?.TrimStart('.').ToLowerInvariant() ?? OutputOptions.ExtensionOf(template);
        format = format switch
        {
            "htm" or "xhtml" => "html",
            "markdown" => "md",
            "text" => "txt",
            _ => format,
        };
        return format is not null && Targets.Contains(format) ? format
            : throw new UsageException(format is null
                ? $"Give --to with the output format ({string.Join(", ", Targets)}) when -o does not end in one."
                : $"'{format}' is not a format convert writes; it writes {string.Join(", ", Targets)}.");
    }

    /// <summary>The deck format a target extension names: PPTX, or one of the OpenDocument ones.</summary>
    private static PresentationFormat DeckFormat(string target) => target switch
    {
        "odp" => PresentationFormat.Odp,
        "otp" => PresentationFormat.Otp,
        "fodp" => PresentationFormat.Fodp,
        _ => PresentationFormat.Pptx,
    };

    /// <summary>A PDF read through layout analysis; an encrypted one is opened with its password.</summary>
    internal static Document FromPdf(EgapSession session, InputFile file, string? password, PdfToDocumentMode mode, EmbeddedSourceMode embedded, Action<PdfDocument>? opened = null)
    {
        PdfToDocumentOptions options = new()
        {
            Mode = mode,
            EmbeddedSource = embedded,
            OnWarning = warning => session.Warn($"{file.Display}: {warning}"),
        };
        using PdfDocument pdf = PdfInput.Open(session, file, password);
        opened?.Invoke(pdf);
        // The document that is open, so that --limit and --strict hold for all of the reading. It is read as opened: a
        // decrypted copy would be a file saved again, whose embedded source is not used.
        Document document = PdfToDocument.Convert(pdf, options);
        document.FileName = file.Path;
        return document;
    }

    /// <summary>
    /// HTML with resources from more folders or the network (Q7): read with a resolver that keeps to them, then laid out with
    /// the page size, margins, PDF/A and tagging asked for.
    /// </summary>
    /// <summary>--attachments: list, embed, draw or both, comma-separated; null when not given.</summary>
    private static EmailAttachmentOptions? EmailAttachments(string? value)
    {
        if (value is null)
        {
            return null;
        }

        EmailAttachmentOptions options = EmailAttachmentOptions.List;
        foreach (string part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            options |= part.ToLowerInvariant() switch
            {
                "list" => EmailAttachmentOptions.List,
                "embed" => EmailAttachmentOptions.Embed,
                "draw" => EmailAttachmentOptions.Draw,
                _ => throw new UsageException($"--attachments takes list, embed, draw or embed,draw, not {part}."),
            };
        }

        return options;
    }

    /// <summary>An e-mail message read with its attachments embedded or drawn as --attachments asks, warning what it leaves out.</summary>
    private static Document LoadMessage(EgapSession session, InputFile file, EmailAttachmentOptions attachments)
    {
        Document document = EmailFormat.Load(file.Path!, out IReadOnlyList<ConversionWarning> warnings, new EmailLoadOptions { Attachments = attachments });
        foreach (ConversionWarning warning in warnings)
        {
            session.Warn($"{file.Display}: {warning.Message}");
        }

        return document;
    }

    private static PdfDocument FromHtml(EgapSession session, string path, PdfConvertOptions options, string[] allowed, bool network)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".html" or ".htm" or ".xhtml"))
        {
            throw new UsageException("--allow-path and --allow-network apply to HTML inputs only.");
        }

        string root = options.BaseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(path))!;
        string[] folders = [root, .. allowed];
        HtmlLoadOptions load = new()
        {
            BaseUri = new Uri(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar),
            ResourceResolver = uri => Resolve(session, uri, folders, network),
        };
        Document document = HtmlFormat.Load(path, out IReadOnlyList<ConversionWarning> warnings, load);
        foreach (ConversionWarning warning in warnings)
        {
            session.Warn($"{path}: {warning.Message}");
        }

        // The page size, margins, letterhead, appended PDFs and export settings, as PdfConvert applies them to any document.
        return PdfConvert.FromDocument(document, options);
    }

    /// <summary>A resource an HTML page links to, from the folders or the network it may come from; null when left out.</summary>
    /// <param name="exists">Stands in for <see cref="File.Exists(string?)"/>, for tests to see which files are asked about.</param>
    internal static byte[]? Resolve(EgapSession session, Uri uri, string[] folders, bool network, Func<string, bool>? exists = null)
    {
        if (uri.IsFile)
        {
            // A link's query and fragment ("a.png?v=2") are not part of the file's name, unless a file is named so. The file
            // system is asked only about a path inside the folders.
            exists ??= File.Exists;
            string path = uri.LocalPath;
            if (path.AsSpan().IndexOfAny('?', '#') is > 0 and var cut && !(Inside(path, folders) is { } whole && exists(whole)))
            {
                path = path[..cut];
            }

            if (Inside(path, folders) is { } full)
            {
                session.Paths?.Check(full);
                return exists(full) ? File.ReadAllBytes(full) : null;
            }

            session.Warn($"left out {uri.LocalPath}: it is outside the folders resources may come from; add --allow-path.");
            return null;
        }

        if (uri.Scheme is "http" or "https")
        {
            if (!network)
            {
                session.Warn($"left out {uri}: add --allow-network to fetch it.");
                return null;
            }

            // One time limit for the whole fetch: HttpClient's own ends once the headers are in.
            using CancellationTokenSource time = CancellationTokenSource.CreateLinkedTokenSource(session.Cancellation);
            time.CancelAfter(session.FetchTimeout);
            try
            {
                using HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
                using HttpResponseMessage response = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, time.Token).GetAwaiter().GetResult();
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxRemoteBytes)
                {
                    session.Warn($"left out {uri}: {(int)response.StatusCode} {response.ReasonPhrase}{(response.Content.Headers.ContentLength > MaxRemoteBytes ? ", larger than 50 MB" : string.Empty)}.");
                    return null;
                }

                using Stream body = response.Content.ReadAsStreamAsync(time.Token).GetAwaiter().GetResult();
                using MemoryStream buffer = new();
                byte[] chunk = new byte[1 << 16];
                int read;
                while ((read = body.ReadAsync(chunk, time.Token).AsTask().GetAwaiter().GetResult()) > 0)
                {
                    if (buffer.Length + read > MaxRemoteBytes)
                    {
                        session.Warn($"left out {uri}: larger than 50 MB.");
                        return null;
                    }

                    buffer.Write(chunk, 0, read);
                }

                session.Info($"fetched {uri} ({buffer.Length.ToString(CultureInfo.InvariantCulture)} bytes)");
                return buffer.ToArray();
            }
            catch (OperationCanceledException) when (!session.Cancellation.IsCancellationRequested)
            {
                session.Warn($"left out {uri}: it took longer than {session.FetchTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
                return null;
            }
            catch (Exception error) when (error is HttpRequestException or IOException)
            {
                session.Warn($"left out {uri}: {error.Message}");
                return null;
            }
        }

        return null;
    }

    /// <summary>A path as a full path when it lies inside one of the folders; null when it does not.</summary>
    private static string? Inside(string path, string[] folders)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        // Making a full path can ask a network server for long file names, so on Windows a path on a server or share that
        // none of the folders is on is refused as written.
        if (OperatingSystem.IsWindows() && path is ['\\' or '/', '\\' or '/', ..]
            && !folders.Any(folder => string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(folder), comparison)))
        {
            return null;
        }

        // No file name holds a NUL, and a full path cannot be made of one.
        if (path.Contains('\0'))
        {
            return null;
        }

        string full = Path.GetFullPath(path);
        return folders.Any(folder => full.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, comparison)) ? full : null;
    }

    /// <summary>A page size: a name such as A4, or WxH in lengths such as 210mmx297mm or 8.5inx11in.</summary>
    internal static PdfPageSize? PageSize(string? text, bool landscape)
    {
        if (text is null)
        {
            return landscape ? throw new UsageException("--landscape turns --page-size; give a page size too.") : null;
        }

        PdfPageSize size = text.ToUpperInvariant() switch
        {
            "A3" => PdfPageSize.A3,
            "A4" => PdfPageSize.A4,
            "A5" => PdfPageSize.A5,
            "LETTER" => PdfPageSize.Letter,
            "LEGAL" => PdfPageSize.Legal,
            "TABLOID" => PdfPageSize.Tabloid,
            _ => Custom(text),
        };
        return landscape && size.Width < size.Height ? new PdfPageSize { Width = size.Height, Height = size.Width } : size;
    }

    private static PdfPageSize Custom(string text)
    {
        int x = text.IndexOfAny(['x', 'X']);
        if (x > 0 && Length.TryParse(text[..x], out Length width) && Length.TryParse(text[(x + 1)..], out Length height) && width.Points > 0 && height.Points > 0)
        {
            return new PdfPageSize { Width = width.Points, Height = height.Points };
        }

        throw new UsageException($"--page-size '{text}' is not A3, A4, A5, Letter, Legal, Tabloid or WxH such as 210mmx297mm.");
    }

    /// <summary>One length for every side, two (top and bottom, then the sides) or four (top, right, bottom, left).</summary>
    internal static PageMargins? Margins(string? text)
    {
        if (text is null)
        {
            return null;
        }

        Length[] parts = [.. text.Split(',', StringSplitOptions.TrimEntries).Select(part => Length.TryParse(part, out Length length)
            ? length : throw new UsageException($"--margins: '{part}' is not a length such as 20mm, 2cm, 1in or 72pt."))];
        return parts.Length switch
        {
            1 => PageMargins.All(parts[0]),
            2 => PageMargins.Symmetric(parts[0], parts[1]),
            4 => new PageMargins(parts[0], parts[1], parts[2], parts[3]),
            _ => throw new UsageException("--margins takes one, two or four lengths."),
        };
    }

    private static PageBand? Band(string? text, string? html, string option)
    {
        if (text is not null && html is not null)
        {
            throw new UsageException($"Give {option} or {option}-html, not both.");
        }

        if (html is not null)
        {
            return PageBand.Html(html);
        }

        if (text is null)
        {
            return null;
        }

        string[] parts = text.Split('|');
        return parts.Length switch
        {
            1 => PageBand.Text(center: parts[0]),
            2 => PageBand.Text(left: parts[0], right: parts[1]),
            3 => PageBand.Text(NullIfEmpty(parts[0]), NullIfEmpty(parts[1]), NullIfEmpty(parts[2])),
            _ => throw new UsageException($"{option} takes up to three parts, left|center|right."),
        };
    }

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    private static TableOfContentsMode Toc(string? text)
    {
        return text switch
        {
            null or "none" => TableOfContentsMode.None,
            "pages" => TableOfContentsMode.WithPageNumbers,
            "no-pages" => TableOfContentsMode.WithoutPageNumbers,
            _ => throw new UsageException($"--toc '{text}' is not pages, no-pages or none."),
        };
    }

    /// <summary>A PDF/A level such as 2b or 4f.</summary>
    internal static PdfAConformance Conformance(string? text)
    {
        if (text is null)
        {
            return PdfAConformance.None;
        }

        string name = "PdfA" + text.Replace("PDF/A-", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return Enum.TryParse(name, ignoreCase: true, out PdfAConformance conformance) && conformance != PdfAConformance.None
            ? conformance
            : throw new UsageException($"--pdfa '{text}' is not one of 1b, 2a, 2b, 2u, 3a, 3b, 3u, 4 and 4f.");
    }

    private static readonly string[] OdtKeys = ["version", "encryption", "unknown-markup"];

    /// <summary>The settings each format convert writes takes through <c>--set</c>.</summary>
    internal static readonly Dictionary<string, string[]> SettingKeys = new()
    {
        ["pdf"] = ["language", "links", "named-destinations", "outline", "form-fields", "ua", "resolved-comments", "strict"],
        ["docx"] = [],
        ["odt"] = OdtKeys,
        ["ott"] = OdtKeys,
        ["fodt"] = OdtKeys,
        ["fott"] = OdtKeys,
        ["rtf"] = ["unknown-groups"],
        ["html"] = ["embed-images", "page-setup"],
        ["md"] = ["images", "images-folder", "figure-dpi", "svg-figures", "min-image-size", "background-images", "html-figures", "front-matter"],
        ["txt"] = ["headers-footers", "notes", "newline"],
        ["xlsx"] = [],
        ["ods"] = [],
        ["csv"] = [],
        ["png"] = [],
        ["jpg"] = [],
        ["webp"] = [],
        ["tif"] = [],
    };

    /// <summary>The <c>--set</c> settings by key, the last of a key winning; a key the format written does not take is a usage error.</summary>
    private static Dictionary<string, string> Settings(string[]? settings, string target)
    {
        Dictionary<string, string> found = [];
        foreach (string text in settings ?? [])
        {
            int equals = text.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new UsageException($"--set '{text}' is not key=value, such as language=en-GB.");
            }

            string key = text[..equals].Trim().ToLowerInvariant(), value = text[(equals + 1)..].Trim();
            string[] keys = SettingKeys.GetValueOrDefault(target, []);
            if (!keys.Contains(key))
            {
                string? other = SettingKeys.FirstOrDefault(f => f.Value.Contains(key)).Key;
                throw new UsageException(other is not null ? $"--set {key} is a {other} setting; this writes {target}."
                    : keys.Length == 0 ? $"--set: {target} output takes no settings."
                    : $"--set: unknown {target} setting '{key}'; {target} settings are {string.Join(", ", keys)}.");
            }

            found[key] = value;
        }

        return found;
    }

    private static PdfExportOptions Export(Dictionary<string, string> settings, PdfSaveOptions save)
    {
        PdfExportOptions export = PdfExportOptions.Default with { Save = save };
        foreach ((string key, string value) in settings)
        {
            export = key switch
            {
                "language" => export with { Language = value },
                "links" => export with { Links = Bool(key, value) },
                "named-destinations" => export with { NamedDestinations = Bool(key, value) },
                "form-fields" => export with { FormFields = Bool(key, value) },
                "ua" => export with { UniversalAccessibility = Bool(key, value) },
                "resolved-comments" => export with { IncludeResolvedComments = Bool(key, value) },
                "strict" => export with { Layout = new LayoutOptions { Strict = Bool(key, value) } },
                "outline" => export with
                {
                    Outline = value switch
                    {
                        "none" => OutlineFrom.None,
                        "headings" => OutlineFrom.Headings,
                        "bookmarks" => OutlineFrom.Bookmarks,
                        _ => throw new UsageException($"--set outline='{value}' is not none, headings or bookmarks."),
                    },
                },
                _ => export,
            };
        }

        return export;
    }

    /// <summary>
    /// Writes a flow format to <paramref name="temporary"/> with the <c>--set</c> settings. <paramref name="path"/> is where
    /// the file lands, so a Markdown file's images folder is named after it and not after the temporary file. A DOCX is
    /// encrypted with <paramref name="savePassword"/> when one is given.
    /// </summary>
    private static IReadOnlyList<ConversionWarning> Write(EgapSession session, Document document, string temporary, string path, string target, Dictionary<string, string> settings, string? savePassword, RevisionView? view)
    {
        if (view is RevisionView.Final or RevisionView.Original && target is not ("html" or "md"))
        {
            // Formats that keep tracked changes (or, as text, show them accepted) get the document with them settled.
            if (view == RevisionView.Final)
            {
                document.Revisions.AcceptAll();
            }
            else
            {
                document.Revisions.RejectAll();
            }
        }

        switch (target)
        {
            case "html":
                return HtmlFormat.Save(document, temporary, new HtmlSaveOptions
                {
                    EmbedImages = Flag(settings, "embed-images", true),
                    WritePageSetup = Flag(settings, "page-setup", true),
                    RevisionView = view ?? new HtmlSaveOptions().RevisionView,
                });
            case "md":
                MarkdownSaveOptions defaults = new();
                return MarkdownFormat.Save(document, temporary, new MarkdownSaveOptions
                {
                    Images = settings.GetValueOrDefault("images") switch
                    {
                        null => defaults.Images,
                        "files" => MarkdownImageMode.Files,
                        "data-uris" => MarkdownImageMode.DataUris,
                        "placeholders" => MarkdownImageMode.Placeholders,
                        "omit" => MarkdownImageMode.Omit,
                        string other => throw new UsageException($"--set images='{other}' is not files, data-uris, placeholders or omit."),
                    },
                    ImagesFolder = ImagesFolder(session, path, settings.GetValueOrDefault("images-folder")),
                    FigureResolution = Number(settings, "figure-dpi", defaults.FigureResolution, positive: true),
                    VectorFiguresAsSvg = Flag(settings, "svg-figures", defaults.VectorFiguresAsSvg),
                    MinImageSize = Number(settings, "min-image-size", defaults.MinImageSize, positive: false),
                    KeepBackgroundImages = Flag(settings, "background-images", defaults.KeepBackgroundImages),
                    CaptionsAsFigures = Flag(settings, "html-figures", defaults.CaptionsAsFigures),
                    WriteFrontMatter = Flag(settings, "front-matter", defaults.WriteFrontMatter),
                    RevisionView = view ?? defaults.RevisionView,
                });
            case "rtf":
                return RtfFormat.Save(document, temporary, new RtfSaveOptions { KeepUnknownGroups = Flag(settings, "unknown-groups", true) });
            case "txt":
                TextSaveOptions text = new();
                return TextFormat.Save(document, temporary, new TextSaveOptions
                {
                    IncludeHeadersAndFooters = Flag(settings, "headers-footers", text.IncludeHeadersAndFooters),
                    IncludeNotes = Flag(settings, "notes", text.IncludeNotes),
                    NewLine = settings.GetValueOrDefault("newline") switch
                    {
                        null => text.NewLine,
                        "lf" => "\n",
                        "crlf" => "\r\n",
                        string other => throw new UsageException($"--set newline='{other}' is not lf or crlf."),
                    },
                });
            case "odt" or "ott" or "fodt" or "fott":
                return OdtFormat.Save(document, temporary, new OdtSaveOptions
                {
                    Kind = target switch
                    {
                        "ott" => OdtKind.Template,
                        "fodt" => OdtKind.FlatDocument,
                        "fott" => OdtKind.FlatTemplate,
                        _ => OdtKind.Document,
                    },
                    Version = settings.GetValueOrDefault("version") switch
                    {
                        null or "1.3" => OdfVersion.Odf13,
                        "1.2" => OdfVersion.Odf12,
                        "1.4" => OdfVersion.Odf14,
                        string other => throw new UsageException($"--set version='{other}' is not 1.2, 1.3 or 1.4."),
                    },
                    Password = savePassword,
                    Encryption = settings.GetValueOrDefault("encryption") switch
                    {
                        null or "aes-cbc" => OdtEncryption.AesCbc,
                        "aes-gcm" => OdtEncryption.AesGcm,
                        string other => throw new UsageException($"--set encryption='{other}' is not aes-cbc or aes-gcm."),
                    },
                    KeepUnknownMarkup = Flag(settings, "unknown-markup", true),
                });
            case "docx" when savePassword is not null:
                return DocxFormat.Save(document, temporary, new DocxSaveOptions { Password = savePassword });
            default:
                return document.Save(temporary);
        }
    }

    /// <summary>
    /// The folder Markdown's images go to: <c>images-folder</c>, or one named after the output, beside the output. It must be
    /// inside the folders the session may write to. For standard output a named folder starts from the working folder.
    /// </summary>
    private static string? ImagesFolder(EgapSession session, string path, string? named)
    {
        if (path == "-")
        {
            return named is null ? null : session.ResolvePath(named);
        }

        string folder = named ?? Path.GetFileNameWithoutExtension(path) + ".images";
        session.ResolvePath(Path.Combine(Path.GetDirectoryName(path)!, folder));
        return folder;
    }

    private static bool Flag(Dictionary<string, string> settings, string key, bool fallback)
    {
        return settings.TryGetValue(key, out string? value) ? Bool(key, value) : fallback;
    }

    private static double Number(Dictionary<string, string> settings, string key, double fallback, bool positive)
    {
        if (!settings.TryGetValue(key, out string? value))
        {
            return fallback;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) && (positive ? number > 0 : number >= 0)
            ? number
            : throw new UsageException($"--set {key}='{value}' is not a {(positive ? "positive" : "non-negative")} number.");
    }

    private static bool Bool(string key, string value)
    {
        return bool.TryParse(value, out bool flag) ? flag : throw new UsageException($"--set {key}='{value}' is not true or false.");
    }
}
