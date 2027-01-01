[![Documentation](https://img.shields.io/badge/Documentation-–?style=for-the-badge&logo=gitbook&color=blue)](https://tomandes.eu/KASPARDocs/)
![Logo](https://github.com/tomandesMSH/KASPAR/blob/main/files/kasparlogo.png?raw=true)

## About

KASPAR is a Windows utility for tweaking settings that aren't exposed in the standard UI. It lets advanced users modify registry keys and other system options safely, through a normal app instead of digging through `regedit` or Group Policy by hand.

## Features

- Modify Windows settings that are normally hidden or hard to reach
- Applies the registry changes for you
- Tweaks can be reverted

## Requirements

- Windows 10 or later
- [.NET SDK](https://dotnet.microsoft.com/download), if building from source (the app shell is [WinUI 3](https://learn.microsoft.com/windows/apps/winui/winui3/))

## Usage

Download `KASPAR-win-Setup.exe` from [Releases](https://github.com/tomandesMSH/KASPAR/releases), install it, and pick a script to run.

To run from source instead:

```
git clone https://github.com/tomandesMSH/KASPAR.git
cd KASPAR/src/KASPAR
dotnet run
```

### Command line

To set up several PCs the same way, export a profile on one of them and apply it from a terminal that runs as administrator:

```
start /wait KASPAR.exe --apply kaspar-profile.json
```

`--revert` turns the same tweaks off again, `--reapply` turns on again what Windows turned off, for example in an update, `--revert-all` turns off everything that was turned on with KASPAR and puts back the services, DNS servers, region, update pause, Windows version lock, power plan, wake settings, Windows features, startup apps, app permissions and right-click menu items changed with its tools, for example before you uninstall it, `--export` saves a profile, `--list` shows all tweaks with their state and `--help` lists the presets, which work in place of a file. The exit code is 0 when everything worked, 1 when a tweak failed or was left as it is, and 2 when nothing was started.

### After a Windows update

Windows updates sometimes turn tweaks off again. KASPAR shows that when you open it. To hear about it without opening KASPAR, turn on "Tell me at sign-in when Windows reverts tweaks" in the Profile menu. The check runs once at sign-in without administrator rights, changes nothing and does not keep running.

## Documentation

Full docs: https://tomandes.eu/KASPARDocs/
