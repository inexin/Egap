"""Stage B test documents for Word 4.0 / 5.1a for the Macintosh, as Mac RTF (ASCII only, \\mac charset).

Every text says what the document is set up to be, so a screenshot is self-explaining. Run: python gen_stage_b.py
It writes the *.rtf files here. The files Word made from them are the w4-*.bin and w51-*.bin beside this folder.
"""
import os

OUT = os.path.dirname(os.path.abspath(__file__))
os.makedirs(OUT, exist_ok=True)

HEAD = (r"{\rtf1\mac\deff2"
        r"{\fonttbl{\f2\froman New York;}{\f20\froman Times;}{\f3\fswiss Geneva;}}"
        r"{\colortbl;\red0\green0\blue0;}"
        r"{\stylesheet{\f2\fs24 \snext0 Normal;}}"
        "\n")
P = r"\pard\plain\f2\fs24 "          # a plain paragraph
SMALL = r"\pard\plain\f2\fs20 "

def para(text, pre=P):
    return pre + text + r"\par" + "\n"

def filler(n, tag="Body"):
    """n short lines of body text, so that columns and pages have something to flow."""
    return ''.join(para(f"{tag} line {i}: the quick brown fox jumps over the lazy dog.") for i in range(1, n + 1))

def doc(name, body, docfmt=""):
    with open(os.path.join(OUT, name + ".rtf"), "w", newline="\n", encoding="ascii") as f:
        f.write(HEAD + docfmt + "\n" + body + "}\n")

LETTER = r"\paperw12240\paperh15840"
M_DEF = r"\margl1800\margr1800\margt1440\margb1440"

# --- 1. page setup -----------------------------------------------------------------------------------------------
doc("m-margins",
    r"\sectd" + "\n" + para("Margins: Letter, left 1.5in, right 1.25in, top 0.75in, bottom 1in.") + filler(6),
    LETTER + r"\margl2160\margr1800\margt1080\margb1440")

doc("m-a4",
    r"\sectd" + "\n" + para("A4 (11906 x 16838 twips), all margins 1in, gutter 0.5in.") + filler(6),
    r"\paperw11906\paperh16838\margl1440\margr1440\margt1440\margb1440\gutter720")

doc("m-landscape",
    r"\sectd" + "\n" + para("Landscape Letter: paper 15840 wide, 12240 high, margins 1in.") + filler(4),
    r"\paperw15840\paperh12240\landscape\margl1440\margr1440\margt1440\margb1440")

# --- 2. headers and footers ----------------------------------------------------------------------------------------
doc("h-header-footer",
    r"\sectd" + "\n"
    + r"{\header\pard\plain\f2\fs24 HEADER-ALL\par}" + "\n"
    + r"{\footer\pard\plain\f2\fs24 FOOTER-ALL page {\chpgn}\par}" + "\n"
    + para("Page one. Header text on every page; footer has the page number.") + r"\page" + "\n"
    + para("Page two.") + r"\page" + "\n" + para("Page three."),
    LETTER + M_DEF)

doc("h-first-page",
    r"\sectd\titlepg" + "\n"
    + r"{\headerf\pard\plain\f2\fs24 HEADER-FIRST\par}" + "\n"
    + r"{\footerf\pard\plain\f2\fs24 FOOTER-FIRST\par}" + "\n"
    + r"{\header\pard\plain\f2\fs24 HEADER-REST\par}" + "\n"
    + r"{\footer\pard\plain\f2\fs24 FOOTER-REST page {\chpgn}\par}" + "\n"
    + para("Page one: Different First Page is on.") + r"\page" + "\n" + para("Page two."),
    LETTER + M_DEF)

