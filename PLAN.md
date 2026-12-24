# FocusGuard implementation plan

Target x64 Windows 10 22H2 and Windows 11 with the in-box .NET Framework 4.8 and WinForms. Build offline using Microsoft's Framework compiler. The initial directory contained no project sources.

1. Build the desktop shell, process selector, protected-target checks and process enforcement. Use Win32_ProcessStartTrace plus reconciliation of already-running processes. Open one process handle for identity and termination checks. Support the owner's Windows tools. Reserve FocusGuard's own applications and maintenance executables. Apply window rules to shared hosts and File Explorer folders. Keep process enforcement within the owner's interactive logon and skip Windows-critical processes.
2. Implement shared rule groups and recurring local-time windows, UTC deadlines, daily reset accounting, foreground allowances and delayed intentional sessions. Add deterministic tests around resets and midnight.
3. Implement separate browser lists and a loopback SOCKS5 decision point for managed browsers. Browser policy directs new network connections to the service. Evaluate names before DNS and relay encrypted bytes unchanged. Unlike HOSTS, this can reject previously unknown hosts and IP literals. WFP ALE operates at the flow level and shared IPs do not uniquely identify websites. UI Automation has browser-specific address-bar dependencies and is unsuitable as a strict network boundary. Test the actual protocol with a local origin and isolated browser profiles.
4. Put all protected mutations and deadlines behind a local named pipe with owner-specific access. The service owns the data, verifies the caller and enforces the lock. Use atomic state replacement, recovery copies and a protected installation directory. Bind edit access to one uninterrupted main-window connection.
5. Build the installer, startup integration, statistics and uninstall documentation. Exercise the packaged payload in isolation and distinguish automated checks from elevated installation, reboot and browser field tests.

## Reference documentation
- https://learn.microsoft.com/en-us/previous-versions/windows/desktop/krnlprov/win32-processstarttrace
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-isprocesscritical
- https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getforegroundwindow
- https://learn.microsoft.com/en-us/windows/win32/fwp/application-layer-enforcement--ale-
- https://chromium.googlesource.com/chromium/src/+/HEAD/net/docs/proxy.md
- https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/proxysettings
- https://mozilla.github.io/enterprise-admin-reference/reference/policies/proxy/
