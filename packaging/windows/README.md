# Windows Feature Preview installer

From the repository root, publish a Windows x64 build and compile the installer with Inno Setup 6.7 or newer. Run the commands from PowerShell with `dotnet` and `ISCC.exe` on your `PATH`. Set the same base version and preview revision for both commands.

```powershell
dotnet publish src/DackelFxp.App -c Release -r win-x64 -o artifacts/win-x64 -p:Version=1.3.0-preview.8
ISCC.exe /DBaseVersion=1.3.0 /DPreviewRevision=8 packaging/windows/FeaturePreview.iss
```

The installer goes in `artifacts`. It registers a per-user Feature Preview with a versioned Start menu shortcut. An upgrade replaces earlier Feature Preview shortcuts and keeps the existing app profile. If the install folder changes, Setup copies the previous portable profile into an empty destination. Upgrades also respect a profile previously moved out of portable mode.

On a fresh install, Setup can seed the preview with app preferences from the earlier SFTP Preview or the user’s DackelFXP configuration. The earlier preview’s protected site list remains in its own profile. The preview package is built separately from the release archives.