doc("h-facing",
    r"\sectd" + "\n"
    + r"{\headerl\pard\plain\f2\fs24 HEADER-EVEN (left page)\par}" + "\n"
    + r"{\headerr\pard\plain\f2\fs24\qr HEADER-ODD (right page)\par}" + "\n"
    + r"{\footerl\pard\plain\f2\fs24 FOOTER-EVEN page {\chpgn}\par}" + "\n"
    + r"{\footerr\pard\plain\f2\fs24\qr FOOTER-ODD page {\chpgn}\par}" + "\n"
    + para("Page one (odd): Facing Pages is on.") + r"\page" + "\n" + para("Page two (even).") + r"\page" + "\n"
    + para("Page three (odd).") + r"\page" + "\n" + para("Page four (even)."),
    LETTER + M_DEF + r"\facingp")

doc("h-date",
    r"\sectd" + "\n"
    + r"{\header\pard\plain\f2\fs24 DATE {\chdate} TIME {\chtime} PAGE {\chpgn}\par}" + "\n"
    + para("Header holds a date field, a time field and a page number."),
    LETTER + M_DEF)

# --- 3. automatic page numbers -------------------------------------------------------------------------------------
doc("p-autonum",
    r"\sectd\pgnx6390\pgny14760" + "\n"
    + para("Automatic page number at 4.44in from the left, 10.25in from the top; no header or footer.") + r"\page" + "\n"
    + para("Page two."),
    LETTER + M_DEF)

doc("p-numfmt",
    r"\sectd\pgnx6390\pgny14760\pgnrestart\pgnstarts5\pgnlcrm" + "\n"
    + r"{\footer\pard\plain\f2\fs24 FOOTER page {\chpgn}\par}" + "\n"
    + para("Page numbers restart at 5, lower-case roman; both the automatic number and the footer's.") + r"\page" + "\n"
    + para("Second page (should be vi).") + r"\sect\sectd\sbkpage\pgncont\pgndec" + "\n"
    + para("Section 2: arabic, continues the numbering."),
    LETTER + M_DEF)

# --- 4. sections ---------------------------------------------------------------------------------------------------
doc("s-breaks",
    r"\sectd\sbknone" + "\n" + para("SECTION 1 (first section, type No Break).") + filler(2, "S1")
    + r"\sect\sectd\sbkpage" + "\n" + para("SECTION 2: starts a New Page.") + filler(2, "S2")
    + r"\sect\sectd\sbknone" + "\n" + para("SECTION 3: No Break (continuous), follows section 2 on the same page.") + filler(2, "S3")
    + r"\sect\sectd\sbkcol" + "\n" + para("SECTION 4: New Column (one column page, so see where it goes).") + filler(2, "S4"),
    LETTER + M_DEF)

doc("s-breaks-oddeven",
    r"\sectd\sbkpage" + "\n" + para("SECTION 1 on page 1 (type New Page).")
    + r"\sect\sectd\sbkodd" + "\n" + para("SECTION 2: Odd Page; should be on page 3.")
    + r"\sect\sectd\sbkeven" + "\n" + para("SECTION 3: Even Page; should be on page 4.")
    + r"\sect\sectd" + "\n" + para("SECTION 4: no type given (Word's default)."),
    LETTER + M_DEF)

doc("s-columns",
    r"\sectd\sbknone" + "\n" + para("ONE COLUMN section, then two columns with a rule, then three.")
    + r"\sect\sectd\sbknone\cols2\colsx360\linebetween" + "\n" + para("TWO COLUMNS, spacing 0.25in, line between.") + filler(14, "C2")
    + r"\sect\sectd\sbknone\cols3\colsx720" + "\n" + para("THREE COLUMNS, spacing 0.5in.") + filler(14, "C3"),
    LETTER + M_DEF)

doc("s-margins",
    r"\sectd\sbkpage" + "\n" + para("SECTION 1: Letter portrait, margins 1.25in sides, 1in top and bottom (document defaults).")
    + r"\sect\sectd\sbkpage\lndscpsxn\pgwsxn15840\pghsxn12240\marglsxn720\margrsxn720\margtsxn1080\margbsxn1080\headery360\footery360" + "\n"
    + para("SECTION 2: its own page: landscape 15840 x 12240, margins 0.5in sides, 0.75in top/bottom, header/footer 0.25in from edge.")
    + r"\sect\sectd\sbkpage\pgwsxn11906\pghsxn16838\marglsxn2880\margrsxn1440\margtsxn1440\margbsxn1440" + "\n"
    + para("SECTION 3: A4, left margin 2in, right 1in."),
    LETTER + M_DEF)

