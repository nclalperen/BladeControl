# The interface: design

Status: **proposed, not approved. No product code has been changed.**
Written against `main` at 7c324d1.

| Label | Meaning |
|---|---|
| **Seen** | Visible in the real app, rendered by Windows CI from the current code with sample data |
| **Run** | Reproduced by running the real runtime code with its own fakes |
| **Code** | Read in the source, not run |
| **Calculated** | WCAG contrast computed from the real theme file |

Nothing here was run on a Blade, and no one has tested it with a screen reader.

Pictures: [the app today](interface/current/) and the [mockups](interface/mockups/). Every mockup is
marked as one. `mockups.html` in the same folder is their source.

---

## 1. Summary

1. **Some of today's interface is wrong, not just unclear.** It offers performance levels the service
   refuses, gives advice after an emergency that cannot work, and never says that Fixed ignores heat.
   Fix these first.
2. **Answer one question first, everywhere: who controls the fans?** One status line, the same on both
   surfaces, in plain words, with an icon as well as a colour.
3. **One rule for applying.** A choice without settings applies on click. A choice with settings needs
   **Apply**. "In use" and "not applied yet" always look different.
4. **The dark theme fails WCAG AA in specific, fixable places.** Two colour changes and one focus ring
   fix most of it.
5. **Windows CI can render the real app.** This was tested and works, so every interface change can
   come with pictures.

---

## 2. What was re-checked

| # | Evaluation finding | Result |
|---|---|---|
| 1 | No AutomationProperties, high contrast or localisation | **Confirmed (Code, Seen)**. See section 4 |
| 2 | README has a drawing instead of screenshots | **Confirmed.** The drawing is also out of date: it shows an "OC" button and an "Auto" label the app does not have |
| 3 | `--design` plus windows-latest could render screenshots | **Works**, with a small program instead of `--design` itself. See section 8 |
| 4 | `gui-v0.1.md` is stale about levels | **The other way round (Run).** For levels, `gui-v0.1.md` matches the service. The README, changelog and v0.1.6 release notes do not |
| 5 | Fixed has no temperature supervision and the UI does not say so | **Confirmed (Code, Seen)** |

### Defects found on the way

| # | Defect | Evidence |
|---|---|---|
| A | The app offers 12 CPU/GPU level pairs. The service accepts 2: CPU Low or Medium, with GPU Low. The sample client accepts all 12, so tests miss it | Run |
| B | After an emergency the compact panel says "start it again deliberately once the machine has cooled". The runtime refuses until it is restarted. The Dashboard says "Restart to resume" at the same moment | Run, Seen |
| C | Start is enabled while Fixed is active, and always fails | Run |
| D | On the Performance page, the CPU and GPU level areas turn into a **pale grey block with barely readable text** unless Custom is selected. That is the page's default state | Seen |
| E | With Fixed 3,500 RPM in force, the slider still says 3,000 | Seen |
| F | Command errors are red on the Dashboard and compact panel, but look like ordinary text on Performance and Fans & Thermal | Code |

A is described in full by the profiles design, which found the same limit in four places.

---

## 3. Critique of today's interface

### Across both surfaces

- **It speaks in the program's words.** "Runtime Core owns cooling", "EmergencyHandoff; profile writes
  are rejected during this transition", "Monitoring snapshot". A person wants to know whether the laptop
  is all right and what to press.
- **The same thing has several names.** Firmware, Firmware Auto and Auto. Dynamic, Dynamic Cooling,
  Dynamic Curve, Runtime-owned dynamic cooling and default.
- **Green means two things.** A green segment can mean "in use" or "you are editing this".
- **Some clicks act at once and others wait for a button**, with no visible difference.
- **The Fixed controls differ.** Compact has one fan control; the full app has two and a Link box.

### Page by page

