# TaskStack

Puts several apps under one taskbar button on Windows 10.

## Install

Needs 64-bit Windows 10, version 1903 or later. There is nothing else to install, and it doesn't need administrator rights. It hasn't been tried on Windows 11.

1. Download `TaskStack-1.2.0.zip` from this repository's **Releases** page and extract it.
2. Run `TaskStack.exe`. It isn't signed, so Windows may say it protected your PC: choose **More info**, then **Run anyway**.
3. It copies itself to `%LOCALAPPDATA%\TaskStack` and runs from there, so you can delete the download afterwards.

To update, run the newer `TaskStack.exe`. It replaces the old copy and keeps your groups. Groups point at programs on your own PC, so each person makes their own.

## Use it

1. Open TaskStack and choose **New group**.
2. Tick the apps you want. **On your taskbar** lists what is pinned or open now; **All apps** is the Start menu's list. You can also drop files or shortcuts onto the window.
3. Name the group, then choose **Show shortcut**. In the folder that opens, right-click the shortcut and choose **Pin to taskbar**. (Pinning the TaskStack window's own button pins the app, not the group.) Windows doesn't let programs pin themselves, so this step is yours.
4. Unpin the separate buttons you no longer need. The group keeps its own copies of their shortcuts.

With **Stack open windows under this button** on:

| Action on the group's button | Result |
|---|---|
| Click | Panel of the group's apps; pick an open one to switch to it. Click again to close it |
| Point at it | Windows' own previews of the open windows |
| Ctrl-click | Switches between the open windows |
| Right-click | List of the apps, Open all, Edit group |

With it off, a click also opens the panel, but open windows keep their own buttons.

TaskStack keeps running next to the clock, because something has to notice new windows. **Quit and unstack windows** gives every window its own button back. Turn on **Start with Windows** to have stacking ready after you sign in; otherwise it starts the first time you click a group.

### Add an app from the taskbar

Drag its icon onto the group's button with the **right** mouse button. A label by the pointer says which group it will join. Let go anywhere else, or press Esc, to cancel. A right-click without dragging opens the usual menu, and dragging with the left button still rearranges icons.

If the app is pinned, its own button stays until you unpin it.

## When a program is updated

Updating a program in place needs nothing from you. If its icon changed, the group's icon and menu catch up the next time you open the group's panel or start TaskStack.

If a program moves, is renamed or is deleted, it's faded in the panel. Click it to see the fix:

- **Use it** switches to the place TaskStack thinks it moved to: a renamed folder, a newer version's folder beside the old one, or a new shortcut with the same name on your taskbar.
- **Locate** lets you pick the file yourself.

Either way the app keeps its name and any options its shortcut had.

## Limits

- Opening the panel with a click while the group has open windows relies on how Windows 10 labels taskbar buttons, and on taskbar buttons being combined. Where that isn't so, the click switches windows as usual; shift-click still opens the panel. Dragging an icon onto a group needs the same labels.
- A website pinned from a browser may not be recognised when you drag it.
- Windows that run as administrator can't be stacked unless TaskStack does too. The group shows a note when this happens.
- Apps are matched by their program file. Two shortcuts that run the same program (say, two PowerShell scripts) stack together.
- If a launcher starts a separate program (a game launcher and its game), add the game too: open it, then pick it from **On your taskbar**.
- If you unpack a new version next to the old one and keep both, the group keeps opening the old one until you delete it or add the new one.
- Renaming a group doesn't rename a button that's already pinned. Unpin it and pin it again.

## Where things are kept

Everything is in `%LOCALAPPDATA%\TaskStack`: groups (`groups.json`, with the version before it in `groups.previous.json`), icons, shortcuts and the copy of the program that the taskbar buttons run. **Start with Windows** adds one entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

To remove it: turn off **Start with Windows**, quit, unpin the groups and delete that folder.

## Build and test

Needs the .NET SDK (built with version 10), and Git Bash for the test script. The result is a single exe that runs on the .NET Framework 4.8 built into Windows 10.

    dotnet build src/TaskStack -c Release
    sh tests/run.sh

The tests need at least three apps pinned to your taskbar. They run the real program on a hidden desktop with a separate data folder, so they don't touch your groups, pins or screen.

## How stacking works

The taskbar combines windows that share an *AppUserModelID*. TaskStack gives each group its own id, puts it on the pinned shortcut and sets it on the windows of the group's apps, remembering each window's original id so it can be restored.

Clicking a button with open windows normally switches windows. To open the panel instead, TaskStack covers the button with an invisible window as the mouse button goes down. Right-dragging works the same way. It only listens to the mouse while the pointer is on a taskbar.
