using System.IO.Compression;
using System.Text;

using Egap.Documents.Odf;

/// <summary>The seed OpenDocument presentations, written by hand: a package with every kind of content (deflated and stored), a
/// template, a flat FODP and an encrypted package.</summary>
internal static class OdpSeeds
{
    private const string Ns =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
        + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
        + "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
        + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" "
        + "xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" xmlns:chart=\"urn:oasis:names:tc:opendocument:xmlns:chart:1.0\" "
        + "xmlns:number=\"urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" "
        + "xmlns:meta=\"urn:oasis:names:tc:opendocument:xmlns:meta:1.0\" "
        + "xmlns:smil=\"urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0\" xmlns:math=\"http://www.w3.org/1998/Math/MathML\" office:version=\"1.3\"";

    private const string MediaType = "application/vnd.oasis.opendocument.presentation";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";

    private const string Styles =
        "<office:styles>"
        + "<draw:gradient draw:name=\"Grad\" draw:style=\"linear\" draw:start-color=\"#ff0000\" draw:end-color=\"#0000ff\" draw:angle=\"450\"/>"
        + "<draw:hatch draw:name=\"Hatch\" draw:style=\"double\" draw:color=\"#000000\" draw:distance=\"0.1in\" draw:rotation=\"450\"/>"
        + "<draw:stroke-dash draw:name=\"Dash\" draw:style=\"rect\" draw:dots1=\"1\" draw:dots1-length=\"0.1in\" draw:distance=\"0.05in\"/>"
        + "<draw:marker draw:name=\"Arrow\" svg:viewBox=\"0 0 20 30\" svg:d=\"M10 0l-10 30h20z\"/>"
        + "<style:style style:name=\"Default-title\" style:family=\"presentation\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/>"
        + "<style:paragraph-properties fo:text-align=\"center\"/><style:text-properties fo:font-size=\"40pt\" fo:color=\"#1f3864\" fo:font-weight=\"bold\"/></style:style>"
        + "<style:style style:name=\"Default-outline1\" style:family=\"presentation\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/>"
        + "<style:text-properties fo:font-size=\"24pt\"/></style:style>"
        + "<style:style style:name=\"Default-outline2\" style:family=\"presentation\" style:parent-style-name=\"Default-outline1\"><style:text-properties fo:font-size=\"20pt\" fo:font-style=\"italic\"/></style:style>"
        + "<style:style style:name=\"Default-notes\" style:family=\"presentation\"><style:text-properties fo:font-size=\"12pt\"/></style:style>"
        + "</office:styles>"
        + "<office:automatic-styles><style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"10in\" fo:page-height=\"7.5in\"/></style:page-layout>"
        + "<style:style style:name=\"dpMaster\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"gradient\" draw:fill-gradient-name=\"Grad\"/></style:style>"
        + "<style:style style:name=\"dpWide\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#fff2cc\"/></style:style></office:automatic-styles>"
        + "<office:master-styles>"
        + "<style:master-page style:name=\"Office\" style:page-layout-name=\"PM1\" draw:style-name=\"dpMaster\">"
        + "<draw:frame presentation:class=\"title\" presentation:style-name=\"Default-title\" svg:x=\"0.5in\" svg:y=\"0.3in\" svg:width=\"9in\" svg:height=\"1in\"><draw:text-box/></draw:frame>"
        + "<draw:frame presentation:class=\"outline\" presentation:style-name=\"Default-outline1\" svg:x=\"0.5in\" svg:y=\"1.5in\" svg:width=\"9in\" svg:height=\"5in\"><draw:text-box/></draw:frame>"
        + "<draw:frame presentation:class=\"footer\" svg:x=\"3in\" svg:y=\"7in\" svg:width=\"4in\" svg:height=\"0.4in\"><draw:text-box><text:p><presentation:footer/></text:p></draw:text-box></draw:frame>"
        + "<draw:frame presentation:class=\"date-time\" svg:x=\"0.5in\" svg:y=\"7in\" svg:width=\"2in\" svg:height=\"0.4in\"><draw:text-box><text:p><presentation:date-time/></text:p></draw:text-box></draw:frame>"
        + "<draw:frame presentation:class=\"page-number\" svg:x=\"8in\" svg:y=\"7in\" svg:width=\"1.5in\" svg:height=\"0.4in\"><draw:text-box><text:p><text:page-number>1</text:page-number></text:p></draw:text-box></draw:frame>"
        + "<presentation:notes><draw:page-thumbnail presentation:class=\"page\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"5in\" svg:height=\"3.75in\"/>"
        + "<draw:frame presentation:class=\"notes\" presentation:style-name=\"Default-notes\" svg:x=\"1in\" svg:y=\"5in\" svg:width=\"5in\" svg:height=\"4in\"><draw:text-box/></draw:frame></presentation:notes>"
        + "</style:master-page>"
        + "<style:master-page style:name=\"Office-Layout2-tTO-Title\" style:page-layout-name=\"PM1\" draw:style-name=\"dpWide\">"
        + "<draw:frame presentation:class=\"title\" svg:x=\"0.5in\" svg:y=\"3in\" svg:width=\"9in\" svg:height=\"1in\"><draw:text-box/></draw:frame></style:master-page>"
        + "</office:master-styles>";

