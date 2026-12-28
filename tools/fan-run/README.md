# Fan run

Sets the fans of one laptop model, the RZ09-0483, for a few minutes and writes down what happens. Needs BladeControl
0.2.0 or later. It can overheat or lock fan control: read the risk first.

## The risk

- **2,000 RPM is little air.** A sudden load can heat the laptop faster than the fans gain speed. The script does not
  begin a point with a hot reading, does not step down below 3,500 RPM with one, and ends a point when it reads too much
  heat, but all that can come too late. The plan on the screen names what else ends a point.
- **Fan control can lock.** In Dynamic, heat that lasts about five seconds locks it. In Fixed and in Dynamic, two
  missing temperature readings in a row or a lost connection to the fans lock it, before this script can do anything.
  Then only a restart of Windows opens it. **Save your open work first.**
- **Stay here** while it runs, and do not use the laptop. Any key stops everything and gives the fans back.
- **If the window stands still or closes**, open BladeControl and press Firmware.
- **After a run, listen:** if the fans stay at one speed, press Firmware; if that shows a fault, restart Windows.

## Start

Plug in the charger. Close every BladeControl window, also beside the clock, and leave it closed. Then, in a normal
Windows PowerShell window in this folder:

```
powershell -NoProfile -ExecutionPolicy Bypass -File fan-run.ps1 -List lists\short-look.txt
```

Without `-Build` it asks the service one question, shows the plan and the risk, prints the full command with the build of
your service, and sends no order. Start that full command if you want the run. It shows the plan again and sends nothing
before you type `yes`. Add `-OutFolder` with a new folder if you do not want the normal one; a folder that already holds a
run is refused.

| Parameter | What it is |
|---|---|
| `-List` | The list to run |
| `-Build` | The build of the service the run is meant for; another one is refused |
| `-OutFolder` | Where the files go. Normally a new folder in `Documents\BladeControl fan runs\` |
| `-YesFrom` | For a start from another program: the yes that a person gave before, with the name and the time. Somebody has to be at the laptop then too. This text is saved in the file |
| `-Reader`, `-ReaderSha256` | A script that reads the real speed of the fans, and its SHA-256; see below |

## What a point does

Each line of a list that sets the fans is one point. For each point the script checks the service, sets the mode, rests
for 20 seconds, waits for 60 calm seconds, starts a guard, sets the fans, and gives them back to the laptop. It believes
that they are back only after two answers in a row that say so. The next point starts only if nothing speaks against the
one before. At the end the mode comes back that was on before.

The **guard** is a second, hidden process. If the script dies or takes too long, the guard ends it and gives the fans
back. It never sets a speed or a mode. When it has acted, it shows a window with what it did.

## Did it work?

A run counts only if all three are true:

1. the exit code is 0,
2. the last line of `fan-run.txt` is `VERDICT: complete`,
3. no guard has shown a window or says in its file that it acted.

| Exit code | Meaning |
|---|---|
| 0 | Complete |
| 1 | A fault or a refused list, before any order |
| 2 | No order was sent |
| 3 | Not complete, but it is proven that the laptop has the fans |
| 4 | Not proven that the laptop has the fans, or fan control is locked |

The folder of a run holds `fan-run.txt` with everything the script saw, one `guard-<n>.txt` for each point,
`events.jsonl` with the service's events, and `last-status.json`. Your Windows user name is replaced in them, a name in
`-YesFrom` is not. Read them before you give them to somebody.

A run stopped with Ctrl+C can also return 0; then the `VERDICT` line is missing.

A way back that needed more than one order is not complete either. A change of the Custom levels by other software during
a point is not always noticed. Close such software before a run.

## Lists

A list is plain text. `#` starts a comment. There are three kinds of line; anything else refuses the whole list.

```
mode Balanced | Silent | Custom <cpu> <gpu>                       (Low, Medium or High)
fixed <rpm> for <s> [then <rpm> for <s>]... [then mode Balanced|Silent for <s>]...
dynamic for <s> [then mode Balanced|Silent for <s>]...
```

`mode` comes first and counts for all lines below it. The limits:

- 2,000 to 5,000 RPM in steps of 100, both fans alike;
- each part 10 seconds or more, a point 300 seconds at most, a run 45 minutes at most, counted with 135 seconds more for
  each point;
- below 3,500 RPM 120 seconds at most in one point. A point with such a speed lasts 150 seconds at most in all, or 90 if it
  also changes the mode;
- a mode change inside a point only in Dynamic or at 3,500 RPM or more, two at most;
- `dynamic` only under Balanced or Silent.

Each part takes about a second more than its number. After 130 seconds below 3,500 RPM a point ends, so one with many short
parts there cannot be complete.

| List | What it answers |
|---|---|
| `short-look` | Do the fans follow a high Fixed speed? About 4 minutes. |
| `session-dynamic` | Does Dynamic keep the fans while the mode changes to Silent and back? About 8 minutes. |
| `session-fixed` | Does Fixed keep its speed while the mode changes to Silent and back? About 4 minutes. |
| `long-look-a` | Do the fans follow the lowest Fixed speed in Balanced? About 5 minutes. |
| `long-look-b` | Do the fans gain speed at once when Fixed goes from the lowest speed to the highest? About 5 minutes. |
| `long-look-c` | Do the fans follow the lowest Fixed speed in Custom? About 5 minutes. |
| `curves-a` | Which real speed belongs to each Fixed speed? About 19 minutes. |
| `curves-b` | How fast do the fans gain speed? Each line stops at another moment on the way up. About 20 minutes. |
| `curves-c` | Do the fans gain speed in Custom as they do in Balanced? About 4 minutes. |
| `curves-d` | How fast do the fans lose speed? About 9 minutes. |
| `curves-e` | Do the fans follow the lowest Fixed speed in Silent? About 4 minutes. |
| `curves-f` | Do the levels of Custom change what the lowest Fixed speed does? About 15 minutes. |

## The real speed

The script writes down the speed that was asked for, not a measured one. It does not use the real speed that a service
newer than 0.2.0 reads, and this folder holds no program that measures. If you have one, name it with `-Reader` and its
SHA-256 with `-ReaderSha256`; any other file is refused. It has to define

```
function Invoke-FanReading([Diagnostics.Stopwatch]$SinceAuto, [scriptblock]$OnLine)
```

`$SinceAuto` is empty before a point, and afterwards runs since the fans were given back. `& $OnLine 'text'` writes a line
into the file. It returns an object with `Word` (`good`, `few`, `failed` or `not free`), `Reason` and `Pairs`, a list of
objects with `SecondsSinceAuto`, `Fan1` and `Fan2`. It may only read. Without `good` or `few` before a point nothing is
pressed. Without a reader the script says that the real speed was not read.

## What is sent

Only lines to BladeControl's own pipe, and only if the pipe belongs to LocalSystem or Administrators: the mode, Fixed, Auto,
Dynamic and Stop, and questions about the state. The script never talks to a device and never uses the network. The service
keeps its own limits and its own watch over the heat.

## Tests

```
powershell -NoProfile -ExecutionPolicy Bypass -File fan-run.tests.ps1
```

They run the real script against a made-up service with a pipe of its own, so no fan moves. They take about 12 minutes, and
a window can appear for a moment. `-Only <pattern>` picks cases. `-TestPipe` of the script is for them only.
