namespace Egap.Pdf;

/// <summary>What kind of repair a <see cref="PdfWarning"/> records.</summary>
public enum PdfWarningCode
{
    /// <summary>A number was malformed (such as <c>--5</c>, <c>1.2.3</c> or <c>4-2</c>) and was read the way other readers do.</summary>
    MalformedNumber = 1,

    /// <summary>An integer was too large for 64 bits and was read as a real number.</summary>
    NumberOutOfRange,

    /// <summary>A name had a <c>#</c> not followed by two hex digits; the <c>#</c> was kept as is.</summary>
    MalformedName,

    /// <summary>A literal string ran to the end of the data without its closing parenthesis.</summary>
    UnterminatedString,

    /// <summary>A hex string held a character that is not a hex digit or white space, or had no closing <c>&gt;</c>.</summary>
    MalformedHexString,

    /// <summary>A stray delimiter (<c>)</c> or a single <c>&gt;</c>) was skipped.</summary>
    UnexpectedDelimiter,

    /// <summary>Two tokens were run together with no white space or delimiter between them.</summary>
    MissingSeparator,

    /// <summary>The file had so many warnings that the rest were dropped.</summary>
    TooManyWarnings,

    /// <summary>A token that cannot appear where it was found, such as an unknown keyword or a stray <c>]</c>, was skipped.</summary>
    UnexpectedToken,

    /// <summary>An array or dictionary was not closed; it was closed where the object ended.</summary>
    UnterminatedObject,

    /// <summary>A dictionary key was not a name, or a key had no value; the entry was dropped.</summary>
    MalformedDictionary,

    /// <summary>A dictionary had the same key twice; the last value was kept.</summary>
    DuplicateKey,

    /// <summary>A reference had an object number below 1 or a generation above 65,535; it was read as null.</summary>
    InvalidReference,

    /// <summary>An indirect object had no <c>endobj</c>.</summary>
    MissingEndobj,

    /// <summary>The <c>stream</c> keyword was not followed by a line feed or carriage return and line feed.</summary>
    MalformedStreamKeyword,

    /// <summary>A stream's <c>/Length</c> was missing or wrong; its data was found by searching for <c>endstream</c>.</summary>
    WrongStreamLength,

    /// <summary>A stream had no <c>endstream</c>; its data was taken to run to <c>endobj</c> or the end of the file.</summary>
    MissingEndstream,

    /// <summary>A stream's encoded data was damaged; what decoded before the damage was kept.</summary>
    DamagedFilterData,

    /// <summary>A filter's <c>/DecodeParms</c> held values out of range; the filter ran with its defaults or without a predictor.</summary>
    MalformedFilterParameters,

    /// <summary>A cross-reference table or stream was malformed (wrong counts, bad entries, numbering off by one); it was read as far as it made sense.</summary>
    MalformedXref,

    /// <summary>A <c>/Prev</c> or <c>/XRefStm</c> pointed nowhere useful or back into the chain; older sections were not read.</summary>
    BrokenXrefChain,

    /// <summary>An object stream's header or offsets were malformed; the objects that could be found were kept.</summary>
    MalformedObjectStream,

    /// <summary>
    /// An object was not where the cross-reference said, or had another number or generation, or could not be loaded; the
    /// reference was read as null.
    /// </summary>
    MissingObject,

    /// <summary>The file has no <c>%PDF-n.n</c> header in its first kilobyte; version 1.7 was assumed.</summary>
    MissingHeader,

    /// <summary>
    /// The header was not at the start of the file, and the file's offsets count from the header; they were read that way.
    /// </summary>
    ShiftedOffsets,

    /// <summary>The cross-reference could not be used, or named no catalog; it was rebuilt by scanning the file for objects.</summary>
    XrefRebuilt,

    /// <summary>An object was not at the offset the cross-reference gave; it was found nearby or by scanning the file.</summary>
    ObjectRelocated,

    /// <summary>Encrypted data or the encryption dictionary was malformed; it was read as far as it made sense.</summary>
    MalformedEncryption,

    /// <summary>
    /// A name tree or number tree was malformed (its nodes loop, its limits or entries are missing, wrong or out of order);
    /// it was read as far as it made sense, and rebuilt from its entries when edited.
    /// </summary>
    MalformedTree,

    /// <summary>
    /// The page tree was malformed (kids that are not dictionaries or loop back, a wrong <c>/Type</c>, <c>/Parent</c> or
    /// <c>/Count</c>, or no tree at all); it was repaired in memory.
    /// </summary>
    MalformedPageTree,

    /// <summary>
    /// The outline was malformed (chains of items that loop or reach something that is not an item, or a wrong
    /// <c>/Parent</c>, <c>/Prev</c> or <c>/Last</c>); it was repaired in memory.
    /// </summary>
    MalformedOutline,

    /// <summary>
    /// An appearance stream was not drawn, such as for text the standard 14 fonts cannot show; the annotation or field keeps
    /// the appearance it had.
    /// </summary>
    AppearanceNotDrawn,

