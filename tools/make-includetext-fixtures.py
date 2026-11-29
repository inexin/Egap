"""Writes the INCLUDETEXT field fixtures in tests/files/fields from scratch.

includetext.docx includes the documents in tests/files/fields/include, by paths relative to tests/files/fields;
includetext-loop.docx includes a document that includes a document that includes the first again. Each field's stored
result is the text Word's documented rules give, so the tests compare Egap with these until
tools/update-field-fixtures.ps1 has saved Word's own results next to them as <name>.word.docx.

    python tools/make-includetext-fixtures.py
"""

import os
import zipfile
from xml.sax.saxutils import escape

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tests", "files", "fields")
INCLUDE = os.path.join(ROOT, "include")

W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
BOOKMARK_MISSING = "Error! Bookmark not defined."

CONTENT_TYPES = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Default Extension="xml" ContentType="application/xml"/>
<Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
<Override PartName="/word/settings.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"/>
<Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>
</Types>"""

RELS = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
</Relationships>"""

DOCUMENT_RELS = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings" Target="settings.xml"/>
<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
</Relationships>"""

SETTINGS = (f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<w:settings xmlns:w="{W}">'
            '<w:decimalSymbol w:val="."/><w:listSeparator w:val=","/></w:settings>')


def styles(extra=""):
    return (f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<w:styles xmlns:w="{W}">'
            '<w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>'
            '<w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/>'
            '<w:pPr><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:b/><w:sz w:val="32"/></w:rPr></w:style>'
            + extra + '</w:styles>')


NOTE_STYLE = ('<w:style w:type="paragraph" w:customStyle="1" w:styleId="IncludedNote"><w:name w:val="Included Note"/>'
              '<w:basedOn w:val="Normal"/><w:rPr><w:i/><w:color w:val="1F4E79"/></w:rPr></w:style>')


def core(title):
    return ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<cp:coreProperties '
            'xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" '
            f'xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{escape(title)}</dc:title></cp:coreProperties>')


def run(text):
    return f'<w:r><w:t xml:space="preserve">{escape(text)}</w:t></w:r>'


def ppr(style):
    return f'<w:pPr><w:pStyle w:val="{style}"/></w:pPr>' if style else ""


def field_paragraphs(code, result_paragraphs, before="", style=None):
    """Paragraphs holding one field whose stored result runs over result_paragraphs (a list of texts)."""
    parts = result_paragraphs or [""]
    xml = (f'<w:p>{ppr(style)}{run(before) if before else ""}<w:r><w:fldChar w:fldCharType="begin"/></w:r>'
           f'<w:r><w:instrText xml:space="preserve">{escape(code)}</w:instrText></w:r>'
           f'<w:r><w:fldChar w:fldCharType="separate"/></w:r>{run(parts[0])}')
    for text in parts[1:]:
        xml += f'</w:p><w:p>{run(text)}'
    return xml + '<w:r><w:fldChar w:fldCharType="end"/></w:r></w:p>'


def paragraph(text, style=None, bookmark=None):
    inner = run(text)
    if bookmark:
        inner = f'<w:bookmarkStart w:id="1" w:name="{bookmark}"/>{inner}<w:bookmarkEnd w:id="1"/>'
    return f'<w:p>{ppr(style)}{inner}</w:p>'


def write(path, body, title, extra_styles=""):
    document = (f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<w:document xmlns:w="{W}"><w:body>{body}'
                '<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134" '
                'w:header="567" w:footer="567" w:gutter="0"/></w:sectPr></w:body></w:document>')
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as package:
        for entry, data in (("[Content_Types].xml", CONTENT_TYPES), ("_rels/.rels", RELS), ("word/_rels/document.xml.rels", DOCUMENT_RELS),
                            ("word/document.xml", document), ("word/settings.xml", SETTINGS), ("word/styles.xml", styles(extra_styles)),
                            ("docProps/core.xml", core(title))):
            info = zipfile.ZipInfo(entry, date_time=(2026, 11, 28, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            package.writestr(info, data)
    print(path)


def main():
    # The included documents.
    plain = (paragraph("Included heading", "Heading1") + paragraph("The part a bookmark marks.", "IncludedNote", bookmark="Part")
             + paragraph("The last included line."))
    write(os.path.join(INCLUDE, "plain.docx"), plain, "Plain title", NOTE_STYLE)
    nested = field_paragraphs('INCLUDETEXT "include/plain.docx" Part', ["The part a bookmark marks."], before="Outer before ") \
        .replace("</w:p>", run(" outer after") + "</w:p>", 1)
    write(os.path.join(INCLUDE, "nested.docx"), nested, "Nested title")
    fields = field_paragraphs("TITLE", ["Fields title"], before="Title here: ")
    write(os.path.join(INCLUDE, "fields.docx"), fields, "Fields title")
    loop_a = field_paragraphs('INCLUDETEXT "include/loop-b.docx"', ["B"], before="A ")
    write(os.path.join(INCLUDE, "loop-a.docx"), loop_a, "Loop A")
    loop_b = field_paragraphs('INCLUDETEXT "include/loop-a.docx"', ["A"], before="B ")
    write(os.path.join(INCLUDE, "loop-b.docx"), loop_b, "Loop B")

    # The including documents: a label paragraph, then the field in a paragraph of its own.
    whole = ["Included heading", "The part a bookmark marks.", "The last included line."]
    lines = [
        ("Whole document", 'INCLUDETEXT "include/plain.docx"', whole),
        ("Bookmark", 'INCLUDETEXT "include/plain.docx" Part', ["The part a bookmark marks."]),
        ("Nested", 'INCLUDETEXT "include/nested.docx"', ["Outer before The part a bookmark marks. outer after"]),
        ("Fields updated here", 'INCLUDETEXT "include/fields.docx"', ["Title here: Main title"]),
        ("Fields kept", r'INCLUDETEXT "include/fields.docx" \!', ["Title here: Fields title"]),
        ("Missing bookmark", 'INCLUDETEXT "include/plain.docx" Nowhere', [BOOKMARK_MISSING]),
        ("Switches kept", r'INCLUDETEXT "include/plain.docx" Part \c MSWord8 \* MERGEFORMAT', ["The part a bookmark marks."]),
    ]
    body = "".join(paragraph(label + ":") + field_paragraphs(code, result) for label, code, result in lines)
    write(os.path.join(ROOT, "includetext.docx"), body, "Main title")
    loop = paragraph("Loop:") + field_paragraphs('INCLUDETEXT "include/loop-a.docx"', [" ".join("AB"[i % 2] for i in range(21))])
    write(os.path.join(ROOT, "includetext-loop.docx"), loop, "Loop title")


if __name__ == "__main__":
    main()
