param([string]$Tag)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$addonNotice = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ESO-Addon-Notice.txt') -Raw).TrimEnd()

function Get-AddonVersion([string]$Folder) {
    $manifest = Join-Path $root "$Folder/$Folder.txt"
    $match = Select-String -LiteralPath $manifest -Pattern '^## Version: (\d+\.\d+\.\d+)$'
    if (!$match) { throw "$Folder must have a three-part version in its manifest." }
    return $match.Matches[0].Groups[1].Value
}

function New-AddonArchive([string]$Folder, [string]$ArchiveName, [string[]]$Files, [string[]]$Readme) {
    $source = Join-Path $root $Folder
    $output = Join-Path $artifacts $ArchiveName
    $temporaryArchive = "$output.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $zip = [IO.Compression.ZipFile]::Open($temporaryArchive, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $zip.CreateEntry("$Folder/") | Out-Null
            foreach ($name in $Files) {
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $source $name), "$Folder/$name") | Out-Null
            }
            $entry = $zip.CreateEntry("$Folder/README.txt")
            $writer = [IO.StreamWriter]::new($entry.Open())
            try {
                foreach ($line in $Readme) { $writer.WriteLine($line) }
                if ($Readme) { $writer.WriteLine() }
                $writer.WriteLine($addonNotice)
            } finally { $writer.Dispose() }
        } finally { $zip.Dispose() }
        Move-Item -LiteralPath $temporaryArchive -Destination $output -Force
    } finally {
        [IO.File]::Delete($temporaryArchive)
    }
    return $output
}

$version = Get-AddonVersion 'GeurtsWoodlandHUD'
if ($Tag -and $Tag -cne "v$version") { throw "Tag $Tag must match the HUD manifest version v$version." }
$archive = New-AddonArchive 'GeurtsWoodlandHUD' "GeurtsESOBeastUI-$version.zip" @(
    'AttributeBars.dds', 'Bindings.xml', 'ButtonBevel.dds', 'GeurtsBoons.lua', 'GeurtsChatBox.lua', 'GeurtsCombatChat.lua', 'GeurtsConsumables.lua', 'GeurtsModeLayout.lua',
    'GeurtsDeathRecap.lua', 'GeurtsEquipmentRepair.lua', 'GeurtsESOBeastLog.lua',
    'GeurtsHeavyAttack.lua', 'GeurtsInteractionPanel.lua', 'GeurtsLootLog.lua', 'GeurtsPanelLayout.lua',
    'GeurtsQuestTracker.lua', 'GeurtsQuestTravel.lua', 'GeurtsQuickslots.lua', 'GeurtsSettingsMenu.lua',
    'GeurtsWoodlandHUD.txt', 'GeurtsWoodlandHUD.lua', 'GeurtsWoodlandHUDNamespace.lua', 'IBMPlexMono-Medium.slug', 'IBMPlexMono-OFL.txt',
    'HeavyAttackRing.dds', 'MatrixPanel.dds'
) @(
    "Geurts ESO Beast UI $version"
    'Extract GeurtsWoodlandHUD to Documents/Elder Scrolls Online/live/AddOns.'
    'Install LibAddonMenu-2.0 for settings, then type /esobeast in ESO.'
    'Geurts Tools requires the separate Geurts Build Snapshot add-on. Install and enable it, then open Geurts Tools in /esobeast.'
    'Install and enable the separate Geurts ESOBeast Minimap add-on to edit its settings in /esobeast.'
    'Releases and instructions: https://github.com/Geurtsy/GeurtsESOBeastUI'
)

$minimapVersion = Get-AddonVersion 'GeurtsESOBeastMinimap'
$minimapArchive = New-AddonArchive 'GeurtsESOBeastMinimap' "GeurtsESOBeastMinimap-$minimapVersion.zip" @(
    'GeurtsESOBeastLog.lua', 'GeurtsESOBeastMinimap.txt', 'GeurtsESOBeastMinimap.lua', 'MinimapFrame.lua', 'QuestMarkers.lua',
    'QuestOffers.lua', 'QuestWorldGuide.lua', 'WalkableRoutes.lua', 'IBMPlexMono-Medium.slug', 'IBMPlexMono-OFL.txt',
    'MapCornerCutouts.dds', 'MatrixPanel.dds', 'POIFrame.dds', 'PlayerChevron.dds', 'QuestAvailable.dds',
    'QuestAvailableBlue.dds', 'QuestDiamond.dds', 'QuestDoorGreen.dds', 'QuestDoorRed.dds', 'QuestDoorYellow.dds',
    'QuestReticleGreen.dds', 'QuestReticleRed.dds', 'QuestReticleYellow.dds', 'QuestWorldGreen.dds',
    'QuestWorldRed.dds', 'QuestWorldYellow.dds', 'WaypointDiamond.dds', 'WaypointSquare.dds'
)

$snapshotVersion = Get-AddonVersion 'GeurtsBuildSnapshot'
$snapshotArchive = New-AddonArchive 'GeurtsBuildSnapshot' "GeurtsBuildSnapshot-$snapshotVersion.zip" @(
    'GeurtsBuildSnapshot.txt', 'GeurtsBuildSnapshot.lua', 'GeurtsESOBeastLog.lua', 'GeurtsSettingsMenu.lua'
)

