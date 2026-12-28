# Changelog

Format based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
BladeControl follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html); while below
1.0.0 the protocol and IPC contract may change in a minor release.

## [Unreleased]

## [0.2.1] — 2026-12-29

The real speed of the fans, a stress test for the processor, a record of what the service does, .NET 10,
and a repair of the menu of the icon by the clock.

### Added

- **Both windows show how fast each fan really turns**, in RPM, with the speed that was asked for small
  below it. Until now the app could show only that one. A number older than 15 seconds is not shown; then
  there is a dash. Diagnostics and `runtime status --verbose` also say how old the number is, or why there
  is none. It is only shown: nothing in the cooling depends on it. With an older service the window looks as
  before. On one laptop the number was normally about 5 or 6 seconds old while Dynamic or Fixed was on. No
  other instrument has checked it.
  [The known limitations](docs/known-limitations.md#the-real-fan-speed-is-only-shown) say more.
- **A stress test in the full window** puts load on the processor for 2, 5 or 10 minutes, so that you can
  see how warm the laptop gets and hear what the fans do. It begins only when you press **Start test**, and
  needs the charger and the running service. The load grows step by step. From a CPU temperature of 85 °C it
  grows no more, from 88 °C it goes down, and one reading of 93 °C ends the test; the graphics card has
  limits of its own. **Stop test** is in both windows. The test also ends when the time is over, when
  temperatures are missing, on battery, on a sleep, when Windows is locked, when you change the performance
  or the cooling, when no BladeControl window is on the screen, and when the app is closed or crashes. The
  load on the processor does not run with the CPU on Boost. The command line tool has the same test:
  `stress cpu`, for 1 to 15 minutes. **There is no load on the graphics card in this version.** On one
  laptop it also heated the CPU to 88 °C again and again. It needs stricter limits first. The load on the
  processor was tried on one laptop, for 2 minutes, in Balanced with the laptop in control of the fans. The
  CPU was at about 75 °C, at most 79 °C in single readings. With Fixed at 5,000 RPM it ran for 84 seconds,
  with the CPU at about 54 °C. Not tried with load: Dynamic, a Fixed slower than 4,500 RPM, Silent and
  Custom, an app that hangs, Exit, and an end by heat or by a sleep. The known limitations [say
  more](docs/known-limitations.md#the-stress-test-has-been-tried-only-in-part).
- **The service can write a record of what it does**: readings, commands to the laptop, decisions, orders
  and trouble, as plain text. It is still there after a crash or a restart of Windows, and trouble gets a
  file of its own, with what came before and after it. The switch is **Write a record to disk** in Settings,
  under RECORD. In a release it is off until you tick it, in a test build it is on. The record is in
  `C:\ProgramData\BladeControl` and never takes more than 50 MB. Every user of the PC can read it. It holds
  the real fan speed for as long as the service asks the laptop for it, but not which programs were running.
  An uninstall leaves it, and deleting it needs administrator rights. **Save the record**, below the switch,
  puts the last trouble and the last ten minutes into one file in `%LocalAppData%\BladeControl\records`,
  where the newest five stay. Read a file before you share it. On one laptop the record grew by about 1.5 MB
  an hour while Dynamic or Fixed was on. A restart of Windows with the record on went well there. Not tried
  on a laptop yet: a crash or an emergency while it is on. [The record](docs/runtime-core-v1.md#the-record)
  has the details.
- **A script for testing the fans of the RZ09-0483 step by step**, in `tools/fan-run`, for people who
  build BladeControl. It is not part of the installer. Its README names the risk first.

### Changed

- **BladeControl now uses .NET 10**, because Microsoft stopped supporting .NET 8 on 10 November 2026. You
  have nothing to install: BladeControl still brings its own copy. Building it yourself now needs the .NET
  10 SDK that `global.json` names. A test version with .NET 10 was tried on one laptop on 28 and 29 December
  2026. It was installed over a test version with .NET 8, without a restart. Fixed for up to about three
  minutes and Dynamic for up to 2 hours and 41 minutes ran without a fault, and the laptop had its fans back
  afterwards. Two sleeps and a restart of Windows, with the laptop in control of its fans, went well. The
  stress test on the processor ran too. Not tried on .NET 10: a sleep that pauses BladeControl while Dynamic
  is on, any sleep with Fixed on, a longer session of Fixed, a restart of Windows with Dynamic or Fixed on,
  Dynamic or Fixed on a laptop that stays hot, a session in Custom, and an update from 0.2.0 on a laptop.
- **Beside Apply Fixed the app says that the fans need time**: from 2,000 to 5,000 RPM can take more than a
  minute. In Custom, with Fixed below 3,800 RPM, it also says that the fans may stay near 3,800 RPM and that
  Firmware can be quieter. That was measured on one laptop, with CPU Medium and GPU Low.
- **When a write to the fans fails and that ends Dynamic or Fixed, the reason now says what went wrong.**
  Until now it only said why the speed was to be changed.
- Two buttons have clearer names: **Clear charts**, and **Clear all events here** in Diagnostics.

### Fixed

- **A press on "Stop Dynamic Cooling" in the menu of the icon by the clock can no longer start Dynamic.**
  While that menu was open, the entry could turn from "Stop" into "Start" and back, for example when Dynamic
  ended by itself, and the press then did the opposite. Now the entry keeps its meaning while the menu is
  open, and turns grey when it cannot be done. Version 0.2.0 has this fault. It was found in the code; nobody
  has seen it happen, and the repair was not tried on a laptop.
- **An answer that belongs to another program's request no longer ends Dynamic or Fixed at once when the
  service asked the laptop a question**: it asks up to two more times. An order is still sent only once.
  If such an answer comes to an order for the fans, Dynamic or Fixed still ends, and that normally locks
  fan control. Tested with a simulated laptop only.
- **An answer without values no longer shows a wrong mode.** The laptop sometimes answers a question that
  way, and it reads as Balanced, as the laptop's own fan control or as the level Low. The app could show that
  for about ten seconds. Now an answer that differs from the last one has to come twice. The service
  asked once more in 0.2.0 already, in the regular check and around a fan write. Now it also does so at a
  start, at a change of the mode and when the fans are given back, if it last knew something else there.
  Tested with a simulated laptop only.
- **The tick at the performance mode no longer goes away for a moment** some seconds after a start of Dynamic
  or Fixed or a change of the mode. Tested with a simulated laptop only.

### Known

- What was not tried on a real laptop stands beside the entries above and in the
  [release notes](docs/release-notes-v0.2.1.md), under *How this was tested*. All of it was written before
  the finished installer was tried on the laptop. The release page says what that try showed.

## [0.2.0] — 2026-12-27

A new design for both windows, Fixed with heat protection, every Custom level, and fixes to handing
the fans back and to sleep.

### Added

- **The first line of both windows says who controls the fans**: the laptop, Dynamic or a Fixed
  speed. It names one only when the service confirmed it. Otherwise it normally says "Reading who
  controls the fans." while it waits for the answer, or "Not known who controls the fans." An
  emergency, a fault and a lost service fill it with colour. Stop is there while Dynamic runs, and
  Reconnect when the service is lost. When Dynamic or Fixed has ended by itself and nothing is locked,
  the line also says when, why and how to go on, as soon as it is confirmed that the laptop has the
  fans.
- **"What to do" stands above everything else in the full window** after an emergency, a fault or a
  lost service, as short numbered steps.
- **A Windows message tells you about an emergency or a fault** when no BladeControl window is in
  front. It comes once for each, and waits while a full-screen program is open, the screen is
  locked or nobody has used the PC for a minute. A click on it opens the small panel. The app has
  to be running, at least in the notification area, and "Do not disturb" in Windows may hide the
  message. There is no such message when heat ends Fixed and the laptop confirms that it has the fans,
  because nothing is locked then; the first line says it.
- **A line for the CPU and one for the GPU show how far each is from its limit**, from 40 to 100 °C.
  While Dynamic runs or Fixed is on, the white mark is the temperature at which BladeControl tries
  to hand the fans to the laptop if the chip stays there: the CPU for about five seconds, the GPU for
  about a second. With Dynamic that normally locks fan control, with Fixed it does not. Otherwise it is
  where the chip slows itself down. A limit the service does not report is shown as "not known".
  While neither is on, the GPU's line can say "reading" for some seconds after the app was opened or
  the mode was changed.
- **The small panel shows the CPU and GPU temperature of the last two minutes.** It leaves the
  graph out when it needs the room.
- **The curve is drawn, not only listed.** While Dynamic runs, a dot shows the speed it asks for
  now, with the reason beside it. "Curve points" opens the table. The charts mark the moment of an
  emergency, and the GPU line is dashed, so colour is not the only difference. The curve still
  cannot be changed.
- **Both windows can be used with the keyboard and have names for screen readers.** In the mode and
  cooling buttons the arrow keys only move; Space or Enter chooses. An emergency, a fault, a lost
  service and the result of a change are announced. Nobody has listened to it with a real screen
  reader yet.
- **When Dynamic or Fixed can't start, the app says in plain words what is missing and what to do**,
  for example that the driver PawnIO is not installed. It also says when the laptop is only too
  warm, for Fixed as the answer to Apply Fixed. The technical reasons are in Diagnostics.
- **Settings says which version BladeControl is**, and whether the running service is the same one. If
  an update left the old service running, it says what to do. Diagnostics shows both versions.
- **The event list in Diagnostics has lines about sleep**: what Windows told the service about sleep and
  the screen, and when the service did not run for two seconds or more. Nothing acts on these lines.
  Whether Windows tells the service about sleep at all has not been tried on a laptop. Windows' own
  Application log gets an entry for every power message too, battery changes included.
- `runtime perf custom --cpu low|medium|high|boost --gpu low|medium|high` sets Custom from the
  command line.
- `runtime status` shows whether BladeControl watches the temperatures for Fixed. If a sleep or
  another interruption, or a mode or a level changed outside BladeControl, ended Dynamic or Fixed, or
  if heat ended Fixed, it also says when and why.

### Changed

- **Fixed now watches the temperatures.** If the processor or the graphics card gets too hot, both
  fans go to 5,000 RPM for at least 30 seconds, and back to your speed when it is cooler. The
  graphics card raises a Fixed speed 3 °C earlier than Dynamic goes to full fans, so that slow fans
  have more time. If heat that lasts about five seconds or more does that for the third time within
  10 minutes, Fixed ends and BladeControl gives the fans back to the laptop. Fixed also ends at the
  temperatures at which Dynamic ends. Nothing is locked in either case, and you can start a new Fixed
  once the laptop is cool enough. Both windows say when heat has raised the fans. A new speed that you
  choose while they are raised counts as soon as the laptop is cooler. On a real Razer Blade 16 a test
  version held Fixed at 3,500 RPM for about 5 minutes, and heat never raised the fans (CPU at most
  about 60 °C in the first three minutes). On 27 December 2026 a CPU reading of 93 °C raised a Fixed
  of 2,000 RPM to 5,000 RPM there; how fast the fans really turned was not measured. The way back to
  your speed, and an end by heat without a lock, were tested with a simulated laptop only.
- Readings that stay missing, or other software that takes the fans, now end Fixed the way they end
  Dynamic, and normally lock fan control. Heat that ends Fixed locks nothing.
- **Fixed is refused, with the reason, when the laptop is already too warm**, when the temperatures
  cannot be read (for example without PawnIO), or when the limits of the graphics card are not
  known. **Without PawnIO there is no Fixed any more.**
- **One hot moment of the processor no longer ends Dynamic, and it no longer locks fan control.** In
  0.1.7 one reading of 100 °C was enough, or three readings in a row of 95 °C or more. Now it takes 10
  readings in a row of 95 °C or more, about five seconds. A reading of 100 °C counts like one of 95 °C.
  The same rule holds for Fixed. Fixed also ends when heat raises its fans for the third time within 10
  minutes. The first reading of 90 °C or more still brings full fans. The graphics card has its own
  steps, which this does not change. This processor can touch 100 °C for a moment, also with little to
  do, and slows itself down there. Heat that lasts still locks fan control when it ends Dynamic, but not
  when it ends Fixed. On 27 December 2026 a test version with the old rule ended a Fixed on a real Razer
  Blade 16 after one reading of 100 °C, right after one of 70 °C, and locked fan control. That is why the
  rule changed. The new rule was tested with a simulated laptop only.
- **The small panel is new.** Temperatures, performance and cooling are in one column, and one part
  opens at a time. One slider sets both fans; two appear when their speeds differ. "Link fans" is in
  the full window. "Why?" opens the full window with the whole reason. "Start with Windows", the
  launch mode and what closing the panel does are now in Settings.
- **Both windows have new colours and a new font for headings.** The background is a dark blue-green,
  and the CPU is drawn in green and the GPU in violet.
- **The full window is one sheet to scroll**: Curve, Charts, Diagnostics and Settings, with the
  small panel's controls always on the right. It opens at 1400 × 940, or smaller on a small screen,
  and comes back at its last size and place. A size saved by an earlier version is dropped once.
- **A tick means "in use", as far as the service confirmed it.** A dashed edge means you have
  chosen something that is not applied yet. Right after a change, after opening the app and after a
  sleep, the app may still be waiting for the laptop's answer. Where it does not know yet what is in
  use, the words beside Performance and Cooling then normally say "Reading…", and "Not known" if no
  answer came or the answer does not fit together. On a real laptop "Reading…" was seen once so far,
  beside Performance right after a start of Fixed. Messages that something worked go away after eight
  seconds; errors stay.
- **Every Custom level that is listed can be applied**: CPU Low, Medium, High and Boost, GPU Low,
  Medium and High. The service used to refuse all but CPU Low or Medium with GPU Low. An earlier test
  version set all twelve combinations on one Blade 16, with a cool GPU and Dynamic off, and the laptop
  reported each of them back. With GPU Low the GPU has the limits of Silent, with GPU Medium or High
  those of Balanced; the CPU level changes nothing about them. Another test version ran Dynamic there
  for about 30 seconds each at CPU Medium with GPU Low, CPU Low with GPU Medium, and CPU High with GPU
  High (at most about 71 °C CPU and 39 °C GPU). Not tried on a laptop: Dynamic at the other pairs that
  were refused before, and, under load, any pair that was refused before.
- **The app lets you change the performance mode and the Custom levels while Dynamic runs.** You no
  longer have to stop Dynamic first; for the fans you still do.
- **If Dynamic ends shortly after a change or its start, the app shows that as an error.** After
  an emergency, or a fault that Stop cannot end, that holds for 20 seconds, and the error has the
  reason. After a fault that Stop can end it holds for about eight seconds, and the error has the
  reason too. The same goes when a sleep or another interruption ended Dynamic without a fault. If it
  ended without a fault because the mode or a level was changed outside BladeControl, that is no error
  of your change: the message that it worked goes away, and the first line has the reason.
- **A fault that Stop can end is no longer called locked.** Both windows say which button to press: Stop
  Dynamic, or Stop Fixed after a fault that Fixed left behind.
- **While Dynamic runs or Fixed is on, BladeControl refuses a change of the mode or the Custom
  levels that could end it because of heat.** That is so with the CPU at 90 °C or more or the GPU at
  75 °C or more, for a few seconds after that, and when the temperatures cannot be read. It counts
  for every mode and level. Nothing is changed then, and Dynamic or Fixed goes on. The app locks the
  modes and Apply and says which chip is too warm and from when it works again; `runtime perf` gives
  the reason too. In 0.1.7 such a change was made and could end Dynamic and lock fan control. A
  change made with a key or by other software cannot be refused. It can still end Dynamic or Fixed.
  Normally it locks fan control only if something else fails at the same time, such as a sensor, or
  if Dynamic ends at real heat; the known limitations name the exceptions. Tested with a simulated
  laptop only.
- **A mode or a level changed outside BladeControl no longer locks fan control by itself.** With a
  key or other software on a warm laptop, Dynamic or Fixed can still end. BladeControl then tries to
  hand the fans to the laptop. Once the laptop has them, both windows say why, and you can start again
  when it is cool enough. If the laptop does not confirm it, BladeControl shows a fault, and every
  Stop tries again. Fan control still locks until Windows restarts if Dynamic ends at real heat (the
  CPU at 95 °C or more for 10 readings in a row, or the GPU at 89 °C or more). It also locks, with
  Dynamic and with Fixed, if something else fails at the same time, such as a sensor or the
  connection to the laptop. Tested with a simulated laptop only.
- **After an emergency, fan control and performance changes stay locked until Windows restarts**, also
  when the BladeControl service starts anew or is updated before that. The message about the emergency
  comes back too. Until now a new start of the service opened the lock. Version 0.1.7 and older did
  not save this lock. If one of them reported an emergency, restart Windows before you update. Choose
  Restart: with Windows' fast startup on, Shut down keeps the lock. If the lock could not be saved or
  read, the next start of the service may be open; the event list in Diagnostics says so. Heat that
  ends Fixed is no such emergency and locks nothing. On 27 December 2026 a restart of Windows ended the
  lock of a real emergency on a real Razer Blade 16, with a test version. Shut down, an update and a
  new start of only the service were not tried on a real laptop with a lock.
- **Dynamic starts in Silent and in Custom only while the GPU is below 75 °C.** It used to start
  below 80 °C, where it could end within seconds and lock fan control. In Balanced it is still
  80 °C, or 75 °C while the GPU still reports the lower limits of another mode. The same
  temperatures count for a new Fixed. Tested with a simulated laptop only.
- **While Dynamic is off and a window is open, the app reads the fans and the mode every ten
  seconds.** A change made with a key or by other software then shows up by itself.
- **The event list in Diagnostics keeps rare events for hours of Dynamic or Fixed**, for example a
  start or an end of Dynamic, an emergency or a sleep. Dynamic writes several lines a second, and in
  0.1.7 they pushed everything older out of the app's list after two minutes at most, and out of the
  service's after about seven at most. The app still shows up to 500 lines, but when they are full,
  the oldest line of the most frequent kind normally goes first. The service keeps its newest 2,048
  lines and, from before them, the newest 256 of each rare kind. The list still ends with the
  service, so a restart of Windows empties it.
- **Every line of the event list shows its day**, and the copied text the whole date with the year.
  Until now both had only the time. A screen reader now also gets the day, the time and the kind of
  a line, not only its message.
- **"Copy diagnostics" is ready for a bug report.** It is in Settings as well, works without the service
  and begins with the versions of the app, the service and Windows. It replaces the path of your user
  folder, the computer's name, and your user name in a path or in "computer\user". Read it all the same
  before you make it public.
- **Opening BladeControl again brings the open app to the front.** Until now every start opened one
  more app, with one more icon by the clock. There can still be two, for example one with
  administrator rights and one without, or an old and a new version after an update.
- **The line above the charts says in plain words where the latest sample comes from**: read by
  Dynamic, while Fixed is on, while Dynamic is off, or for Diagnostics.
- **The licence now permits shipping BladeControl together with six of Microsoft's .NET files** (an
  additional permission under section 7 of the GPL). THIRD-PARTY-NOTICES now also says where the terms
  of each file are, and the installer's licence page shows the permission and that notice.
- Contributions need a sign-off (`git commit -s`), as CONTRIBUTING explains.

### Fixed

- **After a fault the app no longer shows an old mode or old levels as in use.** Nothing is ticked
  then.
- **The app says that the laptop controls the fans only after both fans were read in Auto**, or
  after a handover was confirmed. It used to say so whenever neither Dynamic nor Fixed was on.
- **Stop tries again after a handover that was not confirmed.** Before, a second Stop did nothing.
  Every new Stop is one more try, also with `runtime stop-thermal`, and so is the end of the
  service. BladeControl repeats it by itself only for a short time after a sleep or another
  interruption. After an emergency a try that works gives the fans back, but fan control stays
  locked until Windows restarts.
- **A sleep while Dynamic or Fixed is on normally does not lock fan control.** In 0.1.7 a
  temperature reading of Dynamic that was cut in two by a sleep counted as an emergency. Now Dynamic
  or Fixed ends in that case, BladeControl tries to hand the fans to the laptop, and you can start
  it again; the event list says that BladeControl was interrupted, and so does the first line once
  the laptop has the fans. If the laptop is slow to answer after waking, BladeControl tries again
  every 2 seconds for about 15 seconds. The app says in yellow meanwhile that it is giving the fans
  back, and normally shows a fault only after that. BladeControl also tries again when the sleep
  cuts a press of Fixed, Firmware, Dynamic or Stop, but the app can then show a fault at once. If
  these tries fail as well, the fans may stay at their last speed, and BladeControl does not react
  to heat; every Stop then tries again. In Dynamic, real heat normally still locks: the CPU at 95 °C or
  more for 10 readings in a row, or the GPU at its limit (the exception is a change of the mode made
  outside BladeControl, see the known limitations). A sensor that fails while BladeControl is running
  still locks, in Dynamic and in Fixed. Tested with a simulated laptop only, not across a real sleep.
- **Right after a sleep the app waits up to ten seconds for the service before it calls it lost.** If
  what it knew is too old by then, it normally says meanwhile that it is reading who controls the
  fans. After an emergency it says that this is not known, and names the last reported emergency. In
  0.1.7 it could show the state from before the sleep as if it were new, or say at once that the
  service was offline. Not tried across a real sleep.
- **A sleep in the middle of ending Fixed no longer leaves a fault that only a new start of the
  service ends.** If both fans were read in Auto, Fixed is over. If not, Fixed is still on or
  BladeControl and every new Stop try again as above. Tested with a simulated laptop only.
- **Dynamic normally no longer ends because the GPU warms up right after a change to more power.**
  After a change in BladeControl from Silent, or Custom with GPU Low, to Balanced, or Custom with
  GPU Medium or High, the old, lower limits still counted for 5 to 15 seconds, so Dynamic could end
  at 77 °C and lock fan control. Now the higher limits count the first time the driver names them,
  normally right after the change. If the graphics card reaches 77 °C before that, Dynamic or Fixed
  still ends, and with Dynamic fan control is locked. A change to a stronger mode in a warm game, or
  several quick changes, also lock fan control less often when the graphics driver happens to answer
  late or one degree off. Tested with a simulated laptop only.
- **A hot laptop no longer holds back the higher GPU limits.** Where they have to be reported twice, as
  after a change made with a key, the second report did not count with the CPU at 90 °C or more or the
  GPU at 80 °C or more. The lower limits then stayed, and Dynamic could end at 77 °C and lock fan
  control. Tested with a simulated laptop only.
- **A CPU that gets hot for a moment, or one temperature that is missing, right after a change made
  in BladeControl no longer ends Dynamic by itself.** Heat that lasts still does: the CPU at 95 °C or
  more for 10 readings in a row. Dynamic also goes on if the GPU temperature is missing once when the
  GPU limits are read again later, unless the last change was made outside BladeControl. This counts
  towards the three times in a row described under 0.1.7. Tested with a simulated laptop only.
- **Dynamic and Fixed notice when another program changes the GPU level inside Custom from or to
  Low**, normally within about five seconds. After a change to Low the fans go to full at once, with
  Dynamic from 75 °C and with Fixed from 72 °C. The temperatures at which Dynamic or Fixed ends
  follow about five seconds later, so the change does not end it at once. Stopping leaves the new
  levels on if BladeControl could read them and can set them. Until now such a change was not
  noticed. A change of only the CPU level, or between GPU Medium and High, still is not. Tested with
  a simulated laptop only.
- **When other software has given both fans back to the laptop, Dynamic or Fixed ends without
  writing to them**, also when BladeControl notices it only as it is about to change the fan speed
  by itself. In that case it used to count as an emergency, and BladeControl tried to write to the
  fans once more. Only a new Fixed speed that you choose before BladeControl has noticed takes the
  fans again. Stop now says that nothing was changed, instead of reporting a failed return of the
  fans, and the status keeps the real reason. Fan control still stays locked until the service
  starts anew, which restarting Windows does. Normally nothing is locked if that software changes
  the mode at the same moment, before BladeControl has noticed the new mode, or if BladeControl
  finds the fans taken within about 15 seconds after a sleep. Tested with a simulated laptop only.
- **Firmware can be applied when only one fan is still in Manual.** This was refused, and that fan
  could keep its speed. It works only while Dynamic is off and there is no fault and no lock. After a
  fault that Stop can end, press Stop first.
- **Firmware ends Fixed once both fans were read in Auto**, also when BladeControl cannot set the
  mode from before again. That used to be a fault. If something else changed the mode or levels while
  Fixed was on and they cannot be put back, they stay as they are now, and Diagnostics says what was
  not put back. A write that goes wrong is still a fault.
- **A Fixed speed that had to wait is refused if Dynamic has started meanwhile**, or if there was an
  emergency or a fault. It could still be written then.
- **A second Fixed speed that fails is no longer shown as on** when the fans were given back to the
  laptop.
- **Start Dynamic comes back by itself when what blocked it is over**, for example a hot CPU. The
  app asks again about every ten seconds. Before, a refresh was often needed.
- **A start of Dynamic that gets no answer from the laptop before anything was written is only
  refused.** It no longer blocks everything until the service restarts. Tested with a simulated
  laptop only.
- **If a change of the performance mode has to be undone and other software takes a fan in that
  moment, BladeControl no longer puts the other fan into Manual.** Tested with a simulated laptop
  only.
- A computer clock that is set back no longer holds back a higher fan speed in Dynamic. Tested with
  a simulated laptop only.
- **While Dynamic runs, a change of the mode shows within about a second after the service has
  noticed it, also right after you open the app** and when Dynamic has been running for long. Until
  now the app first went through all older lines of the event list, which could take minutes, and
  read the laptop again for old changes in them. The app also reads the mode and the levels when
  Dynamic was started from the command line.
- **The app no longer looks calm or healthy** while the service does not answer, after an emergency or
  a fault, or while nobody knows who controls the fans. The top of both windows says who controls the
  fans instead of "Stopped". The icon by the clock could go on saying "Running" or "Stopped" when the
  service had stopped answering. Now it says after about 25 seconds that it is not known who controls
  the fans, or that Fixed may still be on.
- **The app says when nothing was changed**, for example "Silent was already on. Nothing was
  changed." After an emergency, Stop says that fan control had already ended. If Dynamic had ended by
  itself without an emergency or a fault just before you press it, Stop says that Dynamic had already
  ended. Apply is locked while the chosen Custom levels are already on.
- **Closing the app while it is still reading from the service can no longer end in a crash.** This was
  found with a test, not seen in the installed app.
- **`thermal run` no longer stops following Dynamic while it runs well.** It could end with "Runtime
  Core event cursor metadata moved backwards or was inconsistent", although the service had not
  restarted. It also gave up when the service was busy for two seconds. Now it tries for up to 30
  seconds, and so does the Stop of its Ctrl+C. If it gives up, it says that Dynamic may still be
  running. Dynamic itself kept running in both cases. It also no longer says that the service is not
  running when it may only be busy, and says so when Dynamic may have started although no answer
  came.
- **`thermal run` says correctly whether a stop was requested**, and also shows the last events of a
  Dynamic that ended while the service was busy.
- **While the service is starting, no part of the app calls it offline.** Windows starts it late.
  After a restart of Windows the app therefore normally waits until four minutes after that restart
  before it says "Service lost". If you open it later, it waits 90 seconds, as before. Not tried
  across a real restart of Windows. While the service does not answer, Diagnostics shows nothing as
  good and says so under Connection.
- Diagnostics no longer shows a warning because the fans are in Manual while Dynamic runs or Fixed
  is on, and says when an older look at them was made. The event list no longer shows any event as
  good news. Diagnostics also said that only the current user can reach the service. In truth every
  user signed in on this PC can, in 0.1.7 too, and now it says so.
- A hint under the mouse pointer goes away together with its text. A small empty box could stay there.
- With two different Fixed speeds, every place that shows the fan target names both, or the one
  higher speed while heat has raised the fans.
- **The app and the command line get their answers sooner while BladeControl catches up on a busy
  laptop.** A waiting question now gets its turn after the running cycle of Dynamic. Before, several
  cycles could go first. Tested with a simulated laptop only.
- **`SHA256SUMS.txt` can be checked with `sha256sum -c` as it is.** In 0.1.7 its Windows line ends
  made that fail.
- **`runtime perf` says what the laptop is on after the change.** It reports a failure when the
  change was refused, when something else was read back, or when Dynamic or Fixed had already ended
  when the command looked, right after the change.
- **The command line says that the laptop controls the fans only after a look at them**, in
  `runtime stop-thermal`, `runtime perf` and `thermal run`. Otherwise it names what helps: another
  Stop, Firmware in the app, or a restart of the service or of Windows. `runtime stop-thermal` and
  `thermal run` also say when fan control is locked.
- **An answer of the laptop without values no longer ends Dynamic or Fixed at once**: in the regular
  check and around a fan write, the service asks once more first. Tested with a simulated laptop only.

### Removed

- The Dashboard and Performance pages and the bar at the side. The Dashboard's values are in
  Diagnostics, and performance is in the controls on the right. "Restore selection" is now "Undo".

### Known

- **This version still contains .NET 8, which Microsoft stopped supporting on 10 November 2026.**
  BladeControl brings its own copy, 8.0.34, the last one there is. Faults that Microsoft finds in
  .NET after that day are not repaired in it, and updating .NET on your computer does not change it.
  BladeControl itself never goes online. A later version is planned with .NET 10.
- What was not tried on a real laptop stands beside the entries above and in the
  [release notes](docs/release-notes-v0.2.0.md), under *How this was tested*. All of it was written
  before the finished installer was tried on the laptop. The release page says what that try showed.

## [0.1.7] — 2026-12-24

Fixes to cooling, to handing the fans back and to what the app says.

### Added

- **The app says that Fixed does not watch temperature**, while you are choosing it and for as
  long as it is on.
- `runtime status` shows how long reading the CPU and reading the GPU each take in Dynamic.

### Changed

- **When the performance mode changes while Dynamic runs, the stricter of the old and new GPU limits
  applies as soon as the service knows of the change.** Dynamic already kept running after such a
  change; new are the fresh limits and this rule. Higher limits apply only after a second reading, at
  least five seconds later, confirms them. Outside Balanced, a session that has just started waits
  for the same confirmation. This covers a mode changed with `runtime perf`, a keyboard shortcut or
  other software; the app itself still asks you to stop Dynamic first. While Dynamic runs, a mode
  changed outside BladeControl is noticed within about five seconds; a level changed there inside
  Custom is not noticed.
- **When reading the GPU limits again gives no usable ones, that alone does not end Dynamic as long
  as the temperatures are good.** The answer can be one degree off, for example; such an answer is
  never used. BladeControl asks again at one of the next regular checks. Until then, after a change
  to Silent or Custom, the strictest limits known for the GPU apply; otherwise the limits in force
  stay. Dynamic ends, and fan control is locked, when BladeControl has asked three times in a row
  without getting usable limits. Each time it asks, it already reads the limits up to three times,
  with a short pause between; those tries count as one.
- **A mode change on a hot laptop can end Dynamic and lock fan control until you restart Windows.**
  That happens with the CPU at 90 °C or more or the GPU at 80 °C or more, and when going from
  Balanced to Silent or Custom already with the GPU at 79 °C, or at 77 °C for three readings. The
  service then tries to hand the fans back to firmware Auto, as it does for any mode that does not
  qualify.
- **The README says which Custom levels can be applied**: CPU Low or Medium, with GPU Low.
- The third-party list is corrected: four `System.*` libraries it had listed as build-only are
  shipped, and it names files of .NET that are not under the MIT licence. SECURITY, CONTRIBUTING
  and the portable readme are corrected too.

### Fixed

- **An update keeps "start with Windows" as you left it.** Every install switched it on again,
  even if you had switched it off, while the app went on saying off. The app now shows what
  Windows has registered.
- **Windows starts the service again when it ends itself after a failure**, twice at most and 20
  seconds later each time. The count starts again after a day without a failure. Until now it did that only when the process was killed or crashed.
- **GPU thermal limits follow the performance mode.** They were read once, when the service
  started, so changing mode afterwards could leave Dynamic on the previous mode's limits, up to
  12 °C too high. They are now read again every time Dynamic starts and when the mode changes while
  it runs. A start whose read fails is refused rather than using the old numbers. While Dynamic
  runs, the rule under "Changed" for when no usable limits come out applies.
- **Stopping the service tries to return a Fixed fan profile to firmware Auto.** After a Dynamic
  session or a refused start, the fans could be left in Manual at the last fixed speed.
- Stopping after a refused start no longer reports a failed Auto restoration when nothing had
  been written.
- **A stop or an emergency now tries to hand the fans back even when the laptop cannot be read
  first or its two fans disagree.** The service could refuse before it had written anything.
- After an emergency, fans confirmed in Auto could be reported as not handed back because putting
  the performance mode back had failed.
- **The service tries to give back a single fan left in Manual when it starts**, and normally keeps
  the performance mode. Such a fan could keep the service from starting.
- After a Fixed speed that failed partway and could not be taken back, `runtime stop-thermal` and
  stopping the service try to hand the fans back. A fan could be left in Manual.
- A performance change that was waiting while the fans were handed back is refused if that ended
  in an emergency or a fault.
- `runtime stop-thermal` says that the laptop controls the fans only when that is confirmed, and
  otherwise fails. It could announce a handoff that had not happened.
- **Stopping Dynamic or Fixed keeps a performance change made through BladeControl while it was
  running.** Dynamic also keeps a mode changed outside BladeControl, if it noticed the change and
  BladeControl can set that mode and its levels. Any other change is still undone: stopping puts back
  the mode and levels from before it.
- **After sleep, the control loop no longer runs every missed cycle back to back.** A loop more
  than two seconds behind drops the missed cycles and reports them as skipped deadlines.
- A GPU temperature that changes by a degree while its limits are being read makes them look
  unrecognised less often. They are then read again, up to three times in all with a short pause
  between. A start can still be refused because of it; then start Dynamic again.
- Status messages name the performance mode in force instead of always saying Balanced.
- **After an emergency, the app no longer advises starting Dynamic again**, which the service
  refuses until it restarts. It says what happened, who controls the fans when that is confirmed,
  and to restart Windows.
- Start Dynamic is no longer offered while Fixed is on, because it always failed.
- A change that fails is shown in red where you made it, with the service's own reason and, when it is
  known, what the laptop is on instead.
- The app shows a performance mode that a keyboard shortcut or other software changed
  while Dynamic runs. It used to keep showing the old one.
- The Fixed sliders start from the speed in force.
- The CPU and GPU levels stay readable when Custom is not selected.
- Without a connection to the service, the app says it cannot tell who controls the fans.

### Known

- **Custom still does not accept every level.** The app lists CPU High and Boost and GPU Medium and
  High, but the service refuses them; only CPU Low or Medium with GPU Low can be applied.
- **If the laptop goes to sleep while Dynamic is on, the service may take it for an emergency and lock
  fan control** until it starts anew, which restarting Windows does. Stop Dynamic before the laptop
  sleeps. Found by reading the code; not tried on a real laptop.

## [0.1.6] — 2026-08-25

Documentation corrections, most of them in the files a reader consults to decide whether to
trust this software with their cooling. No behaviour changed except the message deadline.

### Fixed

- **The safety model published the wrong GPU emergency thresholds.** It gave the ladder as one
  table headed "reference signature 75 / 77 / 80 °C". Since v0.1.1 the thresholds follow the
  performance mode, because they derive from the thermal target the driver is enforcing: in
  Balanced they are 87 keep-control, 84 release, 89 firmware-Auto handoff, 91 immediate. Reading
  the published row understated every Balanced threshold by twelve degrees, in the document that
  explains how the machine is protected. The corrected numbers are checked against the code's
  own derivation rather than inferred.
- **Two design documents still described pre-v0.1.1 behaviour.** `thermal-control-v1.md`, which
  is written as current policy, said a session enters "Balanced + Manual" and gave the emergency
  response as a flat "CPU 90 °C or GPU 80 °C" — the same hard-coded 80 °C that `safety-model.md`
  records as removed on discovering it is where the reference GPU shuts itself down. Two files in
  one repository, one describing the defect and the other still specifying it.
- **The README claimed a safety property the code does not have.** "A machine-wide singleton is
  taken before any device is opened" — the runtime opens the Razer HID session and the telemetry
  providers first and acquires the lease afterwards, which `known-limitations.md` already
  documented as a layering flaw. The exclusion is real; the ordering was not as claimed.
- **The IPC threat model answered memory exhaustion and called it resource exhaustion.** The two
  availability threats found by fuzzing this channel — one message that stopped the service, and
  one silent connection that held it — are now separate rows, the second stating plainly that it
  is mitigated rather than defended.

### Changed

- **The client message deadline is two seconds rather than five**, chosen against measurement:
  a whole exchange was at most 142 ms uncontended and 69 ms with eight clients contending, and
  the part the deadline bounds is a fraction of that.

### Known

- **The control channel can still be occupied by a determined local user.** The v0.1.5 deadline
  bounds how long one connection holds the channel and does not stop the next one being opened.
  Measured on the shipped two-second deadline: three loops opening a silent connection every
  300 ms took a normal client from a 1 ms median to a 1527 ms median with outright failures.
  Tightening from five seconds to two cut that from 6998 ms and did not remove it. The service
  stays up and cooling stays with firmware; the damage is that BladeControl cannot be reached
  reliably. This is accepted rather than deferred: the attacker and the interface are the same
  user, the pipe grants that user access deliberately, and serving more connections at once
  would defeat this attacker but not one that opens a few more loops — while one instance
  already handles real contention at 120 of 120 with a 69 ms worst wait. Reasoned through in
  `docs/known-limitations.md`.

## [0.1.5] — 2026-08-25

A denial of service against the control channel, and the last two instances of a defect shape
that had already cost the service its life once. Found by continuing to fuzz the surfaces
v0.1.4 had not reached.

### Fixed

- **One client could make the runtime unreachable by connecting and saying nothing.** The pipe
  is created with a single server instance, so an occupied connection is the whole channel — and
  the server waited in its read with no deadline. A connection that never sent a message locked
  out every other client, the interface included, for as long as it cared to hold on, while the
  service went on reporting itself Running. Any locally signed-in user can open that connection,
  because the pipe's DACL grants them access by design. Reading a request is now on a five-second
  deadline, after which the connection is abandoned and the channel goes back to accepting.
  Dispatch deliberately keeps no deadline: that work is ours, and a telemetry acquisition
  legitimately takes hundreds of milliseconds. Measured against the deployed build — before, two
  exchanges six seconds apart both failed to connect; after, the channel came back on its own and
  answered in 3 ms once the deadline had passed.
- **A blank telemetry trace did the same in the simulator.** `thermal simulate` against an empty
  trace file printed "The value cannot be an empty string or composed entirely of whitespace",
  naming a parameter the person running the command has never seen, while every other malformed
  trace produced a sentence about the trace. Third instance of one shape; the first cost the
  runtime service its life to a single blank line over IPC.
- **A blank thermal-curve file reported an argument fault instead of a diagnostic.** Pointing
  `thermal curve validate` at an empty file printed a raw "ArgumentException: The value cannot
  be an empty string or composed entirely of whitespace", while every other bad file produced a
  sentence about the curve — and the line directly below the guard already reported a
  null-deserialising document as "The thermal profile document is empty." One concept, two
  exception types. This is the same shape that let one blank line stop the runtime service over
  IPC; this instance is reachable only from the CLI, so it was cosmetic, and is fixed because
  the pattern is what matters rather than this copy's blast radius.

## [0.1.4] — 2026-08-25

Two of these are security or safety fixes rather than polish, and both were found by probing the
running service rather than by reading it. Everything else is the interface and packaging work
that had accumulated since 0.1.3.

### Fixed

- **An idle BladeControl was reading hardware almost continuously.** Every monitoring request
  performed a full provider acquisition — measured at 330–420 ms against about 1 ms for a status
  request — and the interface polls every 500 ms, so a machine sitting in the notification area
  controlling nothing spent most of its time reading sensors. It also held the runtime's
  operation gate for the duration, queueing control commands behind up to 400 ms of monitoring,
  and kept the discrete GPU out of its power-saving state. The runtime now reuses an acquisition
  for 1.5 s, which is well inside the interface's 3 s staleness budget. Measured on the same
  machine at the interface's own 500 ms cadence: 20 polls caused 20 acquisitions before and 6
  after, and wall-clock time spent in acquisition fell from roughly 41% to 22%. Sessions are
  unaffected — a running session serves its own authoritative samples and never reached this
  path — and neither qualification nor the diagnostic snapshot nor the control loop share it.
- **The IPC dispatcher could strand a linked cancellation source on the host token.** Starting a
  session replaced the source without disposing what was there, and stopping one cleared it only
  on the success path — the clear sat after two awaits and outside any `finally`, so a stop that
  threw left a source behind for the next start to strand. A linked source registers a callback
  on the token it links to, and the host token lives as long as the service, so each stranded
  source stayed rooted for the life of a process meant to run for months. Both paths now dispose,
  and the stop path clears in a `finally` and only clears the session it actually stopped.
- **The hardware ownership gate was scoped to one Windows session, not the machine.** The
  semaphore was named `Local\BladeControl.Runtime.ManualControl`, and the `Local\` namespace is
  per-session: the runtime service runs in session 0 while a diagnostic CLI or console host runs
  in the signed-in user's session, so the two contended for different kernel objects and neither
  excluded the other. The "machine-wide singleton" the safety architecture rests on did not span
  that boundary. Observed on the reference machine with the service running and holding its
  lease: a user-session process acquired the same-named semaphore on the first attempt, and
  `BladeControl.Cli fan apply auto` completed a hardware write. The gate is now `Global\`, and
  the three outcomes of reaching for it are distinguished — opened, exists-but-unreadable
  (another host owns the hardware), and cannot-create (ownership cannot be established, so
  refuse) — because conflating the last two sends a user either to stop a service that is not
  running or to elevate against a service that is. Verified end to end afterwards: the same
  write is refused while the service runs, from both an ordinary and an elevated process, and
  succeeds once the service is stopped.
- **Any locally signed-in user could stop the runtime service by sending one blank line to its
  named pipe.** `ParseRequest` guarded empty input with `ArgumentException`, while the pipe
  server's connection handler caught only `FormatException`, `DecoderFallbackException` and
  `IOException`. An empty message therefore escaped the handler, unwound the accept loop and
  ended the host: observed on the reference machine, logging "Runtime host failed and will stop"
  and exiting with code 1, after which the service stayed down. The pipe's DACL grants locally
  signed-in users read and write by design, so the cost of stopping the component that owns
  cooling was one blank line from any account. Emptiness is now reported as malformed input,
  like every other malformed shape, and the handler answers **any** fault from a single message
  rather than enumerating types — only cancellation and conditions the process cannot continue
  through pass through it. Verified by replaying the fourteen-case adversarial suite that found
  it: every case is refused with an error response and the service keeps serving.
- **GPU power readings the device's own limit says are impossible are refused.** `nvidia-smi`
  and BladeControl both observed 593.5 W from a part rated near 150 W, mixed in among plausible
  readings, so the value is the driver's rather than our marshalling. The provider now reads
  NVML's power-management limit once when it opens — never on the sampling path — and marks a
  sample above that limit plus a transient margin as invalid, retaining the raw value with a
  diagnostic naming both numbers rather than clamping it. Failure to read the ceiling fails
  open. The margin is deliberately broad and documented as a guess rather than a measured
  envelope.
- **Every remaining control WPF was drawing with light system chrome is themed.** A control left
  unstyled in a dark application renders inverted, not plain. ComboBoxItem, ScrollBar and
  CheckBox had been fixed one at a time; this enumerates what is actually reachable and covers
  ToolTip, ContextMenu, MenuItem, Separator, ToggleButton, Expander, TextBox, ComboBox and the
  DataGrid's cells and headers. The curve editor was the worst of them — `DataGridTextColumn`
  installs its own editor, so cells opened a white WPF TextBox on a near-black grid.
- **Retained runtime state is no longer presented as a current observation.** The connection
  deliberately keeps the last status when transport is lost, so the state string alone cannot
  establish that anything is happening now — an offline snapshot saying Running is only the last
  thing the interface was told. Values are now classified by observation scope instead. A
  retained fan target no longer reads as a commanded one while offline or mid-transition, a cold
  connection no longer claims a state was reported, a terminal alert retained across a
  disconnect is labelled history, and the compact footer's text and tone can no longer disagree.

### Added

- **The diagnostic CLI ships with the installer and the portable archive**, under
  `Diagnostics\`, and is not added to the machine-wide `PATH`. It is the only tool that can read
  firmware state and the runtime's own view over IPC, and until now field diagnosis of an
  installed machine needed the repository. Its command surface is not read-only; every write and
  probe path acquires the machine-wide ownership gate before opening a device and refuses while
  the service holds it. The MSI grows from roughly 63 MB to 83 MB, being a third self-contained
  .NET tree.

## [0.1.3] — 2026-08-24

Bug fixes found by reading the shipped 0.1.1 interface against the hardware it was
describing.

### Fixed

- **Telemetry was labelled "Live" while no session was running.** The dashboard reached its
  live branch whenever a sample was fresh and the state was not Stopped, so a machine with
  firmware owning the fans showed "Live — 1 s old" beside a runtime state of "Stopped". The UI
  polls the provider while idle, so the sample really was fresh — but freshness and ownership
  are different claims. Idle states now read "Monitoring", matching the wording the compact
  panel already used, and the age is still reported.
- **The same defect in the compact panel, for the other states.** It special-cased Stopped
  alone, leaving Faulted and EmergencyHandoff claiming live telemetry after cooling had gone
  back to firmware. Both surfaces now share one rule: only Running is live.
- **ScrollBar and CheckBox were never themed**, so WPF drew system chrome — a near-white
  scrollbar on every scrolling page, and white box glyphs — against surfaces around `#131815`.
  Both are now templated. `SubtleCheckBoxStyle` set only the foreground, which left the box
  itself system-drawn; it now extends the themed style instead of replacing it.
- **Diagnostics reported "GPU power: Yes" for a value that never arrives.** The capability
  flag tested whether the driver had declined with `NotSupported`, while its CPU counterpart
  tested whether a reading was actually valid. NVML returns a generic failure here, which is
  not `NotSupported`, so the flag stayed Yes. It now means what the CPU one means: a reading
  is available.

### Known

- **GPU power and utilization are intermittent.** Both are refused with `NVML_ERROR_UNKNOWN`
  while the machine is idle and both read correctly under continuous polling — 38 consecutive
  samples matching `nvidia-smi` to within rounding across performance states P0, P5 and P8. The
  dash means "not right now", not "never", and it is not a privilege restriction. Power
  additionally returns a physically impossible value from time to time (593.5 W on a part rated
  near 150 W, seen by `nvidia-smi` too); no plausibility gate is implemented yet, so that value
  can currently reach the display. Measurements in `docs/known-limitations.md`. No control path
  depends on either metric.

## [0.1.1] — 2026-08-24

First tagged and released version. The 0.1.0 milestone below reached feature-complete but was
never independently tagged; this release carries its packaging work forward plus the material
changes made while settling the open questions that milestone left behind.

### Added

- **Visual identity.** Application icon, a state-aware system tray icon (idle / warning /
  emergency, reusing the existing runtime-state-to-tone mapping), and README and GitHub
  social-preview artwork.

### Changed

- **GPU thermal qualification is mode-dependent, not fixed to one signature.** Dynamic Cooling
  qualifies against the limits of whichever performance mode the machine is already in
  (Balanced 87/89/92 °C, Silent/Custom 75/77/80 °C), anchored to the driver's current thermal
  target rather than to a value baked into the GPU signature. An anchor not observed on the
  qualified part is refused even when it looks plausible.
- **Performance mode and fan ownership are orthogonal.** Taking or releasing fan control no
  longer forces the machine to Balanced; Silent stays Silent, Custom stays Custom throughout a
  session.
- **Changing performance mode during a running session now ends it.** The limits in force were
  derived for the mode the session qualified in, so a mode change underneath it hands the fans
  back to firmware rather than continuing to control against stale limits.
- **CPU and GPU performance levels are fully selectable** (CPU Low/Medium/High/Boost, GPU
  Low/Medium/High) in Custom mode. Overclock remains excluded from both, deliberately, so
  BladeControl cannot interfere with tuning done in XTU.
- **UI**: single consolidated fan control replacing the earlier split controls, a redesigned
  slider, and telemetry charts added to the Dashboard, Fans & Thermal, and Performance pages.
  The emergency-handoff banner's tone and wording were corrected to present a completed handoff
  as protection working, not as an alarm.

### Licence

- **`GPL-3.0-or-later`** declared once, in `Directory.Build.props`, as
  `PackageLicenseExpression`, so every built assembly carries it.

### Validated

- **Cold-boot recovery on real hardware.** A genuine reboot, unaided delayed auto-start, the
  machine returning in its pre-reboot performance mode, qualification against that mode's own
  limits, a full session, and a clean stop restoring the booted state.

## 0.1.0 — unreleased (never tagged; superseded by 0.1.1)

First release engineered as installable Windows software. The controller, runtime, compact
panel and advanced application were hardware validated on the reference platform before this
work; everything below is packaging, hosting and distribution.

### Added

- **Windows Installer package.** `BladeControl-0.1.0-win-x64.msi`, built with WiX 5. One
  elevation prompt installs to `%ProgramFiles%\BladeControl\`, registers the
  **BladeControl Runtime** service, creates a Start Menu shortcut and normal Installed Apps
  metadata, and configures sign-in launch. Major-upgrade and clean-uninstall semantics.
- **Windows service host.** The runtime now runs under the SCM as `BladeControl.Runtime`
  (display name *BladeControl Runtime*) as LocalSystem, using the supported
  `Microsoft.Extensions.Hosting.WindowsServices` lifetime. Delayed automatic start, restart
  recovery on unexpected process failure, and a clean SCM stop that runs the existing safe
  shutdown path.
- **Named-pipe access control.** Explicit DACL granting locally logged-on users read/write,
  denying network and anonymous callers, and withholding pipe-instance creation and
  descriptor rewriting from non-administrators. The client verifies the pipe's owner is
  privileged, so an unprivileged process cannot impersonate the runtime. Threat model in
  `docs/ipc-security.md`.
- **Runtime host singleton.** A machine-wide gate taken before any device is opened, so a
  developer console host and the installed service can no longer both own the hardware.
- **Sign-in launch.** `Start BladeControl with Windows`, default on, via the per-user Run key —
  no elevation to change, and disableable from Task Manager's Startup tab. An existing
  registration is re-pointed after an upgrade relocates the binaries.
- **Service readiness presentation.** While the runtime has never answered and the startup
  grace window is open, the interface shows *Connecting to BladeControl Runtime…* instead of a
  hard offline fault — the expected state at sign-in, since the service starts delayed. Command
  gating is unaffected; the existing 5-second reconnect probe keeps its cadence.
- **Portable archive** `BladeControl-0.1.0-win-x64-portable.zip`, documented as not installing
  or starting the service and intended for developers.
- **Symbols archive** and `SHA256SUMS.txt` published with every build.
- **Third-party audit** (`THIRD-PARTY-NOTICES.md`) recording every dependency, its licence, and
  whether BladeControl redistributes it.
- **Repository documentation**: README, SECURITY, CONTRIBUTING, this changelog, IPC security
  model, code-signing plan, installer test checklist, licence recommendation.
- **CI and release workflows.** Every push and pull request runs restore, Release tests,
  Release build and a formatting check. A version tag additionally publishes x64 binaries,
  builds the installer, and produces release assets with hashes — and refuses to publish if any
  gate fails.
- **Release-engineering tests** covering service host mode selection, safe shutdown on stop,
  the pipe ACL policy, reconnect during service startup, startup-registration enable/disable,
  install/config path separation, version consistency, absence of a GUI hardware path, and
  absence of a duplicate runtime ownership path.

### Changed

- **One authoritative version.** `Directory.Build.props` holds the product version; assemblies,
  the interface, the service and the installer all derive it. No version string is maintained
  in more than one place.
- **Design system normalised** into named spacing, corner-radius, compact-density and
  chart-colour tokens, with `TelemetryChart` resolving its palette from the theme rather than
  private constants. Verified pixel-identical on the compact surface.
- **Publish layout** is self-contained x64, deliberately not single-file and not trimmed:
  single-file self-extraction is a poor fit for a service that must run before first sign-in,
  and WPF resource loading plus reflective sensor discovery are what trimming breaks.
- **User settings** remain in `%LocalAppData%\BladeControl\ui-settings.json`, never under
  Program Files, and survive upgrade and uninstall.

### Removed

- The hand-rolled `StartServiceCtrlDispatcher` P/Invoke service host, replaced by the supported
  .NET hosting lifetime.
- `PipeOptions.CurrentUserOnly` on both ends of the IPC channel — meaningless once the server
  runs as LocalSystem, and replaced by an explicit ACL plus server-owner verification rather
  than by a weaker restriction.

### Licence

- **GNU General Public License v3.0.** Applied to the project and conveyed with the binaries:
  the MSI installs `LICENSE.txt`, the portable zip carries it, and the installer's licence
  dialog presents the GPL text. Reasoning in `docs/license-recommendation.md`.

### Not included

- **PawnIO is not bundled.** Detected and reported only. It is GPL-2.0 licensed with a linking
  exception that does not cover the path actually used, it is a third-party signed kernel
  driver, and shipping our own copy would turn an independent provenance check into a
  self-attestation. Reasoning and reconsideration prerequisites in `THIRD-PARTY-NOTICES.md`.
- **No Authenticode signature.** Pre-release builds are unsigned; verify the published SHA-256.
  Where signing belongs in a public pipeline is documented in `docs/code-signing.md`.
- **No validated hardware beyond one machine.** Everything here was exercised on a single
  Razer Blade 16 (RZ09-0483). Thermal-limit qualification is by exact GPU identity and thermal
  signature and fails closed on anything else, so other machines are refused rather than
  guessed at.
- **The GPU thermal ladders have never run live.** The GPU stayed at or below 48 C throughout,
  and manufacturing a thermal emergency to reach them is deliberately out of scope.

[Unreleased]: https://github.com/nclalperen/BladeControl/compare/v0.2.1...HEAD
[0.2.1]: https://github.com/nclalperen/BladeControl/releases/tag/v0.2.1
[0.2.0]: https://github.com/nclalperen/BladeControl/releases/tag/v0.2.0
[0.1.7]: https://github.com/nclalperen/BladeControl/releases/tag/v0.1.7
[0.1.6]: https://github.com/nclalperen/BladeControl/releases/tag/v0.1.6
[0.1.5]: https://github.com/nclalperen/BladeControl/releases/tag/v0.1.5
[0.1.4]: https://github.com/nclalperen/BladeControl/releases/tag/v0.1.4
[0.1.3]: https://github.com/nclalperen/BladeControl/releases/tag/v0.1.3
[0.1.1]: https://github.com/nclalperen/BladeControl/releases/tag/v0.1.1
