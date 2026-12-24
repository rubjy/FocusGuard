# FocusGuard Desktop

FocusGuard is a local Windows distraction blocker for x64 Windows 10 22H2 and Windows 11. It includes a WinForms dashboard, a notification-area interface and an on-demand enforcement service. The offline installer includes the application binaries. It uses the .NET Framework 4.8 runtime supplied with these Windows versions.

## Install and try a rule

1. Run the full **FocusGuard-1.11.0-Setup-x64.exe** from the Windows account that should manage the rules. Approve the administrator prompt. The same installer handles a new installation, a reinstall and repair of a partially removed copy. It registers **FocusGuard Desktop Enforcement**, a Start menu shortcut and a sign-in tray entry. The installer is unsigned.
2. Open **Groups**. Double-click a group, or choose **New group**. Under **Group settings**, choose **Blacklist** or **Whitelist**, then set its schedule and daily limits. Saving a new group opens its member list.
3. Inside the group, choose **Add website** or **Add application**. Use **Bulk add websites** to paste domains or **Import .txt** to import them from a file.
4. In **Settings**, select **Enable browser protection** and restart your browsers. A fresh installation starts with an empty Default blacklist group and browser protection off.
5. Open **Settings Lock**, choose a duration and turn on **Settings lock**. The window immediately shows a large countdown. Keep it open until the timer expires and the controls return.

Applications may lose unsaved work when a session ends. Closing the dashboard hides it in the notification area. Right-click the tray icon for **Open** and **Quit**. Open shows the dashboard. Quit releases FocusGuard’s browser proxy settings, stops application and website enforcement, stops the Windows service and exits the tray. Opening FocusGuard from Start or at the next configured sign-in starts the service and uses your saved rules again.

## Desktop preferences

In **Settings**, turn on **Start FocusGuard when I sign in** to launch it in the tray and resume your saved rules when you sign in to Windows. Turn it off to start FocusGuard yourself from the Start menu. The switch affects future sign-ins. A fresh install enables it by default. Reinstalling preserves your existing Windows startup choice, including a choice made in Windows Startup Apps. The settings lock also covers this switch.

In **Settings**, turn on **Hide Quit from the tray menu** to show only **Open** when you right-click the icon. Clear the checkbox to restore **Quit**. Select **Switch to dark mode** to change FocusGuard’s appearance immediately. The button then offers **Switch to light mode**. Both choices are saved locally and follow the settings lock. Windows supplies the appearance of system file pickers and message boxes.

## Groups, schedules and limits

Open a group and select **Turn group off** to pause the entire group. Select **Turn group on** to resume it. Both buttons save immediately. Your websites, apps, individual member settings, schedule, daily limits and usage history stay in place. A group applies while enabled and inside its schedule, until its optional end date. An application or website may belong to multiple groups.

**Remove group** deletes the group and its website and application entries after one confirmation. This also works for Default or the last remaining group. Entries in other groups and recorded usage survive deletion. To keep selected entries in a different group, choose **Move to group** before removing their current group.

| Active rule | Result |
| --- | --- |
| One or more whitelist groups are active | A website must match an active entry in at least one of those groups, even if a blacklist would allow more time. The winning whitelist group's limits and opening controls apply. An empty active whitelist permits no ordinary sites on its own. |
| No whitelist group is active | A matching blacklisted website can use its daily openings and minutes. With both limits at zero, it is blocked immediately. Other websites can open. |
| Application matches a whitelist | The winning whitelist group's schedule, limits and opening controls apply. With no limits or opening controls, the app runs freely. |
| Application matches only a blacklist | The app closes during the group's schedule unless the group permits controlled use through a daily limit, intentional opening or interruption interval. |
| Application matches no active entry | The app runs freely, including while a whitelist is active. |

Zero disables an individual daily cap. Each distinct target keeps its daily usage across groups and group changes.

For apps and whitelisted sites, clearing **Stop apps and whitelisted sites at the daily limit** permits an intentional confirmation for extra use. An opening cap allows the last admitted session to continue. A time cap interrupts use when its minutes run out.

