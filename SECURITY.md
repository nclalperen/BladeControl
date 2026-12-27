# Security policy

## Reporting a vulnerability

**Do not open a public issue for a security vulnerability.**

Send it privately instead: press **Report a vulnerability** on the
[security page](https://github.com/nclalperen/BladeControl/security) of this project, or
[open the private report directly](https://github.com/nclalperen/BladeControl/security/advisories/new).
You need a GitHub account for it.

In the private report, please include: what an attacker gains, the privilege level they need to start, affected
version, and a reproduction if you have one. A rough report of a real problem is far more
useful than a polished report of a theoretical one.

Expect an acknowledgement within a week. BladeControl is a small project without a paid
security team; there is no bounty, and there is no guaranteed remediation window.

## What is in scope

BladeControl is privileged software: the runtime service runs as LocalSystem and drives fan,
performance and embedded-controller hardware. Reports that matter most:

- **Local privilege escalation** — any path by which a non-administrator gains code execution
  or arbitrary hardware control through the runtime service, its IPC channel, or the installer.
- **IPC boundary bypass** — reaching `\\.\pipe\BladeControl.Runtime.v1` from a context the
  documented ACL is meant to exclude (network logon, anonymous, non-interactive service
  account), or getting the user interface to trust a pipe it should refuse. The intended model
  is in [docs/ipc-security.md](docs/ipc-security.md); a demonstrated gap between that document
  and the implementation is a valid report.
- **Safety-gate bypass** — getting BladeControl to take or hold the fans although one of its own
  checks refuses it ([docs/safety-model.md](docs/safety-model.md) lists them), or defeating an
  emergency handover. These gates exist to prevent a thermal event; bypassing them is a security
  issue, not just a bug.
- **Installer issues** — unquoted service paths, writable install directories, DLL or EXE
  planting, or elevation reachable through the MSI beyond the single intended prompt.
- **The service's record** — getting the service to write, replace or delete a file outside its folder,
  changing the record without administrator rights, or getting text of your own into it.
  [docs/runtime-core-v1.md](docs/runtime-core-v1.md#the-record) says where it is and what it holds.
- **Supply-chain issues** in what BladeControl actually redistributes (see
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).

## What is out of scope

- **An interactive user changing fan or performance settings.** This is the product working as
  designed. The pipe ACL deliberately grants locally logged-on users write access, because they
  are the physical operators of the machine — they already control its power button. The ACL is
  the "who may ask" boundary, not the thermal-safety boundary.
- **A user of the PC reading the record.** Every user can read it, and it stays after an uninstall. That
  is intended and documented. A password or a folder path in it is a mistake, so report that.
- **An administrator doing administrator things.** Anyone who is already an administrator can
  stop the service, replace the binaries, or load their own driver.
- **PawnIO, NVML and the NVIDIA driver.** BladeControl redistributes none of these; report
  vulnerabilities in them upstream. A flaw in *how BladeControl uses* them — for example accepting
  an unverified PawnIO driver image — is in scope here.
- **Flaws in LibreHardwareMonitor's own code.** BladeControl does ship its library, so report the
  flaw upstream, and tell us as well if a BladeControl release needs the fixed version.
- **Unsigned builds triggering SmartScreen.** Known and documented; see
  [docs/code-signing.md](docs/code-signing.md).
- **Missing hardening that has no reachable impact**, absent a concrete attack path.

## Supported versions

Only the [newest release](https://github.com/nclalperen/BladeControl/releases/latest) is supported.
Fixes come in a new release; older releases do not get them.

## Disclosure

Coordinated disclosure preferred. Once a fix is available and released, credit is given in
`CHANGELOG.md` unless the reporter prefers otherwise. If a report is declined as out of scope,
the reasoning is given rather than silence.

## Security-relevant design already documented

Before reporting, these may answer the question:

- [docs/ipc-security.md](docs/ipc-security.md) — pipe threat model, ACL, anti-squatting
- [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) — the PawnIO trust and provenance decision
- [docs/runtime-core-v1.md](docs/runtime-core-v1.md) — runtime state machine and safety gates
- [README.md](README.md#safety-architecture) — safety architecture overview
