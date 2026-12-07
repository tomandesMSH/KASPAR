# KASPAR (Rust)

A Rust + [Slint](https://slint.dev) port of the WinUI 3 app in `src/KASPAR`. It offers the same tweaks, dialogs, splash screen, UAC relaunch and Velopack self-update.

## Build

Requires a recent stable Rust toolchain (edition 2024).

```
cd rust
cargo run            # debug build, with a console window for logs
cargo build --release
```

The release binary is `target/release/KASPAR.exe`. The app icon and the manifest (PerMonitorV2 DPI, Windows 10 compatibility) are embedded at build time from `assets/`.

From Linux you can cross-compile with MinGW:

```
rustup target add x86_64-pc-windows-gnu
sudo apt install gcc-mingw-w64-x86-64
cargo build --release --target x86_64-pc-windows-gnu
```

On Linux the UI also builds and runs natively, so you can preview it there. The tweaks only work on Windows; elsewhere they report "only available on Windows".

## Layout

| Path | What it is | Ported from |
| --- | --- | --- |
| `ui/main.slint` | Main window, cards, and all dialogs | `MainPage.xaml`, `RunProgressDialog.cs`, `Dialogs/*` |
| `ui/splash.slint` | Splash screen | `SplashWindow.xaml` |
| `ui/controls.slint`, `ui/theme.slint` | Buttons, radio options, progress bar, modal, colors | WinUI controls |
| `src/main.rs` | Startup, selection, run / revert / restore point, updater flow | `App.xaml.cs`, `MainPage.xaml.cs` |
| `src/dialogs.rs` | Interactive tweak dialogs | `Dialogs/*` |
| `src/catalog.rs` | The tweak list | `Models/ScriptCatalog.cs` |
| `src/tweaks/` | Registry, power plans, accounts, microphone, region, restore point | `Services/Tweaks/*` |
| `src/platform.rs` | Elevation, UAC relaunch, opening links | `Services/AdminService.cs`, `Services/DocsLauncher.cs` |
| `src/update.rs` | Velopack updates from GitHub releases | `Services/UpdateService.cs` |

## Releasing with Velopack

The updater reads the same GitHub releases as the C# app. Pack the release binary with `vpk`, using the same pack id as the existing C# releases so installed copies update across:

```
vpk pack --packId <same-id-as-C#-releases> --packVersion <version> --packDir target/release --mainExe KASPAR.exe --icon assets/AppIcon.ico
```
