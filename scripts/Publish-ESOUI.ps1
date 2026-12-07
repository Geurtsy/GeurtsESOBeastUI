param(
    [Parameter(Mandatory)][int]$ListingId,
    [Parameter(Mandatory)][string]$AddonFolder,
    [Parameter(Mandatory)][string]$AssetPrefix,
    [string]$ReleaseTag,
    [switch]$TestOnly
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:ESOUI_API_TOKEN)) {
    throw 'Set the ESOUI_API_TOKEN repository secret in GitHub Actions.'
}

$releaseArgs = @('--repo', $env:GITHUB_REPOSITORY, '--json', 'tagName,url,body,assets,isDraft,isPrerelease')
if ($ReleaseTag) { $releaseArgs = @($ReleaseTag) + $releaseArgs }
$releaseJson = gh release view @releaseArgs
if ($LASTEXITCODE -ne 0) { throw 'Could not read the published GitHub release.' }
$release = $releaseJson | ConvertFrom-Json
if ($release.isDraft -or $release.isPrerelease -or $release.tagName -notmatch '^v\d+\.\d+\.\d+$') {
    throw 'ESOUI publishing requires a published, stable GitHub release.'
}

$assetPattern = '^' + [regex]::Escape($AssetPrefix) + '-(\d+\.\d+\.\d+)\.zip$'
$assets = @($release.assets | Where-Object { $_.name -match $assetPattern })
if ($assets.Count -ne 1) { throw "Expected exactly one $AssetPrefix ZIP in $($release.tagName)." }
$asset = $assets[0]
$version = [regex]::Match($asset.name, $assetPattern).Groups[1].Value

# This endpoint includes the submitted version and pending status, even before first approval.
$listing = @(Invoke-RestMethod -Uri "https://api.mmoui.com/v3/game/ESO/filedetails/$ListingId.json" -TimeoutSec 30)
if ($listing.Count -ne 1 -or $listing[0].UID -ne $ListingId -or $listing[0].UIVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw "Could not verify the current version of ESOUI listing $ListingId."
}
$current = $listing[0]
if (-not $TestOnly -and [version]$current.UIVersion -ge [version]$version) {
    Write-Output "ESOUI listing $ListingId already has $($current.UIVersion). Skipped $version."
    return
}

$staging = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
$paragraphBreak = [Environment]::NewLine * 2
try {
    gh release download $release.tagName --repo $env:GITHUB_REPOSITORY --pattern $asset.name --dir $staging.FullName
    if ($LASTEXITCODE -ne 0) { throw "Could not download $($asset.name)." }

    $downloadPath = Join-Path $staging.FullName $asset.name
    $uploadPath = Join-Path $staging.FullName "$AssetPrefix-$version-ESOUI.zip"
    Copy-Item -LiteralPath $downloadPath -Destination $uploadPath

    $archive = [IO.Compression.ZipFile]::Open($uploadPath, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $manifest = $archive.GetEntry("$AddonFolder/$AddonFolder.txt")
        if (-not $manifest) {
            # Reuse the uploader for a historical release without carrying its console manifest suffix to ESOUI.
            $legacy = $archive.GetEntry("$AddonFolder/$AddonFolder.addon")
            if (-not $legacy) { throw "$($asset.name) does not contain the expected add-on manifest." }
            $manifest = $archive.CreateEntry("$AddonFolder/$AddonFolder.txt")
            $legacyStream = $legacy.Open()
            try {
                $manifestStream = $manifest.Open()
                try { $legacyStream.CopyTo($manifestStream) } finally { $manifestStream.Dispose() }
            } finally { $legacyStream.Dispose() }
            $legacy.Delete()
        }
        $reader = [IO.StreamReader]::new($manifest.Open())
        try { $manifestText = $reader.ReadToEnd() } finally { $reader.Dispose() }

        $declaredVersion = [regex]::Match($manifestText, '(?m)^## Version:[ \t]*(\d+\.\d+\.\d+)[ \t]*\r?$').Groups[1].Value
        if ($declaredVersion -ne $version) { throw "$($asset.name) does not match its manifest version." }
        $apiLine = [regex]::Match($manifestText, '(?m)^## APIVersion:[ \t]*(.+)\r?$').Groups[1].Value
        $apiVersions = $apiLine.Trim() -split '\s+'
        if ($apiVersions.Count -gt 2 -or @($apiVersions | Where-Object { $_ -notmatch '^\d{6}$' }).Count) {
            throw "$($asset.name) must declare one or two six-digit API versions."
        }

        $notice = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ESO-Addon-Notice.txt') -Raw).TrimEnd()
        $readmePath = "$AddonFolder/README.txt"
        $readme = $archive.GetEntry($readmePath)
        $readmeText = "$($current.UIName) $version"
        if ($readme) {
            $reader = [IO.StreamReader]::new($readme.Open())
            try { $readmeText = $reader.ReadToEnd().TrimEnd() } finally { $reader.Dispose() }
        }
        if (-not $readmeText.Contains($notice)) {
            if ($readme) { $readme.Delete() }
            $writer = [IO.StreamWriter]::new($archive.CreateEntry($readmePath).Open())
            try { $writer.WriteLine($readmeText + $paragraphBreak + $notice) } finally { $writer.Dispose() }
        }
    } finally {
        $archive.Dispose()
    }

    $apiHeaders = @{ 'x-api-token' = $env:ESOUI_API_TOKEN }
    $catalog = Invoke-RestMethod -Uri 'https://api.esoui.com/addons/compatible.json' -Headers $apiHeaders -MaximumRedirection 0 -TimeoutSec 30
    $compatible = @($catalog | Where-Object { $_.interface -in $apiVersions } | Select-Object -ExpandProperty id -Unique)
    if (-not $compatible.Count) { throw "ESOUI has no compatibility entry for $($apiVersions -join ', ')." }

    $priorChangelog = [string]$current.UIChangeLog
    if ($priorChangelog -match '^\s*None\s*$') { $priorChangelog = '' }
    $changelog = @($version, $release.body, "[url=$($release.url)]GitHub release[/url]")
    if ($priorChangelog) { $changelog += $priorChangelog }
    $form = @{
        id = [string]$ListingId
        version = $version
        compatible = $compatible -join ','
        changelog = $changelog -join $paragraphBreak
        updatefile = Get-Item -LiteralPath $uploadPath
    }

    $endpoint = if ($TestOnly) { 'updatetest' } else { 'update' }
    $request = @{
        Uri = "https://api.esoui.com/addons/$endpoint"
        Method = 'Post'
        Headers = $apiHeaders
        Form = $form
        MaximumRedirection = 0
        TimeoutSec = 90
        SkipHttpErrorCheck = $true
    }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -ne 202) {
        $reason = ''
        try {
            $body = ConvertFrom-Json -InputObject $response.Content
            $reason = ([string]$body.ERROR).Replace($env:ESOUI_API_TOKEN, '[redacted]')
        } catch {
            # The test endpoint can append a request dump instead of returning a single JSON object.
        }
        throw "ESOUI $endpoint rejected listing $ListingId version $version (HTTP $($response.StatusCode)). $reason"
    }
    if ($TestOnly) {
        Write-Output "ESOUI validated $ListingId version $version without saving it (pending status: $($current.UIPending))."
    } else {
        Write-Output "ESOUI accepted $ListingId version $version for moderation."
    }
} finally {
    $staging.Delete($true)
}
