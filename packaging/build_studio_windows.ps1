[CmdletBinding()]
param(
    [string]$Python = "python",
    [switch]$NoInstall
)

$ErrorActionPreference = "Stop"
$Root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$Dist = Join-Path $Root "dist"
$Bundle = Join-Path $Dist "BILEStudio"
$Stage = Join-Path $Dist (".BILEStudio-" + [Guid]::NewGuid().ToString("N"))

if ((Test-Path -LiteralPath $Dist) -and
    ((Get-Item -LiteralPath $Dist).Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
    throw "Build output must remain within the checkout: $Dist"
}
if (Test-Path -LiteralPath $Bundle) {
    throw "Choose a fresh build checkout or move the existing candidate bundle: $Bundle"
}

& (Join-Path $PSScriptRoot "build_windows.ps1") -Python $Python -NoInstall:$NoInstall
New-Item -ItemType Directory -Path $Stage | Out-Null
Push-Location $Root
try {
    Copy-Item -LiteralPath (Join-Path $Dist "BILEWorkbench") -Destination (Join-Path $Stage "PySide6") -Recurse
    foreach ($Shell in @(
        @{ Directory = "Cli"; Project = "WC4.AnimationStudio.Cli" },
        @{ Directory = "Wpf"; Project = "WC4.AnimationStudio.Editor" }
    )) {
        $Project = Join-Path $Root ("dotnet/src/{0}/{1}.csproj" -f $Shell.Directory, $Shell.Project)
        $Output = Join-Path $Stage $Shell.Directory
        & dotnet publish $Project --configuration Release --no-self-contained --output $Output
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $Output ($Shell.Project + ".exe")) -PathType Leaf)) {
            throw "Could not build $($Shell.Project)"
        }
    }

    foreach ($File in @("README.md", "LICENSE", "LICENSES", "RELEASE_PROCESS.md")) {
        Copy-Item -LiteralPath (Join-Path $Root $File) -Destination $Stage -Recurse
    }
    $Cli = Join-Path $Stage "Cli/WC4.AnimationStudio.Cli.exe"
    $Api = & $Cli sprite-api | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $Api.schema -ne "WC4AnimationStudioCli/v1") {
        throw "The staged CLI failed the protocol check."
    }

    [System.IO.Directory]::Move($Stage, $Bundle)
    Write-Host "BILE Studio candidate created at $Bundle"
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $Stage -PathType Container) {
        $ResolvedStage = (Resolve-Path -LiteralPath $Stage).Path
        $ResolvedDist = (Resolve-Path -LiteralPath $Dist).Path
        if (-not ((Get-Item -LiteralPath $ResolvedStage).Attributes -band [System.IO.FileAttributes]::ReparsePoint) -and
            (Split-Path -LiteralPath $ResolvedStage) -eq $ResolvedDist -and
            (Split-Path -Leaf $ResolvedStage) -match '^\.BILEStudio-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $ResolvedStage -Recurse
        }
    }
}