| Surface | Main problems |
|---|---|
| Compact panel | Who controls the fans is in small grey text at the bottom, and is cut off in an emergency. Offline, old temperatures stay large and white as if current. Buttons that cannot work look normal |
| Dashboard | The Cooling card, which answers "who controls the fans", is mostly below the visible area. Quick Actions takes the best place and shows Start and Stop together. While Dynamic runs, the same explanation appears twice. Runtime Health is for troubleshooting, and its text is cut off |
| Performance | Defect D. Descriptions repeat the names: "Raised CPU power ceiling" |
| Fans & Thermal | The curve editor looks usable, but its edits can never be sent |
| Monitoring | Good base. CPU and GPU lines differ only by hue. The fan axis zooms so far that a constant 3,400 looks like a measurement |
| Diagnostics | Correct and thorough, but every row has equal weight, so a problem does not stand out |

The honesty of the current text about targets, stale data and ownership is a real strength. The
redesign keeps it and shortens it.

---

## 4. Accessibility audit, WCAG 2.1 AA

WCAG is written for web content. It is used here as the measure for a desktop app, as the brief asked.
Ratios come from [`contrast.py`](interface/contrast.py), which reads the real theme file and prints every pair.

### Contrast (Calculated)

| Pair | Today | Needs | Proposed |
|---|---|---|---|
| Main text on cards | 16.32 | 4.5 | unchanged |
| Muted captions on cards | **4.35** | 4.5 | 6.77 |
| Muted captions on a selected option | **3.03** | 4.5 | 4.72 |
| Muted captions on the warning banner | **3.52** | 4.5 | 5.48 |
| Muted captions on the danger banner | **3.97** | 4.5 | 6.18 |
| Outline of buttons, fields and checkboxes on cards | **1.70** | 3 | 3.97 |
| Unfilled slider track on cards | **1.07** | 3 | 3.97 |
| Selected segment against its card, compact | **1.43** | 3 | 9.21, using an accent outline |
| WPF's default black focus dashes on cards | **1.16** | 3 | 16.32 |

Button, danger, warning and "good" text already pass. So do the chart lines against their background.

### Everything else

| Criterion | Finding | Evidence |
|---|---|---|
| 1.4.1 Colour alone | CPU and GPU lines have the same brightness (1.00 to 1), so they differ by hue only. In the compact panel, selection is fill colour only | Calculated, Seen |
| 2.1.1 Keyboard | Controls are reachable, but arrow keys in a radio group select. On Performance, Silent and Auto that could apply a setting while someone is only looking. Must be checked by hand | Code |
| 2.4.7 Focus visible | Most custom templates define no focus style, so the default dashes above apply | Code, Calculated |
| 4.1.2 Name, role, value | A screen reader gets `BladeControl.UI.ViewModels.DashboardViewModel` as the name of a navigation item, and `PolicyOptionViewModel` for each level. The panel's buttons are called "↗" and "×". The slider, lists and Settings button have no name | Seen, in the automation tree |
| 4.1.3 Status messages | No live regions. An emergency is not announced | Code |
| 1.1.1 Text alternative | Charts have no text equivalent | Code |
| Disabled controls | Exempt from contrast rules, but reasons are sometimes in tooltips, which WPF does not show on a disabled control unless told to | Code |
| High contrast | Windows contrast themes are ignored | Code |

**Not established:** the CI run could not put keyboard focus on a control, so the focus ring problem is
calculated, not photographed. It needs one minute of Tab on a real machine.

---

## 5. The design

### 5.1 Status line

The first thing on every main page and in the compact panel. It is the only place that states who
controls the fans. Each state has its own icon **and** words, so colour is never needed.

![Mockup of every status](interface/mockups/status-line.png)

If the app is not connected, it says it does not know who controls the fans. It never repeats the last state as if it were current.

### 5.2 Compact panel

![Mockup: everyday use](interface/mockups/compact-1-everyday.png)
![Mockup: Fixed and emergency](interface/mockups/compact-2-heat.png)
![Mockup: blocked, waking, offline](interface/mockups/compact-3-interrupted.png)

