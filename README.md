<p align="center">
  <img src="src/Obliterator.App/Assets/obliterator-256.png" width="96" alt="Obliterator logo">
</p>

<h1 align="center">Obliterator</h1>

<p align="center">
  A secure file shredder for Windows and Linux.<br>
  Files are overwritten in place, verified, renamed and only then removed, so recovery tools find nothing but noise.
</p>

<p align="center">
  <img src="docs/screenshots/splash.png" width="640" alt="Obliterator start-up screen">
</p>

## Features

- **Shred files and folders.** Drag them onto the window, pick them with *Add files* / *Add folder*,
  or right-click them in your file manager and choose **Shred permanently**.
- **Six security levels (seven methods)**, from a single zero pass to the 35-pass Gutmann method, each explained in
  plain language with an estimated time measured on your own machine.
- **Verified overwrites.** The last pass is read back straight from the disk (bypassing the cache)
  and compared before the file is removed.
- **More than the file contents.** The slack after the end of the file, NTFS alternate data
  streams and tiny files stored inside the NTFS file table are overwritten too. File and folder
  names are replaced with random characters several times and timestamps are reset before removal.
- **Trash autopilot.** Shred whatever lands in the Recycle Bin / Trash instantly, after a grace
  period, or on a schedule. It runs while the app is open or minimised to the tray.
- **Free-space wipe.** Fills every free byte of a drive with random data and then releases it, to
  clean up files that were deleted the normal way in the past.
- **Start-up self-checks.** Every launch runs an overwrite-and-verify self-test, FIPS 140-2 tests
  on the random generator, a disk and RNG speed measurement, and computes the SHA-256 of the
  executable so you can compare it with the published release hash.
- **Cloud-sync warning.** Shredding inside a OneDrive, Dropbox or Google Drive folder warns that the
  provider keeps its own copies.
- **A command-line version for servers.** `obliterator-cli` brings every feature to SSH sessions and
  machines without a desktop: an interactive menu with the logo and a system summary, and a
  scriptable command for everything, including a trash autopilot that runs as a service.
- **Private by design.** No telemetry and no network access. The activity log keeps counts and
  sizes only, never file names.

<p align="center">
  <img src="docs/screenshots/home.png" width="49%" alt="Home: queue and security levels">
  <img src="docs/screenshots/autopilot.png" width="49%" alt="Trash autopilot">
</p>

## Security levels

| Level | Method | Passes | Protects against |
| --- | --- | --- | --- |
| 1 · Quick | Zero fill | 1 | Undelete and file-recovery apps (Recuva, PhotoRec, TestDisk) |
| 2 · Standard *(recommended)* | NIST SP 800-88 Clear: one random pass | 1 | Recovery software and forensic lab tools on any modern hard drive |
| 3 · Discreet | Random, then zeros | 2 | Same as Standard, and hides that a shredder was used |
| 4 · Strong | DoD 5220.22-M (E): zeros, ones, random | 3 | Everything above, with a margin for old or unusual drives |
| 5 · Paranoid | DoD 5220.22-M (ECE) | 7 | Mostly about meeting a policy; adds time, not much security |
| 5 · Paranoid | Bruce Schneier | 7 | Ones, zeros and five random passes |
| 6 · Maximum | Peter Gutmann | 35 | Designed for 1990s MFM/RLL drives; overkill today |

Random data comes from the operating system's cryptographically secure generator.

## What shredding can and can't do

Overwriting in place is reliable on **hard drives (HDD)**. On **SSDs, NVMe drives and USB flash**,
the drive's controller may write each pass to new cells, so old copies can survive until the drive
erases them internally. Shredding still removes the file from the file system and from every
normal recovery tool, but for real certainty on flash storage use full-disk encryption (BitLocker,
LUKS) from day one.

Copies elsewhere aren't touched: cloud-sync version history, backups, System Restore points and
snapshots, copy-on-write blocks on Btrfs/ZFS/ReFS, and the file-system journal, which may still
remember old names. Online-only files in OneDrive and other cloud-sync folders have no contents on
the PC, so they are deleted without being downloaded and overwritten.

## Download

Get the latest build from the [Releases page](../../releases/latest).

| Platform | Desktop app | Command line |
| --- | --- | --- |
| Windows 10/11, x64 | `Obliterator-<version>-windows-x64.exe` (installs itself on first run) | `obliterator-cli-<version>-windows-x64.exe` |
| Linux, x64 | `Obliterator-<version>-linux-x64.tar.gz` | `obliterator-cli-<version>-linux-x64.tar.gz` |
| Linux, arm64 | | `obliterator-cli-<version>-linux-arm64.tar.gz` |

**Windows:** run the `.exe`. It isn't code-signed, so SmartScreen may warn the first time; choose
*More info* → *Run anyway*. The first thing it asks is whether to install: that copies it to
`%LOCALAPPDATA%\Programs\Obliterator` for your user (no admin rights needed), adds it to the Start
menu and to *Settings › Apps* (where you can uninstall it), lets you start it from *Win+R* by typing
`obliterator`, and restarts it from there. Choose *Run without installing* to use it as a portable
app instead. Running a newer download later offers to update the installed copy.