    private const string Automatic =
        "<office:automatic-styles>"
        + "<number:number-style style:name=\"N1\"><number:number number:decimal-places=\"2\" number:min-integer-digits=\"1\" number:grouping=\"true\"/></number:number-style>"
        + "<style:style style:name=\"dp1\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:display-page-number=\"true\" presentation:display-footer=\"true\" presentation:display-date-time=\"true\" smil:type=\"barWipe\" smil:subtype=\"topToBottom\" smil:direction=\"reverse\" presentation:transition-speed=\"fast\" presentation:duration=\"PT00H00M05S\" presentation:transition-type=\"automatic\"/></style:style>"
        + "<style:style style:name=\"dp2\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:visibility=\"hidden\" draw:fill=\"hatch\" draw:fill-hatch-name=\"Hatch\" draw:fill-hatch-solid=\"true\" draw:fill-color=\"#ddeeff\" presentation:background-objects-visible=\"false\"/></style:style>"
        + "<style:style style:name=\"dp3\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"bitmap\" draw:fill-image-name=\"Pic\" style:repeat=\"repeat\" smil:type=\"fade\" smil:subtype=\"crossfade\"/></style:style>"
        + "<style:style style:name=\"gr1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:opacity=\"60%\" draw:stroke=\"dash\" draw:stroke-dash=\"Dash\" svg:stroke-color=\"#0000ff\" svg:stroke-width=\"2pt\" draw:shadow=\"visible\" draw:shadow-offset-x=\"0.05in\" draw:shadow-offset-y=\"0.05in\" draw:textarea-vertical-align=\"middle\" fo:padding-left=\"0.1in\"/></style:style>"
        + "<style:style style:name=\"gr2\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"solid\" svg:stroke-color=\"#00aa00\" svg:stroke-width=\"3pt\" draw:marker-end=\"Arrow\" draw:marker-end-width=\"0.2in\" draw:fill=\"gradient\" draw:fill-gradient-name=\"Grad\"/></style:style>"
        + "<style:style style:name=\"gr3\" style:family=\"graphic\"><style:graphic-properties draw:color-mode=\"greyscale\" draw:luminance=\"10%\" draw:contrast=\"-20%\" fo:clip=\"rect(0in, 0.1in, 0in, 0.1in)\"/></style:style>"
        + "<style:style style:name=\"gr4\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\" draw:auto-grow-height=\"true\" fo:wrap-option=\"wrap\" draw:fit-to-size=\"shrink-to-fit\"/><style:paragraph-properties style:writing-mode=\"tb-rl\"/></style:style>"
        + "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties fo:text-align=\"end\" fo:margin-left=\"0.25in\" fo:text-indent=\"-0.25in\" fo:line-height=\"120%\" fo:margin-top=\"6pt\"/></style:style>"
        + "<style:style style:name=\"T1\" style:family=\"text\"><style:text-properties fo:font-weight=\"bold\" style:text-underline-style=\"solid\" style:text-line-through-style=\"solid\" fo:color=\"#c00000\" style:text-position=\"super 58%\" fo:font-family=\"Arial\" fo:letter-spacing=\"1pt\"/></style:style>"
        + "<style:style style:name=\"T2\" style:family=\"text\"><style:text-properties fo:font-variant=\"small-caps\" fo:text-transform=\"uppercase\" fo:background-color=\"#ffff00\" style:text-outline=\"true\"/></style:style>"
        + "<style:style style:name=\"cell\" style:family=\"table-cell\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#00ff00\"/><style:table-cell-properties fo:border=\"1pt solid #000000\" fo:padding=\"0.05in\" style:vertical-align=\"middle\" style:writing-mode=\"tb-rl\"/></style:style>"
        + "<style:style style:name=\"col\" style:family=\"table-column\"><style:table-column-properties style:column-width=\"2in\"/></style:style>"
        + "<style:style style:name=\"row\" style:family=\"table-row\"><style:table-row-properties style:row-height=\"0.5in\"/></style:style>"
        + "<text:list-style style:name=\"L1\"><text:list-level-style-bullet text:level=\"1\" text:bullet-char=\"●\"><style:list-level-properties text:space-before=\"0.1in\" text:min-label-width=\"0.25in\"/><style:text-properties fo:color=\"#ff0000\" style:font-size-rel=\"80%\"/></text:list-level-style-bullet>"
        + "<text:list-level-style-number text:level=\"2\" style:num-format=\"a\" style:num-suffix=\")\" text:start-value=\"3\"/></text:list-style>"
        + "</office:automatic-styles>";

