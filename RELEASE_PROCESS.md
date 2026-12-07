# BILE Studio build and release

## Verify a source revision

Build the independent solution on Windows with the .NET 8 SDK. Run the managed
tests and the Python suite against the executable from that build.

```powershell
dotnet build BILE.Studio.sln -c Release
dotnet test BILE.Studio.sln -c Release --no-build
$env:QT_QPA_PLATFORM = 'offscreen'
$env:WC4_ANIMATION_TEST_CLI = (Resolve-Path dotnet/src/Cli/bin/Release/net8.0/WC4.AnimationStudio.Cli.exe).Path
python -m pip check
python -m unittest discover -s tests
python tools/validate_repository_boundary.py
git diff --check
```

The Windows CI workflow tests Python 3.11–3.13 and builds the one-folder
PySide6 application. The imported Workbench release tag v0.1.0-rc.1 identifies
the old public MIT release. Keep its commit and tag immutable.

## Build local candidates

Run packaging/build_studio_windows.ps1 on Windows to build one candidate with
PySide6, CLI and WPF in dist/BILEStudio. Keep the directory layout and license
notices together. The CLI requires the .NET 8 runtime. WPF requires the Windows
Desktop .NET 8 runtime.

Open PySide6/BILEWorkbench.exe or Wpf/WC4.AnimationStudio.Editor.exe. To use
the shared Core features from PySide6, choose Cli/WC4.AnimationStudio.Cli.exe
when prompted or set BILE_CORE_CLI to its full path. The existing
packaging/build_windows.ps1 entry point also builds PySide6 alone.

## Build the Windows preview ZIP

The CI packaging job verifies the frozen local candidate, then runs
packaging/build_release_preview.ps1 from the same clean commit. This produces
a ZIP and SHA-256 with framework-dependent CLI and WPF assemblies, matching
source and PySide6 setup instructions. Install .NET, Python and PySide6
dependencies separately. The frozen PyInstaller candidate stays in the build
environment pending a separate review of its third-party binaries.

## Publication approval

CI builds and tests candidates. A formal release requires separate
authorization for the destination, version and artifacts. Before a release,
record the exact source commit and artifact SHA-256s, review the complete
distribution for private or original game assets, and verify the bundled
third-party license notices and corresponding-source obligations for the
specific dependency versions. See [product governance](PRODUCT_GOVERNANCE.md)
and [provenance](docs/PROVENANCE.md).

Report automated passes, fixture-dependent skips, desktop interaction and
target-game acceptance separately. Describe an unsigned build as unsigned.
Stable releases require recorded human desktop acceptance. Target-game claims
require evidence for the exact compatible format or game scope.
