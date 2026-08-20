# 4iInstaller

A reusable Windows installer builder for Flutter desktop applications.

`4iInstaller` is designed to be installed once on a Windows development computer and then used from PowerShell, Windows Terminal, or the VS Code terminal inside any Flutter project.

## Goal

```text
install 4iInstaller once
        ↓
cd into any Flutter Windows project
        ↓
4iinstaller init
        ↓
4iinstaller build
        ↓
YourApp-Setup-1.0.0.exe
```

The installed `4iinstaller.exe` is published as a self-contained Windows executable, so the .NET SDK is not required on machines that only use the finished CLI. Flutter and the normal Flutter Windows build prerequisites are still required because `4iinstaller build` runs `flutter build windows --release`.

## Commands

### Initialize a Flutter project

```powershell
4iinstaller init
```

Creates:

```text
installer\4iInstaller.json
```

The command reads what it can from the Flutter project and asks for the remaining application-specific installer information. It also generates a unique Windows Product ID for the project.

### Check the computer and project

```powershell
4iinstaller doctor
```

Checks the current Flutter project, `pubspec.yaml`, Flutter availability, Windows desktop support, installer configuration, and expected Windows build structure.

### Build an installer

```powershell
4iinstaller build
```

The version and build number are read from `pubspec.yaml`.

Example:

```yaml
version: 1.2.0+120
```

Typical output:

```text
installer\Output\YourApp-Setup-1.2.0.exe
installer\Output\YourApp_Setup.exe
```

### Show version

```powershell
4iinstaller version
```

## Project configuration

Each Flutter project owns its own small configuration file:

```text
installer\4iInstaller.json
```

Example:

```json
{
  "appName": "Example App",
  "publisher": "4iDeas",
  "publisherUrl": "https://www.4ideasapp.com",
  "exeName": "example_app.exe",
  "installFolder": "Example App",
  "productId": "GENERATED-UNIQUE-GUID",
  "fileAssociationExtension": "",
  "fileAssociationDescription": "",
  "releaseDirectory": "build\\windows\\x64\\runner\\Release",
  "outputBaseName": "Example-App-Setup",
  "stableOutputName": "Example-App_Setup.exe",
  "desktopShortcutDefault": true
}
```

Do not reuse a Product ID between different applications.

## Development

The CLI source is under `src/4iInstaller` and targets .NET 8. GitHub Actions builds a self-contained `win-x64` single-file executable.

To build the CLI source manually on Windows:

```powershell
dotnet publish .\src\4iInstaller\4iInstaller.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The .NET SDK is only needed to develop or rebuild the CLI itself; it is not required to use a published self-contained `4iinstaller.exe`.

## Status

Initial generic CLI implementation. The first migration target is 4iCAD, after which the same tool can be reused by other Flutter Windows projects.