$performanceVersion = Get-AddonVersion 'GeurtsESOBeastPerformance'
$performanceArchive = New-AddonArchive 'GeurtsESOBeastPerformance' "GeurtsESOBeastPerformance-$performanceVersion.zip" @(
    'ComputerProfile.lua', 'DungeonBenchmark.lua', 'DungeonRecommendations.lua', 'GeurtsESOBeastPerformance.txt', 'GeurtsESOBeastLog.lua', 'GeurtsESOBeastPerformance.lua',
    'HiddenPerformanceSettings.lua', 'PerformanceGraphs.lua', 'PerformanceOverlay.lua', 'PerformanceSkin.lua',
    'PerformanceTuning.lua', 'PerformanceWizard.lua', 'VideoSettings.lua'
) @(
    "Geurts ESOBeast Performance $performanceVersion"
    'Open the Performance window with /esoperformance or Open Performance in ESO Beast Manager on PC.'
    'The live benchmark appears at the top left. Use /esoperfhud full, compact, off, or reset to control it.'
    'The full HUD graphs the last 60 seconds of frame time, latency, and the Lua heap. Add-on pool and script CPU counters appear where ESO exposes them.'
    'To add a static hardware inventory to the full HUD, fill in the optional fields in ComputerProfile.lua.'
    'Use Advanced Performance Settings to select individual controls and review hidden UserSettings.txt keys. Review your changes before applying them. Use Undo last apply to restore the previous values.'
    'Use Dungeon Benchmarks to set a target, capture a baseline, compare matching runs, and stage one recommended setting change at a time.'
    'Measure before and after in the same place with the same camera angle. Native Video settings retain their detailed tooltips.'
)

$loggerCopies = @('GeurtsWoodlandHUD', 'GeurtsESOBeastMinimap', 'GeurtsBuildSnapshot', 'GeurtsESOBeastPerformance') | ForEach-Object {
    (Get-FileHash -LiteralPath (Join-Path $root "$_/GeurtsESOBeastLog.lua")).Hash
}
if (@($loggerCopies | Select-Object -Unique).Count -ne 1) { throw 'The shared ESO Beast logger copies differ.' }
$settingsCopies = @('GeurtsWoodlandHUD', 'GeurtsBuildSnapshot') | ForEach-Object {
    (Get-FileHash -LiteralPath (Join-Path $root "$_/GeurtsSettingsMenu.lua")).Hash
}
if (@($settingsCopies | Select-Object -Unique).Count -ne 1) { throw 'The shared ESO Beast settings menu copies differ.' }
$addonArchives = @($archive, $minimapArchive, $snapshotArchive, $performanceArchive)
& (Join-Path $PSScriptRoot 'Test-ESOUIArchives.ps1') -ArchivePath $addonArchives -Notice $addonNotice
python (Join-Path $PSScriptRoot 'Test-LuaArchives.py') @addonArchives
if ($LASTEXITCODE -ne 0) { throw "Lua 5.1 archive checks failed with exit code $LASTEXITCODE." }

$packages = @(
    @{ Path = $archive; Version = $version; Folder = 'GeurtsWoodlandHUD' },
    @{ Path = $minimapArchive; Version = $minimapVersion; Folder = 'GeurtsESOBeastMinimap' },
    @{ Path = $snapshotArchive; Version = $snapshotVersion; Folder = 'GeurtsBuildSnapshot' }
)

$testProject = Join-Path $root 'tests/InstallerRegression/InstallerRegression.csproj'
$testArguments = foreach ($package in $packages) {
    $package.Path
    $package.Version
}
dotnet run --project $testProject --configuration Release -- @testArguments
if ($LASTEXITCODE -ne 0) { throw "Installer regression checks failed with exit code $LASTEXITCODE." }

$project = Join-Path $root 'installer/GeurtsESOBeastUISetup.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "Installer build failed with exit code $LASTEXITCODE." }

$installer = Join-Path $publish 'GeurtsESOBeastUISetup.exe'
foreach ($package in $packages) {
    $verification = Start-Process -FilePath $installer -ArgumentList '--verify-package', ('"{0}"' -f $package.Path), $package.Version, $package.Folder -WindowStyle Hidden -Wait -PassThru
    if ($verification.ExitCode -ne 0) { throw "The installer rejected the $($package.Folder) package (exit code $($verification.ExitCode))." }
}

Copy-Item -LiteralPath $installer -Destination $artifacts -Force
$installerVersion = (Get-Item -LiteralPath $installer).VersionInfo.FileVersion
if ($installerVersion -cnotmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'The installer needs a four-part Windows file version.' }
$versionAsset = Join-Path $artifacts 'GeurtsESOBeastUISetup.version.txt'
Set-Content -LiteralPath $versionAsset -Value $installerVersion -Encoding ascii
Get-Item -LiteralPath $archive, $minimapArchive, $snapshotArchive, $performanceArchive, (Join-Path $artifacts 'GeurtsESOBeastUISetup.exe'), $versionAsset | Select-Object FullName, Length