Delays can increase per counted opening up to the configured maximum. An approved opening can start within 45 seconds. A completed countdown must be claimed within two minutes. For an executable selected by full path, the service matches that path. Name rules match executables with that basename in the owner's interactive sessions. Several processes for one target share a session until the last one closes. Relaunching from the prompt starts the executable as the desktop user. Document paths, command-line arguments and launcher-specific state from the original attempt are not replayed.

### Windows tools

Inside a group, choose **Add application**. Select **Installed** or **Running**, browse to an executable, or enter its name. You can add Task Manager (`taskmgr.exe`), Command Prompt (`cmd.exe`), PowerShell (`powershell.exe` or `pwsh.exe`), Registry Editor (`regedit.exe`), Windows Settings (`SystemSettings.exe`) and other Windows tools. To cover management consoles such as Services and Group Policy Editor, add their shared executable, `mmc.exe`. A name rule covers all matching paths. A full path selects that copy alone.

FocusGuard reserves its desktop app, enforcement service, installer and uninstaller. Windows tools follow the owning group's schedule, limits and whitelist precedence. The service checks process starts and reconciles running tools every two seconds. It verifies the user's interactive logon and Windows critical-process status, and closes a denied application using the same process handle. A short command may finish before the service acts.

For File Explorer, FocusGuard minimizes a blocked folder window when it comes to the foreground. The desktop and taskbar continue running. Shared Windows hosts and Windows Security interfaces also use foreground-window rules so their background work can continue. Keep the FocusGuard tray app running for these window rules. Process rules apply to the owner's interactive logon. Windows-critical processes, system services, other accounts and the Windows secure desktop are outside that scope.

The desktop sensor samples the Windows foreground process once per second. If the sensor disappears for more than four seconds, the service conservatively charges each running restricted target until the sensor reconnects. Application opening limits count admitted sessions. The statistics page shows openings, time and rate-limited block notices. Local statistics keep the latest 90 recorded usage days. Time is checkpointed every 15 seconds and on a clean service stop. A sudden power loss can lose the last uncheckpointed usage interval. Daily opening quotas are checkpointed when consumed.

### Weekly schedule

Enter one weekly period per line, or select **Show period builder and end date** to add periods by weekday and time. For example:

    Mon,Tue,Wed,Thu,Fri 09:00-12:00
    Mon,Tue,Wed,Thu,Fri 13:00-17:00
    Fri,Sat 21:00-07:00

An empty schedule applies continuously. An overnight period belongs to its start day. Equal times span 24 hours from the selected start day. Ends are exclusive. For a temporary group, check the **End permanently at** field. The daily reset time is in **Settings**. Weekly periods follow the Windows local clock, including daylight-saving changes. The repeated local hour matches its schedule both times. The settings wait uses elapsed time measured by the service.

## Websites

Use the **List type** setting in each group to run whitelists and blacklists at the same time. Websites on active whitelists take priority over every blacklist match. While a whitelist is active, pausing a member or disabling it removes its allowance unless another active whitelist entry covers it. Disabling an entire group or reaching the end of its schedule releases that group's rules.

Within the applicable list type, the longest matching domain wins. An explicit wildcard matches descendants and excludes the apex. At the same suffix it takes precedence over a parent's include-subdomains flag. For applications, a full path takes priority over a basename within the same list type. When several active groups have equally specific matches of the same type, the first group in saved order supplies the limits.

Inside the destination group, use **Bulk add websites** for one domain per line. Paste domain names without URL schemes or paths. The importer accepts blank lines, comments beginning with #, IPv4 and IPv6 literals, Unicode internationalized hostnames and wildcard suffixes. Normalization lowercases names, converts Unicode to ASCII, removes a final dot and deduplicates entries. The import is validated before a change is committed. Search, Ctrl/Shift multiselect, removal and temporary pausing are available inside each group. Additions, imports and exports use only the website members of the open group. The same pattern can also belong to another group. Plain-text export contains domain patterns only. Group assignments, enable flags and include-subdomains settings stay in the local configuration. An example list is included with the installer.

For a delayed or interrupted site, open **Dashboard → Website opening requests** or select its pending request on the Dashboard. Complete the countdown and reload the site. Website quotas count network sessions to a matched entry. Time accrues once per matched entry while it has open connections. Background requests can count and a cached page can stay visible after its last connection closes. These measurements do not represent foreground tab time.

