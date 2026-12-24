# FocusGuard

Block distracting websites and Windows applications on a schedule. Set daily limits, put a short wait before opening an app, or require a countdown before you can change your rules.

**[Download for Windows x64](https://github.com/rubjy/FocusGuard/releases/download/v1.11.0/FocusGuard-1.11.0-Setup-x64.exe)** · [Website](https://rubjy.github.io/FocusGuard/) · [Release notes and checksums](https://github.com/rubjy/FocusGuard/releases/tag/v1.11.0) · [Full guide](GUIDE.md)

FocusGuard runs locally. It has no account, subscription, or telemetry. Rules and usage records stay on your PC.

![FocusGuard's Groups screen showing sample website and application schedules](docs/groups.png)

## What you can do

- **Set a routine.** Block games on weekday mornings, or allow only study sites during a class. Add several time periods to a group or schedule one across midnight.
- **Limit a habit.** Give each site or app a daily number of openings or minutes. Add a delay that grows with each opening.
- **Make changes deliberate.** Settings Lock requires you to keep the dashboard open for a chosen duration before changing protected settings. Closing it to the tray resets the wait.
- **Manage lists.** Paste domains, import a text file, or move sites and applications between groups. Pause a group without losing its entries or usage.

## Install and try a rule

FocusGuard targets **64-bit Windows 10 22H2 and Windows 11** with .NET Framework 4.8. Windows 11 and a full elevated installation have not been verified end to end. The offline installer is **unsigned** and needs administrator approval to install the Windows service. You can [check the download](#verify-the-download) or build from source.

1. Run the setup file from the Windows account that will manage your rules. A new installation starts with an empty Default group and browser protection off.
2. Open **Groups → New group**. Choose **Blacklist**, name the group *Study hours*, and enter `Mon,Tue,Wed,Thu,Fri 09:00-12:00`. Leave both daily limits at zero to block immediately during those hours.
3. Save the group, then add a website or application. Save your work first. FocusGuard can close a running application when its allowance ends.
4. For websites, enable **Settings → Enable browser protection**, restart the browser, and select **Check browser routing**. Try one allowed site and one blocked site before turning on Settings Lock.

### What to expect

Browser protection configures machine-wide proxy policies for Chrome, Edge, Firefox, and Brave. A VPN, existing proxy, or managed browser may interfere. Only traffic routed through the proxy is covered. FocusGuard checks destination hostnames and ports and leaves HTTPS content encrypted. Site limits track open network connections, so background requests can use time.

An active website whitelist limits browsing to listed sites and any applicable exceptions. An empty whitelist can block most sites. Application whitelists leave unrelated apps alone. See [rule priority and examples](GUIDE.md#groups-schedules-and-limits) and [browser coverage](GUIDE.md#browser-coverage-and-verification).

Closing the dashboard leaves enforcement running in the tray. **Quit** stops it and releases browser routing. Windows administrators retain control of the machine.

## Update or remove

Run setup again to update or repair an installation while keeping rules and usage history. To remove the app, use **Windows Settings → Apps → FocusGuard Desktop → Uninstall** or the [standalone uninstaller](https://github.com/rubjy/FocusGuard/releases/download/v1.11.0/FocusGuard-1.11.0-Uninstall-x64.exe). **Uninstalling deletes local settings and usage history.** Restart your browsers after removal.

## Verify the download

In PowerShell, open the folder containing the downloaded file and run

```powershell
Get-FileHash .\FocusGuard-1.11.0-Setup-x64.exe -Algorithm SHA256
```

Compare the result with [SHA256SUMS.txt](https://github.com/rubjy/FocusGuard/releases/download/v1.11.0/SHA256SUMS.txt). A matching hash confirms the file matches the published bytes. It does not authenticate the publisher.

## Build and test

On 64-bit Windows with .NET Framework 4.8, open PowerShell in the repository root and run

```powershell
.\build.ps1 -Test
```

The script uses the Framework C# compiler without NuGet packages. It writes the offline setup program, uninstaller, desktop app, service, and tests to `build\`. The desktop app requires the installed service. The installer embeds [the full guide](GUIDE.md) as its local README.

To check the proxy against a local HTTPS test site, run `python tests/https.py` after building with Python 3 and OpenSSL on your PATH. Read the [verification notes](VERIFICATION.md) for test coverage and remaining manual checks.

[Architecture notes](PLAN.md) · [Report a problem](https://github.com/rubjy/FocusGuard/issues) · [Project website files](docs)

If you report a bug, include your Windows and browser versions, the FocusGuard version, and a minimal example using sample domains. Omit personal rules, paths, and browsing records.

## License

FocusGuard, including the source code and Windows binaries for version 1.11.0, is available under the [BSD Zero Clause License (0BSD)](LICENSE). You can use, modify, redistribute, and sell it without giving credit or publishing your changes. The software comes without warranty.
