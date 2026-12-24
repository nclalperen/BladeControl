# Third-party notices

BladeControl includes and depends on third-party software. This file lists every component,
its licence, and — importantly — whether BladeControl **redistributes** it or merely
**detects and uses** an independently installed copy. The distinction decides which licence
obligations attach to a BladeControl release.

Last checked in December 2026, against the self-contained publish output of the three programs.
Package versions are the exact resolved ones. The .NET runtime's patch version is not pinned: it
comes from the SDK that builds the release.

---

## 1. Redistributed in the BladeControl installer and portable archive

These ship inside `BladeControl-<version>-win-x64.msi` and the portable zip, because
BladeControl publishes self-contained.

| Component | Version | Licence | Why it is present |
|---|---|---|---|
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | CPU package temperature decoding |
| [BlackSharp.Core](https://github.com/Blacktempel/BlackSharp) | 1.0.7 | MPL-2.0 | Transitive dependency of LibreHardwareMonitorLib |
| [DiskInfoToolkit](https://github.com/Blacktempel/DiskInfoToolkit) | 1.1.2 | MPL-2.0 | Transitive dependency of LibreHardwareMonitorLib |
| [RAMSPDToolkit-NDD](https://github.com/Blacktempel/RAMSPDToolkit) | 1.4.2 | MPL-2.0 | Transitive dependency of LibreHardwareMonitorLib |
| [HidSharp](https://software.seekye.com/hidsharp) | 2.6.4 | Apache-2.0 | Transitive dependency of LibreHardwareMonitorLib |
| Mono.Posix.NETStandard (+ `MonoPosixHelper.dll`, `libMonoPosixHelper.dll`) | 1.0.0 | MIT (Mono project) | Transitive dependency of LibreHardwareMonitorLib |
| System.CodeDom, System.Management | 10.0.2 | MIT | Transitive dependencies of LibreHardwareMonitorLib |
| System.IO.Ports, System.Threading.AccessControl | 10.0.3 | MIT | System.IO.Ports: transitive dependency of LibreHardwareMonitorLib. System.Threading.AccessControl: also referenced by BladeControl directly |
| .NET 8 runtime and libraries — the managed assemblies (`System.*`, `Microsoft.Extensions.*`, WPF) and **every native component the self-contained publish carries with them**, including the host, the runtime, the JIT, the GC, the debugger and diagnostic shims, and the resource binaries | 8.0.x | MIT, except the six files below | Self-contained publish; the user does not install a runtime by hand |
| `coreclr.dll`, `Microsoft.DiaSymReader.Native.amd64.dll` | as shipped with .NET 8 | .NET Library License | The .NET runtime itself and its debug-symbol reader, in all three programs |
| `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll`, `PresentationNative_cor3.dll` | as shipped with .NET 8 | .NET Library License | Native parts of WPF, in the user interface only |
| `D3DCompiler_47_cor3.dll` | as shipped with .NET 8 | Windows SDK License | Native part of WPF, in the user interface only |
| [msquic](https://github.com/microsoft/msquic) (`msquic.dll`) | as vendored by .NET 8 | MIT | Ships inside the .NET runtime for HTTP/3. BladeControl opens no network connection and does not use it; it is present because a self-contained publish carries the whole runtime |

### Notes on the redistributed set

**Why the runtime row describes rather than enumerates.** It used to name four native binaries —
`hostfxr`, `coreclr`, `mscordaccore`, `createdump` — which read as a complete list and was not
one. Checked against the actual publish output, nine more ship unnamed: `clretwrc`, `clrgc`,
`clrjit`, `hostpolicy`, `mscordbi`, `mscorlib`, `mscorrc`, a versioned `mscordaccore_*`, and
`msquic`. Those nine are MIT. That check missed a tenth, `Microsoft.DiaSymReader.Native.amd64.dll`,
which is not, and neither is `coreclr`; both now have their own row. A partial list in a file whose
first line claims an audit is worse than no list, and it would drift again with every servicing
update, so only the exceptions are named. `msquic` is broken out separately because it is a distinct upstream project with its own repository rather than a piece of the
runtime's own source, which is what someone auditing licences would want to see named.

**Six files in .NET are not MIT.** Microsoft
[lists the exceptions](https://github.com/dotnet/core/blob/main/license-information-windows.md) for
its Windows builds of .NET and says that all other files are MIT. Every file in the 0.1.6 publish
output of the three programs was compared with that list; the six named in the table are the ones that
BladeControl ships.

| File | Licence | Its terms |
|---|---|---|
| `coreclr.dll` | .NET Library License | <https://dotnet.microsoft.com/dotnet_library_license.htm> |
| `Microsoft.DiaSymReader.Native.amd64.dll` | .NET Library License | <https://dotnet.microsoft.com/dotnet_library_license.htm> |
| `vcruntime140_cor3.dll` | .NET Library License | <https://dotnet.microsoft.com/dotnet_library_license.htm> |
| `wpfgfx_cor3.dll` | .NET Library License | <https://dotnet.microsoft.com/dotnet_library_license.htm> |
| `PresentationNative_cor3.dll` | .NET Library License | <https://dotnet.microsoft.com/dotnet_library_license.htm> |
| `D3DCompiler_47_cor3.dll` | Windows SDK License | <https://learn.microsoft.com/legal/windows-sdk/license> |

These six files are Microsoft's, are shipped unmodified, and are not under the GPL. Both licences
allow a program to ship them, and both ask that the people who pass them on and the people who use
them agree to terms that protect the files at least as much as Microsoft's own. BladeControl
therefore passes them on under Microsoft's terms, linked above: by installing or using a packaged
build of BladeControl, or by passing one on, you agree to those terms for these six files. They
apply to these six files only. BladeControl's own code stays under the GPL, with the
[additional permission](#additional-permission-under-gnu-gpl-version-3-section-7) in section 5.

**MPL-2.0 components.** The Mozilla Public License 2.0 is file-level weak copyleft.
BladeControl uses these as unmodified binary libraries and does not alter their source, so
the obligation is to make the covered source available and to preserve these notices —
satisfied by the upstream links above. MPL-2.0 explicitly permits combining covered software
into a "Larger Work" under a different licence, so it places no licence requirement on
BladeControl's own code.

**Transitive weight is real and larger than it looks.** BladeControl uses
LibreHardwareMonitor for exactly one thing — decoding CPU package temperature — with GPU,
motherboard, controller, storage, network, memory, battery, PSU and power-monitor providers
all disabled. It nevertheless drags in disk, RAM-SPD, HID and Mono-POSIX libraries, because
they are unconditional package dependencies. `MonoPosixHelper.dll` and
`libMonoPosixHelper.dll` are native Unix helpers that ship in the Windows publish and are
inert on Windows. Nothing here is a licence problem; it is recorded so the size and the
attribution list are not mistaken for feature scope.

---

## 2. Detected, never redistributed

### PawnIO — **not bundled** (audited decision)

| Property | Finding |
|---|---|
| Licence | **GPL-2.0-or-later**, with a special linking exception |
| Modules (`PawnIO.Modules`) | LGPL-2.1 |
| Bundled in BladeControl | **No** |
| Installed, downloaded, updated or removed by BladeControl | **No** |
| Upstream | <https://github.com/namazso/PawnIO>, binaries from <https://pawnio.eu> |
| Alternative licensing contact | `admin@namazso.eu` (offered by the author) |

**Exactly how BladeControl reaches PawnIO.** Traced through the code, there are three
touch points and all are indirect or read-only:

1. **Through LibreHardwareMonitor only.** The single API surface BladeControl uses is
   `LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled` and `.Version`
   (`src/BladeControl.Hardware.Windows/Telemetry/LibreHardwareMonitorCpuProvider.cs`,
   `PawnIoProvenance.cs`). BladeControl never opens the PawnIO device, never issues an
   IOCTL, never calls `PawnIOLib`, and never loads a Pawn module.
2. **Read-only registry inspection.** `HKLM\SYSTEM\CurrentControlSet\Services\PawnIO`
   `ImagePath`, read through the 64-bit view, to locate the driver image for provenance
   reporting.
3. **Read-only file and service inspection.** SHA-256 of the driver image, Authenticode /
   Windows-catalog trust verification, and an SCM status query opened with
   `SERVICE_QUERY_STATUS` only.

**Which PawnIO interface is involved.** This is the question the GPL exception turns on.
PawnIO's exception permits combination with "independent modules that communicate with
PawnIO solely through the device IO control interface", and explicitly withholds that
permission from "programs that communicate with PawnIO over the Pawn interface" — anything
loading an `.amx` module into the Pawn virtual machine must itself be GPL-compatible.

BladeControl uses **neither** interface. The IOCTL and Pawn-VM traffic belongs entirely to
LibreHardwareMonitor and `PawnIOLib`, one layer below BladeControl's dependency on managed
LHM types. BladeControl's own relationship to PawnIO is limited to "is it installed, is it
signed, what version" — i.e. inspection of a system component, not use of its programming
interfaces.

**Why bundling is refused.** Four independent reasons, any one sufficient:

- *Licence entanglement.* Redistributing PawnIO would make BladeControl a distributor of
  GPL-2.0 code, with the corresponding source-availability obligations, and would raise a
  combined-work question that today does not exist. The linking exception is narrower than
  it first appears: the path actually used in practice (LHM → PawnIOLib → Pawn VM modules)
  is the path the exception carves *out*.
- *Signed kernel driver.* PawnIO is a Microsoft-attestation-signed kernel-mode driver. The
  signature, and the trust users place in it, belong to its author. Re-hosting someone
  else's signed driver inside an unsigned third-party installer inverts that trust
  relationship, and would make BladeControl a distribution channel for kernel code it does
  not author, review, or sign.
- *It would weaken a validated safety property.* The runtime verifies PawnIO's provenance —
  Authenticode or catalog trust, publisher subject, file hash — and refuses authoritative
  CPU telemetry, and therefore Manual fan mode, when verification fails
  (`PawnIoProvenanceReader.IsSafeForThermalOwnership`). That check exists precisely because
  the driver arrives from outside BladeControl. Shipping our own copy would turn an
  independent verification into a self-attestation.
- *Not required for the product to work.* Without PawnIO, the performance modes and the
  laptop's own fan control (Firmware) remain available. Dynamic and Fixed are withheld, and they
  are withheld deliberately and visibly, because the authoritative CPU package temperature they
  depend on is unavailable.

**What the installer does instead.** It searches the PawnIO service registry key — the same
location the runtime's provenance reader uses, so the two cannot disagree — records the
result in the `PAWNIOSERVICE` property, shows it on its last page, and installs
regardless. It never downloads or installs anything. Diagnostics in the full window reports the full provenance, and the app
says the specific reason beside Dynamic and Fixed when the dependency is missing.

**If bundling is revisited.** The prerequisites are: written clarification from the PawnIO
author (the project offers alternative licensing at the address above) or a legal review
concluding the exception covers the LHM-mediated path; a signing story for the installer; and a replacement
for the provenance check that does not reduce to self-attestation.

### NVIDIA Management Library (NVML)

| Property | Finding |
|---|---|
| Provider | NVIDIA display driver |
| Bundled | **No** |
| Loading | `nvml.dll` from `System32` (DCH drivers), with the NVIDIA `NVSMI` directory as a compatibility fallback |
| Entry points declared | Initialise, shutdown, device enumeration and identity, temperature, power, utilisation, clocks, memory |
| Mutation entry points | **None declared or exposed** |

NVML is part of the installed graphics driver and is governed by the NVIDIA driver licence.
BladeControl links no NVIDIA import library and redistributes no NVIDIA binary.
Reference: <https://docs.nvidia.com/deploy/nvml-api/>

### Windows platform APIs

BladeControl uses documented Win32 APIs (HID, SetupAPI, named pipes, Service Control
Manager, WinTrust/WinVerifyTrust, `advapi32` security primitives) through P/Invoke. These
are operating-system components, redistributed by nobody.

---

## 3. Build and test only — never redistributed

Present in the repository and the CI pipeline, absent from every shipped artifact.

| Component | Version | Licence | Role |
|---|---|---|---|
| MSTest.TestFramework / MSTest.TestAdapter | 3.1.1 | MIT | Test framework |
| Microsoft.NET.Test.Sdk | 17.8.0 | MIT | Test host |
| `runtime.*.runtime.native.System.IO.Ports` (non-Windows packs) | 10.0.3 | MIT | Restored with System.IO.Ports; no file from them is published |
| [WiX Toolset](https://wixtoolset.org/) | 5.0.2 | MS-RL | Builds the MSI; no WiX code ships inside it |

`build/pack.ps1` fails the build if any test-framework assembly appears in the publish
output, so this separation is enforced rather than assumed.

---

## 4. Trademarks

BladeControl is an independent, unofficial project. It is **not** produced, endorsed,
sponsored or supported by Razer Inc. "Razer" and "Razer Blade" are trademarks of Razer Inc.
and are used solely to identify the hardware this software targets. "Windows" is a trademark
of Microsoft Corporation. "NVIDIA" is a trademark of NVIDIA Corporation.

---

## 5. BladeControl's own licence

**GNU General Public License v3.0 or later** (`GPL-3.0-or-later`). See [LICENSE](LICENSE) for the full text, and
[docs/license-recommendation.md](docs/license-recommendation.md) for the analysis this audit fed
and why the copyright holder chose copyleft over the Apache-2.0 that was recommended there.

### Additional permission under GNU GPL version 3 section 7

Copyright (c) BladeControl Project

If you modify this Program, or any covered work, by linking or combining it with `coreclr.dll`,
`Microsoft.DiaSymReader.Native.amd64.dll`, `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll`,
`PresentationNative_cor3.dll` or `D3DCompiler_47_cor3.dll` from Microsoft's .NET (or a modified
version of those files), containing parts covered by the terms of the .NET Library License or the
Windows SDK License, the licensors of this Program grant you additional permission to convey the
resulting work.

"This Program" is BladeControl. The permission covers all of BladeControl's own code, and is given
because a self-contained build carries those files. The wording follows the
[Free Software Foundation's example](https://www.gnu.org/licenses/gpl-faq.en.html#GPLIncompatibleLibs).
It changes nothing in Microsoft's licences and gives no rights to Microsoft's files. As section 7
of the GPL says, you may remove the permission from a copy that you convey.

### What ships with the binaries

The licence is conveyed with the binaries as GPL-3.0 requires: the MSI installs `LICENSE.txt`,
the portable zip carries it, and the installer's licence dialog presents the GPL text. This file,
with the additional permission and the notice on Microsoft's six files, is in both packages too, and
the installer's licence dialog shows both ahead of the GPL text.
