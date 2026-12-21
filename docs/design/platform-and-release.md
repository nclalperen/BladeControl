# Design: platform and release

Status: **proposed, awaiting approval.** Nothing here has been applied to product code, workflows
or releases. Based on `main` at `7c324d1`; sources and versions checked on 21 December 2026.

## 1. Summary

| # | Decision | Recommendation | Main alternative |
|---|---|---|---|
| D1 | Runtime | A small safety release first (v0.1.7), then .NET 10 alone (v0.1.8), then features | .NET 10 first |
| D2 | Host failure on .NET 10 | Fix in the same release; the move is unsafe without it | None acceptable |
| D3 | SDK | `global.json` at 10.0.405, `rollForward: latestPatch` | `latestFeature`, or no pin |
| D4 | Signing | Stay unsigned through v0.1.8, then apply to SignPath Foundation | Certum certificate, €49 |
| D5 | Updates | winget first, then an opt-in in-app notice that is off by default | winget only |
| D6 | Supply chain | Pin actions to commits, Dependabot, build attestations, immutable releases | Pinning only |
| D7 | CI | Keep Windows only; add a separate screenshot job when the interface work needs it | Add a Linux job |
| D8 | Tests | MSTest 4 as its own change after v0.1.8 | Stay on 3.1.1 |
| D9 | Installer tool | Stay on WiX 5.0.2 for now | WiX 7 |
| D10 | Name clash | Settle the product name, then migrate in v0.1.9, before winget or signing | Migrate in v0.1.8, or keep the names |

## 2. .NET 10

### Why now

.NET 8 support [ended on 10 November 2026][policy]; 8.0.34 was its last patch. .NET 10 is LTS and
supported until 14 November 2028. A self-contained application is
[responsible for its own runtime updates][policy], so v0.1.6 users receive no runtime fixes until
BladeControl ships them. .NET 11 is not a better target: it is a standard-term release with the
[same end date][index].

### Trial result

Scratch copies, built with SDK 10.0.405 on Linux. The baseline is unmodified `main` on net8.0.

| Check | Result |
|---|---|
| Change the target frameworks only | One error: NU1510, `System.Threading.AccessControl` is redundant |
| Remove that reference; move the two hosting packages to 10.0.16 | Builds, 0 warnings |
| Razer, Thermal, Cli tests | 230, 252 and 9 pass, same as net8.0 |
| Runtime tests | 163 pass, 1 fails; the same Windows-only failure as net8.0 |
| Service tests | 36 pass, 29 fail; net8.0 gives 32 and 33. **The 4 extra passes hide a regression**, see below |
| `dotnet format`, vulnerable packages | Clean, none listed |
| Self-contained win-x64 publish of all three apps | Succeeds; 317 MB becomes 340 MB unpacked |
| UI tests, MSI, real service, real hardware | **Not tested.** They need Windows |

### Finding 1: a failed host start would look like a success

`RuntimeBackgroundService` takes the machine-wide hardware lock before its first `await`. .NET 10
[runs all of `ExecuteAsync` on a background thread][bgs], so an exception there no longer reaches
`Host.Run`. A probe through the real `RuntimeHostBuilder`, with a lock that throws, showed:

| Runtime | `Host.Run` | `ExitCode` |
|---|---|---|
| 8.0.34 | throws; the process fails visibly | not used |
| 10.0.16 | returns normally | **0, meaning success** |

No device is opened in either case, and the usual lock failures are already handled without
throwing. But an unexpected failure would stop the service cleanly, so Windows would probably not
apply its restart policy. .NET 11 [restores the failure by default][bgs11].

**Proposal:** catch an unexpected failure in `RuntimeBackgroundService`, log it as critical, set
`RuntimeHostExitCode.HostFailure` and stop the host. A prototype returned exit code 1 in the same
probe. Add this case as a permanent test.

Still to check on Windows:

- Whether a non-zero exit code after a clean stop triggers the restart policy. The installer does
  not visibly set the "restart on non-crash failure" flag. `RuntimeHostExitCode` assumes a restart
  happens, so this may be an existing gap. The safety chat should own any wider change.
- Host tests that start and stop immediately. The body may now be cancelled before it begins.

### Finding 2: the CPU temperature library changes too