The setup that follows can add **Shred permanently** to the Explorer context menu and start it with
Windows; both can be changed later under **Integrations**. On Windows 11 the context-menu entry
appears under *Show more options*.

**Linux:** extract and run it:

```sh
tar -xzf Obliterator-*-linux-x64.tar.gz
./Obliterator
```

It needs an X11 or XWayland session. On first run it offers to install itself to
`~/.local/bin/obliterator` with an application-menu entry. Context-menu actions for Files
(Nautilus), Dolphin, Nemo and Thunar are offered during setup and on the **Integrations** page.

### Verifying a download

Each release lists the SHA-256 of every file in `SHA256SUMS.txt`, plus the hash of the unpacked
Linux binary in the release notes. *Preferences › About* shows the SHA-256 of the executable that
is actually running, so you can compare the two.

## Command-line version

`obliterator-cli` is a separate, self-contained executable for servers and terminals. It needs no
desktop, no .NET installation and no network, and it shares preferences and the activity log with
the desktop app.

Run it without arguments to open the interactive menu: the logo with a summary of the system
(security level, trash contents, disk, engine status), then menus for everything the desktop app
does. Shredding has a file browser with marking, filtering and a go-to prompt with Tab completion,
and every destructive step shows what it will do and asks first (unless you turn that off in
Preferences).

| Keys | |
| --- | --- |
| `↑` `↓` or `j` `k` | move |
| `Enter` or `→`, `1`-`9` | choose |
| `Esc` or `←` | back |
| `Space` | mark (in lists and the file browser) |
| `/` `.` `:` `d` | file browser: filter, show hidden files, go to a path, done |
| `?` | help |
| `Ctrl+C` | quit, or stop a running shred between writes |

It draws with Unicode and colour where the terminal supports them, with simpler characters on the
Linux console and the classic Windows console, and in plain ASCII on dumb terminals and non-UTF-8
locales (or with `--ascii`). The layout follows the window size.

### Installing

**Linux:**

```sh
tar -xzf obliterator-cli-*-linux-x64.tar.gz        # or linux-arm64
sudo install -m 755 obliterator-cli /usr/local/bin/
obliterator-cli
```

To install it for your user only, use `install -D -m 755 obliterator-cli ~/.local/bin/obliterator-cli`
instead.

**Windows:** rename the download to `obliterator-cli.exe` and put it in a folder on your `PATH`.

### Commands

Everything in the menu is also a command:

```text
obliterator-cli                       open the interactive menu
obliterator-cli shred <path>...       overwrite files and folders, then delete them
obliterator-cli trash [list]          show what's in the trash / Recycle Bin
obliterator-cli trash empty           shred everything in it (--older-than 7d for older items only)
obliterator-cli wipe-free [folder]    overwrite a drive's free space
obliterator-cli autopilot [status]    show what the trash autopilot does
obliterator-cli autopilot set <mode>  off, instant, older-than <age> or every <interval>
obliterator-cli autopilot run         run the autopilot (for services, cron and scheduled tasks)
obliterator-cli config [list|get|set] show or change the preferences
obliterator-cli levels | drives | doctor | activity | info | version
obliterator-cli help [command]        options and examples for each command
```

```sh
obliterator-cli shred report.pdf ~/old-project
obliterator-cli shred -m strong --dry-run /srv/exports     # show what would go, change nothing
obliterator-cli trash empty --older-than 30d --yes
obliterator-cli config set method strong
```

Security levels are given as `-m 1` to `-m 6`, a level name (`quick`, `standard`, `strong`, ...) or a
method id. Drive roots, system folders and your home folder itself are always refused, and links
are removed without touching what they point to.

### Running the trash autopilot on a server

On Linux the trash is the standard one in `~/.local/share/Trash`, which file managers, `gio trash`
and `trash-cli` use (`rm` bypasses it). Choose what the autopilot does, then run it as a service:

```sh
obliterator-cli autopilot set older-than 7d
```

```ini
# ~/.config/systemd/user/obliterator-autopilot.service
[Unit]
Description=Obliterator trash autopilot

[Service]
ExecStart=/usr/local/bin/obliterator-cli autopilot run
Restart=on-failure

[Install]
WantedBy=default.target
```

```sh
systemctl --user enable --now obliterator-autopilot
loginctl enable-linger "$USER"                        # keep it running while you are logged out
journalctl --user -u obliterator-autopilot            # what it shredded, and when
```

It picks up setting changes without a restart, and on `systemctl stop` it stops between writes
and logs what it was working on. For cron or the Windows Task Scheduler, `autopilot run --once` applies the
setting a single time and exits; a plain command works too:

```sh
0 3 * * * /usr/local/bin/obliterator-cli trash empty --older-than 7d --yes --quiet
```

```powershell
schtasks /Create /TN "Obliterator autopilot" /SC HOURLY /TR "C:\Tools\obliterator-cli.exe autopilot run --once"
```

`autopilot run` refuses to start while the desktop app is running, because the app already does
the same job; `--force` overrides that.

