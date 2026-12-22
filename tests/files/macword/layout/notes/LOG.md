# macword-b run log

Done 2026-12-22 in a copy of SheepShaver (`a copy of the SheepShaver folder`, prefs line
`disk the work volume`), Mac OS 9 guest, work disk WORDB. The original disk
images in a folder on the host were not touched. Nothing installed or downloaded.

## Files per version

| Version | .bin | .txt | .png | check-out.py |
| --- | --- | --- | --- | --- |
| Word 5.1a (w51) | 17 + m-margins-fast | 17 + fastsave.txt | 121 | all `Word 5` (fe370023) |
| Word 4.0 (w4) | 17 + m-margins-fast | 17 + fastsave.txt | 120 | all `Word 4` (fe37001c) |

All 17 RTFs were opened (Interpret RTF: Yes), previewed, inspected and saved Normal into WORDB:out:w51 / out:w4. No skips.

## Setup and changes made in the guest

- Chooser: LaserWriter 300/LS selected (Print Preview was blank with no printer); this created a "LaserWriter 300"
  desktop printer.
- Word 5.1a, at first launch: "insert disk Install" -> Cancel; initialization-file warning -> OK; "locate Word Commands"
  -> Cancel. User name "Fixture". Preferences: Allow Fast Saves and Prompt for Summary Info unticked for step 3 (both were
  on by default); Allow Fast Saves turned back on for the Fast Save test.
- Word 4.0 started in Short Menus; Edit > Full Menus chosen. User name "Fixture". No auto-save or fast-save preference exists.
- Shut down with Finder Special > Shut Down; SheepShaver exited by itself (not killed).

## Screenshot naming

`<base>-pN.png` is Print Preview scrolled to page N. Both versions show two pages side by side, so -p1 shows pages 1-2,
-p2 pages 2-3 and so on (h-facing steps by spread: -p1, -p2, -p4). Dialog shots: -document, -section / -sectionN (cursor in
section N), -pagesetup, -paragraph[-kind], -tabs, -border-*, -character[-kind], plus -pagesizes and -header where useful.

## Paper sizes

Neither version can choose A4 with this driver. LaserWriter 300/LS Page Setup offers US Letter, US Legal, Executive,
#10 Envelope, Monarch Envelope and a Custom size of 8.27 x 11.69in (Word 4 shows 8.264 x 11.694in) taken from the RTF.
m-a4 keeps US Letter selected in Page Setup in both.

## Word oddities (same in both unless noted)

- m-landscape: laid out and previewed 11 x 8.5in, but Page Setup shows portrait.
- s-margins: page size and margins are per document only; S2's landscape and S3's A4 and margins are dropped.
- s-columns: no line between columns (`\linebetcol` lost); the last section's 3 columns are not balanced.
- p-numfmt: section 1 restarts at 1 (i), not 5 (v); section 2 continues arabic.
- p-autonum: the 4.44in horizontal position is shown as "From Right".
- c-strike-raised: plain `\super`/`\sub` lost (Normal); raised 6, lowered 4, expanded 3, condensed 1.5 and strike kept;
  no double strike.
- n-footnotes: start 3 and bottom of page kept; restart each page lost.
- t-tabs: the dot leader on the 6in decimal tab is not drawn.
- b-spacing-borders: Word 5.1a turns single/double/1.5 into At Least 12/24/18pt. Word 4 shows 12/24/18 pt, exactly 24 as
  -24 pt, at least 24 as 24 pt (same as double), and has no paragraph shading (the 20% shading is lost).
- Word 4's Tabs dialog never lists the paragraph's stops (the ruler shows them).

Each `<base>.txt` has the full numbers and its differences from EXPECTED.md.

## Fast Save

- **Word 5.1a:** fast-saves when Preferences > Allow Fast Saves is on, which is the default. m-margins-fast.bin: flags
  byte +$0A = $24 (2 fast saves), zone 18 piece table of 79 bytes, pieces with property word $3C81, no $01 blocks.
- **Word 4.0:** no preference; Save As ticks Fast Save by default when re-saving an existing Word file under its own
  name (greyed for a new name or an unsaved document). m-margins-fast.bin: flags $20 (2 fast saves), zone 18 of 55
  bytes, property words $3C81, no $01 blocks.
- Details: w51/fastsave.txt, w4/fastsave.txt.

## Paths

- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-border-box.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-border-left.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-border-shaded.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-border-topbottom.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-document.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-paragraph-15.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-paragraph-atleast.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-paragraph-double.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-paragraph-exactly.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-paragraph.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-section.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders-tabs.png
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders.bin
- C:\Source\Repos\specs\macword-b-out\w51\b-spacing-borders.txt
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character-condensed.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character-expanded.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character-lowered.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character-raised.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character-sub.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character-super.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-character.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-document.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised-section.png
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised.bin
- C:\Source\Repos\specs\macword-b-out\w51\c-strike-raised.txt
- C:\Source\Repos\specs\macword-b-out\w51\fastsave-1-saveas-greyed.png
- C:\Source\Repos\specs\macword-b-out\w51\fastsave-2-prefs-off.png
- C:\Source\Repos\specs\macword-b-out\w51\fastsave-3-saveas-enabled.png
- C:\Source\Repos\specs\macword-b-out\w51\fastsave-4-saveas-after-cmds.png
- C:\Source\Repos\specs\macword-b-out\w51\fastsave.txt
- C:\Source\Repos\specs\macword-b-out\w51\h-date-document.png
- C:\Source\Repos\specs\macword-b-out\w51\h-date-header.png
- C:\Source\Repos\specs\macword-b-out\w51\h-date-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\h-date-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\h-date-section.png
- C:\Source\Repos\specs\macword-b-out\w51\h-date.bin
- C:\Source\Repos\specs\macword-b-out\w51\h-date.txt
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-document.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-p3.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-p4.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing-section.png
- C:\Source\Repos\specs\macword-b-out\w51\h-facing.bin
- C:\Source\Repos\specs\macword-b-out\w51\h-facing.txt
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page-document.png
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page-section.png
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page.bin
- C:\Source\Repos\specs\macword-b-out\w51\h-first-page.txt
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer-document.png
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer-p3.png
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer-section.png
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer.bin
- C:\Source\Repos\specs\macword-b-out\w51\h-header-footer.txt
- C:\Source\Repos\specs\macword-b-out\w51\m-a4-document.png
- C:\Source\Repos\specs\macword-b-out\w51\m-a4-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\m-a4-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\m-a4-pagesizes.png
- C:\Source\Repos\specs\macword-b-out\w51\m-a4-section.png
- C:\Source\Repos\specs\macword-b-out\w51\m-a4.bin
- C:\Source\Repos\specs\macword-b-out\w51\m-a4.txt
- C:\Source\Repos\specs\macword-b-out\w51\m-landscape-document.png
- C:\Source\Repos\specs\macword-b-out\w51\m-landscape-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\m-landscape-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\m-landscape-section.png
- C:\Source\Repos\specs\macword-b-out\w51\m-landscape.bin
- C:\Source\Repos\specs\macword-b-out\w51\m-landscape.txt
- C:\Source\Repos\specs\macword-b-out\w51\m-margins-document.png
- C:\Source\Repos\specs\macword-b-out\w51\m-margins-fast.bin
- C:\Source\Repos\specs\macword-b-out\w51\m-margins-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\m-margins-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\m-margins-section.png
- C:\Source\Repos\specs\macword-b-out\w51\m-margins.bin
- C:\Source\Repos\specs\macword-b-out\w51\m-margins.txt
- C:\Source\Repos\specs\macword-b-out\w51\n-footnotes-document.png
- C:\Source\Repos\specs\macword-b-out\w51\n-footnotes-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\n-footnotes-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\n-footnotes-section.png
- C:\Source\Repos\specs\macword-b-out\w51\n-footnotes.bin
- C:\Source\Repos\specs\macword-b-out\w51\n-footnotes.txt
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum-document.png
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum-section.png
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum.bin
- C:\Source\Repos\specs\macword-b-out\w51\p-autonum.txt
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-document.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-p3.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-section1.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt-section2.png
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt.bin
- C:\Source\Repos\specs\macword-b-out\w51\p-numfmt.txt
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-document.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-document.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-p3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-p4.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-p5.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-section1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-section2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-section3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven-section4.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven.bin
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-oddeven.txt
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-p3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-section1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-section2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-section3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks-section4.png
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks.bin
- C:\Source\Repos\specs\macword-b-out\w51\s-breaks.txt
- C:\Source\Repos\specs\macword-b-out\w51\s-columns-document.png
- C:\Source\Repos\specs\macword-b-out\w51\s-columns-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-columns-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\s-columns-section1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-columns-section2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-columns-section3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-columns.bin
- C:\Source\Repos\specs\macword-b-out\w51\s-columns.txt
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-document.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-p2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-p3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-section1.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-section2.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins-section3.png
- C:\Source\Repos\specs\macword-b-out\w51\s-margins.bin
- C:\Source\Repos\specs\macword-b-out\w51\s-margins.txt
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs-document.png
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs-p1.png
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs-paragraph.png
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs-section.png
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs-tabs.png
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs.bin
- C:\Source\Repos\specs\macword-b-out\w51\t-tabs.txt
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-border-box.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-border-left.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-border-shaded.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-border-topbottom.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-document.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-paragraph-15.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-paragraph-atleast.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-paragraph-double.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-paragraph-exactly.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-paragraph.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-section.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders-tabs.png
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders.bin
- C:\Source\Repos\specs\macword-b-out\w4\b-spacing-borders.txt
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character-condensed.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character-expanded.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character-lowered.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character-raised.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character-sub.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character-super.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-character.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-document.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised-section.png
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised.bin
- C:\Source\Repos\specs\macword-b-out\w4\c-strike-raised.txt
- C:\Source\Repos\specs\macword-b-out\w4\fastsave-1-saveas-enabled.png
- C:\Source\Repos\specs\macword-b-out\w4\fastsave-2-saveas-newname-greyed.png
- C:\Source\Repos\specs\macword-b-out\w4\fastsave-3-saveas-after-cmds.png
- C:\Source\Repos\specs\macword-b-out\w4\fastsave.txt
- C:\Source\Repos\specs\macword-b-out\w4\h-date-document.png
- C:\Source\Repos\specs\macword-b-out\w4\h-date-header.png
- C:\Source\Repos\specs\macword-b-out\w4\h-date-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\h-date-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\h-date-section.png
- C:\Source\Repos\specs\macword-b-out\w4\h-date.bin
- C:\Source\Repos\specs\macword-b-out\w4\h-date.txt
- C:\Source\Repos\specs\macword-b-out\w4\h-facing-document.png
- C:\Source\Repos\specs\macword-b-out\w4\h-facing-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\h-facing-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\h-facing-p4.png
- C:\Source\Repos\specs\macword-b-out\w4\h-facing-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\h-facing-section.png
- C:\Source\Repos\specs\macword-b-out\w4\h-facing.bin
- C:\Source\Repos\specs\macword-b-out\w4\h-facing.txt
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page-document.png
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page-section.png
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page.bin
- C:\Source\Repos\specs\macword-b-out\w4\h-first-page.txt
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer-document.png
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer-p3.png
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer-section.png
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer.bin
- C:\Source\Repos\specs\macword-b-out\w4\h-header-footer.txt
- C:\Source\Repos\specs\macword-b-out\w4\m-a4-document.png
- C:\Source\Repos\specs\macword-b-out\w4\m-a4-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\m-a4-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\m-a4-pagesizes.png
- C:\Source\Repos\specs\macword-b-out\w4\m-a4-section.png
- C:\Source\Repos\specs\macword-b-out\w4\m-a4.bin
- C:\Source\Repos\specs\macword-b-out\w4\m-a4.txt
- C:\Source\Repos\specs\macword-b-out\w4\m-landscape-document.png
- C:\Source\Repos\specs\macword-b-out\w4\m-landscape-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\m-landscape-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\m-landscape-section.png
- C:\Source\Repos\specs\macword-b-out\w4\m-landscape.bin
- C:\Source\Repos\specs\macword-b-out\w4\m-landscape.txt
- C:\Source\Repos\specs\macword-b-out\w4\m-margins-document.png
- C:\Source\Repos\specs\macword-b-out\w4\m-margins-fast.bin
- C:\Source\Repos\specs\macword-b-out\w4\m-margins-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\m-margins-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\m-margins-section.png
- C:\Source\Repos\specs\macword-b-out\w4\m-margins.bin
- C:\Source\Repos\specs\macword-b-out\w4\m-margins.txt
- C:\Source\Repos\specs\macword-b-out\w4\n-footnotes-document.png
- C:\Source\Repos\specs\macword-b-out\w4\n-footnotes-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\n-footnotes-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\n-footnotes-section.png
- C:\Source\Repos\specs\macword-b-out\w4\n-footnotes.bin
- C:\Source\Repos\specs\macword-b-out\w4\n-footnotes.txt
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum-document.png
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum-section.png
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum.bin
- C:\Source\Repos\specs\macword-b-out\w4\p-autonum.txt
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-document.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-p3.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-section1.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt-section2.png
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt.bin
- C:\Source\Repos\specs\macword-b-out\w4\p-numfmt.txt
- C:\Source\Repos\specs\macword-b-out\w4\preferences.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-document.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-document.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-p3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-p4.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-p5.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-section1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-section2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-section3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven-section4.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven.bin
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-oddeven.txt
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-p3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-section1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-section2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-section3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks-section4.png
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks.bin
- C:\Source\Repos\specs\macword-b-out\w4\s-breaks.txt
- C:\Source\Repos\specs\macword-b-out\w4\s-columns-document.png
- C:\Source\Repos\specs\macword-b-out\w4\s-columns-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-columns-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\s-columns-section1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-columns-section2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-columns-section3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-columns.bin
- C:\Source\Repos\specs\macword-b-out\w4\s-columns.txt
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-document.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-p2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-p3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-section1.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-section2.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins-section3.png
- C:\Source\Repos\specs\macword-b-out\w4\s-margins.bin
- C:\Source\Repos\specs\macword-b-out\w4\s-margins.txt
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs-document.png
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs-p1.png
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs-pagesetup.png
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs-paragraph.png
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs-section.png
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs-tabs.png
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs.bin
- C:\Source\Repos\specs\macword-b-out\w4\t-tabs.txt
