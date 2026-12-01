# Builds publish/NSF2NES-<version>-win-x64.zip for GitHub Releases.
#
#   .\release.ps1 -Version 1.0.0
#
# Needs the .NET 10 SDK, git and cc65 in ./cc65. The exes are self-contained.

param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$')]
    [string]$Version,
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

function Assert-Success([string]$step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$step failed with exit code $LASTEXITCODE"
    }
}

$name = "NSF2NES-$Version-win-x64"
$outDir = Join-Path $PSScriptRoot "publish"
$stage = Join-Path $outDir $name
$build = Join-Path $outDir "build"
$zip = Join-Path $outDir "$name.zip"

Push-Location $PSScriptRoot
try {
    $tools = "cc65\bin\ca65.exe", "cc65\bin\ld65.exe"
    foreach ($tool in $tools) {
        if (-not (Test-Path $tool)) {
            throw "$tool not found, see README.md 'Building'"
        }
    }

    if (-not $SkipTests) {
        dotnet test nsf_converter/NSF2NES.Core.Tests -c Release
        Assert-Success "dotnet test"
    }

    foreach ($path in $stage, $build, $zip) {
        if (Test-Path $path) {
            Remove-Item $path -Recurse -Force
        }
    }
    New-Item -ItemType Directory -Force $stage | Out-Null

    # The apps find nes_player/ and cc65/ next to the exe (RepoLayout.cs).
    $apps = @{ "NSF2NES.Cli" = "nsf2nes.exe"; "NSF2NES.Gui" = "nsf2nes-gui.exe" }
    foreach ($project in $apps.Keys) {
        $projectOut = Join-Path $build $project
        dotnet publish "nsf_converter/$project" -c Release -r win-x64 --self-contained `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -p:DebugType=none `
            "-p:Version=$Version" -o $projectOut
        Assert-Success "dotnet publish $project"
        Copy-Item (Join-Path $projectOut "$project.exe") (Join-Path $stage $apps[$project])
    }

    # Tracked files only: nes_player/ also holds generated files with song data.
    $playerFiles = git ls-files nes_player/core nes_player/mappers nes_player/res
    Assert-Success "git ls-files"
    foreach ($file in @($playerFiles) + $tools + "README.md", "LICENSE") {
        $target = Join-Path $stage $file
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $file $target
    }

    Set-Content (Join-Path $stage "cc65\README.txt") -Encoding ascii -Value @(
        "ca65 and ld65 are part of cc65 (https://cc65.github.io), distributed",
        "unmodified under the zlib license (https://github.com/cc65/cc65/blob/master/LICENSE)."
    )

    Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
    Remove-Item $build -Recurse -Force

    $size = "{0:N1} MB" -f ((Get-Item $zip).Length / 1MB)
    Write-Host "Built $zip ($size)"
}
finally {
    Pop-Location
}
