param([string]$Tag)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'GeurtsWoodlandHUD'
$manifest = Join-Path $source 'GeurtsWoodlandHUD.addon'
$match = Select-String -LiteralPath $manifest -Pattern '^## Version: (\d+\.\d+\.\d+)$'
if (!$match) { throw 'The add-on manifest must contain a three-part version.' }
$version = $match.Matches[0].Groups[1].Value
if ($Tag -and $Tag -cne "v$version") { throw "Tag $Tag must match the add-on manifest version v$version." }

$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$archive = Join-Path $artifacts "GeurtsESOBeastUI-$version.zip"
$temporaryArchive = "$archive.$([Guid]::NewGuid().ToString('N')).tmp"

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($temporaryArchive, [IO.Compression.ZipArchiveMode]::Create)
try {
    $zip.CreateEntry('GeurtsWoodlandHUD/') | Out-Null
    foreach ($name in @(
        'AttributeBars.dds', 'Bindings.xml', 'ButtonBevel.dds', 'GeurtsInteractionPanel.lua', 'GeurtsPanelLayout.lua',
        'GeurtsQuestTracker.lua', 'GeurtsQuestTravel.lua', 'GeurtsQuickslots.lua', 'GeurtsSettingsMenu.lua',
        'GeurtsWoodlandHUD.addon', 'GeurtsWoodlandHUD.lua', 'IBMPlexMono-Medium.slug', 'IBMPlexMono-OFL.txt',
        'MatrixPanel.dds'
    )) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $source $name), "GeurtsWoodlandHUD/$name") | Out-Null
    }
    $entry = $zip.CreateEntry('GeurtsWoodlandHUD/README.txt')
    $writer = [IO.StreamWriter]::new($entry.Open())
    try {
        $writer.WriteLine("Geurts ESO Beast UI $version")
        $writer.WriteLine('Extract GeurtsWoodlandHUD to Documents/Elder Scrolls Online/live/AddOns.')
        $writer.WriteLine('Install LibAddonMenu-2.0 for settings, then type /esobeast in ESO.')
        $writer.WriteLine('Releases and instructions: https://github.com/Geurtsy/GeurtsESOBeastUI')
    } finally { $writer.Dispose() }
} finally { $zip.Dispose() }
Move-Item -LiteralPath $temporaryArchive -Destination $archive -Force

$project = Join-Path $root 'installer/GeurtsESOBeastUISetup.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "Installer build failed with exit code $LASTEXITCODE." }

$installer = Join-Path $publish 'GeurtsESOBeastUISetup.exe'
$verification = Start-Process -FilePath $installer -ArgumentList '--verify-package', "`"$archive`"", $version -WindowStyle Hidden -Wait -PassThru
if ($verification.ExitCode -ne 0) { throw "The installer rejected the packaged add-on (exit code $($verification.ExitCode))." }

Copy-Item -LiteralPath $installer -Destination $artifacts -Force
$installerVersion = (Get-Item -LiteralPath $installer).VersionInfo.FileVersion
if ($installerVersion -cnotmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'The installer needs a four-part Windows file version.' }
$versionAsset = Join-Path $artifacts 'GeurtsESOBeastUISetup.version.txt'
Set-Content -LiteralPath $versionAsset -Value $installerVersion -Encoding ascii
Get-Item -LiteralPath $archive, (Join-Path $artifacts 'GeurtsESOBeastUISetup.exe'), $versionAsset | Select-Object FullName, Length