- Order: status, temperatures, profile, performance, cooling.
- A tick and an outline mean **in use**. A dashed outline and a pencil mean **not applied yet**.
- A locked choice shows a padlock and the reason in visible text below it.
- "None", "No reading", "Waiting" and "Unknown" replace the dash. None of them is ever shown as zero.
- The tallest state needs about 625 pixels; today's limit is 596. Raise the limit to 640 and keep scrolling as the fallback.
- "Fixed today, before supervision ships" is the wording for now. The middle panel replaces it once the safety design's supervision exists.

### 5.3 Full app

Navigation: **Dashboard, Performance, Cooling, Profiles, Monitoring, Diagnostics**, with Settings below.
Settings gets the choices now spread across both windows: start with Windows and close to the
notification area. It is not mocked up.

| Page | Change |
|---|---|
| [Dashboard](interface/mockups/full-1-dashboard.png) | Status, three numbers, profile, two quick choices, battery switching. Runtime Health moves to Diagnostics |
| [Performance](interface/mockups/full-2-performance.png) | Levels the service refuses are visible but locked, with the reason. Errors look like errors and say what is still in force |
| [Cooling, curve](interface/mockups/full-3-curve.png) | Saved curves on the left, one editor on the right. The number table is the keyboard and screen-reader route; dragging is an extra |
| [Cooling, Fixed](interface/mockups/full-4-fixed.png) | One speed for both fans, and a table of what happens if it gets hot |
| [Profiles](interface/mockups/full-5-profiles.png) | Saved profiles, startup, and battery and mains |
| [Profiles, paused](interface/mockups/full-6-blocked.png) | What a person sees after a crash or emergency |
| [Monitoring](interface/mockups/full-7-monitoring.png) | GPU line dashed, lines named at their ends, gaps labelled, fan axis fixed at 2,000 to 5,000 |
| [Diagnostics](interface/mockups/full-8-diagnostics.png) | A health check first, then plain-language events, then today's detail, folded away |

### 5.4 Behaviour rules

1. Balanced, Silent and Auto apply on click or with Space or Enter. **Arrow keys only move focus.**
2. Custom, Fixed and Curve open their settings and wait for **Apply**. **Cancel** returns to what is in use.
3. Opening Fixed starts from the speed in force, if there is one.
4. While a command runs, its button says "Applying…" and other choices wait.
5. **Return to Auto** is always one click away while BladeControl controls the fans.
6. A failed command leaves the tick where the *service* says it is, never where the user clicked.
7. Locked until told otherwise: a feature the connected service does not list is hidden or locked with a reason.

### 5.5 Theme changes

| Token | Today | Proposed |
|---|---|---|
| Muted text | `#738078` | `#95A29A` |
| Control outline, new | borrowed `#354239` | `#6B7A70` |
| Focus ring, new | none | 2 px `#F1F5F2`, 2 px gap |
| Smallest text | 10.5 | 12 |
| Section labels | small capitals, muted | normal case, main text colour |
| Pill radius | 99, which WPF draws as an ellipse | 6 |

Card borders stay faint; they are decoration, not controls. High contrast needs the palette split into
two dictionaries, Dark and HighContrast, with the second mapped to Windows' own system colours.

---

## 6. Wording

Rules: say what is true now, then what the person can do. No blame, no internal names, no "please".
Put technical text under **Show details** and in Diagnostics.