`LibreHardwareMonitorLib` stays at 0.9.6, but the package holds one build per framework. The
published `LibreHardwareMonitorLib.dll`, `BlackSharp.Core.dll`, `DiskInfoToolkit.dll` and
`RAMSPDToolkit-NDD.dll` all differ from the net8.0 ones. This library supplies the temperature that
thermal control depends on. **v0.1.8 therefore needs a run on the reference laptop**, not only CI.

### Other risks

| Area | Assessment |
|---|---|
| WPF and tray icon | None of the [listed WPF breaks][breaks] was found: no `DynamicResource`, no empty grid definitions, and tray menu types are fully qualified. Windows CI and a visual check must confirm |
| Editor menu test | `DesignSystemTests` asserts the stock .NET 8 text menu. It may need new wording or values |
| Native loading | The [`AssemblyDirectory` change][native] does not apply; the code uses `System32` and explicit paths |
| Console close | .NET 10 [drops the default close handler][sigterm]. No code here uses `ProcessExit`, so behaviour should not change. Closing a console window already skips safe shutdown; noted for the safety chat |
| Installer upgrade | Major upgrades remove the old product first, so added and removed runtime files should be handled. Test 0.1.7 to 0.1.8, and 0.1.6 to 0.1.8, including during a Dynamic session |
| Windows version | .NET 10 [supports][os] current Windows 11 and only enterprise/IoT Windows 10. Our documents say Windows 11, but the MSI accepts older systems. Correct its message; do not block installation in a patch |
| New advisories | .NET 10 [audits transitive packages][audit] at restore. With warnings as errors, a new advisory can break an unchanged build. Keep that, since it is a useful stop before release |

Rollback is to uninstall 0.1.8 and install 0.1.7, because the MSI blocks downgrades. Settings survive.

### SDK pinning

SDK 8.0.134 still fails on `ThermalSimulation.cs:75` (CS0121), which confirms that a major version
alone is not a precise requirement.

```json
{
  "sdk": {
    "version": "10.0.405",
    "rollForward": "latestPatch",
    "errorMessage": "BladeControl needs .NET SDK 10.0.405 or a later 10.0.4xx patch."
  }
}
```

[`latestPatch`][globaljson] stays in the 10.0.4xx band. Workflows then use `global-json-file`, so the
version lives in one place. The SDK also decides which runtime patch we ship, so **updating
`global.json` is how users get runtime fixes**. `pack.ps1` should print the runtime version, and the
release notes should state it.

`latestFeature` is easier for contributors but lets compiler behaviour vary between machines.

### Release order

**Recommended: safety fixes as v0.1.7, .NET 10 alone as v0.1.8, then features.** This replaces the
first version of this design, which put .NET 10 first. The owner has not decided.

The reason is a fault in the shipped version, found by the safety and profiles chats and confirmed here
in `WindowsTelemetrySession`: GPU limits are read once, when the service starts. If it starts in
Balanced and the laptop later moves to Silent or Custom, Dynamic uses limits about 12 °C too high. Its
first GPU step, 87 °C, is then above that mode's 80 °C hardware shutdown point. The hardware chat also
reports that fans can stay in Manual after a service stop, when a Fixed profile followed a Dynamic
session; that was not re-checked here.

That matters more than a runtime that went out of support six weeks ago, in an app with no network
code. v0.1.7 would carry the last .NET 8 patch, 8.0.34, for one more short release.

- **v0.1.7 contains only those fixes.** The safety chat owns them. If they grow or slip by more than
  about two weeks, ship .NET 10 first instead.
- **v0.1.8 contains only the platform move.** If fan or temperature behaviour then changes, there is
  one suspect.
- **Do not combine them.** It saves one laptop check, but a problem could come from either change.

**Alternative: .NET 10 first.** Users leave the unsupported runtime sooner, and the safety fixes are
written once on the new platform, but the limits fault stays in users' hands for longer.

**Landing point:** feature work from the other chats starts after v0.1.8. Only the v0.1.7 safety fixes
come before it.

After it ships, release a runtime update when a .NET 10 patch fixes something that affects
BladeControl, and otherwise at least quarterly.

## 3. Code signing

