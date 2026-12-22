# What Word should show for each stage B test document

All pages Letter portrait with 1.25in side margins and 1in top and bottom unless a line says otherwise. Word 4.0 and 5.1a
should agree; where they do not, that is itself a finding. Every document's text says what it is set up to be.
Where Word's own dialogs differ from the RTF (it may round, or ignore a control), the dialog is the truth: write what the dialog
shows in the notes file. Dialogs: **Format > Document** (margins, gutter, facing pages, footnote options, default tab stops),
**Format > Section** (section start, columns, title page, page numbers, header/footer distances, line numbers),
**File > Page Setup** (paper and orientation), **Format > Paragraph** and **Format > Tabs** for the paragraph documents.

| File | What Word should show |
| ---- | --------------------- |
| m-margins | Document: left 1.5in, right 1.25in, top 0.75in, bottom 1in. Paper Letter. One page. |
| m-a4 | Paper A4 (8.27 x 11.69in; if the printer offers no A4, note what it shows). Margins 1in all round, gutter 0.5in. |
| m-landscape | Landscape; paper 11 x 8.5in; margins 1in all round. Print Preview shows a wide page. |
| h-header-footer | 3 pages. Every page: header HEADER-ALL; footer "FOOTER-ALL page N" with N = 1, 2, 3. |
| h-first-page | Section has Title Page on. Page 1: HEADER-FIRST and FOOTER-FIRST. Page 2: HEADER-REST and "FOOTER-REST page 2". |
| h-facing | Document: Facing Pages on. 4 pages. Odd pages (1, 3): HEADER-ODD right-aligned and "FOOTER-ODD page N" right-aligned. Even pages (2, 4): HEADER-EVEN and "FOOTER-EVEN page N" at the left. |
| h-date | Header has "DATE <today> TIME <now> PAGE 1" where DATE and TIME are Word's date and time fields (look at what Word inserts; with Show Field Codes if it can). |
| p-autonum | Section > Page Numbers: Auto on, from top 10.25in, from left 4.44in. Page 1 and 2 each show their number at the bottom, 4.44in from the left edge. No header or footer text. If Word shows no auto number setting, say so. |
| p-numfmt | Section 1: page numbers restart at 5, lower-case roman. Page 1 footer "FOOTER page v", automatic number v; page 2 shows vi. Section 2 (new page, page 3): arabic, continuing: "FOOTER page 7"? (restart/format of section 2: write what Word shows; the RTF asks for decimal, continued). |
| s-breaks | 4 sections. S1 first section type No Break. S2 New Page: begins page 2. S3 No Break: continues on page 2 under S2. S4 New Column: the page has one column, so see what Word does (start of page 3?). Format > Section shows each section's start type. |
| s-breaks-oddeven | S1 page 1 (New Page). S2 Odd Page: page 3. S3 Even Page: page 4. S4 no type given: Word's default (New Page?) page 5. Print Preview shows page numbers 1, 3, 4, 5 with blank pages between if Word makes them. |
| s-columns | Section 1 one column; section 2 two columns, 0.25in apart, line between, No Break (same page); section 3 three columns, 0.5in apart, No Break. The section break after the 2-column text balances the columns. |
| s-margins | 3 sections, each on its own page. S1: Letter portrait, margins as the document. S2: landscape 11 x 8.5in, margins 0.5in left and right, 0.75in top and bottom, header and footer 0.25in from the edge. S3: A4, left 2in, right 1in. This settles whether a section's page size and margins are stored in the section. If Word shows S2 and S3 with S1's page, say so: Word 4 and 5 may keep page size per document only. |
| t-tabs | Tab ruler: left 1in, centre 3in, right 5in, decimal 6in with dot leader (the RTF's leader applies to the stop it precedes). Line "L C R 1234.56" aligned accordingly; line "aa bb cc 7.5" decimal-aligned at 6in. Leader lines: hyphen, dot, underscore leaders to a right tab at 5in, numbers 1, 2, 3 at the right. |
| b-spacing-borders | Line spacing: Single, Double, Exactly 24pt, At Least 24pt, 1.5 lines (Format > Paragraph: Line Spacing shows Auto/Exactly/At Least and a value). Borders: a box (single 1pt), top single and bottom double, thick left, a box with 20% shading. |
| c-strike-raised | Strike-through on "struck through"; superscript 2 and subscript 2 (Format > Character: Superscript / Subscript); raised 6pt and lowered 4pt (Format > Character Position: Raise/Lower in points); expanded 3pt and condensed 1.5pt (Spacing); "double" strike may be ignored. Write the Character dialog's numbers. |
| n-footnotes | Two footnotes numbered 3 and 4 (start at 3), arabic, restart each page, at the bottom of the page. Format > Document shows the footnote options (position, start number, restart). If Word ignores them, say so. |
