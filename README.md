# MPCVR-Updater

[Deutsche Version](README.de.md)

MPCVR-Updater keeps the [MPCVR-Plus](https://github.com/HumbleUser33/MPCVR-Plus) video renderer in MPC-HC x64 up to date. Every time you start MPC-HC, it looks for a new release on the `dlss5` branch, checks the release's SHA-256 checksum and replaces `MpcVideoRenderer64.ax` and `dlss\nvngx.dll` in the `MPCVR` folder next to MPC-HC. Then it starts MPC-HC with the file you opened.

It leaves every other file in the `MPCVR` folder alone. `nvngx_dlss.dll`, `nvngx_dlssnr.dll` and the `nvidia-vfx` folder (the runtime for NVIDIA VFG) stay as they are.

## Requirements

- Windows 10 or 11, 64-bit, with .NET Framework 4.8 (part of Windows)
- MPC-HC x64 in any folder, with the renderer in its `MPCVR` subfolder

## Setup

1. Download `MPCVR-Updater.exe` from the latest release.
2. Double-click it and pick German or English. Messages, the log and the scheduled task use that language.
3. The updater suggests the MPC-HC folder it found. Click "Set up", or "Other folder …" to pick `mpc-hc64.exe` yourself.

To find MPC-HC, it checks the entry of the MPC-HC setup in the registry, the `mpc-hc64.exe` MPC-HC started last, shortcuts on the desktop and in the Start menu, and `C:\Program Files\MPC-HC`. You can also name the folder directly:

```powershell
.\MPCVR-Updater.exe --install "D:\Tools\MPC-HC"
```

The updater installs itself into the subfolder `MPCVR-Updater` of the MPC-HC folder. Whether it needs administrator rights depends on that folder:

- If only administrators can change the folder (as in `C:\Program Files`), Windows asks once for administrator rights. The scheduled task then runs as SYSTEM, so starting MPC-HC shows no UAC prompt. Your account may only start the task, not change it. This needs an administrator account.
- If you can write to the folder yourself (a portable MPC-HC on another drive, for example), everything runs under your account without administrator rights and without a UAC prompt. If other accounts on the PC can change that folder too (the default for new folders on a second drive), setup warns you: they could replace MPC-HC or the updater, and the replaced updater would run under your account. On a PC only you use, that does not matter.
- If other accounts can change the folder but you cannot, setup stops. An updater with administrator rights in such a folder would let anyone who replaces the exe there gain administrator rights.

To switch the language later, run `MPCVR-Updater.exe --install` again from the `MPCVR-Updater` folder. Only one setup at a time is supported, because all setups share the task "MPCVR-Plus Update".

An MPC-HC update sometimes points the Start menu shortcut back at `mpc-hc64.exe` and puts its own, older renderer over MPCVR-Plus. The updater fixes both on its next run (logon or daily at 12:00). It stores the checksums of the installed files in `version.txt` and installs MPCVR-Plus again when they no longer match. To fix the shortcuts right away, run `MPCVR-Updater.exe --install` again.

## How it works

After setup, the shortcuts that pointed at `mpc-hc64.exe` and the "Open with > MPC-HC x64" entry point at the updater. When you start MPC-HC through them, the updater triggers the scheduled task "MPCVR-Plus Update", waits 30 seconds at most and then starts MPC-HC with the same arguments. If the update fails or you are offline, MPC-HC starts anyway.

The task also runs two minutes after logon and daily at 12:00. While MPC-HC is running, the task postpones the update to the next start, because the player locks the renderer.

Before replacing anything, the task backs up the old files in `MPCVR-Updater\backup` and restores them if copying fails. `MPCVR-Updater\update.log` records what happened, and `version.txt` holds the installed version.

## Security

- The updater downloads only the release zip named after the tag and checks it against the SHA-256 checksum that GitHub reports for that file. It extracts exactly two files under fixed names.
- It accepts only releases built from the `dlss5` branch.
- A task with administrator rights is set up only for folders on a local fixed drive that no one except administrators, SYSTEM and TrustedInstaller can change. It checks the folders above them, who owns each folder and whether a junction or symbolic link is in the path.
- That task runs as SYSTEM and not as your account. Nothing from your user profile (environment variables, certificates, proxy) reaches the process with administrator rights.
- Before every update the task checks the renderer folders again and stops if their rights have changed. That cannot protect an updater exe that was already replaced; the setup check and the SYSTEM task have to do that.
- The checksum guards against damaged downloads and downloads changed on the way. It cannot catch a bad release that was published in the MPCVR-Plus repository itself. By using this updater you trust that repository.

## Uninstall

```powershell
& "C:\Program Files\MPC-HC\MPCVR-Updater\MPCVR-Updater.exe" --uninstall
```

Use the path of your own setup. Uninstalling deletes the task and the `MPCVR-Updater` folder and points the shortcuts back at `mpc-hc64.exe`. The installed renderer stays but is no longer updated.

## Build and test

The C# compiler that ships with Windows builds the updater, so you do not need a .NET SDK.

```powershell
.\build.ps1
```

`build.ps1` builds `MPCVR-Updater.exe` and runs the self-test (arguments, task XML in both languages, folder rights, shortcuts). The self-test needs no network and no administrator rights.

```powershell
.\tests\sandbox.ps1
```

`tests\sandbox.ps1` runs updates with the real latest release in a throwaway folder under `%TEMP%`: first install, same version, missing, overwritten and read-only files, and an English log. It also checks that arguments reach MPC-HC unchanged. It needs network access, uses 9 of the 60 GitHub API requests allowed per hour and leaves the installed task alone.

## License and liability

MIT license, see [LICENSE](LICENSE). Security problems: see [SECURITY.md](SECURITY.md). The updater downloads files from the HumbleUser33/MPCVR-Plus repository, and whether you trust those files is your call.
