# Opens each field fixture in Word, updates every field and saves Word's results next to it as <name>.word.docx, which
# the field tests then compare Egap with. Needs Microsoft Word on Windows. Run it from the repository root:
#
#     powershell -ExecutionPolicy Bypass -File tools/update-field-fixtures.ps1
#
# Word reads and writes formula numbers with the decimal symbol, digit grouping symbol and list separator of the Windows
# region settings, not the document's. So for each fixture the script sets those three in the current user's region
# settings (HKCU:\Control Panel\International) to the fixture's own (its w:decimalSymbol and w:listSeparator, the grouping
# symbol a comma for a decimal period and a period for a decimal comma), starts Word, and puts the settings back when it
# is done, also when it fails. Word windows already open keep their settings, but Word or Excel started by anything
# else during the run (about a minute) gets the fixture's symbols too.
#
# A fixture with document variables (w:docVars) gets any Word did not read from the file added through
# Document.Variables before the update, and is also saved as <name>.word.doc and <name>.word.rtf, so the DOC and RTF
# readers are checked against the variables as Word itself writes them.
#
# The INDEX fixtures (index*.docx) are updated twice, so the index lists the pages as they are once every field has its
# new result.
#
# The INCLUDETEXT fixtures (includetext*.docx) name the files they include by paths relative to tests/files/fields
# ("include/plain.docx"), and Word resolves a relative path against its own current folder, not the document's. So the
# script copies them and the include folder to a new temp folder, rewrites each "include/..." path in the copies'
# word/document.xml to the absolute path in that temp folder (backslashes doubled, as a field code wants), lets Word update
# and save each copy, rewrites the absolute paths in the saved document.xml back to "include/...", and puts that file in
# tests/files/fields as <name>.word.docx. Each of those runs in a PowerShell process of its own with a Word of its own; if
# one takes longer than two minutes (a loop Word does not stop), the script ends that process and the Word it started,
# and no other Word.