    /// <summary>
    /// Part of a source document was not brought along with imported pages, such as its structure tree (tagged PDF comes in
    /// 5.x) or its XFA form.
    /// </summary>
    NotImported,

    /// <summary>An imported form field was renamed with a suffix, since the document has a field of that name (Phase 2 Q5).</summary>
    FieldRenamed,

    /// <summary>
    /// A removed page's outline destinations, links or named destinations were cleaned up (Phase 2 Q7); the message gives the
    /// counts.
    /// </summary>
    PageReferencesRemoved,

    /// <summary>
    /// A content stream held something that is not an operation (stray delimiters, operands with no operator after them, an
    /// unclosed array, a stream that could not be decoded); it was skipped or closed and reading went on.
    /// </summary>
    MalformedContent,

    /// <summary>An operator had more or fewer operands than the spec gives it; the operation was kept as written.</summary>
    WrongOperandCount,

    /// <summary>
    /// An inline image's end (<c>EI</c>) could not be found where its length or filters put it; it was found by searching,
    /// or the image runs to the end of the content.
    /// </summary>
    MalformedInlineImage,

    /// <summary>
    /// A <see cref="PdfCanvas"/> call that PDF cannot express (a blur, noise, a Porter-Duff blend, a layer filter) was drawn
    /// into an image at the fallback resolution and placed instead (Phase 3 design Q14).
    /// </summary>
    RasterFallback,

    /// <summary>
    /// A font's embedded program could not be read as TrueType, OpenType, CFF or Type 1; the font's metrics and text still
    /// work, but not its outlines.
    /// </summary>
    FontProgramUnreadable,

    /// <summary>
    /// Text extraction found glyphs whose fonts say no Unicode text for them (no ToUnicode map, no glyph name the Adobe
    /// Glyph List knows); they were given private-use characters (Phase 3 design Q10).
    /// </summary>
    TextWithoutUnicode,

    /// <summary>
    /// A save or a new signature changes the document in a way an existing signature does not allow, or rewrites a signed
    /// file whole, so that signature no longer verifies (Phase 5 design Q7); in strict mode it throws instead, and
    /// <see cref="PdfSaveOptions.AllowInvalidatingSignatures"/> or <see cref="PdfSignOptions.AllowInvalidatingSignatures"/> lets it go ahead.
    /// </summary>
    SignatureInvalidated,

    /// <summary>
    /// A match of <see cref="PdfDocument.ReplaceText(string, string, PdfFindOptions?, PdfReplaceOptions?)"/> was left as it
    /// was: its font lacks a glyph the new text needs, or its text cannot be written in that font, and no fallback font was
    /// given; or the match is a marked-content span's replacement text (<c>/ActualText</c>), not glyphs.
    /// </summary>
    TextNotReplaced,

    /// <summary>
    /// Part of form data was not taken: FDF JavaScript, page templates or embedded FDF files, an encoding other than
    /// PDFDocEncoding, fields nested too deep, or more values than are read.
    /// </summary>
    FormDataIgnored,

    /// <summary>
    /// A map's coordinates were not written to the PDF: its coordinate reference system has no EPSG code or is one Egap
    /// cannot turn into latitude and longitude without a converter, or it has no transform from pixels to the map.
    /// </summary>
    GeoReferenceNotKept,

    /// <summary>
    /// An image page made for a map would have been larger than 14,400 units (200 inches), the largest page Acrobat opens;
    /// the image was placed at a higher resolution so the page fits.
    /// </summary>
    PageSizeReduced,

    /// <summary>
    /// A PostScript program stopped with an error, such as <c>undefined</c> or <c>typecheck</c>; the pages it finished before
    /// are kept. The message names the error and the command that raised it.
    /// </summary>
    PostScriptError,

    /// <summary>
    /// A PostScript program reached a limit of <see cref="PdfPostScriptOptions"/>, such as its step or memory budget, and was
    /// stopped; the pages it finished before are kept.
    /// </summary>
    PostScriptLimitReached,

    /// <summary>
    /// A PostScript program used something the PDF does not keep, such as a halftone screen, or an
    /// image's data is damaged; the pages are drawn without it.
    /// </summary>
    PostScriptFeatureIgnored,

    /// <summary>
    /// A PostScript program used a font it does not include and that is not one of the 35 standard PostScript fonts, and
    /// <see cref="PdfPostScriptOptions.FontResolver"/> gave none: a bundled font its name suggests was used instead. Text
    /// takes the bundled font's own widths, so it looks different and its spacing can differ too.
    /// </summary>
    PostScriptFontSubstituted,

    /// <summary>
    /// Part of an XPS document is broken or cannot be read, such as a missing page, a damaged picture or font, or markup
    /// that is not valid; it was left out and the rest was converted.
    /// </summary>
    XpsContentSkipped,

    /// <summary>
    /// An XPS document uses something the PDF does not keep, such as a digital signature, or something this version draws
    /// only approximately; the message says which.
    /// </summary>
    XpsFeatureIgnored,
}
