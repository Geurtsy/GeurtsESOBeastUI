param(
    [Parameter(Mandatory)][string[]]$ArchivePath,
    [Parameter(Mandatory)][string]$Notice
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

# ESOUI links to DakJaniels' bindings and UI-control schemas. Pin the reviewed revision.
$schemaBase = 'https://raw.githubusercontent.com/DakJaniels/esoui_gui_xsd/42a1dc61255d63d433a3a6ecc2b86a87237a113e'
$schemaFiles = @{ Bindings = 'esobindings.xsd'; GuiXml = 'esoui_gui_xml.xsd' }
$schemas = @{}

function Test-AddonXml($Entry, [string]$Path) {
    $readerOptions = [Xml.XmlReaderSettings]::new()
    $readerOptions.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $readerOptions.XmlResolver = $null
    $document = [Xml.XmlDocument]::new()
    $stream = $Entry.Open()
    try {
        $reader = [Xml.XmlReader]::Create($stream, $readerOptions)
        try { $document.Load($reader) } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }

    $root = $document.DocumentElement.LocalName
    if (!$schemaFiles.ContainsKey($root)) { throw "$Path has an unsupported ESO XML root in $($Entry.FullName)." }
    if (!$schemas.ContainsKey($root)) {
        $response = Invoke-WebRequest -Uri "$schemaBase/$($schemaFiles[$root])" -TimeoutSec 20
        $schemaText = [IO.StringReader]::new($response.Content)
        try {
            $schemaReader = [Xml.XmlReader]::Create($schemaText, $readerOptions)
            try { $schemas[$root] = [Xml.Schema.XmlSchema]::Read($schemaReader, $null) }
            finally { $schemaReader.Dispose() }
        } finally { $schemaText.Dispose() }
    }
    $document.Schemas.XmlResolver = $null
    $document.Schemas.Add($schemas[$root]) | Out-Null
    try { $document.Validate($null) }
    catch { throw "$Path has invalid ESO XML in $($Entry.FullName). $($_.Exception.Message)" }
}
foreach ($path in $ArchivePath) {
    $zip = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $files = @($zip.Entries | Where-Object Name)
        $manifests = @($files | Where-Object {
            $parts = $_.FullName.Split('/')
            $parts.Count -eq 2 -and ($parts[1] -ceq "$($parts[0]).txt" -or $parts[1] -ceq "$($parts[0]).addon")
        })
        if ($manifests.Count -ne 1 -or !$manifests[0].Name.EndsWith('.txt')) {
            throw "$path must contain one folder-matched PC .txt manifest."
        }
        $folder = $manifests[0].FullName.Split('/')[0]
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $files) {
            $parts = $file.FullName.Split('/')
            if (!$file.FullName.StartsWith("$folder/", [StringComparison]::Ordinal) -or
                $parts.Where({ $_ -match '^(\.|__MACOSX$)' }).Count -or
                [IO.Path]::GetExtension($file.Name) -notin '.txt', '.lua', '.xml', '.dds', '.slug' -or
                !$seen.Add($file.FullName)) {
                throw "$path contains an unexpected entry $($file.FullName)."
            }
            if ($file.Name.EndsWith('.xml', [StringComparison]::OrdinalIgnoreCase)) { Test-AddonXml $file $path }
            if ($file.Name.EndsWith('.dds', [StringComparison]::OrdinalIgnoreCase)) {
                $stream = $file.Open()
                $reader = [IO.BinaryReader]::new($stream)
                try { $header = $reader.ReadBytes(128) } finally { $reader.Dispose() }
                if ($header.Length -ne 128 -or [Text.Encoding]::ASCII.GetString($header, 0, 4) -cne 'DDS ') {
                    throw "$path contains an invalid DDS header in $($file.FullName)."
                }
                if ([Text.Encoding]::ASCII.GetString($header, 84, 4) -cnotin 'DXT3', 'DXT5') {
                    throw "$path requires DXT3 or DXT5 for $($file.FullName)."
                }
            }
        }

        $reader = [IO.StreamReader]::new($manifests[0].Open())
        try { $manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($manifest -notmatch '(?m)^## APIVersion:[ \t]+\d{6}(?:[ \t]+\d{6})?[ \t]*\r?$') {
            throw "$path must declare one or two API versions."
        }
        foreach ($line in ($manifest -split '\r?\n')) {
            $item = $line.Trim()
            if (!$item -or $item.StartsWith('#')) { continue }
            if (!$zip.GetEntry("$folder/$item")) { throw "$path is missing the manifest entry $item." }
        }
        $readme = $zip.GetEntry("$folder/README.txt")
        if (!$readme) { throw "$path has no add-on notice file." }
        $reader = [IO.StreamReader]::new($readme.Open())
        try {
            if (!$reader.ReadToEnd().Contains($Notice)) { throw "$path is missing the ZeniMax add-on notice." }
        } finally { $reader.Dispose() }
        Write-Output "ESOUI archive checks passed for $([IO.Path]::GetFileName($path))."
    } finally {
        $zip.Dispose()
    }
}