param(
    # Used by the script itself: update one INCLUDETEXT fixture copy in a Word of its own and save it to -Target.
    [string]$Source,
    [string]$Target,
    [string]$PidFile
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Opens $path in a new Word, updates its fields and saves Word's document to $target; writes the new Word's process id
# to $pidFile first.
function Update-InWord([string]$path, [string]$target, [string]$pidFile) {
    $before = @(Get-Process -Name WINWORD -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    $word = New-Object -ComObject Word.Application
    try {
        $started = @(Get-Process -Name WINWORD -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id } | ForEach-Object { $_.Id })
        Set-Content -Path $pidFile -Value ($started -join ',')
        $word.Visible = $false
        $word.DisplayAlerts = 0
        $document = $word.Documents.Open($path, $false, $true)
        try {
            [void]$document.Fields.Update()
            $document.Repaginate()
            # wdFormatDocumentDefault = 16
            $document.SaveAs2([string]$target, 16)
            return $document.Fields.Count
        }
        finally {
            # wdDoNotSaveChanges = 0
            $document.Close(0)
            [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($document)
        }
    }
    finally {
        $word.Quit()
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($word)
    }
}

if ($Source) {
    $count = Update-InWord $Source $Target $PidFile
    Write-Host "  ($count fields)"
    exit 0
}

$folder = (Resolve-Path (Join-Path $PSScriptRoot '..\tests\files\fields')).Path
$fixtures = Get-ChildItem -Path $folder -Filter '*.docx' | Where-Object { $_.Name -notlike '*.word.docx' -and $_.Name -notlike '~$*' -and $_.Name -notlike 'includetext*' }
$includeFixtures = @(Get-ChildItem -Path $folder -Filter 'includetext*.docx' | Where-Object { $_.Name -notlike '*.word.docx' })
$international = 'HKCU:\Control Panel\International'
$names = 'sDecimal', 'sThousand', 'sList'
$main = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'
$saved = @{}
foreach ($name in $names) {
    $saved[$name] = (Get-ItemProperty -Path $international -Name $name).$name
}

# The fixture's settings part as text.
function Get-Settings([string]$path) {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($path)
    try {
        $reader = New-Object System.IO.StreamReader($zip.GetEntry('word/settings.xml').Open())
        $xml = $reader.ReadToEnd()
        $reader.Close()
        return $xml
    }
    finally {
        $zip.Dispose()
    }
}

# The fixture's decimal symbol and list separator.
function Get-Symbols([string]$xml) {
    $decimal = if ($xml -match 'decimalSymbol w:val="(.)"') { $Matches[1] } else { '.' }
    $list = if ($xml -match 'listSeparator w:val="(.)"') { $Matches[1] } else { ',' }
    $group = if ($decimal -eq ',') { '.' } else { ',' }
    return @{ sDecimal = $decimal; sThousand = $group; sList = $list }
}

# The fixture's document variables, as name and value pairs.
function Get-Variables([string]$xml) {
    $settings = New-Object System.Xml.XmlDocument
    $settings.LoadXml($xml)
    $namespaces = New-Object System.Xml.XmlNamespaceManager($settings.NameTable)
    $namespaces.AddNamespace('w', $main)
    return @(foreach ($variable in $settings.SelectNodes('//w:docVars/w:docVar', $namespaces)) {
            @{ Name = $variable.GetAttribute('name', $main); Value = $variable.GetAttribute('val', $main) }
        })
}

# The text of word/document.xml in the package at $path.
function Get-DocumentXml([string]$path) {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($path)
    try {
        $reader = New-Object System.IO.StreamReader($zip.GetEntry('word/document.xml').Open())
        $xml = $reader.ReadToEnd()
        $reader.Close()
        return $xml
    }
    finally {
        $zip.Dispose()
    }
}

# Replaces word/document.xml in the package at $path with $xml.
function Set-DocumentXml([string]$path, [string]$xml) {
    $zip = [System.IO.Compression.ZipFile]::Open($path, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $zip.GetEntry('word/document.xml').Delete()
        $writer = New-Object System.IO.StreamWriter($zip.CreateEntry('word/document.xml').Open(), (New-Object System.Text.UTF8Encoding($false)))
        $writer.Write($xml)
        $writer.Close()
    }
    finally {
        $zip.Dispose()
    }
}

try {
    foreach ($fixture in $fixtures) {
        $settingsXml = Get-Settings $fixture.FullName
        $symbols = Get-Symbols $settingsXml
        $variables = Get-Variables $settingsXml
        foreach ($name in $names) {
            Set-ItemProperty -Path $international -Name $name -Value $symbols[$name]
        }

        $word = New-Object -ComObject Word.Application
        try {
            $word.Visible = $false
            $word.DisplayAlerts = 0
            # wdDecimalSeparator = 18, wdListSeparator = 17
            $decimal = $word.International(18)
            $list = $word.International(17)
            if ($decimal -ne $symbols.sDecimal -or $list -ne $symbols.sList) {
                Write-Warning "$($fixture.Name): Word uses '$decimal' and '$list', not '$($symbols.sDecimal)' and '$($symbols.sList)'; skipped."
                continue
            }

            $target = Join-Path $folder ($fixture.BaseName + '.word.docx')
            $document = $word.Documents.Open($fixture.FullName, $false, $true)
            try {
                $present = @(foreach ($variable in $document.Variables) { $variable.Name })
                foreach ($variable in $variables) {
                    if ($present -notcontains $variable.Name) {
                        [void]$document.Variables.Add($variable.Name, $variable.Value)
                        Write-Host "$($fixture.Name): added variable $($variable.Name)"
                    }
                }

                [void]$document.Fields.Update()
                $document.Repaginate()
                if ($fixture.Name -like 'index*') {
                    # An index's pages are the ones after the first update laid the document out with the new results.
                    [void]$document.Fields.Update()
                    $document.Repaginate()
                }

                # wdFormatDocumentDefault = 16
                $document.SaveAs2([string]$target, 16)
                Write-Host "$($fixture.Name) -> $([System.IO.Path]::GetFileName($target)) ($($document.Fields.Count) fields, '$decimal' and '$list')"
                if ($variables.Count -gt 0) {
                    # wdFormatDocument = 0, wdFormatRTF = 6
                    foreach ($format in @(@{ Extension = '.word.doc'; Code = 0 }, @{ Extension = '.word.rtf'; Code = 6 })) {
                        $copy = Join-Path $folder ($fixture.BaseName + $format.Extension)
                        $document.SaveAs2([string]$copy, $format.Code)
                        Write-Host "$($fixture.Name) -> $([System.IO.Path]::GetFileName($copy)) ($($document.Variables.Count) variables)"
                    }
                }
            }
            finally {
                $document.Close()
                [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($document)
            }
        }
        finally {
            $word.Quit()
            [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($word)
        }
    }
}
finally {
    foreach ($name in $names) {
        Set-ItemProperty -Path $international -Name $name -Value $saved[$name]
    }

    Write-Host "Region settings put back: decimal '$($saved.sDecimal)', grouping '$($saved.sThousand)', list '$($saved.sList)'"
}

# The INCLUDETEXT fixtures: absolute paths in a temp copy for Word, relative ones again in what it saved.
if ($includeFixtures.Count -gt 0) {
    $temp = Join-Path ([System.IO.Path]::GetTempPath()) ('egap-includetext-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $temp | Out-Null
    try {
        Copy-Item -Path (Join-Path $folder 'include') -Destination $temp -Recurse
        foreach ($fixture in $includeFixtures) {
            Copy-Item -Path $fixture.FullName -Destination $temp
        }

        # A field code doubles each backslash in a quoted path.
        $single = $temp + '\include\'
        $doubled = $single.Replace('\', '\\')
        foreach ($copy in Get-ChildItem -Path $temp -Filter '*.docx' -Recurse) {
            Set-DocumentXml $copy.FullName ((Get-DocumentXml $copy.FullName).Replace('INCLUDETEXT "include/', 'INCLUDETEXT "' + $doubled))
        }

        foreach ($fixture in $includeFixtures) {
            $copy = Join-Path $temp $fixture.Name
            $result = Join-Path $temp ($fixture.BaseName + '.word.docx')
            $pidFile = Join-Path $temp ($fixture.BaseName + '.pid')
            Write-Host "$($fixture.Name) -> $($fixture.BaseName).word.docx"
            $child = Start-Process -FilePath 'powershell.exe' -NoNewWindow -PassThru -ArgumentList @(
                '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"",
                '-Source', "`"$copy`"", '-Target', "`"$result`"", '-PidFile', "`"$pidFile`"")
            # Holding the handle keeps the exit code readable once the process is gone.
            $null = $child.Handle
            if (-not $child.WaitForExit(120000)) {
                Write-Warning "$($fixture.Name): Word took more than two minutes; stopping the Word this script started for it. Skipped."
                Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue
                if (Test-Path $pidFile) {
                    foreach ($id in ((Get-Content $pidFile) -split ',' | Where-Object { $_ })) {
                        Stop-Process -Id ([int]$id) -Force -ErrorAction SilentlyContinue
                    }
                }

                continue
            }

            if ($child.ExitCode -ne 0 -or -not (Test-Path $result)) {
                Write-Warning "$($fixture.Name): Word did not save it (exit code $($child.ExitCode)); skipped."
                continue
            }

            # Back to paths relative to tests/files/fields, in either form Word kept them.
            $xml = (Get-DocumentXml $result).Replace($doubled, 'include/').Replace($single, 'include/')
            Set-DocumentXml $result $xml
            if ($xml.Contains($temp)) {
                Write-Warning "$($fixture.Name): some INCLUDETEXT codes in $($fixture.BaseName).word.docx still name $temp (Word split the path over runs)."
            }

            Copy-Item -Path $result -Destination (Join-Path $folder ($fixture.BaseName + '.word.docx')) -Force
        }
    }
    finally {
        Remove-Item -Path $temp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