    private const string Pages =
        "<presentation:footer-decl presentation:name=\"ftr1\">Fuzz footer</presentation:footer-decl>"
        + "<presentation:date-time-decl presentation:name=\"dtd1\" presentation:source=\"fixed\">30 November 2026</presentation:date-time-decl>"
        + "<draw:page draw:name=\"page1\" draw:style-name=\"dp1\" draw:master-page-name=\"Office\" presentation:presentation-page-layout-name=\"AL1T0\" presentation:use-footer-name=\"ftr1\" presentation:use-date-time-name=\"dtd1\">"
        + "<draw:frame presentation:style-name=\"Default-title\" presentation:class=\"title\" presentation:placeholder=\"false\" svg:x=\"0.5in\" svg:y=\"0.5in\" svg:width=\"9in\" svg:height=\"1in\"><draw:text-box><text:p>Hello <text:span text:style-name=\"T1\">ODP</text:span><text:tab/>seed<text:line-break/>two<text:s text:c=\"3\"/>spaces</text:p></draw:text-box></draw:frame>"
        + "<draw:frame presentation:style-name=\"Default-outline1\" presentation:class=\"outline\" svg:x=\"0.5in\" svg:y=\"2in\" svg:width=\"9in\" svg:height=\"4in\"><draw:text-box>"
        + "<text:list text:style-name=\"L1\"><text:list-item><text:p text:style-name=\"P1\">First <text:span text:style-name=\"T2\">point</text:span> <text:a xlink:href=\"https://example.com/\">link</text:a></text:p>"
        + "<text:list><text:list-item><text:p>Second level</text:p></text:list-item><text:list-item text:start-value=\"7\"><text:p>Numbered</text:p></text:list-item></text:list></text:list-item>"
        + "<text:list-header><text:p>Header</text:p></text:list-header></text:list></draw:text-box></draw:frame>"
        + "<draw:custom-shape draw:style-name=\"gr1\" draw:name=\"Star\" svg:x=\"6in\" svg:y=\"5in\" svg:width=\"2in\" svg:height=\"1in\" draw:transform=\"rotate(0.5236) translate(6in 5in)\" draw:z-index=\"5\">"
        + "<svg:title>Star title</svg:title><svg:desc>A star</svg:desc>"
        + "<text:p>Star</text:p><draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"star5\" draw:mirror-horizontal=\"true\" draw:modifiers=\"4000\" draw:enhanced-path=\"M 10800 0 L 13000 8000 21600 8000 14500 13000 17000 21600 10800 16500 4600 21600 7100 13000 0 8000 8600 8000 Z N\">"
        + "<draw:equation draw:name=\"f0\" draw:formula=\"$0 *2\"/><draw:handle draw:handle-position=\"$0 top\"/></draw:enhanced-geometry></draw:custom-shape>"
        + "<draw:custom-shape draw:style-name=\"gr2\" svg:x=\"1in\" svg:y=\"5in\" svg:width=\"2in\" svg:height=\"1in\"><draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"mso-spt100\" draw:enhanced-path=\"M 0 0 C 5000 20000 15000 20000 21600 0 A 0 0 21600 21600 0 0 21600 10800 W 0 0 21600 21600 21600 10800 0 10800 Q 10800 21600 0 21600 N\"/></draw:custom-shape>"
        + "<draw:frame draw:style-name=\"gr4\" svg:x=\"8in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"3in\"><draw:text-box><text:p>Vertical</text:p></draw:text-box></draw:frame>"
        + "<presentation:notes><draw:page-thumbnail presentation:class=\"page\" draw:page-number=\"1\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"5in\" svg:height=\"3.75in\"/>"
        + "<draw:frame presentation:class=\"notes\" svg:x=\"1in\" svg:y=\"5in\" svg:width=\"5in\" svg:height=\"4in\"><draw:text-box><text:p>Speaker notes here</text:p><text:p>Second</text:p></draw:text-box></draw:frame></presentation:notes>"
        + "<anim:par xmlns:anim=\"urn:oasis:names:tc:opendocument:xmlns:animation:1.0\" presentation:node-type=\"timing-root\"><anim:seq presentation:node-type=\"main-sequence\"/></anim:par>"
        + "</draw:page>"
        + "<draw:page draw:name=\"page2\" draw:style-name=\"dp2\" draw:master-page-name=\"Office\">"
        + "<draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\" presentation:class=\"table\"><table:table table:template-name=\"{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}\" table:use-first-row-styles=\"true\" table:use-banding-rows-styles=\"true\"><table:table-column table:style-name=\"col\" table:number-columns-repeated=\"2\"/>"
        + "<table:table-row table:style-name=\"row\"><table:table-cell table:style-name=\"cell\" table:number-columns-spanned=\"2\"><text:p>Merged</text:p></table:table-cell><table:covered-table-cell/></table:table-row>"
        + "<table:table-row table:style-name=\"row\"><table:table-cell table:number-rows-spanned=\"2\"><text:p>A</text:p></table:table-cell><table:table-cell><text:p>B</text:p></table:table-cell></table:table-row>"
        + "<table:table-row><table:covered-table-cell/><table:table-cell><text:p>C</text:p></table:table-cell></table:table-row></table:table></draw:frame>"
        + "<draw:frame draw:style-name=\"gr3\" svg:x=\"5in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"><draw:image xlink:href=\"Pictures/dot.png\"/><svg:desc>A dot</svg:desc></draw:frame>"
        + "<draw:frame svg:x=\"1in\" svg:y=\"3in\" svg:width=\"6in\" svg:height=\"4in\"><draw:object xlink:href=\"./Object 1\"/><draw:image xlink:href=\"./ObjectReplacements/Object 1\"/></draw:frame>"
        + "<draw:frame svg:x=\"7in\" svg:y=\"3in\" svg:width=\"2in\" svg:height=\"1in\"><draw:object xlink:href=\"./Object 2\"/></draw:frame>"
        + "<draw:g draw:name=\"Group\"><draw:rect draw:style-name=\"gr1\" draw:corner-radius=\"0.1in\" svg:x=\"7in\" svg:y=\"5in\" svg:width=\"1in\" svg:height=\"1in\"/>"
        + "<draw:ellipse draw:style-name=\"gr2\" draw:kind=\"section\" draw:start-angle=\"30\" draw:end-angle=\"300\" svg:x=\"8in\" svg:y=\"5in\" svg:width=\"1in\" svg:height=\"1in\"/>"
        + "<draw:circle svg:x=\"8in\" svg:y=\"6in\" svg:width=\"0.5in\" svg:height=\"0.5in\"/></draw:g>"
        + "<draw:line draw:style-name=\"gr2\" svg:x1=\"1in\" svg:y1=\"7in\" svg:x2=\"9in\" svg:y2=\"7in\"/>"
        + "<draw:connector draw:style-name=\"gr2\" draw:type=\"curve\" svg:x1=\"1in\" svg:y1=\"1in\" svg:x2=\"3in\" svg:y2=\"2in\" svg:d=\"M1 1C2 1 2 2 3 2\" svg:viewBox=\"0 0 3 3\"/>"
        + "<draw:polyline svg:x=\"2in\" svg:y=\"6in\" svg:width=\"2in\" svg:height=\"1in\" svg:viewBox=\"0 0 200 100\" svg:points=\"0,0 100,100 200,0\"/>"
        + "<draw:polygon svg:x=\"4in\" svg:y=\"6in\" svg:width=\"1in\" svg:height=\"1in\" svg:viewBox=\"0 0 100 100\" svg:points=\"0,100 50,0 100,100\"/>"
        + "<draw:path svg:x=\"5in\" svg:y=\"6in\" svg:width=\"1in\" svg:height=\"1in\" svg:viewBox=\"0 0 100 100\" svg:d=\"M0 0 Q50 100 100 0 T 100 100 A 20 20 0 0 1 0 100 z\"/>"
        + "<draw:regular-polygon draw:corners=\"6\" draw:concave=\"true\" draw:sharpness=\"30%\" svg:x=\"6in\" svg:y=\"6in\" svg:width=\"1in\" svg:height=\"1in\"/>"
        + "<draw:a xlink:href=\"#page1\"><draw:rect svg:x=\"0in\" svg:y=\"0in\" svg:width=\"0.5in\" svg:height=\"0.5in\"/></draw:a>"
        + "</draw:page>"
        + "<draw:page draw:name=\"page3\" draw:style-name=\"dp3\" draw:master-page-name=\"Office-Layout2-tTO-Title\">"
        + "<draw:frame presentation:class=\"title\" svg:x=\"0.5in\" svg:y=\"3in\" svg:width=\"9in\" svg:height=\"1in\"><draw:text-box><text:p>"
        + "<draw:frame text:anchor-type=\"as-char\" svg:width=\"1in\" svg:height=\"0.5in\"><draw:object><math:math><math:mfrac><math:mi>x</math:mi><math:msup><math:mn>2</math:mn><math:mi>n</math:mi></math:msup></math:mfrac></math:math></draw:object></draw:frame>"
        + "</text:p></draw:text-box></draw:frame></draw:page>";