| Option | Cost | Can this project use it? | Effort |
|---|---|---|---|
| [SignPath Foundation][signpath] | Free | Perhaps. Needs an open licence, an existing release, active maintenance, MFA, a signing policy page and "verifiable reputation" | Application, policy page, CI integration, manual approval of each release |
| [Certum Open Source][certum] | €49 for the cloud version | [Individuals only][certumdocs]: identity check, utility bill, public project page. No country limit was listed | Phone app generates access codes, so probably a manual step per release |
| [Azure Artifact Signing][azure] | [About $9.99 a month][options] | Individuals only in the US or Canada; organisations only in listed countries | Good CI integration; paid Azure subscription |
| [OV certificate][options] | $150–300 a year | Yes, after identity checks | Hardware token or cloud key |
| [EV certificate][options] | $400+ a year | Depends on the issuer | As OV |

Microsoft now says [EV certificates no longer bypass SmartScreen][smartscreen]. Any signature must
earn reputation, but a signed publisher keeps it across releases, while each unsigned file starts at
zero. `docs/code-signing.md` still recommends EV for immediate reputation; that is out of date.

**Recommendation:** ship v0.1.7 and v0.1.8 unsigned, prepare the policy page, then apply to SignPath. It is free,
fits CI builds and needs no stored private key. Two cautions:

- The repository is about four months old, has no stars, and v0.1.6 shows 5 MSI downloads. SignPath may
  refuse on reputation.
- Windows would show **SignPath Foundation** as publisher, not BladeControl. SignPath also expects
  us to sign only our own binaries; it currently allows unsigned upstream libraries inside the MSI.

**Fallback:** Certum. Its certificate publicly shows the holder's personal name after "Open Source
Developer". Signing outside CI also changes the file, so hashes and attestations would have to be
produced after signing.

When signing is added, the order is: publish, sign our EXE and DLL files, build the MSI, sign the
MSI, hash, attest. Signing runs only for tags, in a protected environment that needs approval.

## 4. Updates

**Step 1: winget.** It adds no network code to the app. Its [policies][wingetpolicy] ask for a silent
installer hosted by the publisher and do not mention signing, so an unsigned MSI is not ruled out,
though Microsoft may refuse any submission. The first submission is a public pull request from the
owner's account. Do it by hand; automate later only if it becomes tedious, because automation would
need a token with write access.

Before submitting, test a silent install and uninstall. The manifest must describe PawnIO as
optional and the RZ09-0483 as the only validated model.

**Step 2: opt-in notice in the app.**

- **Off by default.** Settings gets "Check GitHub for new versions" plus a "Check now" button.
- The setting explains that GitHub receives the user's IP address, as with any web request. No
  identifier, hardware data or installed version is sent.
- Only the UI makes the request. The LocalSystem service must never gain network access; enforce
  this with an architecture test.
- One HTTPS request to this repository's latest release, at most daily, with a short timeout and size
  limit. GitHub allows [60 anonymous requests an hour per IP address][rate].
- It compares versions and shows a quiet notice. The button opens a fixed release page address in the
  browser. **The app never downloads or runs an installer.**
- Failure is silent for automatic checks and shown for "Check now".

A self-updater is rejected: unsigned, elevated updates to a hardware service are too risky. The main
alternative is winget only, which keeps the app free of network code but reaches fewer users.
The interface chat should decide where the setting and notice appear. `THIRD-PARTY-NOTICES.md` says
BladeControl opens no network connection, so it must change in the same pull request.

### Name clash and migration

The hardware and community design (section 6.1, branch `claude/design-hardware-community`) reports
that another project, `jdsgnrinfo/blade-control`, uses the same `%LocalAppData%\BladeControl` folder
and the same sign-in entry, `HKCU\...\Run\BladeControl`. Our side is confirmed in the code; their side
is that chat's reading and was not re-checked here.

**Timing.** Do not put this in v0.1.8, which should change only the platform. Do it in v0.1.9, and
**before** winget and signing: a winget identifier and a signing application both fix the name in
public, and changing either later is awkward. If the owner keeps the product name, only the folder
and sign-in entry change.

**Effects on the installer:**

- Keep the `UpgradeCode` whatever the name, so Windows still treats the new version as an upgrade.
  A changed `UpgradeCode` could leave two products and two services competing for the hardware.