### Styles, scripts and images on whitelisted pages

When you open an allowed Substack, Walmart or Khan Academy page, FocusGuard also permits connections to its known resource hosts on port 443. These connections cost no additional openings. The site's schedule, time limit and interruption rules still apply. A page can finish fetching files for up to a minute after its last connection closes. Reload with **Ctrl+F5** if the browser cached an incomplete page.

| Allowed site | Associated resource hosts |
| --- | --- |
| Substack | `substackcdn.com`, `www.substackcdn.com`, `substack-post-media.s3.amazonaws.com` |
| Walmart | `i5.walmartimages.com` |
| Khan Academy | `cdn.kastatic.org`, `fastly.kastatic.org`, `ka-perseus-graphie.s3.amazonaws.com` |

An explicit resource rule takes precedence. The proxy sees destination hostnames and ports. While an allowance is active, any tab using the proxy can reach the listed resource host. The proxy cannot identify the requesting tab or distinguish individual URLs inside an encrypted connection.

### Browser coverage and verification

The service listens only on **127.0.0.1:39746**. When browser protection is enabled it configures these machine-wide Windows browser policy locations:

| Browser | Policy | Verification in this build environment |
| --- | --- | --- |
| Chrome | Google Chrome ProxySettings | Isolated browser run attempted. Full navigation and installed policy uptake unverified. |
| Edge | Microsoft Edge ProxySettings | Isolated browser run attempted. Full navigation and installed policy uptake unverified. |
| Firefox | Mozilla Firefox locked manual SOCKS5 proxy with remote DNS | Isolated browser run attempted. Its tab subprocess could not start. Installed policy uptake unverified. |
| Brave | BraveSoftware Brave ProxySettings | Policy adapter included. No Brave installation available for a browser run. |

With browser protection on, choose **Settings → Check browser routing**, or visit http://check.focusguard.invalid/ in each browser. The proxy generates this page locally for this exact hostname on HTTP port 80. A browser that reaches the page has routed this request through FocusGuard. Use chrome://policy, edge://policy, brave://policy or about:policies to inspect the active policy after restarting the browser. A managed browser should show the loopback SOCKS5 proxy. Verify a permitted and denied domain in your actual profile. Existing enterprise settings, extensions, browser versions or management software can affect policy uptake. Browser protection can conflict with a VPN or proxy that depends on the browser's previous proxy choice. The service refuses to overwrite an existing managed browser proxy policy. It only removes values matching its own recorded configuration.

The browser supplies the SOCKS5 destination hostname or literal address before HTTP or HTTPS data is sent. The service evaluates the active rules before resolving the name, checks again before admitting the tunnel and rechecks open tunnels as schedules and usage change. DNS cache entries and browser DoH do not change the decision when the browser supplies a hostname. Literal IP destinations are separately matched by their numeric address. TLS travels unchanged. FocusGuard installs no certificate and does not read URL paths, page contents or address-bar text. Saving group changes disconnects existing proxy sessions and replaces the active rules in one service operation. The service reconciles managed browser settings on startup and periodically thereafter.

This coverage is limited to traffic routed through the configured browser proxy. Other applications, direct UDP/WebRTC traffic, embedded browsers, already-cached or offline pages and traffic multiplexed inside a previously admitted tunnel can fall outside hostname enforcement. A whitelist may need separate entries for a site's login, scripts, images and CDN hosts. A blacklist domain and its numerical IP are different destinations. FocusGuard provides neither system-wide network isolation nor application execution control at the kernel boundary.

**Built-in exceptions.** Localhost, .localhost and literal loopback addresses are accessible. Chromium policies restore only explicit loopback exceptions after subtracting the browser's implicit link-local and unspecified-address bypasses. Firefox explicitly exempts localhost, 127.0.0.1 and ::1. No private network range or Microsoft domain is broadly whitelisted. Windows Update, Windows services, the system DNS configuration and WinHTTP continue using their existing network settings. FocusGuard local control uses a named pipe. The application leaves HOSTS and firewall rules untouched.

## Settings lock, reinstall and uninstall

