# Groundfly Setup for Windows x64

`Groundfly-Setup.exe` installs Groundfly for the current user. The Simplified Chinese wizard offers one optional desktop shortcut. The Start menu shortcut is always included. The finish page offers to open Groundfly once. Setup does not register a login task, request administrator rights, change Windows security settings or grant microphone access.

The installation lives in `%LOCALAPPDATA%\Programs\Groundfly`. To update, exit Groundfly from the wing and run the new installer. The app appears in **Settings → Apps → Installed apps**. Uninstalling keeps settings in `%LOCALAPPDATA%\Groundfly`. Clear saved credentials in Groundfly settings before uninstalling if you want to remove them.

The installation and the portable ZIP use the same self-contained `Groundfly.exe`. Current builds are unsigned. Compare the published SHA-256 with `Get-FileHash .\Groundfly-Setup.exe` before running it. A checksum establishes file integrity only when obtained from a trusted source.

## Build

Use PowerShell 7.4 or later on Windows x64. Start in the repository root with the verified `artifacts/app` output from [Windows validation](../scripts/test-windows.ps1) at the same Git revision.

```powershell
./installer/build.ps1
```

The script checks the executable, commit and version against the portable package before compiling. It writes `artifacts/installer/Groundfly-Setup.exe` and a separate `artifacts/installer/SHA256SUMS.txt`. The installed folder contains the app, the portable executable checksum, third-party notices and installer licenses. The ZIP keeps its own extraction instructions and remains unchanged.

## Hosted Windows acceptance test

Run this step after building both artifacts in the credential-free `Windows validation` job. The script refuses to install on a development machine.

```powershell
./installer/test.ps1
```

The probe uses Windows PowerShell for its built-in UI Automation assemblies. On an elevated runner it launches a restricted child under the same account. The child must have medium integrity and no enabled Administrators membership before setup can run.

1. Install with default choices. Compare the files with the portable build. Verify the Start menu shortcut, per-user uninstall registration and absence of a desktop shortcut or login entry.
2. Reinstall in place with the desktop shortcut selected. Check both shortcuts and the payload again.
3. Start the installed app without arguments. Locate its wing and configuration control. Reveal the exit button by hovering or, if the hosted desktop restricts the cursor, keyboard focus. Invoke the visible button, check the process exit code and watch for a restart. The separate portable test exercises the physical pointer.
4. Uninstall silently. Verify that files, shortcuts and registration are gone, Groundfly has exited, and a temporary marker in the user data directory survived. Remove only the test marker.

The main build and the manual `installer_only` run use the [Chinese wizard](../docs/windows-setup.png) for the first installation. The test captures just the installer pages and invokes Install and [Finish](../docs/windows-ready.png) without changing the default options. It also checks that the automatic launch opens one installed app. The reinstall and uninstall are silent. The test never enters an API key or starts a voice session. A download with Windows SmartScreen or device management policies requires a separate check.

## Compiler and licenses

- [Inno Setup 6.7.1](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_1) is present on the [hosted Windows image](https://github.com/actions/runner-images/blob/win25-vs2026/20261207.335/images/windows/Windows2025-VS2026-Readme.md). Local builds use the default `Program Files (x86)\Inno Setup 6` installation. Only the hosted validation job may download the official compiler when needed. The script checks its pinned [Microsoft WinGet SHA-256](https://github.com/microsoft/winget-pkgs/blob/master/manifests/j/JRSoftware/InnoSetup/6.7.1/JRSoftware.InnoSetup.installer.yaml) before extracting it in portable mode.
- The [Inno Setup license](third-party/inno-setup-license.txt) permits commercial use subject to its redistribution terms. The maintainers [request a commercial license purchase](https://jrsoftware.org/inno-setup/purchase) for commercial use and describe it as voluntary. The installer retains the original Inno Setup acknowledgments.
- The Simplified Chinese message file is [the upstream translation by Zhenghan Yang](https://github.com/jrsoftware/issrc/blob/dc47b555e51186bc4652ca88bbba6dfc04435b43/Files/Languages/ChineseSimplified.isl). Its [MIT notice](third-party/chinese-translation-license.txt) and the Inno Setup license ship with the installation. Groundfly-specific copy is kept in [Groundfly.iss](Groundfly.iss).
