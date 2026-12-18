# Groundfly Setup for Windows x64

`Groundfly-Setup.exe` installs Groundfly for the current user on 64-bit Windows 10 build 19041 or newer, including Windows 11. The Simplified Chinese wizard offers one optional desktop shortcut. The Start menu shortcut is always included. The finish page offers to open Groundfly once. Setup does not register a login task, request administrator rights, change Windows security settings or grant microphone access.

The installation lives in `%LOCALAPPDATA%\Programs\Groundfly`. To update, exit Groundfly from the wing and run the new installer. The app appears in **Settings → Apps → Installed apps**. Uninstalling keeps settings in `%LOCALAPPDATA%\Groundfly`. Clear saved credentials in Groundfly settings before uninstalling if you want to remove them.

### First use

Click the wing or press **Ctrl+Alt+G**. Enter the Qwen API key and **API Host** from the same Beijing workspace. The host field also accepts a Beijing workspace ID or its Base URL. Local encrypted storage is optional. Changes take effect when you save. Click the wing again to start. If Windows needs microphone access, follow the prompt and try again. When asked to allow desktop collaboration, review the choices and select **允许并开始**. Wait for **正在听**, then say “Open Notepad”.

Press **Esc** to end collaboration. Right-click the wing and choose **退出 Groundfly** to exit.

The [release](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) contains one installer ZIP. Exit the old portable app, extract the new ZIP and run **`Groundfly-Setup.exe`**. This build is unsigned. Compare the published SHA-256 with `Get-FileHash .\Groundfly-Setup.exe` before running it. A checksum establishes file integrity only when obtained from a trusted source.

## Build

Use PowerShell 7.4 or later on Windows x64. Start in the repository root with the verified `artifacts/app` output from [Windows validation](../scripts/test-windows.ps1) at the same Git revision.

```powershell
./installer/build.ps1
```

The script checks the executable, commit and version against the portable package before compiling. It writes `artifacts/installer/Groundfly-Setup.exe` and a separate `artifacts/installer/SHA256SUMS.txt`. The installed folder contains the app, the portable executable checksum, third-party notices and installer licenses. The portable archive is an intermediate build artifact used by Windows tests.

### Cross-publish a portable archive

For a limited build check on Linux, use a clean checkout, .NET 10 and Python 3.11 or later. Run from the repository root. Start with a fresh output folder.

```sh
dotnet publish src/Groundfly.Windows -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -o artifacts/app
python3 -B -m scripts.pack_portable
```

The packager checks the release number, manifest, x64 header, Git revision and .NET bundle. It adds the runtime notices, checks all four files after extraction and prints SHA-256 digests for the executable and versioned archive. The check does not run WPF, test setup or certify a publisher. Use the Windows job for release acceptance.

## Hosted Windows acceptance test

Run this step after building both artifacts in the credential-free `Windows validation` job. The script refuses to install on a development machine.

```powershell
./installer/test.ps1
```

The probe uses Windows PowerShell for its built-in UI Automation assemblies. On an elevated runner it launches a restricted child under the same account. The child must have medium integrity and no enabled Administrators membership before setup can run.

1. Install with default choices. Compare the files with the portable build. Verify the Start menu shortcut, per-user uninstall registration and absence of a desktop shortcut or login entry.
2. Reinstall in place with the desktop shortcut selected. Check both shortcuts, the payload, the first-use preference and a temporary marker in the profile location. The probe creates this marker only when the file is absent. It contains a random test identifier.
3. Start the installed app without arguments. Locate its wing and configuration control. Reveal the exit button by hovering or, if the hosted desktop restricts the cursor, keyboard focus. Invoke the visible button, check the process exit code and watch for a restart. The separate portable test exercises the physical pointer.
4. Uninstall silently. Verify that files, shortcuts and registration are gone, Groundfly has exited, and a temporary marker in the user data directory survived. Remove only the test marker.

An optional rehearsal uses the installer from [the verified 0.1.0 build](https://github.com/Wimen/groundfly/actions/runs/50067905941) at `artifacts/previous/Groundfly-Setup.exe` on the isolated Windows runner. The probe checks the pinned installer digest before launch, verifies the installed 0.1.0 executable, then updates it in place and checks the shortcuts, new version, retained profile marker, launch and uninstall. The default test works without this archive.

The main build and the manual `installer_only` run use the Chinese wizard for the first installation. The test captures only the Install and Finish pages, keeps the default options and checks that Finish opens exactly one installed app. Reinstallation and uninstallation are silent.

The manual rehearsal also sets `GROUNDFLY_FIRST_VOICE=1`. On a clean runner, [FirstVoice.ps1](FirstVoice.ps1) opens setup from Quick Start and fills the two fields with synthetic values for this process only. It clicks the configured wing, cancels the permission prompt or dismisses microphone help, and checks the return to standby without a saved profile or grant. It never grants access, changes Windows settings or connects to a provider. Actual voice interaction, SmartScreen and managed device policies need separate checks.

## Compiler and licenses

- [Inno Setup 6.7.1](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_1) is present on the [hosted Windows image](https://github.com/actions/runner-images/blob/win25-vs2026/20261207.335/images/windows/Windows2025-VS2026-Readme.md). Local builds use the default `Program Files (x86)\Inno Setup 6` installation. Only the hosted validation job may download the official compiler when needed. The script checks its pinned [Microsoft WinGet SHA-256](https://github.com/microsoft/winget-pkgs/blob/master/manifests/j/JRSoftware/InnoSetup/6.7.1/JRSoftware.InnoSetup.installer.yaml) before extracting it in portable mode.
- The [Inno Setup license](third-party/inno-setup-license.txt) permits commercial use subject to its redistribution terms. The maintainers [request a commercial license purchase](https://jrsoftware.org/inno-setup/purchase) for commercial use and describe it as voluntary. The installer retains the original Inno Setup acknowledgments.
- The Simplified Chinese message file is [the upstream translation by Zhenghan Yang](https://github.com/jrsoftware/issrc/blob/dc47b555e51186bc4652ca88bbba6dfc04435b43/Files/Languages/ChineseSimplified.isl). Its [MIT notice](third-party/chinese-translation-license.txt) and the Inno Setup license ship with the installation. Groundfly-specific copy is kept in [Groundfly.iss](Groundfly.iss).
