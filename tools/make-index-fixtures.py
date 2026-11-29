"""Writes the INDEX and XE field fixtures in tests/files/fields from scratch.

index.docx has XE fields on four pages (explicit page breaks, so the pages do not depend on fonts) and, on a page after
them, one INDEX field per switch set. index-columns.docx has an INDEX field with \\c "2" alone in a section of its own.
The stored results are placeholders; the tests compare Egap with Word once tools/update-field-fixtures.ps1 has saved
Word's results next to them as <name>.word.docx.

    python tools/make-index-fixtures.py
"""

import os
import zipfile
from xml.sax.saxutils import escape

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tests", "files", "fields")
W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
B = chr(92)

CONTENT_TYPES = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Default Extension="xml" ContentType="application/xml"/>
<Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
<Override PartName="/word/settings.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"/>
<Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
</Types>"""

RELS = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
</Relationships>"""

DOCUMENT_RELS = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings" Target="settings.xml"/>
<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
</Relationships>"""

SETTINGS = (f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<w:settings xmlns:w="{W}">'
            '<w:decimalSymbol w:val="."/><w:listSeparator w:val=","/></w:settings>')

STYLES = (f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<w:styles xmlns:w="{W}">'
          '<w:docDefaults><w:rPrDefault><w:rPr><w:lang w:val="en-US"/></w:rPr></w:rPrDefault></w:docDefaults>'
          '<w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style></w:styles>')

SECTION = ('<w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134" '
           'w:header="567" w:footer="567" w:gutter="0"/>')

PLACEHOLDER = "Index not updated."


def run(text):
    return f'<w:r><w:t xml:space="preserve">{escape(text)}</w:t></w:r>'


def field(code, result=""):
    """One field's runs; an XE field has no result."""
    xml = (f'<w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText xml:space="preserve"> {escape(code)} </w:instrText></w:r>'
           '<w:r><w:fldChar w:fldCharType="separate"/></w:r>')
    return xml + (run(result) if result else "") + '<w:r><w:fldChar w:fldCharType="end"/></w:r>'


def xe(text, switches=""):
    return field(f'XE "{text}"' + (" " + switches if switches else ""))


def paragraph(inner):
    return f'<w:p>{inner}</w:p>'


def page_break():
    return '<w:p><w:r><w:br w:type="page"/></w:r></w:p>'


def write(name, body, last_section=SECTION):
    document = (f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<w:document xmlns:w="{W}"><w:body>{body}'
                f'<w:sectPr>{last_section}</w:sectPr></w:body></w:document>')
    path = os.path.join(ROOT, name)
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as package:
        for entry, data in (("[Content_Types].xml", CONTENT_TYPES), ("_rels/.rels", RELS), ("word/_rels/document.xml.rels", DOCUMENT_RELS),
                            ("word/document.xml", document), ("word/settings.xml", SETTINGS), ("word/styles.xml", STYLES)):
            info = zipfile.ZipInfo(entry, date_time=(2026, 11, 29, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            package.writestr(info, data)
    print(path)


def entries():
    """Four pages of text with XE fields; a SEQ Chapter field starts pages 1 and 3."""
    pages = [
        # Page 1, chapter 1.
        [run("Chapter ") + field("SEQ Chapter", "1"),
         run("Apples grow on trees.") + xe("Apple") + xe("Fruit:Apple"),
         run("Bananas are long.") + xe("Banana", B + "b") + xe("Fruit:Banana"),
         run("The 2024 report.") + xe("2024 report"),
         run("Cherries.") + xe("Cherry", B + 't "See Fruit"') + xe("Cherry", B + 't "Stone fruit"'),
         run("Eels.") + xe("Ærfugl") + xe("eel")],
        # Page 2.
        [run("Apple sauce.") + xe("Apple", B + "i") + xe("apple pie"),
         run("Dates.") + xe("Date") + xe("Fruit:Date:Medjool"),
         f'<w:bookmarkStart w:id="1" w:name="Durians"/>' + run("Durians start here.") + xe("Durian", B + "r Durians"),
         run("Elderberries.") + xe("Elder", B + 'f "x"') + xe("Éclair"),
         run("Ratios.") + xe("Ratio" + B + ":Golden")],
        # Page 3, chapter 2.
        [run("Chapter ") + field("SEQ Chapter", "2"),
         run("Durians end here.") + '<w:bookmarkEnd w:id="1"/>',
         run("More apples.") + xe("Apple") + xe("Østers"),
         run("Figs.") + xe("Fig", B + 'y "Apple"') + xe("Grape:Red:Seedless"),
         f'<w:bookmarkStart w:id="2" w:name="Late"/>' + run("Late entries.") + xe("Kiwi") + xe("Lemon", B + "b " + B + "i")],
        # Page 4.
        [run("Kiwis again.") + xe("Kiwi") + xe("Ål") + '<w:bookmarkEnd w:id="2"/>',
         run("Mangoes.") + xe("Mango") + xe("Fruit:Mango")],
    ]
    body = ""
    for i, page in enumerate(pages):
        if i > 0:
            body += page_break()
        body += "".join(paragraph(p) for p in page)
    return body


def main():
    indexes = [
        ("Default", "INDEX"),
        ("Headings", B + 'h "A"'),
        ("Heading as a blank line", B + 'h " "'),
        ("Entry and list separators", B + 'e "; " ' + B + 'l " and "'),
        ("Range separator", B + 'g " to "'),
        ("Cross-reference separator", B + 'k " — "'),
        ("Letters a to e", B + 'p "a--e"'),
        ("Run-in", B + "r"),
        ("Chapter numbers", B + "s Chapter " + B + 'd "."'),
        ("Entry type x", B + 'f "x"'),
        ("Bookmark Late", B + "b Late"),
        ("Yomi", B + "y"),
        ("Norwegian sorting", B + 'z "1044"'),
        ("Tab before the pages", B + 'e "\t"'),
    ]
    body = entries() + page_break()
    for label, switches in indexes:
        code = "INDEX" if switches == "INDEX" else "INDEX " + switches
        body += paragraph(run(label + ":")) + paragraph(field(code, PLACEHOLDER))
    write("index.docx", body)

    # Columns: the index alone in a section of its own, as Word's Insert Index puts it.
    columns = entries() + f'<w:p><w:pPr><w:sectPr>{SECTION}</w:sectPr></w:pPr></w:p>'
    columns += paragraph(field("INDEX " + B + 'c "2" ' + B + 'h "A"', PLACEHOLDER))
    write("index-columns.docx", columns, '<w:type w:val="nextPage"/>' + SECTION)


if __name__ == "__main__":
    main()