| Situation | Text |
|---|---|
| Fixed, today | **Fixed 3,000 RPM. Not watching temperature.** The fans will not speed up if the laptop gets hot. Its own slowdown and shutdown protection still works. |
| Fixed, once supervised | **Fixed 3,000 RPM.** BladeControl raises the fans if the CPU or GPU gets too hot. |
| Fixed raised by heat | **Fans raised to maximum: CPU 91 °C.** Your 3,000 RPM setting returns when it cools. |
| Fixed ended by repeated heat | **Fixed was turned off.** 2,000 RPM was too low for this work. The laptop controls the fans. |
| Emergency, return to Auto confirmed | **Too hot. The laptop now controls the fans.** CPU reached 100 °C. Fan control is locked until you restart Windows. Choose Restart, not Shut down. |
| Emergency, return to Auto not confirmed | **BladeControl can't confirm who controls the fans.** Restart Windows. Choose Restart, not Shut down. |
| Emergency caused by missing readings | **Temperature readings stopped. The laptop now controls the fans.** Then as above. Never say "too hot" here. |
| Waking | **Woke from sleep. Checking the sensors.** The laptop controls the fans until the checks finish. |
| Not resumed after sleep | **Your curve did not start again after sleep.** *Reason.* The laptop controls the fans. |
| Control interrupted, no sleep proven | **Fan control was interrupted.** The laptop controls the fans. Start your curve again when ready. |
| Not connected | **Not connected to the BladeControl service.** It can't tell you who controls the fans. |
| Laptop model not supported | **This laptop model is not supported yet. Monitoring only.** BladeControl has not been tested on this model, so it does not change performance or the fans. *(Do not say who controls the fans: at the lowest level the app does not ask.)* |
| Partly supported model | Fixed and Curve are not available on this laptop model yet. *(Name only the locked choices.)* |
| Sensor driver missing | Fixed and Curve need the CPU temperature. The PawnIO sensor driver is not available. |
| Level refused | Not available yet. The service does not accept this level. |
| Curve chosen while Fixed is active | Return to Auto first. *(Until the service can do it in one step.)* |
| Command failed | **Custom was not applied.** The laptop is still on Balanced. *Reason.* |
| Half of a profile applied | **"Work" could not start fully.** Silent is on. The laptop controls the fans. *Reason.* |
| Automation blocked | **Automatic switching is paused.** BladeControl did not shut down normally while it controlled the fans. Nothing starts by itself until you turn it back on. |

"Restart, not Shut down" matters because Windows' Fast Startup may bring the locked service back
unchanged after a shutdown. That is likely but not verified on a Blade, and restarting is safe either way.

Windows notifications: only for an emergency, Fixed being turned off, a failed resume after sleep, and
automation being paused.

---

## 7. How this fits the other designs

The safety, profiles and hardware documents were read on their branches. This design has a place for each
state they define. **These points conflict or need one owner's answer:**

| # | Point | Safety | Profiles | Recommended here |
|---|---|---|---|---|
| 1 | What re-enables automation after an emergency | The user starting any mode | A separate explicit action | **The explicit action.** Trying a curve by hand is not the same as trusting it unattended |
| 2 | Resuming **Fixed** after sleep | Yes, once a person is present | Fixed may never start unattended, because nothing supervises it | **Yes after sleep**, once supervised, because a person is there. Keep it out of startup and power slots |
| 3 | Fans set separately | Expects unequal targets | A profile stores one speed | **One speed.** It removes today's Link box, so it needs your agreement |
| 4 | Names | "Dynamic", "Firmware" | "Dynamic", "Firmware" | **Curve and Auto** on screen. Code, IPC and CLI keep their names |
| 5 | Leaving an emergency | Service restart, no button | Same | **Agreed.** The text above depends on it |
| 6 | README pictures | n/a | n/a | The hardware design wants real ones from your Blade; the brief suggested CI. See section 8 |

Dependencies:

- The runtime state stays `Stopped` during Fixed. The interface needs the safety design's new owner field,
  or it must keep guessing.
- Changing performance mode while a curve runs should stay blocked until the GPU limit defect is fixed.
  Both designs put that fix first. The Dashboard mockup shows it unblocked.
- The mockups lock Fixed when temperature readings are missing. That is the safety design's decision D4, which
  you have not approved yet. Today the service allows it.
- A read-only laptop from the hardware design shows the "not supported yet" status line and hides nothing:
  the controls stay visible with the padlock and reason.
- If the battery charge limit (Off or 80%) ships, it goes in Settings, worded "Limit accepted by firmware".
  It is not part of a profile. No mockup, because it still needs hardware tests.
