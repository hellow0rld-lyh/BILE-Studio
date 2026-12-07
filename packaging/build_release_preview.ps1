[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$Root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Push-Location $Root
try {
    $Commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $Commit -notmatch '^[0-9a-f]{40}$') {
        throw "Could not resolve the release source revision."
    }
    if (git status --porcelain) {
        throw "Build the release preview from a clean checkout."
    }

    $Output = Join-Path $Root "dist"
    $Name = "BILEStudio-Windows-x64-preview"
    $Zip = Join-Path $Output "$Name.zip"
    $Checksum = "$Zip.sha256"
    if ((Test-Path -LiteralPath $Zip) -or (Test-Path -LiteralPath $Checksum)) {
        throw "The release preview output already exists."
    }

    New-Item -ItemType Directory -Force -Path $Output | Out-Null
    $Stage = Join-Path $Output (".preview-" + [Guid]::NewGuid().ToString("N"))
    $Bundle = Join-Path $Stage $Name
    New-Item -ItemType Directory -Path $Bundle | Out-Null

    # This archive provides the matching first-party source and build scripts.
    $SourceZip = Join-Path $Stage "source.zip"
    git archive --format=zip --output=$SourceZip $Commit
    if ($LASTEXITCODE -ne 0) {
        throw "Could not archive the corresponding first-party source."
    }
    Expand-Archive -LiteralPath $SourceZip -DestinationPath (Join-Path $Bundle "Source")

    foreach ($Shell in @(
        @{ Directory = "Cli"; Project = "WC4.AnimationStudio.Cli" },
        @{ Directory = "Wpf"; Project = "WC4.AnimationStudio.Editor" }
    )) {
        $Project = "dotnet/src/$($Shell.Directory)/$($Shell.Project).csproj"
        $Published = Join-Path $Bundle $Shell.Directory
        dotnet publish $Project -c Release --no-self-contained -p:UseAppHost=false -p:DebugType=None --output $Published
        if ($LASTEXITCODE -ne 0) {
            throw "Could not publish $($Shell.Project)."
        }

        $Names = @((Get-ChildItem -LiteralPath $Published -Force).Name)
        $Expected = @(
            "$($Shell.Project).dll",
            "$($Shell.Project).deps.json",
            "$($Shell.Project).runtimeconfig.json",
            "WC4.AnimationStudio.Core.dll",
            "WC4.AnimationStudio.ProjectModel.dll",
            "WC4.AnimationStudio.Compiler.dll",
            "WC4.Runtime.AnimationData.dll",
            "WC4.Runtime.AnimationPresentation.dll"
        )
        if (Compare-Object @($Expected | Sort-Object) @($Names | Sort-Object)) {
            throw "Unexpected application or runtime files in $($Shell.Directory)."
        }
    }

    $Cli = Join-Path $Bundle "Cli/WC4.AnimationStudio.Cli.dll"
    $Api = dotnet $Cli sprite-api | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $Api.schema -ne "WC4AnimationStudioCli/v1") {
        throw "The packaged CLI failed its protocol check."
    }
    $Instructions = Get-Content -LiteralPath "packaging/PREVIEW.md" -Raw
    $Instructions.Replace("SOURCE_COMMIT_PLACEHOLDER", $Commit) |
        Set-Content -LiteralPath (Join-Path $Bundle "START-HERE.md") -Encoding utf8
    Copy-Item -LiteralPath @(
        (Join-Path $Bundle "Source/LICENSE"),
        (Join-Path $Bundle "Source/LICENSES")
    ) -Destination $Bundle -Recurse

    $StageZip = Join-Path $Stage "$Name.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $Bundle, $StageZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Move-Item -LiteralPath $StageZip -Destination $Zip
    $Hash = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$Hash  $Name.zip" | Set-Content -LiteralPath $Checksum -Encoding ascii
    Write-Host "Release preview built from $Commit"
    Write-Host "$Hash  $Name.zip"
}
finally {
    Pop-Location
}
