# Design: hardware support and community

Status: **proposal, nothing here is implemented.** Written against `7c324d1`, sources read on
2026-12-21.

Labels used throughout:

- **[Source]** read directly in the linked code, capture or page.
- **[Excerpt]** seen only as a search-engine excerpt. Razer's support site returns an empty page
  to automated readers, so open these in a browser before quoting them publicly.
- **[Inferred]** our reasoning from the above.
- **[Needs hardware]** unknown until tested on a real machine.

## 1. Summary

1. **Represent support as separate capabilities per model, grouped into five named levels.**
   Unknown models get no controller traffic at all.
2. **Close a gap before adding any second model.** Dynamic cooling checks the GPU, not the
   laptop. Today the single hard-coded USB product ID hides that.
3. **Add a `report` command that is private by construction.** The existing `probe` command
   prints serial numbers of every attached HID device and must not be used for reports.
4. **Battery charge limit is worth pursuing**, because the exact frames are public. It needs a
   hardware test first, because on at least one Blade the controller accepts the command and
   does nothing.
5. **Keyboard lighting and other Synapse features stay out of scope.**
6. **Another active project is also called "Blade Control"** and shares our settings folder and
   startup entry. This needs an owner decision soon.

## 2. What was re-checked

| Earlier finding | Result |
|---|---|
| One validated machine | Correct. |
| Other GPUs refused for Dynamic | Correct, but **only** Dynamic. See 2.1. |
| No issue templates or topics, 0 stars | Correct. Across all releases: 9 MSI and 3 portable downloads. |
| No real screenshots | Correct. The README has a header image and an ASCII drawing. |
| Other projects support a battery limit on this model | Correct, now read in source. See section 5. |

Found along the way:

- **Private vulnerability reporting is off.** `SECURITY.md` tells reporters to use it; GitHub's
  API returns `enabled: false`.
- **`CONTRIBUTING.md` says no licence has been applied** and asks people to hold code
  contributions. The project has been GPL-3.0-or-later since `LICENSE` was added. This turns
  contributors away for a reason that no longer exists.
- **`BladeControl.Cli probe` prints `SerialString` for every HID device**, not only Razer ones,
  even without `--verbose`. `telemetry doctor` can print the GPU UUID, and
  Copy Diagnostics includes raw event and error text.

### 2.1 What happens on other hardware today

| Machine | Today |
|---|---|
| Different USB product ID | The transport accepts only `1532:029F`. The service exits, Windows restarts it twice, and the panel says "Runtime offline". Safe, but there is no telemetry and no explanation. |
| Same product ID, different GPU | Performance and Fixed fan work. Dynamic is refused. |

