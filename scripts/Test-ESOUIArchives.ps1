param(
    [Parameter(Mandatory)][string[]]$ArchivePath,
    [Parameter(Mandatory)][string]$Notice
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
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