- **Continuous wait.** Closing the main window to the tray discards all progress, even after the timer has finished. Reopening starts the full duration. While the timer runs, the countdown fills the window. Navigation, the title bar, tray menus and opening prompts stay hidden. Press Alt+F4 to close to the tray. Minimizing through Windows keeps the window open. Quitting the desktop, signing out or restarting the service discards progress. The configured toggle and duration persist.
- **Editing.** During the wait, every protected settings write is rejected, including changes to the toggle and its duration. When the wait finishes, settings become editable for that opening of the window. Turn off the toggle to stop requiring future waits, or leave it enabled to require the wait again on the next opening. Changing the duration while enabled starts the new wait immediately.
- **Reinstall.** Double-click the downloaded setup EXE. Setup closes the installed tray interface, replaces the previous program files, recreates a missing service and refreshes the Start menu shortcut. Your rules, preferences and usage history stay in place. Setup cleans up any browser routing left by older versions, even when the old service is already stopped. Choosing **No** at **Open FocusGuard now?** leaves enforcement off. You can run the same setup again. An active version 1.0 timed lock becomes a window wait using its remaining duration, rounded up to the next second. A version 1.0 PIN still pending after expiry becomes a five-minute wait.
- **Groups from earlier versions.** The first startup converts previous global lists into per-group rules. Previously inactive website entries are kept in disabled groups. Where an old group mixed active whitelist sites and restricted apps, its apps move into a matching blacklist group. If the old global whitelist also blocked unlisted websites outside all member schedules, an always-active whitelist preserves that behavior. From versions with the original stock Allow and Block groups, unedited stock groups merge into Default, and formerly unrestricted app entries stay disabled. Schedules, limits, desktop preferences and recorded usage carry forward.

- **Uninstall.** Double-click **FocusGuard-1.11.0-Uninstall-x64.exe** or use Windows Settings → Apps → FocusGuard Desktop → Uninstall. Confirm local data deletion and approve the administrator prompt. The uninstaller closes the tray interface and removes the service, sign-in launch, shortcut, owned browser policy values, binaries and local data. Close browsers and restart them to refresh policy. Windows removes files still in use on reboot.
- **Service unavailable.** Run the full setup again to restore FocusGuard Desktop Enforcement. You can check its status in Windows Services. If Chrome still shows a proxy error after Quit, open chrome://policy and choose **Reload policies**, then retry. A full browser restart also refreshes cached settings. Setup cleans up FocusGuard-owned values without deleting browser policy folders.
- **Privacy and permissions.** Checksummed local state, its atomic backup and the bounded error log reside under the installation's Data directory. Its ACL grants access to SYSTEM and administrators. Program files allow ordinary users read and execute access. The service accepts requests only from its designated owner through a local named pipe. Both sides check identities, and protected edits are rejected by the service during a lock. There is no account, cloud service, telemetry or upload of usage information. The proxy makes the user-requested outbound connections.

Windows administrators retain operating-system control over installed software.

## Build and tests

Run **.\build.ps1 -Test** in Windows PowerShell or PowerShell on 64-bit Windows with .NET Framework 4.8. If PowerShell blocks a downloaded script, review the source and unblock that individual file. The build uses the in-box Framework C# compiler and no NuGet packages. Output is in build. The executable installer embeds its dependencies, the desktop application, service, guide and example list. Running the raw desktop executable alone requires the installed service.

The suite uses disposable processes, temporary data, simulated time, a local HTTP origin behind a real SOCKS5 listener, an isolated browser-policy store and the actual WinForms pages. It covers overlapping whitelist and blacklist groups, deletion, wildcard and exact matching, local exemptions, schedule transitions, schedules, quotas, delay cancellation, continuous-window waits and lock enforcement, persistence and stale edits. The browser harness takes --browser followed by the absolute path to an installed browser. It uses a temporary profile and leaves the real profile and machine policies alone.

Run **python tests/https.py** after building to verify TLS against a temporary local certificate and test the routing-check page. This optional check uses Python and OpenSSL for test fixtures. See PLAN.md for architecture references. The verification notes accompanying the source distinguish observed test results from remaining install, browser-policy and reboot checks.