- The product name is still an open decision. Step 5 puts it in the text resource file, so a rename is one
  edit there. In the mockups it is plain text.

The service would need to report: who controls the fans and which curve; the user's own target as well as
the raised one; why control ended; sleep phase; accepted levels; feature list; automation state and reason.

---

## 8. Screenshots in Windows CI

**Tested.** A small program starts the app's real windows with the existing sample client and saves each
page. On `windows-latest` it produced 38 images across 7 states, and the whole job took under a minute. No
laptop, service or driver was involved. It is kept in [`screenshot-probe`](interface/screenshot-probe/).

**Recommendation**

1. Add it as a test tool with a CI job that uploads images on every pull request touching the interface.
2. Do not compare pixels automatically. Font rendering changes between runner images, and the job would
   fail for no reason. A person looks at the pictures.
3. Do fail the job if a window does not render, or if any control in the automation tree has no name or
   has a type name such as `BladeControl.UI.ViewModels…`. This catches a real defect today.
4. Fix the sample client first: reject what the service rejects, and report Fixed properly after applying it.
5. README: use CI images now, captioned "sample data". Replace them with real ones from your Blade when
   you have them. This needs no waiting and stays honest.

*Alternative: screenshots taken by hand.* They show the real machine, but go stale, as the README drawing did.

---

## 9. Order of work

Each step is one small pull request, useful alone. None touches hardware.

| Step | Content | Waits for |
|---|---|---|
| **1. Tell the truth** | Emergency text; Fixed warning; lock the refused levels; block Start while Fixed; correct README, changelog note and `gui-v0.1.md`; honest sample client | Nothing |
| **2. Pictures** | The screenshot job and the control-name check, listing known failures until step 4 | Nothing |
| **3. Theme** | Colours, outlines, focus ring, 12 px minimum, pale-block fix, padlock style | 2, to review it |
| **4. Names and keys** | Names for every control, live regions, arrow-key rule, chart text | Nothing |
| **5. One language** | Status line, Auto/Fixed/Curve, one apply rule, shared by both surfaces. Texts move to one resource file | 1 |
| **6. Rearrange** | Dashboard, Diagnostics, Monitoring, Settings. README pictures | 5 |
| **7. Saved curves** | Cooling page with the real editor | Profiles step 3 |
| **8. Profiles page** | Profiles, then startup, then battery and mains | Profiles steps 4 to 6 |
| **9. Supervised Fixed and sleep** | New texts replace the interim warning | Safety steps 3 to 5; same release |
| **10. High contrast** | Second palette | 3 |

Translation is not planned yet. Step 5 makes it possible later without touching every page.

Tests per step: view-model tests for text and gates, the control-name check, and the pictures. By hand on
Windows once per release: Tab through both windows, Narrator, a contrast theme, and 200% scaling.

---

## 10. Decisions needed

| # | Decision | Recommendation | Main alternative, and why not |
|---|---|---|---|
| 1 | Start with step 1 before any redesign? | **Yes** | Redesign first: leaves wrong emergency advice in place for longer |
| 2 | Refused levels: lock or hide? | **Lock, with the reason** | Hide: cleaner, but people know the README promises them |
| 3 | Rename Firmware and Dynamic to Auto and Curve on screen? | **Yes** | Keep: matches the CLI, but "Dynamic" explains nothing |
| 4 | One fan speed instead of two? | **Yes** | Two behind "Advanced": profiles could not store it |
| 5 | Fixed warning always visible until supervision ships? | **Yes, cannot be dismissed** | Show once: forgotten by the time it gets hot |
| 6 | Automation needs its own "turn back on" after an emergency? | **Yes** | Any manual start clears it: simpler, but easy to do by accident |
| 7 | A separate Profiles page? | **Yes** | Put it in Settings: startup and power switching would be hard to find |
| 8 | README pictures from CI, marked as sample data? | **Yes, until you have real ones** | Wait for the Blade: the README keeps its outdated drawing |