- Upgrading removes the old product first, and that deletes `Run\BladeControl` even if the other
  project wrote it last. The v0.1.6 package already does this, so we can only document it.
- The installer writes the sign-in entry on every upgrade, so it probably re-enables startup for
  someone who turned it off. Test this, and let the migration preserve the user's choice.
- The app must migrate for other Windows users, whom the installer cannot reach. It should copy only
  our own `ui-settings.json`, never move or delete the shared folder, and remove the old sign-in entry
  only when it points to our own executable.
- Keep the service name `BladeControl.Runtime`, the pipe name and the hardware lock name. They are not
  part of the reported clash, and changing the lock could let an old and a new host run together.
- If the product is renamed, the program folder, file names, publisher text and SignPath product name
  change too. That is a larger, separate change.

## 5. Supply chain

1. **Pin every action to a full commit**, with the version in a comment, as
   [GitHub advises][secureuse]. All six current actions are behind their latest major version.
2. **Remove `softprops/action-gh-release`.** `gh release create --draft` does the same job with a tool
   already on the runner, leaving only GitHub's own actions in the workflows.
3. **Add Dependabot** for GitHub Actions, NuGet and the [.NET SDK][dependabot], weekly and grouped.
   Hold `LibreHardwareMonitorLib` out of grouped updates because it needs a hardware check. The
   `dotnet-sdk` entry gets version updates only, so also watch .NET security announcements.
4. **Attest release files** with [`actions/attest`][attest]. This proves which workflow and commit built
   a file; it does not prove the file is safe or remove Windows warnings. The packaging job alone gets
   `id-token: write` and `attestations: write`. Users verify with:
   `gh attestation verify <file> -R nclalperen/BladeControl`
5. **Turn on [immutable releases][immutable].** The current draft-then-publish flow suits this. It
   applies only to future releases, and mistakes then need a new version.
6. **Protect `main` and `v*` tags.** There are currently no rulesets and `main` is unprotected.
7. **Turn on [private vulnerability reporting][pvr].** `SECURITY.md` tells people to use it, but it is
   disabled today.

Keep `SHA256SUMS.txt`. NuGet lock files are deferred: direct versions are already exact, and lock
files would add upkeep to runtime-specific publishing.

Items 5 to 7 are repository settings that only the owner should change.

**WiX:** 5.0.2 has [no published advisories][wixadv] and [no fee][wixfee]. Version 7 requires accepting
an agreement to build, and removes Heat, which our installer uses. Staying is reasonable for now, but
plan to replace Heat with WiX's built-in file harvesting so a later upgrade is possible.

## 6. CI

**Keep Windows as the only required platform.** The latest `main` run took 2 min 23 s for build and
tests, then 2 min 34 s for packaging. A Linux job would save perhaps a minute, but 30 tests would need
marking as Windows-only on .NET 10. Finding 1 also shows that Linux results can mislead. Revisit this if
the Windows run passes about ten minutes.

**Screenshots:** the interface chat gets a separate `ui-screenshots` job on `windows-latest`:

- read-only permissions, fake runtime data, no service and no hardware;
- fixed window size, scale, theme and language;
- PNG files uploaded as an artifact, kept about 14 days;
- not a required check at first, and no pixel comparison until output proves stable.

The interface chat owns the renderer; this design only reserves the job and its limits.

**MSTest:** 3.1.1 is deprecated. In the trial, 4.5.3 failed to build because `ThrowsException` was
removed, and 3.11.1 failed on analyzer rules for the same calls. Both need similar mechanical edits,
so go straight to version 4, in a separate change that touches only tests.

## 7. Documents to correct

| File | Problem |
|---|---|
| `CONTRIBUTING.md` | Says no licence is applied. It is GPL-3.0-or-later. SDK requirement is imprecise |
| `docs/install-test-checklist.md` | Expects a "no licence chosen" page; the installer shows the GPL. Version 0.1.6 is written in |
| `docs/code-signing.md` | EV advice is out of date; calls released versions "pre-release"; refers to installer "pre-release terms" that no longer exist |
| `SECURITY.md` | Private reporting is disabled. Says LibreHardwareMonitor is not redistributed; it is |
| `README.md` | ".NET 8 SDK" is imprecise; calls builds "pre-release" |
| `THIRD-PARTY-NOTICES.md` | Names .NET 8, `System.Threading.AccessControl` and an audit of `release/v0.1.0`. Update with the move |
| `docs/license-recommendation.md` | Describes the old installer text as current. Mark as historical |