    private const string ChartContent =
        "<office:automatic-styles><number:number-style style:name=\"N0\"><number:number number:decimal-places=\"1\"/><number:text> kg</number:text></number:number-style>"
        + "<style:style style:name=\"ch1\" style:family=\"chart\"><style:chart-properties chart:stacked=\"true\" chart:vertical=\"false\" chart:gap-width=\"80\" chart:overlap=\"100\"/></style:style>"
        + "<style:style style:name=\"ch2\" style:family=\"chart\" style:data-style-name=\"N0\"><style:chart-properties chart:display-label=\"true\" chart:data-label-number=\"value\" chart:link-data-style-to-source=\"false\"/><style:graphic-properties draw:fill-color=\"#336699\"/></style:style>"
        + "<style:style style:name=\"ch3\" style:family=\"chart\"><style:chart-properties chart:symbol-type=\"named-symbol\" chart:symbol-name=\"diamond\" chart:symbol-width=\"0.1in\" chart:symbol-height=\"0.1in\"/><style:graphic-properties svg:stroke-color=\"#aa0000\"/></style:style></office:automatic-styles>"
        + "<office:body><office:chart><chart:chart chart:class=\"chart:bar\" svg:width=\"6in\" svg:height=\"4in\"><chart:title><text:p>Sales</text:p></chart:title>"
        + "<chart:subtitle><text:p>2026</text:p></chart:subtitle>"
        + "<chart:legend chart:legend-position=\"bottom\"/><chart:plot-area chart:style-name=\"ch1\" chart:data-source-has-labels=\"both\">"
        + "<chart:axis chart:dimension=\"x\" chart:name=\"primary-x\"><chart:title><text:p>Region</text:p></chart:title><chart:categories table:cell-range-address=\"local-table.$A$2:.$A$3\"/></chart:axis>"
        + "<chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"><chart:grid chart:class=\"major\"/></chart:axis>"
        + "<chart:series chart:style-name=\"ch2\" chart:label-cell-address=\"local-table.$B$1\" chart:values-cell-range-address=\"local-table.$B$2:.$B$3\" chart:class=\"chart:bar\"><chart:data-point chart:repeated=\"1\"/><chart:error-indicator chart:dimension=\"y\"/></chart:series>"
        + "<chart:series chart:style-name=\"ch3\" chart:label-cell-address=\"local-table.$C$1\" chart:values-cell-range-address=\"local-table.$C$2:.$C$3\" chart:class=\"chart:line\" chart:attached-axis=\"primary-y\"><chart:regression-curve/></chart:series>"
        + "<chart:wall/><chart:floor/></chart:plot-area><table:table table:name=\"local-table\"><table:table-header-rows><table:table-row><table:table-cell/>"
        + "<table:table-cell office:value-type=\"string\"><text:p>Units</text:p></table:table-cell><table:table-cell office:value-type=\"string\"><text:p>Trend</text:p></table:table-cell></table:table-row></table:table-header-rows>"
        + "<table:table-row><table:table-cell office:value-type=\"string\"><text:p>North</text:p></table:table-cell><table:table-cell office:value-type=\"float\" office:value=\"4\"/><table:table-cell office:value-type=\"float\" office:value=\"1.5\"/></table:table-row>"
        + "<table:table-row><table:table-cell office:value-type=\"string\"><text:p>South</text:p></table:table-cell><table:table-cell office:value-type=\"float\" office:value=\"7\"/><table:table-cell office:value-type=\"float\" office:value=\"2.5\"/></table:table-row>"
        + "</table:table></chart:chart></office:chart></office:body>";

