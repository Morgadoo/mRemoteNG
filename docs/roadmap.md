# Roadmap of the cross-platform app

What the WinForms app has and this one does not, and what else would be worth building. Written 2026-12-24 from
the sources in this repository. Effort: S = about a day, M = several days, L = weeks.

## Missing compared with the WinForms app

| Feature | Effort | Note |
|---------|--------|------|
| Properties panel that stays open beside the tree | M | Properties open in a dialog now |
| Own connection icons (`Icons/*.ico`) | S | The icon name is kept in the file, but a protocol glyph is shown |
| Choose per message kind (info, warning, error) whether it is shown, pops up or is logged | S | There are switches for connect, disconnect and error notifications, and one level for the log file |
| Agent forwarding and X11 forwarding | M | SSH.NET 2026.0.0 does not offer them; needs its own channel handling |
| Hide single toolbars, auto-hide the tab strip | S | |
| Rename with a slow second click | S | F2 and the menu work |
| Syslog output | S | |
| Settings forced by an administrator (registry policies) | M | A policy file would suit all systems |
| Embedded web pages for HTTP/HTTPS | L | Opens in the browser; no web view for Avalonia 11 that Linux ships |
| WinForms plug-in windows | – | Cannot work outside Windows |

Different on purpose: Ctrl+Shift+C copies the host name (it connects in the WinForms app), because it means
"copy" in most terminals.

## To verify

- Windows and macOS by hand: tray, second start, SSH agent, embedded RDP.
- RDP against Windows Server, including RD Gateway and Hyper-V.
- Whether the general connect timeout reaches the RDP client.
- Screen readers: names and roles of the main controls.

## Ideas for new features, best value first

| Idea | Effort | Why |
|------|--------|-----|
| Mark tabs with new output, and optionally tell when a long command ends | S | The first thing missed with many open terminals |
| Snippets: saved commands with variables, sent to one or all sessions | S | Multi-SSH and the External Tool variables already do most of it |
| Jump host picked in the connection editor (chain of hosts) | S | Tunnels through another connection exist but are hard to find |
| Reachability dot in the tree (TCP check, off by default) | S | Shows what is down before connecting |
| Follow `~/.ssh/config` live instead of importing it once | M | No second copy to maintain |
| Unlock with Windows Hello, Touch ID or the system keyring | M | Instead of typing the master password |
| Bitwarden and KeePassXC as credential sources | M | Fits the existing provider interface |
| Share a connection file through Git or a synced folder, with merge | M | Teams without a database server |
| Tags and saved filters ("prod", "linux") | M | Folders allow only one way to group |
| Wayland-native RDP view | L | Embedding needs X11 or XWayland now |

The first three would be the next step: small, and useful every day.