The second row matters. The 2023 Blade 16 was sold with GPUs from the RTX 4060 to the RTX 4090
**[Excerpt]** ([Tom's Guide](https://tomsguide.com/computing/gaming-laptops/razer-blade-16-2023)),
and [OpenRazer](https://github.com/openrazer/openrazer/blob/d2ef6275b0a4b8accc30df10993dd0c2ed7f26dd/README.md)
lists one product ID, `029F`, for the "Blade 16 (2023)" **[Source]**. So siblings of the
reference machine very likely share its ID **[Inferred]**, and already receive fan writes that
were validated only on the 4090 version.

## 3. From unknown to validated

### 3.1 Levels

| Level | The app may | Evidence required |
|---|---|---|
| **0 Unknown** | Show Windows and NVIDIA telemetry. Send nothing to the Razer controller. | None |
| **1 Read-only** | Also send the three GETs already on our whitelist: `0D82`, `0D81`, `0D87` | The exact product ID and those commands appear in a public source for that model; an owner's passive report shows exactly one matching 91-byte interface; the owner opts in |
| **2 Performance** | Also apply Balanced, Silent and Custom levels, always with fan mode Auto | Level 1 replies decode to known values in at least two modes chosen by Fn key or Synapse; then an owner-run, supervised test of each mode with readback and return to the original state |
| **3 Fixed fan** | Also Manual mode with fixed targets | Level 2, plus a supervised fan test: accepted range, both zones, return to Auto, and recovery after a killed service. The owner confirms audibly or visually that the fans respond |
| **4 Full** | Also Dynamic cooling | Level 3, plus a validated GPU signature **for every performance mode offered**, a healthy CPU package sensor with verified PawnIO, and one supervised session on the released build |

Rules:

- **Promotion is a reviewed code change** that links to the evidence. There is no "enable
  anyway" switch, remote list or user-editable file.
- **Level 1 is not probing.** It uses only commands already on the whitelist and already
  published for that model. A GET is still a HID write at the USB level, which is why Level 0
  sends none and Level 1 needs opt-in.
- **An unexpected reply stops the test.** No retries with different bytes.
- **One owner's evidence covers their exact configuration.** A second independent owner is
  needed before the README calls a whole model "validated" rather than "reported working".
- **Demotion is immediate.** A credible contradicting report lowers the level in the next
  release, before the cause is known.
- **Fan limits are per model.** The Linux project
  [lists](https://github.com/Razer-Linux/razer-laptop-control-no-dkms/blob/813c93788cd1c9316ec23304b248ac6feae2c150/razer_control_gui/data/devices/laptops.json)
  ranges from 2200–5000 to 3500–5300 RPM for different Blades, and 2300–4300 for the 2021
  Pro 17 **[Source]**. Our 2000–5000 range must not be copied to another model.

Main alternative: try every known Blade and let the firmware reject what it lacks.
[jdsgnrinfo/blade-control](https://github.com/jdsgnrinfo/blade-control/blob/52c2f913b418b6f1feefb2cf346b0aaef8e926fc/src/BladeControl.Core/Hardware/RazerLaptopModels.cs)
does this. It gives wide coverage quickly, but the same file records a Blade 15 (2020) that
"echoes every class 0x07 read and write without acting on it" **[Source]**. A clean reply is
therefore not proof that a command worked, so we should not adopt it.

### 3.2 How the code represents it

A compiled, immutable catalogue in `BladeControl.Razer`:

```csharp
[Flags]
public enum BladeCapabilities
{
    None = 0,
    ReadControllerState = 1,
    PerformanceControl  = 2,
    FixedFanControl     = 4,
    DynamicCooling      = 8,   // necessary, never sufficient: the GPU signature still applies
    BatteryChargeLimit  = 16
}

public sealed record BladeModel(
    ushort ProductId,
    string SkuPrefix,              // "RZ09-0483"
    string DisplayName,
    BladeCapabilities Capabilities,
    FanRpmRange? FanRange,         // null unless FixedFanControl
    SupportConfidence Confidence,  // Validated | ReportedWorking | Experimental
    string Evidence);              // link to the report or engineering-log entry
```

- **Flags in code, levels in documents.** Features are not strictly ordered: battery limit does
  not depend on fan control. A test enforces the dependencies that do exist, such as Dynamic
  requiring Fixed fan.
- **Match on product ID and SKU prefix together.** If they disagree, use Level 0. If the SKU is
  unreadable, use at most Level 1. *Exception to decide:* an existing `029F` machine with an
  unreadable SKU would lose control it has today. That is the safe direction, but it needs a
  release note.
- **Enforce in two places.** The runtime refuses an operation with a clear reason, and the
  packet whitelist takes the active model so a bug above it still cannot send a forbidden SET.
- **Dynamic must require the model capability *and* the GPU signature.** The signature
  deliberately ignores the laptop. That is right for interpreting GPU data, but if we only
  widened the product ID list, an RTX 4090 Laptop GPU in another chassis could pass the GPU
  check with unvalidated fans. **This change must land before a second product ID does.**
- **Startup recovery obeys the catalogue.** At startup the service returns stranded Manual fans
  to Auto, which is a write. Below Level 3 it must report the state and write nothing;
  BladeControl could not have caused it.
- **Level 0 is a running state, not a crash.** The service starts without a Razer session and
  the panel explains why. The wording belongs to the interface chat.
- **Show the level over IPC** so the interface disables controls with a reason instead of
  guessing.

Main alternative: a JSON file, which contributors could edit more easily. Rejected, because a
file next to a LocalSystem service becomes a way to bypass a safety gate.

### 3.3 The 2023 Blade 16 siblings

**Recommendation:** keep Performance and Fixed fan for `029F` + `RZ09-0483`, label non-4090
versions "same model family, not confirmed on this configuration", and ask those owners for
reports. Dynamic stays refused. No gate is loosened.

**Alternative:** drop them to Read-only until someone reports. Stricter, but it removes working
features from the owners most likely to help. The firmware handles the same commands under the
same ID **[Inferred]**, and its thermal protection stays active.

## 4. Hardware reports

### 4.1 The command

`BladeControl.Cli report` prints a short text block and saves it only if asked. It never uploads.
It is built from an **allow-list of fields**, so new data cannot leak in by default.

| Collected | Reason |
|---|---|
| Manufacturer, product name, SKU cut to `RZ09-` + four digits + one letter | Identify the model |
| BIOS version | Behaviour may differ by firmware |
| For vendor `1532` only: product ID, usage page, usage, report lengths, count | Find the control interface |
| CPU name, GPU name, NVIDIA driver version | Dynamic cooling prerequisites |
| GPU T.Limit offsets, margin and temperature, NVML result codes | GPU signature |
| BladeControl and Windows build, PawnIO present and verified (yes/no) | Context |

| Never collected | Reason |
|---|---|
| Any serial number, including HID serial strings | Identifies the unit |
| Device paths, instance IDs, GPU UUID, PCI address | Stable identifiers |
| User, computer or account name; file paths; network details | Personal |
| Non-Razer devices | Irrelevant, and reveals what else someone owns |
| Raw exception text and event logs | Can contain any of the above |

Two stages:

- **Passive (default):** opens HID handles with zero access and sends no reports, as `probe`
  does now. Safe on any laptop.
- **Controller read (`--read-controller`):** the three whitelisted GETs, once each per zone or
  cluster. Offered only for models listed at Level 1 or above, after explaining what is sent.
  Other models refuse it.

Tests should feed fake devices with serials, paths and user names into the builder and assert
that none appear in the output. An unparseable SKU prints as "unrecognised", not raw.

**Alternative:** redact `probe` output. Rejected: a deny-list misses the field nobody thought of.
Separately, `probe` should hide serials unless explicitly asked.

### 4.2 The issue form

Draft: [hardware-report.yml](drafts/ISSUE_TEMPLATE/hardware-report.yml). It works before the
command exists, using two read-only PowerShell lines that print only the model, BIOS version and
Razer product IDs. Those lines have not been run on Windows yet **[Needs hardware]**.

It asks for observations, never experiments, and says that reports made by bypassing a safety
check cannot be used. Owners also confirm they removed serial numbers.

### 4.3 What happens to a report

1. Triage: `hardware-report` label, check for private data. If any was posted, edit it out and
   tell the owner that GitHub keeps edit history, so deleting and refiling is safer.
2. Compare it with public sources and record the model at Level 0 or 1.
3. For each further level, the maintainer prepares a build and a written test with stop
   conditions. **The owner runs it, on mains power, present throughout, with Synapse closed.**
4. Save the result in `docs/hardware/<model>.md` and promote by pull request.

## 5. Battery charge limit

### 5.1 What is documented

| Claim | Status |
|---|---|
| Razer's page for the RZ09-0483 describes "Battery Health Optimizer": 50–80% in 5% steps, set in Synapse | **[Excerpt]** [Razer](https://mysupport.razer.com/app/answers/detail/a_id/13584), [general article](https://mysupport.razer.com/app/answers/detail/a_id/9681) |
| Razer says the limit holds with the laptop shut down | **[Excerpt]** same article |
| Synapse sends SET `0712` with one byte on a 2023 Blade 16: `D0` for 80%, `50` for off | **[Source]** [tdakhran capture](https://github.com/tdakhran/razer-ctl/blob/8e12e778d303d4ed01eeb2c1e99ce2e97f1c8917/data/wireshark_dump_raw.csv) |
| The frame checksums are `C4` and `44`, which matches our algorithm (XOR of bytes 2–87) | **[Source]** for the bytes; recomputed here |
| The byte is an on/off top bit plus the percentage (`0x80 + 80 = 0xD0`) | **[Source]** [Linux project](https://github.com/Razer-Linux/razer-laptop-control-no-dkms/blob/813c93788cd1c9316ec23304b248ac6feae2c150/razer_control_gui/src/daemon/device.rs). The capture confirms only 80% and off |
| GET `0792` reads the setting | **[Source]** librazer, razer-ctl and the Linux project. Not in the capture |
| The reply to `0792` breaks the usual pattern | **[Source]** [razer-ctl](https://github.com/tdakhran/razer-ctl/blob/8e12e778d303d4ed01eeb2c1e99ce2e97f1c8917/librazer/src/packet.rs) skips the `remaining_packets` check for it |

The original report holds up: [librazer 0.8.2](https://docs.rs/crate/librazer/0.8.2/source/README.md)
does list Battery Care for RZ09-0483T and credits tdakhran. The implementation and capture are
tdakhran's, so librazer is **not** independent confirmation.

### 5.2 Risk

Low thermal risk and no known route to damage, but real product risk:

- **It can appear to work and do nothing.** The echo-only Blade 15 (2020) shows that echo and
  readback are not enough. Only watching the battery stop charging counts.
- **Reports of it not holding exist.** Owners of a
  [2022 Blade 14](https://insider.razer.com/razer-support-45/razer-blade-14-2022-battery-optimizer-not-working-bios-charge-limit-resets-automatically-76926)
  describe charging to 100% despite an 80% limit, and one blames Synapse for overriding the
  BIOS setting. These are unconfirmed forum posts **[Source]**.
- **Persistence is disputed.** Razer says it survives shutdown; jdsgnrinfo's
  [code comment](https://github.com/jdsgnrinfo/blade-control/blob/52c2f913b418b6f1feefb2cf346b0aaef8e926fc/src/BladeControl/ViewModels/PerformanceViewModel.cs)
  says the controller forgets it "when it loses power". Both may be true if standby power
  matters **[Inferred]**.
- **A limit can outlive the app.** After uninstalling, a user could be left with a battery that
  stops at 80% and no visible reason.
- **`0792` would fail our reply check**, which requires equal `remaining_packets`. The fix is an
  exact expectation for that one command, taken from a real reply. Do not relax the shared check.

### 5.3 What must be proven first

On the reference machine only, run by the owner. Stop at the first surprise.

1. **Capture Synapse** (USBPcap/Wireshark) opening the battery page, setting 80%, another value
   such as 60%, and off. This sends nothing of ours and should show the `0792` request and reply.
2. **Freeze the evidence** as golden test vectors, and write the exact expected reply.
3. **Read only:** one GET `0792` from a development build, compared with Synapse's setting.
4. **Write 80% once,** then read back. Restore the original value afterwards.
5. **Behaviour:** start near 70%, charge, and confirm it stops near 80% and stays there for an
   hour. Then turn the limit off and confirm it charges past 80%.
6. **Above the limit:** set 80% while at 95%. Does it hold, drain or keep charging?
7. **Persistence:** repeat the read after sleep, restart, shutdown with charger in, shutdown with
   charger out, and with Synapse running.

Ship if 1–5 pass. Steps 6 and 7 decide the wording and whether the setting must be reapplied.

### 5.4 Proposed first version

- **Off and 80% only.** Those are the only values in the capture. Offer Razer's other steps
  (50–75%) after a second value is proven. Do not offer 85–99%: Synapse does not, by the
  excerpt above.
- Read the current value at startup and show it. **Never change it unasked.**
- Say "Limit accepted by firmware", not "Battery protected".
- Uninstall leaves the setting alone; the docs explain how to turn it off first.
- Its own capability flag, `0483` only. Its own typed packet, whitelist entry and IPC operation.
- Automatic reapplication, if needed at all, belongs to the profiles and automation chat.

**Alternative:** leave it to the BIOS or Synapse. That costs nothing, but one BIOS owner above
says the setting does not stick, and "no Synapse" is a main reason to use this kind of tool.

### 5.5 Other Synapse features

| Feature | Decision | Reason |
|---|---|---|
| Keyboard and logo lighting | **Out** | Large feature set unrelated to cooling. Other tools below already cover it. Brightness works with Fn keys ([razer-ctl README](https://github.com/tdakhran/razer-ctl/blob/8e12e778d303d4ed01eeb2c1e99ce2e97f1c8917/README.md)) |
| Mouse, macros, Chroma | **Out** | Different devices, different project |
| Refresh rate, GPU switching, debloat | **Out** | Windows features; more privileged surface |
| CPU Overclock | **Out** | Existing owner decision (XTU) |
| Max fan (`070F`) | **Still blocked** | [Existing note](../protocol/max-fan-research.md) stands. New evidence strengthens it: this class is echo-only on one Blade |
| Actual fan speed (`0D88`) | **Research lead** | See below |

**Fan speed lead.** Our docs say no read-only source for real RPM was found. jdsgnrinfo's project
[reads `0D88`](https://github.com/jdsgnrinfo/blade-control/blob/52c2f913b418b6f1feefb2cf346b0aaef8e926fc/src/BladeControl.Core/Services/FanTelemetryService.cs)
as actual fan speed, distinguishes it from the `0D81` target, and lists the 2023 Blade 16 as
verified **[Source]**. If true, this would be more valuable than the battery limit: it could show
that fans really respond. It is one project's claim **[Needs hardware]**, so treat it like
`0792`: look for it in a Synapse capture first, then one owner-approved GET, then compare with
audible fan changes. Until then the known-limitations text stays as it is.

That project also found a temperature read (`0D85`) by scanning the controller. We do not scan,
and it describes the value as slow and lower than the CPU die, so it is unsuitable for control.

### 5.6 Licences

| Project | Licence | Use in GPL-3.0-or-later |
|---|---|---|
| tdakhran/razer-ctl, librazer, jdsgnrinfo/blade-control | MIT | Code may be reused with the copyright notice kept |
| Razer-Linux/razer-laptop-control-no-dkms | GPL-2.0 text, no "or later" statement found | **Do not copy code** |
| Fan Control | Proprietary; personal, non-commercial use | Nothing to reuse |

**Recommendation:** copy no code from any of them. Use the protocol facts, write our own typed
implementation, and credit the source. Captured frames used as test vectors should carry
tdakhran's MIT notice. This is a reading of the licence files, not legal advice.

## 6. Alternatives, honestly

| Tool | Better than BladeControl at | Weaker at, or different |
|---|---|---|
| [Razer Synapse](https://mysupport.razer.com/app/answers/detail/a_id/671) | Official support, every current Blade, lighting, battery limit. Custom fan curve on 2025 and later models **[Excerpt]** | On the 2023 Blade 16, no curve by that excerpt. Closed source |
| [jdsgnrinfo/blade-control](https://github.com/jdsgnrinfo/blade-control) (MIT) | Many more models and features: battery limit, lighting, display, app profiles, fan-speed readout. No service or driver to install. Active | Its README offers modes and max fan speed, not a temperature curve. Tries unverified models by design |
| [razer-ctl](https://github.com/tdakhran/razer-ctl) (MIT) | Small tray app; the original research | Marked end-of-life; its author no longer owns a Razer laptop |
| [librazer / blade-helper](https://github.com/stvnksslr/razer-ctl) (MIT) | Windows and Linux, usable as a library, battery care | Command line. Two models. Last commit read: December 2025 |
| [Fan Control](https://github.com/Rem0o/FanControl.Releases) | Excellent curves, mixing and plugins on desktops | Closed source. No Blade laptop support found: its [Razer plugin](https://github.com/EvanMulawski/FanControl.Razer) lists only a desktop fan controller |
| [razer-laptop-control](https://github.com/Razer-Linux/razer-laptop-control-no-dkms) (GPL-2.0) | The Linux option, with many models and a battery limit | Linux only |
| [Secretarybird](https://github.com/infinityInfinite/secbird) | Razer mice, keyboards and lighting | Peripherals, not laptop cooling |

These are descriptions from each project's own documents and code. Nothing was installed or
benchmarked.

**What BladeControl offers that we did not find elsewhere for this laptop:** a temperature-driven
fan curve that checks its sensors before starting, verifies each fan write, and returns control
to firmware when something is wrong, with the evidence and limitations written down.

**Who it is for:** owners of a 2023 Blade 16, above all the RTX 4090 version, who want automatic
cooling they can inspect and trust.

**Who should use something else:** anyone who needs lighting, wants a battery limit today, or has
a different Blade. The README should say so plainly.

### 6.1 The name clash

Both projects use **[Source]**:

- the name "Blade Control" / "BladeControl";
- the folder `%LocalAppData%\BladeControl` (different file names, so settings do not overwrite);
- the sign-in entry `HKCU\...\Run\BladeControl`. Turning startup on or off in one
  app overwrites or deletes the other's entry, and BladeControl's own repair step rewrites an
  existing entry to point at itself every time it starts.

People will also download the wrong one, or report bugs to the wrong project, and running both
means two programs changing the same controller.

**Recommendation:** in the next release, rename our startup entry and settings folder to something
unique, with migration (for the platform/release chat), and add a README line distinguishing the
two. Decide on the product name before promoting it. With so few users, a rename will never be
cheaper. **Alternative:** keep the name and accept the confusion.

## 7. Community basics

**README.** Lead with: what it does, a real screenshot, supported hardware, download, warning.
Move the long design explanations to the docs they duplicate. Proposed opening:

> **Automatic, inspectable fan control for the Razer Blade 16 (2023).**
> BladeControl runs a temperature-based fan curve, checks every fan change, and hands cooling
> back to the laptop's firmware when anything looks wrong.
>
> Fully tested on one machine: RZ09-0483 with an RTX 4090. Other 2023 Blade 16 versions get
> performance and fixed fan control, but not Dynamic. Other Blade models are not supported yet;
> [send a report](#) to help. Not a Razer product, and not related to jdsgnrinfo/blade-control.

**Screenshots.** Three real ones from the reference machine: compact panel, Dynamic running,
Diagnostics. Crop out the desktop and user name. Sample-data images must be labelled as such.

**Topics.** `razer`, `razer-blade`, `razer-blade-16`, `fan-control`, `laptop`, `thermal`,
`cooling`, `windows`, `wpf`, `dotnet`, `csharp`, `synapse-alternative`.

**Issue templates.** Drafts in [drafts/ISSUE_TEMPLATE](drafts/ISSUE_TEMPLATE): hardware report,
bug report, and a chooser that sends security issues to private reporting. Blank issues stay
available for questions. Leave Discussions off until issues are busy enough to need it: an empty
forum looks abandoned.

**Fix `CONTRIBUTING.md`.** Remove the licence notice. For contributions, recommend
"inbound = outbound": contributors keep copyright and license under GPL-3.0-or-later, with a
`Signed-off-by` line. The alternative is a contributor agreement that preserves the freedom to
relicense, but it deters casual contributors.

**Helping without the hardware.** The test suite needs no Razer hardware, so list concrete tasks:

- tests for the report builder's privacy rules and the model catalogue;
- decoding tests from published captures;
- interface work against the existing fake runtime client;
- documentation, accessibility and translation;
- reviewing evidence in hardware reports.

Label a few well-described ones `good first issue`. Owners of other Blades are a separate
audience: ask them for reports, not code.

**Announcing.** Wait until screenshots, templates and the name are settled. Any post on Reddit or
Razer's forum is the owner's to write.

## 8. Order of work

| # | Step | Needs |
|---|---|---|
| 1 | Fix `CONTRIBUTING.md`; turn on private vulnerability reporting; add topics | Owner for the two settings |
| 2 | Decide the name; make the startup entry and folder unique | Owner; release chat |
| 3 | README rewrite and screenshots; move templates to `.github/ISSUE_TEMPLATE` | Owner's machine for screenshots; run the two PowerShell lines |
| 4 | Hide serials in `probe`; add `report` (passive only) with privacy tests | Code, no hardware |
| 5 | Model catalogue with only `0483`; two-layer enforcement; Dynamic requires model **and** GPU | Code; regression check on the reference machine |
| 6 | Level 0 as a running, explained state | Code; interface and safety chats |
| 7 | Synapse capture: battery page, and look for `0D88` | Reference machine |
| 8 | Battery limit, if section 5.3 passes | Reference machine |
| 9 | First outside model at Level 1, when a real report arrives | A volunteer owner |

Steps 1–4 are independent and can start at once. Step 5 must come before step 9. Do not build
test tooling for Levels 2–4 until a volunteer exists.

## 9. Decisions for the owner

| # | Decision | Recommendation | Main alternative |
|---|---|---|---|
| 1 | Product name | Decide now, before promotion; at minimum separate the folder and startup entry | Keep everything and explain in the README |
| 2 | Support model | Per-model capabilities, five levels, promotion by reviewed evidence | Try all known models and hide what fails |
| 3 | 2023 Blade 16 with other GPUs | Keep today's access, label as unconfirmed | Read-only until reported |
| 4 | Battery limit | Run the capture and test plan, then ship Off/80% | Leave to Synapse or BIOS |
| 5 | Lighting and other Synapse features | Out of scope | Add brightness only |
| 6 | Contributions | Inbound = outbound with sign-off | Contributor agreement |