    private const string PieContent =
        "<office:body><office:chart><chart:chart chart:class=\"chart:circle\" svg:width=\"2in\" svg:height=\"1in\"><chart:plot-area chart:data-source-has-labels=\"row\">"
        + "<chart:series chart:values-cell-range-address=\"local-table.$A$1:.$C$1\"/></chart:plot-area>"
        + "<table:table table:name=\"local-table\"><table:table-row><table:table-cell office:value-type=\"float\" office:value=\"1\"/><table:table-cell office:value-type=\"float\" office:value=\"2\"/><table:table-cell office:value-type=\"percentage\" office:value=\"0.3\"/></table:table-row></table:table>"
        + "</chart:chart></office:chart></office:body>";

    private const string Meta =
        "<office:meta><dc:title>Fuzz seed</dc:title><dc:creator>Egap</dc:creator><meta:creation-date>2026-11-30T10:00:00</meta:creation-date>"
        + "<meta:keyword>seed</meta:keyword><meta:user-defined meta:name=\"Seed\">yes</meta:user-defined></office:meta>";

    /// <summary>Writes the seeds to <c>odp</c> under <paramref name="folder"/>.</summary>
    public static void Write(string folder, string password)
    {
        string odp = Path.Combine(folder, "odp");
        Directory.CreateDirectory(odp);
        byte[] features = Package(MediaType, CompressionLevel.Optimal);
        File.WriteAllBytes(Path.Combine(odp, "own-features.odp"), features);
        File.WriteAllBytes(Path.Combine(odp, "own-features-stored.odp"), Package(MediaType, CompressionLevel.NoCompression));
        File.WriteAllBytes(Path.Combine(odp, "own-template-stored.otp"), Package(MediaType + "-template", CompressionLevel.NoCompression));
        File.WriteAllBytes(Path.Combine(odp, "own-features.fodp"), Encoding.UTF8.GetBytes(Flat()));
        using MemoryStream encrypted = new();
        OdfEncryption.Encrypt(features, password, OdfEncryptionMethod.AesCbc, encrypted);
        File.WriteAllBytes(Path.Combine(odp, "own-encrypted.odp"), encrypted.ToArray());

        // Hostile geometry, once a finding each: a text area whose formula does not parse, a formula of many minus signs, and
        // an arc whose angle no loop brings into one turn.
        File.WriteAllBytes(Path.Combine(odp, "own-hostile-text-area.odp"), Package(MediaType, CompressionLevel.NoCompression, Hostile(
            "draw:enhanced-path=\"M 0 0 L 21600 21600 N\" draw:text-areas=\"foo ?bad ?f0 0\"><draw:equation draw:name=\"f0\" draw:formula=\"1+\"/></draw:enhanced-geometry>")));
        File.WriteAllBytes(Path.Combine(odp, "own-hostile-signs.odp"), Package(MediaType, CompressionLevel.Optimal, Hostile(
            $"draw:enhanced-path=\"M ?f0 0 L 21600 21600 N\"><draw:equation draw:name=\"f0\" draw:formula=\"{new string('-', 200_000)}1\"/></draw:enhanced-geometry>")));
        File.WriteAllBytes(Path.Combine(odp, "own-hostile-arc.odp"), Package(MediaType, CompressionLevel.NoCompression, Hostile(
            "draw:enhanced-path=\"T 0 0 10 10 1e300 0 T 0 0 10 10 1e15 0 Z N\"/>")));

        // A table of one wide row over many empty ones, which pads to millions of cells.
        File.WriteAllBytes(Path.Combine(odp, "own-hostile-table.odp"), Package(MediaType, CompressionLevel.Optimal,
            "<draw:page draw:name=\"page1\" draw:master-page-name=\"Office\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><table:table><table:table-row>"
            + string.Concat(Enumerable.Repeat("<table:table-cell/>", 2000)) + "</table:table-row>"
            + string.Concat(Enumerable.Repeat("<table:table-row/>", 2000)) + "</table:table></draw:frame></draw:page>"));
    }