### Scripting

Without a terminal (cron, pipes, CI), nothing is ever asked: destructive commands need `--yes`
and otherwise stop with exit code 3. `--json` prints machine-readable results, `--quiet` prints
only errors, and `--dry-run` shows what would be shredded. Output that isn't a terminal is plain
text, without colour or redraws.

| Exit code | Meaning |
| --- | --- |
| 0 | done |
| 1 | failed (for example, some items couldn't be shredded) |
| 2 | usage error |
| 3 | not confirmed (no `--yes`, or the answer was no) |
| 130 | interrupted (Ctrl+C) |

| Environment | |
| --- | --- |
| `OBLITERATOR_CONFIG_DIR` | keep preferences and the activity log in this folder instead of the desktop app's |
| `NO_COLOR` / `FORCE_COLOR` | turn colour off / on (`--color auto\|always\|never` on the command line) |
| `OBLITERATOR_ASCII=1` | draw with plain ASCII characters only (`--ascii`) |

## Desktop app command line

The desktop app has a smaller command line of its own:

```text
Obliterator                         open the app
Obliterator --shred <paths...>      confirm-and-shred window (used by the context menu)
Obliterator --background            run the trash autopilot in the tray
Obliterator cli shred <paths...>    shred files/folders   [--method id] [--no-verify] [--yes]
Obliterator cli empty-trash         shred everything in the trash / recycle bin  [--yes]
Obliterator cli wipe-free <dir>     overwrite free space on that volume  [--yes]
Obliterator cli methods             list erasure methods
```

Method ids for `--method`: `zero`, `nist`, `randzero`, `dod3`, `dod7`, `schneier`, `gutmann`.
Without `--yes`, every destructive command asks for confirmation.

On Windows, `Obliterator.exe` is a windowed program that borrows the console it was started from.
The shell doesn't wait for it, so it can't ask for confirmation there: pass `--yes`. To wait for it
to finish and get its exit code (0 = success, 1 = cancelled or some items failed, 2 = usage error),
run it with `start /wait` in Command Prompt or pipe it into `Out-Host` in PowerShell.

## Settings and data

| | Windows | Linux |
| --- | --- | --- |
| Settings and activity log (shared by the app and `obliterator-cli`) | `%APPDATA%\Obliterator` | `~/.config/obliterator` (or `$XDG_CONFIG_HOME`) |
| Installed copy | `%LOCALAPPDATA%\Programs\Obliterator` | `~/.local/bin/obliterator` |

To uninstall, use *Settings › Apps* on Windows, or run `Obliterator --uninstall` on either
platform. It removes the menus, autostart entry, launcher and installed copy; settings stay
behind in case you reinstall.

<p align="center">
  <img src="docs/screenshots/preferences.png" width="640" alt="Preferences">
</p>

## Building from source

Requirements: the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
git clone <this repository>
cd <repository folder>
dotnet test                          # build everything and run the tests
dotnet run --project src/Obliterator.App
```

Self-contained single-file executables, as published in the releases:

```sh
dotnet publish src/Obliterator.App -c Release -r win-x64   -o dist/windows
dotnet publish src/Obliterator.App -c Release -r linux-x64 -o dist/linux
dotnet publish src/Obliterator.Cli -c Release -r linux-x64 -o dist/cli    # also win-x64, linux-arm64
```

The icons in `src/Obliterator.App/Assets` are generated from the same code that draws the in-app
logo. After changing `Views/LogoRenderer.cs`, regenerate them on Windows with
`tools/make-icons.ps1`.

### Project layout

| Path | Contents |
| --- | --- |
| `src/Obliterator.Core` | Shredding engine: overwrite passes, verification, renaming, free-space wipe, Recycle Bin / Trash access, shell integration, settings. No UI dependencies. |
| `src/Obliterator.App` | Avalonia desktop app, tray icon, context-menu handler and command line. |
| `src/Obliterator.Cli` | `obliterator-cli`: the command-line version, with its own small terminal UI toolkit (no dependencies). |
| `tests/Obliterator.Tests` | xUnit tests for the engine. |
| `tests/Obliterator.Cli.Tests` | xUnit tests for the CLI, including the interactive menus, driven on a virtual terminal. |
| `.github/workflows` | CI (build and test on Windows and Linux) and the release pipeline. |

## Releases

Releases are built by GitHub Actions (`.github/workflows/release.yml`). Pushing a version tag
runs the tests, builds the desktop app for Windows and Linux and the CLI for Windows x64 and
Linux x64 and arm64, and publishes a GitHub release with the executables and their checksums:

```sh
git tag v1.0.0
git push origin v1.0.0
```

The version shown in the app comes from the tag.

## Contributing

Bug reports and pull requests are welcome. Please run `dotnet test` before opening a pull request.
Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE). Third-party components and their licenses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Acknowledgements

Obliterator was built with the help of [Claude](https://claude.ai), Anthropic's AI assistant,
using Claude Code. Claude wrote much of the code, the artwork generator and this documentation,
working from the maintainer's direction, testing and review.
