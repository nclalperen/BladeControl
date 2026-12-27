# BladeControl portable build

**The MSI installer is the normal way to install BladeControl.** This archive exists for
developers and advanced users who want the binaries without an installer. If you are not
sure which you want, use the
[installer](https://github.com/nclalperen/BladeControl/releases/latest).

**It works only on the Razer Blade 16 of 2023, model RZ09-0483.** The runtime accepts no other laptop.

These programs are not signed, so Windows may warn about them too. `SHA256SUMS.txt` on the release
page covers the `.zip` this archive came in: compare it with what `Get-FileHash` prints in PowerShell.

Six files in it are Microsoft's and come under Microsoft's own terms. By using this build you agree
to them; `THIRD-PARTY-NOTICES.md` in this folder names the files and the terms.

## What the portable archive does not do

The portable build is a plain file copy. It does **not**:

- install the `BladeControl.Runtime` Windows service;
- start the runtime automatically with Windows;
- register BladeControl to start when you sign in;
- appear in Installed Apps / Add or Remove Programs;
- create Start Menu shortcuts;
- configure service failure recovery.

Without the service registered and running, the user interface has nothing to connect to. It
will start, show **Connecting to BladeControl Runtime…**, then settle into an offline state
with every hardware control disabled. That is correct behaviour, not a fault: the UI is a
thin IPC client and never touches hardware itself.

## Layout

```
BladeControl/
    BladeControl.UI.exe          user interface (no elevation required)
    Runtime/
        BladeControl.Service.exe runtime host — owns all hardware access
    Diagnostics/
        BladeControl.Cli.exe     diagnostic and development command line
    LICENSE.txt
    THIRD-PARTY-NOTICES.md
    README-PORTABLE.md           this file
```

All three application trees are self-contained x64 builds; no .NET runtime installation is
required. They stay separate because flattening self-contained applications would make their
dependency files collide.

The CLI is not a read-only viewer. Alongside status and diagnostic commands, it contains direct
hardware writes, thermal-session operations and hardware self-tests. Shipping the portable
archive does not restrict that development surface. Inspect the output of
`Diagnostics\BladeControl.Cli.exe --help` before using it, and invoke write-capable commands only
deliberately.

## Running the runtime in the foreground

For development, the runtime host can run as a console process instead of a service. It
requires an **elevated** prompt, because it opens Razer HID and CPU MSR interfaces:

```
Runtime\BladeControl.Service.exe console
```

Add `--verbose` for extra diagnostics. `Ctrl+C` stops it through the same safe shutdown path
the service uses: it tries to restore firmware fan mode, the event stream is drained, and any active
thermal session is stopped exactly once.

The executable deliberately **cannot** install, remove, start or stop a Windows service.
That is the installer's job, and keeping it out of the runtime host means a compromised or
mistaken invocation cannot reconfigure the machine.

Only one runtime host may own the hardware at a time. A machine-wide singleton is taken before
the runtime serves any request or writes anything, so if the installed service is running, a
console host exits with an explanatory message rather than fighting it for the controller. Stop
the service first, in an elevated prompt:

```
sc.exe stop BladeControl.Runtime
```

Write `sc.exe`, not only `sc`. In Windows PowerShell `sc` is another command, which writes a file
called `stop` and leaves the service running.

## Where settings live

`%LocalAppData%\BladeControl\ui-settings.json` — the same location the installed build uses.
A portable copy therefore shares preferences with an installed copy, and nothing is written
next to the executables.

## PawnIO

BladeControl does not bundle PawnIO. Without it, Firmware and the performance modes work, but
Dynamic and Fixed do not start, because both need the processor's temperature that PawnIO makes
readable.

Get the normal, signed edition from <https://pawnio.eu>. The runtime looks for PawnIO only when it
starts, so start the runtime again after you install it. See
[THIRD-PARTY-NOTICES.md](https://github.com/nclalperen/BladeControl/blob/main/THIRD-PARTY-NOTICES.md),
which is also included in this archive, for the reasons and for what the runtime checks.

## Removing it

In this order:

1. In BladeControl, open Settings and switch off **Start BladeControl with Windows**.
2. Exit BladeControl: right-click its icon in the notification area and choose **Exit**.
3. If a runtime runs in a console window, stop it with `Ctrl+C`.
4. Delete the folder.

Your settings stay in `%LocalAppData%\BladeControl`, with the copies of the record that you saved. A
runtime in a console window writes no record. A folder `C:\ProgramData\BladeControl` comes from the
installed version, and is not removed with this one.
[The record](https://github.com/nclalperen/BladeControl/blob/main/docs/runtime-core-v1.md#the-record)
says what is in it and how to delete it.

If the installed version is on this laptop too, open it afterwards and switch **Start BladeControl with
Windows** on again there, if you want it. Both share one startup entry, and a portable copy points an
existing entry to itself each time it opens. If BladeControl of the same version is open already, that
one normally comes to the front instead, and the entry stays as it is.