    private static string Flat() =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><office:document {Ns} office:mimetype=\"{MediaType}\">{Meta}"
        + Styles.Replace("<office:automatic-styles>", "<office:automatic-styles>" + Automatic["<office:automatic-styles>".Length..^"</office:automatic-styles>".Length], StringComparison.Ordinal)
        + $"<office:body><office:presentation>{Pages.Replace("Pictures/dot.png", "missing.png", StringComparison.Ordinal)}</office:presentation></office:body></office:document>";

    /// <summary>A page holding one custom shape whose enhanced geometry ends with <paramref name="geometry"/> (its attributes and children).</summary>
    private static string Hostile(string geometry) =>
        "<draw:page draw:name=\"page1\" draw:master-page-name=\"Office\"><draw:custom-shape svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"1in\">"
        + "<text:p>Hostile</text:p><draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" " + geometry + "</draw:custom-shape></draw:page>";

    private static byte[] Package(string mediaType, CompressionLevel level, string pages = Pages)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data, CompressionLevel at)
            {
                using Stream entry = zip.CreateEntry(name, at).Open();
                entry.Write(data);
            }

            void Text(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text), level);

            Add("mimetype", Encoding.ASCII.GetBytes(mediaType), CompressionLevel.NoCompression);
            Text("content.xml", $"<office:document-content {Ns}>{Automatic}<office:body><office:presentation>{pages}</office:presentation></office:body></office:document-content>");
            Text("styles.xml", $"<office:document-styles {Ns}>{Styles}</office:document-styles>");
            Text("meta.xml", $"<office:document-meta {Ns}>{Meta}</office:document-meta>");
            Text("settings.xml", $"<office:document-settings {Ns}/>");
            Text("Object 1/content.xml", $"<office:document-content {Ns}>{ChartContent}</office:document-content>");
            Text("Object 2/content.xml", $"<office:document-content {Ns}>{PieContent}</office:document-content>");
            Add("Pictures/dot.png", Convert.FromBase64String(Png), level);
            Add("ObjectReplacements/Object 1", Convert.FromBase64String(Png), level);
            Text("META-INF/manifest.xml",
                "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">"
                + $"<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"{mediaType}\"/>"
                + "<manifest:file-entry manifest:full-path=\"content.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"styles.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"meta.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"settings.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"Object 1/\" manifest:media-type=\"application/vnd.oasis.opendocument.chart\"/>"
                + "<manifest:file-entry manifest:full-path=\"Object 1/content.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"Object 2/\" manifest:media-type=\"application/vnd.oasis.opendocument.chart\"/>"
                + "<manifest:file-entry manifest:full-path=\"Object 2/content.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"Pictures/dot.png\" manifest:media-type=\"image/png\"/>"
                + "</manifest:manifest>");
        }

        return stream.ToArray();
    }
}