# --- 5. paragraphs -------------------------------------------------------------------------------------------------
doc("t-tabs",
    r"\sectd" + "\n"
    + para("Tab stops: left 1in, centre 3in, right 5in, decimal 6in with a dot leader.")
    + r"\pard\plain\f2\fs24\tx1440\tqc\tx4320\tqr\tx7200\tldot\tqdec\tx8640 L\tab C\tab R\tab 1234.56\par" + "\n"
    + r"\pard\plain\f2\fs24\tx1440\tqc\tx4320\tqr\tx7200\tldot\tqdec\tx8640 aa\tab bb\tab cc\tab 7.5\par" + "\n"
    + para("Leaders: line below uses hyphen, dot, underscore leaders to a right tab at 5in.")
    + r"\pard\plain\f2\fs24\tlhyph\tqr\tx7200 hyphen\tab 1\par" + "\n"
    + r"\pard\plain\f2\fs24\tldot\tqr\tx7200 dot\tab 2\par" + "\n"
    + r"\pard\plain\f2\fs24\tlul\tqr\tx7200 underscore\tab 3\par" + "\n",
    LETTER + M_DEF)

doc("b-spacing-borders",
    r"\sectd" + "\n"
    + r"\pard\plain\f2\fs24\sl240\slmult1 LINE SPACING single: two lines of text\line second line of the same paragraph.\par" + "\n"
    + r"\pard\plain\f2\fs24\sl480\slmult1 LINE SPACING double: two lines\line second line.\par" + "\n"
    + r"\pard\plain\f2\fs24\sl-480\slmult0 LINE SPACING exactly 24pt: two lines\line second line.\par" + "\n"
    + r"\pard\plain\f2\fs24\sl480\slmult0 LINE SPACING at least 24pt: two lines\line second line.\par" + "\n"
    + r"\pard\plain\f2\fs24\sl360\slmult1 LINE SPACING 1.5 lines: two lines\line second line.\par" + "\n"
    + r"\pard\plain\f2\fs24\box\brdrs\brdrw20\brsp60 BORDER box, single, 1pt.\par" + "\n"
    + r"\pard\plain\f2\fs24\brdrt\brdrs\brdrw15\brdrb\brdrdb\brdrw15 BORDER top single, bottom double.\par" + "\n"
    + r"\pard\plain\f2\fs24\brdrl\brdrth\brdrw30 BORDER left thick.\par" + "\n"
    + r"\pard\plain\f2\fs24\box\brdrs\brdrw15\shading2000 BORDER box with 20% shading.\par" + "\n",
    LETTER + M_DEF)

doc("c-strike-raised",
    r"\sectd" + "\n"
    + para(r"Strike: {\strike struck through} normal.")
    + para(r"Super: x{\super 2} and sub: H{\sub 2}O (Word's own raise and lower).")
    + para(r"Raised 6pt: A{\up12 raised} Lowered 4pt: B{\dn8 lowered} (\up12 and \dn8 are in half points).")
    + para(r"Expanded 3pt: {\expnd12\expndtw60 e x p a n d e d} Condensed 1.5pt: {\expnd-6\expndtw-30 condensed}.")
    + para(r"Double strike? {\striked1 double}. Normal."),
    LETTER + M_DEF)

doc("n-footnotes",
    r"\sectd" + "\n"
    + para(r"Footnote one{\chftn{\footnote \pard\plain\f2\fs20 {\chftn} First note.}} and two{\chftn{\footnote \pard\plain\f2\fs20 {\chftn} Second note.}}.")
    + filler(3),
    LETTER + M_DEF + r"\ftnbj\ftnstart3\ftnnar\ftnrstpg")

print(sorted(os.listdir(OUT)))
