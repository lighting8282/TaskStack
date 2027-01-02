# TaskStack guide

How to use every part of TaskStack, what it can't do, and how to build it. For what it is and why, see the [project page](../README.md).

## Install

Needs 64-bit Windows 10, version 1903 or later. There is nothing else to install, and it doesn't need administrator rights. It hasn't been tried on Windows 11.

1. Download `TaskStack-1.6.0.zip` from this repository's **Releases** page and extract it.
2. Run `TaskStack.exe`. It isn't signed, so Windows may say it protected your PC: choose **More info**, then **Run anyway**.
3. It copies itself to `%LOCALAPPDATA%\TaskStack` and runs from there, so you can delete the download afterwards.

TaskStack looks on GitHub for a newer version a few times a day and offers it in its window; nothing is installed until you choose **Update**. You can also run a newer `TaskStack.exe` yourself. Either way your groups are kept. Groups point at programs on your own PC, so each person makes their own.

## Use it

1. Open TaskStack and choose **New group**.
2. Tick the apps you want. **On your taskbar** lists what is pinned or open now; **All apps** is the Start menu's list. You can also drop files or shortcuts onto the window.
3. Name the group, then choose **Show shortcut**. In the folder that opens, right-click the shortcut and choose **Pin to taskbar**. (Pinning the TaskStack window's own button pins the app, not the group.) Windows has no official way for programs to pin things, so TaskStack leaves this step to you.
4. Unpin the separate buttons you no longer need. The group keeps its own copies of their shortcuts.

With **Stack open windows under this button** on:

| Action on the group's button | Result |
|---|---|
| Click | Panel of the group's apps; pick an open one to switch to it. Click again to close it |
| Point at it | Windows' own previews of the open windows |
| Ctrl-click | Switches between the open windows |
| Right-click | List of the apps, Open all, Focus on or off, Edit group |
| Turn the wheel | Goes through the open windows |
| Middle-click | Switches to the last window used, and again to go back |

With it off, a click also opens the panel, but open windows keep their own buttons.

TaskStack keeps running next to the clock, because something has to notice new windows. **Quit and unstack windows** gives every window its own button back. Turn on **Start with Windows** to have stacking ready after you sign in; otherwise it starts the first time you click a group.

### In the panel

- **Click** an app to open it or switch to it. If it has several windows open, you choose one from a list. Shift-click opens another window.
- **Right-click** an app to open a new window, run it as administrator, show its file, close its windows or remove it from the group.
- **Drag** apps to reorder them, or drag one out of the panel to remove it. **Undo** brings it back.
- **Close all** closes the group's windows after a second click. Programs that ask about unsaved work still do; some, games above all, don't ask.
- **Type** a letter to jump to an app, then press Enter.

### Focus

**Focus** in a group's panel minimizes every window that isn't in the group. **End focus** brings back exactly those, in the order they were. You can also right-click the group's button and choose **Focus on or off**.

- Windows you had minimized yourself stay minimized. A window you bring back while Focus is on is yours again.
- Windows you open while Focus is on are left alone.
- Choosing Focus in another group moves it there. Quitting TaskStack or deleting the group ends it.

### Profiles

A profile is a whole taskbar: its own groups and its own single icons. An app can be in a group in one profile and on its own in another.

<img src="profiles.png" width="544" alt="The Profiles window with two profiles, Work and Study. Study is in use.">

To make one:

1. Choose **Profiles** in the TaskStack window, then **New profile**. Your taskbar as it is becomes the first profile. The new one starts as a copy and is in use from then on.
2. Give it a name and arrange the taskbar the way you want it: pin and unpin icons, and change, add or delete groups. You do this once per profile.
3. Choose **Switch** to go back to the other one. You can also right-click TaskStack's icon next to the clock and choose **Profile**.

There's no save button. Whatever you change belongs to the profile in use, and is kept when you switch.

What happens when you switch:

- The taskbar disappears for 5 to 10 seconds, because Windows only reads the pinned icons when Explorer starts. Your programs stay open.
- Most folder windows close with Explorer. TaskStack opens those folders again, but not in the same place on the screen.
- Open windows move under the buttons of the new profile. An open app that isn't pinned there still has a button until you close it.
- Focus ends first, so nothing stays minimized.
- It won't start while files are being copied, moved or deleted in Explorer.
- If something goes wrong, your groups and icons are put back.

### Work insights

**Work insights** in the TaskStack window can record how long you spend in each group. **It's off until you switch it on.** It shows:

- the time in each group today, or over the last 7 or 30 days
- which groups pulled you away from others
- how often you leave a group with Focus on and without it

While it's recording, TaskStack's icon next to the clock says so when you point at it. What it notes is the group, the app in it and the time. It never notes window titles, files or websites, and apps outside your groups are only counted as "Other apps", without their names. Everything stays in a folder on your PC: TaskStack doesn't send it anywhere, and backups don't include it. **Delete all recorded data** removes it.

It's meant for looking at your own work. Please don't switch it on for someone else without telling them.

#### The exported data

**Export for analysis** saves one CSV file with a row for every unbroken stretch in one app:

| Column | Meaning |
|---|---|
| `start`, `end` | Local time, `yyyy-MM-dd HH:mm:ss` |
| `utc_offset` | Local time's distance from UTC at the start, like `-05:00` |
| `seconds` | Length. Use this rather than `end` minus `start`, which is an hour off when the clocks change |
| `group_id`, `group` | The group. The id stays the same when you rename it. No id means "Other apps" |
| `app` | The app's name in the group; empty for "Other apps" |
| `focus_group_id`, `focus_group` | The group Focus was on, if any |
| `ended` | `switched` to something else, `focus` turned on or off, `away`, or `stopped` recording |

How it counts, so you can judge the numbers:

- It looks at the front window once a second. Windows you pass for less than 2 seconds don't count as a switch.
- The desktop, Start menu and taskbar count as the app before them for 15 seconds, then as "Other apps".
- After 5 minutes without mouse or keyboard you're away, and the stretch ends at your last input. Locking the PC or sleep ends it too. While a program keeps the screen on, as videos, calls and most games do, you count as present for up to 2 hours without input.
- An interruption is leaving a group and coming back within 10 minutes. It's counted for the first thing you went to.
- An app that's in two groups counts for the one with Focus on, then the one you were in, then the first in the list.
- Only one window is in front at a time. Reading on a second screen counts for the window you last clicked.

### Keyboard shortcuts

Ctrl+Alt+1 opens the first group's panel, Ctrl+Alt+2 the second, up to 9. If one of your keyboard layouts types characters with those keys (AltGr counts as Ctrl+Alt), it's Ctrl+Alt+F1 to F9 instead. The TaskStack window shows each group's shortcut.

### Window layouts

Open a group's apps, put the windows where you want them, then choose **Save layout** in the TaskStack window. From then on **Open all** puts them back there, on any screen. Windows of apps that weren't open when you saved are left alone. Some programs insist on their own position, and games that fill the screen are never moved.

### Badges

A group's button gets a red mark when one of its apps flashes for attention, or a number when a window's title starts with one, like "(3) Inbox". The panel shows which app it is.

### Settings

**Settings** in the TaskStack window switches shortcuts, wheel and middle click, badges and the update check on or off. It also saves and restores backups:

- A backup is one zip file with your groups, their icons, shortcuts and layouts. With profiles, it holds the groups of the one in use, not the others and not the pinned icons.
- Restoring puts those groups back as they were and leaves your other groups alone. Only restore a backup you trust, as its groups can start any program.
- TaskStack also keeps a copy by itself, once a day before your first change, for the last 14 such days.

### Add an app from the taskbar

Drag its icon along the taskbar with the left mouse button and drop it on a group's button.

Drop it between two other icons to move it there. A line shows where it will go, and the icons move when you let go.

You can also pull the icon straight up off the taskbar first, then drop it on a group.

A label by the pointer says what will happen. Press Esc to cancel. If the app is pinned, its own button stays until you unpin it.

You can also drag an icon straight onto a group with the **right** mouse button. A right-click without dragging opens the usual menu.

### Make a group from two icons

Drag one app's icon onto the middle of another app's icon. The other icon lights up. When you let go, TaskStack asks what you want:

- **Make a group** puts both apps in a new group. Its button takes the place of the two icons. The taskbar disappears for a few seconds while Windows reloads it. If the change can't be made, both icons stay and TaskStack tells you why.
- **Just move it here** moves the icon to that place instead.

Press Esc or click somewhere else to do neither. If you use profiles, the new group is saved in the one you're using, and the others don't change. The group is named after its two apps. To change the name, right-click its button and choose **Edit group**. To get the two icons back, [delete the group](#delete-a-group) and choose **Split into separate icons**.

### Delete a group

Choose **Delete group** in the TaskStack window. If the group is on the taskbar, choose what to leave there:

- **Split into separate icons** gives each of its apps its own button again. An app that already has one keeps it.
- **Leave no icons** only takes the group's button away. The apps stay installed.

The taskbar disappears for a few seconds while Windows reloads it. **Undo** puts everything back as it was, which reloads it again. If the change can't be made, TaskStack restores the taskbar, keeps the group and tells you why.

Clicking a leftover button of a group you deleted earlier offers to remove it.

## When a program is updated

Updating a program in place needs nothing from you. If its icon changed, the group's icon and menu catch up the next time you open the group's panel or start TaskStack.

If a program moves, is renamed or is deleted, it's faded in the panel. Click it to see the fix:

- **Use it** switches to the place TaskStack thinks it moved to: a renamed folder, a newer version's folder beside the old one, or a new shortcut with the same name on your taskbar.
- **Locate** lets you pick the file yourself.

Either way the app keeps its name and any options its shortcut had.

## Limits

- Making a group from two icons, and removing a deleted group's button, work like switching profiles: TaskStack changes the list of pinned icons, which Microsoft doesn't document, and restarts Explorer. It only does this right after you ask for it, and keeps a copy of the taskbar from before. An update to Windows could stop it from working.
- If your taskbar has several rows, or shows names next to the icons, dragging sideways only rearranges. Pull the icon up first to drop it on a group or another app.
- Opening the panel with a click while the group has open windows relies on how Windows 10 labels taskbar buttons, and on taskbar buttons being combined. Where that isn't so, the click switches windows as usual; shift-click still opens the panel. Dragging icons onto things needs the same labels.
- Windows normally opens an app's right-click menu when you pull its icon up. While TaskStack runs, pulling picks the icon up instead; right-click still opens the menu.
- While a program running as administrator is in front, TaskStack leaves the taskbar to Windows: icons can't be pulled or right-dragged onto things, and clicking a group with open windows switches windows instead of opening the panel.
- Windows doesn't let programs read each other's badges, so TaskStack only sees flashing and numbers in titles. An app that shows a count only on its own icon gets no badge on the group.
- Profiles rely on how Windows 10 stores the pinned icons, which Microsoft doesn't document. TaskStack checks that the data looks the way it should and otherwise leaves it alone. An update to Windows could stop profiles from working. They're switched off on Windows 11.
- A profile keeps the icons as they were when you last used it. If you uninstall an app meanwhile, its icon may be blank there until you unpin it.
- **Close all**, Focus and the wheel only cover windows on the current virtual desktop. Windows of programs that run as administrator can't be closed, placed or minimized unless TaskStack runs as administrator too.
- Work insights knows apps by their program, so a website opened in your browser counts as the browser.
- A website pinned from a browser may not be recognised when you drag it.
- Windows that run as administrator can't be stacked unless TaskStack does too. The group shows a note when this happens.
- Apps are matched by their program file. Two shortcuts that run the same program (say, two PowerShell scripts) stack together.
- If a launcher starts a separate program (a game launcher and its game), add the game too: open it, then pick it from **On your taskbar**.
- If you unpack a new version next to the old one and keep both, the group keeps opening the old one until you delete it or add the new one.
- Renaming a group doesn't rename a button that's already pinned. Unpin it and pin it again.

## Where things are kept

Everything is in `%LOCALAPPDATA%\TaskStack`: groups (`groups.json`, with the version before it in `groups.previous.json`), icons, shortcuts, automatic backups (`Backups`), profiles (`Profiles`, with the pinned icons of each and one older copy), what Work insights recorded (`Insights`, one CSV file a month) and the copy of the program that the taskbar buttons run. **Start with Windows** adds one entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

To remove it: turn off **Start with Windows**, quit, unpin the groups and delete that folder.

## Build and test

Needs the .NET SDK (built with version 10), and Git Bash for the test script. The result is a single exe that runs on the .NET Framework 4.8 built into Windows 10.

    dotnet build src/TaskStack -c Release
    sh tests/run.sh

The tests need at least three apps pinned to your taskbar. They run the real program on a hidden desktop with a separate data folder, so they don't touch your groups, pins or screen.

That desktop can't receive real mouse input. After changing how clicks or drags work, also run this and keep your hands off the mouse for about 45 seconds. It uses a stand-in taskbar in the middle of the screen, a few small windows of its own and a separate data folder:

    mkdir -p test-output/live/home test-output/live/pins
    export TASKSTACK_HOME="$(cygpath -w "$PWD/test-output/live/home")" TASKSTACK_PINNED="$(cygpath -w "$PWD/test-output/live/pins")" TASKSTACK_TASKBAND='Software\TaskStackTests\live'
    tests/bin/Release/net48/TaskStack.Tests.exe --live-mouse test-output/live

This one switches your **real** taskbar to a different one and back. It makes a copy first and puts everything back, but the taskbar disappears twice for a few seconds:

    tests/bin/Release/net48/TaskStack.Tests.exe --live-switch "$TEMP/switch"

And this one puts a made-up group on your **real** taskbar and deletes it both ways. The taskbar disappears four times:

    tests/bin/Release/net48/TaskStack.Tests.exe --live-pins "$TEMP/pintest"

The last one pins three icons at the end of your **real** taskbar and makes a group of two of them. The taskbar disappears three times:

    tests/bin/Release/net48/TaskStack.Tests.exe --live-group "$TEMP/grouptest"

## How stacking works

The taskbar combines windows that share an *AppUserModelID*. TaskStack gives each group its own id, puts it on the pinned shortcut and sets it on the windows of the group's apps, remembering each window's original id so it can be restored.

Clicking a button with open windows normally switches windows. TaskStack holds back each press on a taskbar button until it's clear whether you're clicking, rearranging or pulling an icon off. It then opens the panel for a click on a group, and hands other clicks and rearranging on to the taskbar. It only listens to the mouse while the pointer is on a taskbar, or while you're dragging an icon from it.

Windows waits for that listener at every mouse event and gives up after a second, so it must never send input itself; a separate thread does that.