An earlier version of this table said the GPU limits were contradictory. They are not: 92 and 80 °C are
the hardware shutdown points, and 91 and 79 °C are BladeControl's handoff, one degree earlier.

Whether to accept outside code without a contributor agreement is still open. It limits later
relicensing, and `CONTRIBUTING.md` needs an answer. Recommendation: accept contributions under
GPL-3.0-or-later with no agreement, since the stated aim is that the project cannot be closed.

## 8. Order of work

Each row is one pull request unless marked as an owner action.

| Step | Work | Done when |
|---|---|---|
| 0 | Safety fixes, led by the safety chat; *owner:* publish **v0.1.7** | Checked on the laptop and released |
| 1 | .NET 10, hosting packages, `global.json`, host failure fix and test, workflow SDK setup, notices | Windows CI passes, including UI tests and MSI |
| 2 | Correct the stale documents | Each row in section 7 is resolved or handed over |
| 3 | Pin actions, replace the release action, add attestations and Dependabot | A dry-run release succeeds |
| 4 | *Owner:* vulnerability reporting, rulesets, immutable releases | Settings are on |
| 5 | Validate the MSI in a VM, then on the reference laptop | Checklist passes, plus the checks below |
| 6 | *Owner:* tag and publish **v0.1.8** | Release is public. **Other designs start here** |
| 7 | MSTest 4 | Same test count, all passing |
| 8 | *Owner:* settle the product name; then folder and sign-in migration as **v0.1.9** | Upgrade keeps settings and the startup choice |
| 9 | *Owner:* submit to winget | Package is accepted |
| 10 | Signing policy page; *owner:* apply to SignPath | Accepted, or move to Certum |
| 11 | Opt-in update notice, with the interface work | Architecture and privacy tests pass |

Extra checks for step 5:

- CPU temperature agrees with v0.1.7 at idle and under load, and acquisition time is no worse.
- Upgrade from 0.1.7, both idle and during a Dynamic session; fans return to Auto.
- Cold boot, sign-in start, service stop, and restart after the process is killed.
- A forced host failure is logged, and its restart behaviour is recorded.
- Tray menu, text box menu, compact panel and full window look right.

## 9. What was not verified

- Nothing ran on Windows or on the laptop. The first Windows result will come from step 1.
- SignPath acceptance, and winget acceptance of an unsigned MSI, are unknown until someone applies.
- Azure's own pricing page did not display its prices; the figure comes from Microsoft Learn.
- The WiX fee pages were read partly in summary. Read them in full before moving to version 6 or 7.

[policy]: https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core
[index]: https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json
[breaks]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/10
[bgs]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/10.0/backgroundservice-executeasync-task
[bgs11]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/extensions/11/ihost-runasync-stopasync-throw-backgroundservice-failure
[native]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/10.0/search-assembly-directory
[sigterm]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/10.0/sigterm-signal-handler
[audit]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/sdk/10.0/nugetaudit-transitive-packages
[os]: https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md
[globaljson]: https://learn.microsoft.com/en-us/dotnet/core/tools/global-json
[signpath]: https://signpath.org/terms
[certum]: https://shop.certum.eu/open-source-code-signing-on-simplysign.html
[certumdocs]: https://support.certum.eu/en/code-signing-required-documents/
[azure]: https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart
[options]: https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options
[smartscreen]: https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation
[wingetpolicy]: https://learn.microsoft.com/en-us/windows/package-manager/package/windows-package-manager-policies
[rate]: https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api
[secureuse]: https://docs.github.com/en/actions/reference/security/secure-use
[dependabot]: https://docs.github.com/en/code-security/dependabot/ecosystems-supported-by-dependabot/supported-ecosystems-and-repositories
[attest]: https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations
[immutable]: https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes
[pvr]: https://docs.github.com/en/code-security/security-advisories/working-with-repository-security-advisories/configuring-private-vulnerability-reporting-for-a-repository
[wixadv]: https://github.com/wixtoolset/wix/security/advisories
[wixfee]: https://docs.firegiant.com/wix/osmf/faq/
