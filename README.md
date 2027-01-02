# TaskStack

**Organizes a Windows 10 PC around the task you're doing, and shows where your time went.**

TaskStack puts the apps for one task, such as closing the month's books, under one taskbar button. You can open them together, hide everything else, and see how long you spent on each task.

![Ten separate taskbar buttons become three, one for each task. A panel above the first button shows its apps.](docs/before-after.png)

*The apps and groups in the pictures are examples.*

**[Download the latest version](https://github.com/lighting8282/TaskStack/releases/latest)** · [Guide](docs/guide.md) · Needs 64-bit Windows 10, version 1903 or later

## The problem

People work on tasks, but the taskbar is organized by program. One task can need a spreadsheet, a browser, a folder and a notes app, all mixed in with everything else that's open. That raises two questions:

1. Can one button hold everything a task needs?
2. **Does hiding unrelated windows reduce how often you switch away from a task?**

The app answers the first. It also collects the data to study the second.

## What it does

- **Groups:** one taskbar button per task. Click it to open an app or switch to one that's open.
- **Focus:** minimizes every window that isn't part of the task, then brings back exactly those.
- **Profiles:** switches between whole taskbars, such as one for work and one for study. Each has its own groups and single icons.
- **Layouts:** opens a group's apps with their windows where you saved them.
- **Everyday tools:** drag an icon onto a group, or onto another icon to make one, use keyboard shortcuts, scroll through a group's windows, see which group wants attention, and back up your groups.

### Work insights

An optional record of how long you spend in each group, which groups pull you away from others, and how often you leave a group with and without Focus. It exports to CSV for SQL, Python or a spreadsheet. The [data dictionary](docs/guide.md#the-exported-data) explains every column and counting rule.

<img src="docs/insights.png" width="480" alt="The Work insights window with sample data: a bar for the time in each group, a list of interruptions, and a section that compares Focus.">

## Where it could help

These are example groups. I haven't tested them with people in these jobs.

| Field | Task | What the group could hold |
|---|---|---|
| Finance | Month-end close | Ledger, reconciliation workbook, bank site, shared folder |
| Insurance | Claims review | Claims system, policy PDFs, email, notes |
| Healthcare administration | Billing | Scheduling, billing portal, code lookup |
| Data analysis | Monthly report | SQL editor, Power BI, source folder, documentation |

## Why not just use PowerToys?

Microsoft's free PowerToys includes Workspaces, which also opens a set of apps in saved positions. It's better at giving each app its own startup options, and you can use both. TaskStack is for what comes after everything is open.

| | PowerToys Workspaces | TaskStack |
|---|---|---|
| Opens a set of apps in saved positions | Yes | Yes |
| Startup options for each app | Yes | Only those already in the app's shortcut |
| Stacks different apps' windows under one taskbar button | Not mentioned | Yes |
| Switches between, hides around or closes the set's windows | Not mentioned | Yes |
| Shows how long you spent on the set | Not mentioned | Yes |

"Not mentioned" means [Microsoft's guide](https://learn.microsoft.com/en-us/windows/powertoys/workspaces) didn't describe it when checked in December 2026. Other open-source projects, such as [Taskbar Groups](https://github.com/davi-ro/taskbar-groups) and [AppGroup](https://github.com/iandiv/appgroup), also group taskbar icons. I haven't compared them in detail.

## Decisions, and why

| Decision | Reason |
|---|---|
| Recording is off by default, stays on the PC and never notes window titles | Titles can hold customer names or email subjects. A time log shouldn't become a way to monitor people. |
| Apps outside the groups are only "Other apps" | The question is about tasks, so naming everything else would collect more than it needs. |
| A window has to be in front for 2 seconds to count as a switch | Passing windows on the way to another one isn't a change of task. |
| No input for 5 minutes counts as away, unless a program keeps the screen on | Otherwise lunch counts as work, or a video call counts as absence. |
| An interruption is leaving a task and returning within 10 minutes | This separates being pulled away from moving on. The cutoff is a judgment call, and the exported data lets you try others. |
| Focus minimizes windows instead of closing them | The programs keep running, so unsaved work stays as it was. |
| Switching profiles restarts Explorer, the program that draws the taskbar | Windows has no official way to change the pinned icons. TaskStack checks the data first, keeps a copy, and puts everything back if a switch fails. |
| Deleting a group asks what to leave on the taskbar | Some people want the separate icons back, others want them gone. Guessing would be wrong for one of them. |
| **Close all** needs a second click | Some programs close without asking about unsaved work. |

## How it was checked

- **507 automated checks** run the program on a hidden desktop with its own data folder.
- **38 more checks use the real mouse** on a stand-in taskbar.
- **The time log has to add up:** 200 random simulated days must match to the second, with no gaps or overlaps.
- **Version 1.6.0** was tested again from a fresh copy of the code, and the public download was compared with the tested file.

### What the tests missed

- **Dragging didn't work, though every automated check passed.** The hidden desktop can't receive real mouse input. On my own taskbar, icons stopped moving. The code that listens to the mouse was also sending mouse input, which made Windows wait on it. That work moved to a separate thread, and the real-mouse checks were added.
- **An early test run deleted my own saved groups.** The tests now refuse to start unless they're using a separate folder, and the test script confirms the real one didn't change.

## The analysis: planned, no results yet

- **Question:** do I leave a task less often when unrelated windows are hidden?
- **Method:** about four weeks of my own data, alternating days with and without Focus. The days are chosen in advance, so I don't just use it on busy ones.
- **Main measure:** how many times an hour I leave a group, compared by the planned kind of day. Comparing only the hours when Focus was on would favor the times I chose to use it.
- **Checks before any conclusion:** compare the first day with what I remember, look for gaps and implausibly long stretches, and confirm that daily totals match the raw rows.
- **What it can't show:** it's one person, who also made the app. It can show whether I left tasks less often on Focus days. It can't prove Focus was the reason, or that it would help others.

The result will go here with a recommendation, whichever way it turns out.

## How AI was used

Claude, Anthropic's AI model, wrote the code, the tests and the first draft of this page, working in Claude Code.

My part was deciding what to build and judging whether it worked:

- I came up with the idea and chose which features to build.
- I tried each version on my own PC before it was published, and reported what failed, including the dragging problem above.
- I changed the design after using it. Adding an app first took a right-button drag; I asked for the left button instead.
- I asked what happens when a grouped program is updated. That led to the feature that finds programs that have moved.

## Limits

- **Windows 11 is untested.** TaskStack is built and tested for Windows 10.
- It has been tested on one PC.
- Profiles, and removing a deleted group's button, rely on data Microsoft doesn't document. A Windows update could stop them from working.
- The program isn't signed, so Windows may warn you when you first run it.
- Websites opened in a browser count as the browser, not as separate apps.
- Each person makes their own groups. There's no way yet to share a ready-made group with a team.

The [guide](docs/guide.md#limits) has the full list.

## Install

1. Download `TaskStack-1.6.0.zip` from the [latest release](https://github.com/lighting8282/TaskStack/releases/latest) and extract it.
2. Run `TaskStack.exe`. If Windows says it protected your PC, choose **More info**, then **Run anyway**.
3. Choose **New group**, tick your apps, and follow the steps to pin the group.

TaskStack is written in C# with WPF and runs on the .NET Framework built into Windows 10. The guide explains [how to build and test it](docs/guide.md#build-and-test) and [how stacking works](docs/guide.md#how-stacking-works).

## License

[MIT](LICENSE): you can use, change and share the code, as long as you keep the copyright notice.
