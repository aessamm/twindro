# Phone files: file manager redesign (v1.3)

Owner feedback on v1.2: the page is "a feature that is just there". No preview, no file types, multi-select is hidden, no new folder, rename, move, copy/paste. Goal: a real file manager for the phone that feels like Windows File Explorer, for non-technical users.

## Layout (fills the whole content area, no page scroll)

```
Phone files                                                     (title only, no subtitle)
[CommandBar] New folder | Cut Copy Paste Rename Delete | Copy to computer  Send from computer | Select | Sort ▾ View ▾ Details pane | … (Show hidden files, Refresh)
[Address]    ← → ↑  [ Phone storage › Download ›   ]  ⟳   [🔍 Search in Download   ]
┌ nav pane 210 ─┬ list (details or large icons) ───────────────┬ details pane 280 ┐
│ Places        │ Name            Date modified   Type    Size │ [preview]        │
│  Phone storage│ 📁 Camera       2026-01-02      Folder       │ name             │
│  Camera       │ 🖼 IMG_1.jpg    …               JPG image 2MB│ JPG image · 2 MB │
│  Screenshots  │                                              │ Modified …       │
│  Downloads    │                                              │ Location …       │
│  Documents    │                                              │ [Open] [Copy to  │
│  Pictures     │                                              │  computer]       │
│  Music        │                                              │                  │
│  Movies       │                                              │                  │
│  WhatsApp     │                                              │                  │
│ Storage       │                                              │                  │
│  Internal ▬▬░ │                                              │                  │
│  SD card  ▬░░ │                                              │                  │
└───────────────┴──────────────────────────────────────────────┴──────────────────┘
[transfer strip, only while a job runs]  Copying 3 of 12 · photo.jpg  ▬▬▬▬░░░  [Cancel]
[status bar]  124 items · 3 selected (12.4 MB)                     23 GB free of 64 GB
```

- Window narrower than 760 px of page width: nav pane hides, a "Places" drop-down button appears at the start of the address row.
- Narrower than 1000 px: details pane hides unless the user turned it on.
- CommandBar uses dynamic overflow, so labels collapse into "…" on narrow windows.
- The breadcrumb stays left-to-right (it is a path); everything else mirrors in Arabic.

## Selecting

- Default: Explorer behaviour (click = one, Ctrl/Shift = several, Ctrl+A = all, drag-rectangle not needed).
- "Select" toggle in the CommandBar switches the list to checkbox mode (one click ticks an item). For people who don't know Ctrl/Shift.
- Status bar shows the count and total size of the selection, plus a "Clear" link.

## Actions

| Action | Where | Keys | Phone command |
|---|---|---|---|
| Open | double-click, Enter, context menu, details pane | Enter | folder: go in; file: pull to temp, open with the Windows default app (programs never run: show in Explorer) |
| Open with… | context menu | | pull, then the Windows "Open with" dialog |
| New folder | CommandBar, empty-area menu | Ctrl+Shift+N | `mkdir` |
| Rename | CommandBar, menu | F2 | dialog, name pre-selected without extension; `mv` |
| Cut / Copy / Paste | CommandBar, menu | Ctrl+X / C / V | `mv` / `cp -r` on the phone |
| Delete | CommandBar, menu | Delete | confirm dialog: "The phone has no recycle bin. This can't be undone." `rm -rf` |
| Copy to computer | CommandBar, menu, details pane, drag out to Explorer, Ctrl+C then paste in Explorer | | `adb pull` |
| Send from computer | CommandBar, empty-area menu, drag in from Explorer, copy in Explorer then Ctrl+V here | | `adb push` |
| Install on phone | menu, .apk only | | `pm install -r` |
| Move by dragging | drag rows onto a folder row | | `mv` |
| Refresh | address row, menu | F5 | |
| Back / Forward / Up | address row | Alt+Left, Backspace / Alt+Right / Alt+Up | |
| Search | address row | Ctrl+F, Ctrl+E | typing filters this folder; Enter searches all sub-folders (`find`, first 500) |

Clipboard: copying in Twindro puts both a private "Twindro.PhoneFiles" entry and delayed file contents on the Windows clipboard, so Ctrl+V in Twindro does a phone-side copy/move, and Ctrl+V in Explorer pulls the files to the computer.

Name clashes (paste, send, move): dialog "A file named X is already here": Replace / Keep both ("name (2).ext") / Skip, with "Do this for the rest".

## Seeing what files are

- Type column: "JPG image", "MP4 video", "PDF document", "Android app", "Folder", else "XYZ file".
- Coloured type icons: folders gold, images teal, video purple, audio orange, apps green, documents blue, others grey.
- Large icons view: 120 px tiles; image files show real thumbnails (pulled lazily for visible tiles only, 2 at a time, files up to 25 MB, cached on disk by path+size+date).
- Details pane: image preview, first 8 KB of text files, big icon otherwise; name, type, size, modified, location. Folders: number of items and total size (computed in the background). Several selected: count and total size.

## States

- Loading: ring in the list area, shown only after 300 ms.
- Empty folder: icon, "This folder is empty", button "Send files here".
- Can't open: "Can't open this folder" + reason. Permission denied on Android/data and Android/obb: "Android doesn't let other apps see inside this folder." + Retry.
- No phone: existing empty state.
- A running job: transfer strip with count, current name, progress by bytes, Cancel (kills adb). Browsing stays possible; actions that change files wait.

## Remembered (state.json)

Sort column and direction, view (details / icons), details pane on/off, show hidden files. Folder is remembered for the app run only (as today).
