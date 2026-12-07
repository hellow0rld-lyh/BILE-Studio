# BILE Studio source and licensing

BILE Studio combines the imported Workbench and the .NET animation toolchain
under GPL-3.0-only. The complete GNU license is in [LICENSE](../LICENSE).
The [legacy MIT notice](../LICENSES/MIT.txt) preserves the original 2026
3136818780 copyright and permission notice for the imported Workbench.

## Source lineage

The Python application, its public tests and its documentation descend from
Workbench commit `4b5210459f6b5b13ee8fff54d13867292dc4a7b0`. That history includes
the original annotated tag `v0.1.0-rc.1`. [Legacy Workbench release](https://github.com/hellow0rld-lyh/EasyTech-BILE-PySide6-Desktop/releases/tag/v0.1.0-rc.1)

The one-time authorized .NET source export uses Reconstruction commit
`ce903b86a1ca8c650d1ee5025f6517768dbd40fc`. The source blobs were taken from the
pinned commit. The standalone Git history contains only the public Workbench
lineage and BILE Studio commits.

| Origin under Reconstruction | BILE Studio destination |
| --- | --- |
| AnimationStudio Core, ProjectModel and Compiler | `dotnet/src/Core` |
| Runtime AnimationData parser and models | `dotnet/src/Core/Format` |
| Runtime AnimationPresentation animation player | `dotnet/src/Core/Playback` |
| AnimationStudio CLI and WPF | `dotnet/src/Cli` and `dotnet/src/Wpf` |
| AnimationStudio synthetic tests | `dotnet/tests/Core` |

The export excludes Runtime.Data, the original game asset loader, formation
playback, native probes and captures, private report fixtures, credentials and
original game resources. The bounded research export still requires an exact,
externally supplied donor or qualified profile. Existing project schemas,
managed assembly names and the `WC4AnimationStudioCli/v1` handshake remain
compatible. General new BILE generation remains NoGo.

## Dependency license checks

The managed production projects build against .NET 8 and Windows Desktop.
Their NuGet test tools declare Apache-2.0 for xUnit and its Visual Studio
runner, and MIT for Microsoft.NET.Test.Sdk.

The local Python validation used PySide6 and Shiboken6 6.12.1, Pillow 13.0.0,
NumPy 2.5.5, defusedxml 0.7.1 and PyInstaller 6.22.3. Pillow declares MIT-CMU,
NumPy's wheel declares BSD-3-Clause and additional notices, and defusedxml
declares the Python Software Foundation license. Qt for Python provides
open-source GPL/LGPL terms. The PyInstaller exception permits packaging
subject to the dependency licenses. [Qt for Python license notices](https://doc.qt.io/qtforpython-6/licenses.html) · [PyInstaller license](https://pyinstaller.org/en/stable/license.html)

The build includes the project GPL and legacy MIT notices. Review the actual
Qt modules, native libraries, third-party notices and corresponding source
for the intended binary distribution during release qualification. See
[build and release](../RELEASE_PROCESS.md).
