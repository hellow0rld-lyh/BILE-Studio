# BILE Studio Windows x64 preview

Source revision `SOURCE_COMMIT_PLACEHOLDER`. The full source and build
scripts for the assemblies in this preview are in `Source`.

## Start WPF and the CLI

Install the Windows x64 .NET 8 Desktop Runtime. Open PowerShell in this
directory and run:

```powershell
dotnet .\Wpf\WC4.AnimationStudio.Editor.dll
dotnet .\Cli\WC4.AnimationStudio.Cli.dll sprite-api
```

## Start PySide6

With Python 3.11, 3.12 or 3.13 installed, run the following from this
directory. Pip installs the dependencies from its configured upstream index.

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e .\Source
.\.venv\Scripts\bile-workbench.exe
```

To enable shared Core features, opt in to the included CLI and then launch
PySide6. The frontend uses the installed dotnet host for the managed assembly.

```powershell
$env:BILE_CORE_CLI = (Resolve-Path .\Cli\WC4.AnimationStudio.Cli.dll).Path
.\.venv\Scripts\bile-workbench.exe
```

The pre-release is unsigned. Existing-BILE byte preservation and the
restricted overlay workflow apply. General new BILE generation remains NoGo.
