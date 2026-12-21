# DackelFXP archive add-ins

Choose one or both `.dackeladdon` files from the release downloads. Each file registers a DackelFXP integration. Use **Download recommended package** to get the corresponding command-line tool, or select a copy you already have.

## 7-Zip extraction

- **Windows** — Install 7-Zip for your architecture. In a default installation, the executable is `C:\Program Files\7-Zip\7z.exe`. [Official 7-Zip downloads](https://www.7-zip.org/download.html)
- **Linux and macOS** — Download and extract the console build for your platform. Select `7zz` from the extracted folder. If your distribution already provides 7-Zip, you can select its installed `7zz` or `7z` executable instead. [Official 7-Zip downloads](https://www.7-zip.org/download.html)
- Import `DackelFxp-7-Zip.dackeladdon` in DackelFXP.

## PAR2 verification and repair

- **Windows, par2cmdline (default)** — Download the matching portable `win-x64.zip` or `win-arm64.zip` and extract it into a permanent folder. Select the extracted `par2.exe`. [Official par2cmdline releases](https://github.com/Parchive/par2cmdline/releases/latest)
- **Windows, MultiPar (optional)** — Install MultiPar or extract its portable ZIP. Select **MultiPar** under **PAR2 tool** and browse to `par2j64.exe` or `par2j.exe` in that folder. [Official MultiPar releases](https://github.com/Yutaka-Sawada/MultiPar/releases/latest)
- **Linux and macOS** — Install `par2cmdline` through your package manager or extract the corresponding release archive. Select the installed or extracted `par2` executable. [Official par2cmdline releases](https://github.com/Parchive/par2cmdline/releases/latest)
- Import `DackelFxp-PAR2.dackeladdon` in DackelFXP if it is not already installed. The same add-in handles both backends. The executable paths are saved separately, so you can switch back without browsing again.

MultiPar publishes Windows builds. DackelFXP uses par2cmdline for native PAR2 repair on Linux and macOS.

## Enable or remove an add-in

1. Open **Settings → Add-ins → Import** and open the downloaded add-in file.
2. Choose **Download recommended package**. For a supported portable package, confirm the download. DackelFXP checks the publisher's release checksum, extracts into a versioned subfolder of the location shown in Settings, and fills in the executable path. For 7-Zip on Windows, run the official installer from your browser downloads. DackelFXP checks the installation folder recorded in Windows and fills in an empty executable path when you return to Settings.
3. For a manually installed or extracted copy, choose **Browse** to select the executable. **Find installed tool** also checks standard install locations.
4. Enable **Run after downloads**, then **Save**.

Detection checks file paths without starting a tool or changing settings. Review any suggested path before selecting it.

On Windows, DackelFXP checks the MultiPar installer's registered location and looks for par2cmdline in standard install folders and in your Windows `PATH`. If you unpack par2cmdline into a custom folder, select **Choose folder…** and point to the folder containing `par2.exe`. Use **Browse** to select MultiPar's executable directly.

If both are enabled, PAR2 repair runs first. Use the log to see the results. DackelFXP keeps the downloaded files and writes repaired or extracted files to separate folders.

Clear **Run after downloads** to pause the integration and keep its configured path. **Remove** deletes its DackelFXP configuration. You can keep using the separately installed tool.
