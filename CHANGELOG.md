# Changelog

## [1.3.0] - 2026-12-31

### Added

- **G3MStudio for Android** (beta) runs on 64-bit phones and tablets with Android 8 or newer. It has touch controls, portrait and landscape layouts, projects, Git over HTTPS, plugins, patches and scripts. Open local or cloud files through Android's picker. **Help > Check for Updates** downloads and checks the APK, then opens the Android installer.
- UndertaleModTool projects: open a UTMT project and keep working on it, side by side with people who use UndertaleModTool, create a new one, or convert it to a G3MStudio project. A G3MStudio project can be converted to a UTMT project too. **Settings** has a choice for what happens when one is opened, which assets are written and when to warn about edits a UTMT project cannot store.
- Android games: open an `.apk`, edit its data and save it as a signed package. **Settings** has your own signing key (`.p12`, `.jks`, `.pem` and others), a button that makes a new one, and a package name suffix, so the mod installs beside the original game. Split packages (`.xapk`, `.apks`, `.apkm`) open and save too, with every part signed by the same key, and on a phone Studio offers to install the result. A warning says when the signature differs from the original app's, and the version number, version name, app name and package name can be changed.
- Data files inside archives open directly: `.zip`, `.7z`, `.rar`, `.tar` and others, with a password when they need one. Saving writes back into `.zip`, `.jar`, `.7z`, `.tar`, `.tar.gz` and `.tar.bz2` without a password and into Android packages; other archives ask for **Save As**. Open the same entry again to recover changes that never reached the archive.
- **Included Files** can rename, move and delete files inside those archives, and export, replace or delete several files at once. Studio warns before a change to an APK file the app needs to start.
- **Project > Project Snapshots...** shows earlier versions of a project's resources, compares them and restores the ones you pick. **Settings > Projects** has when snapshots are made and how many are kept.
- Android keeps code drafts and sends pending changes back to the files picked in other apps when Studio leaves the screen.
- The status bar shows memory and CPU use as your system's own monitor counts them (**Settings** can hide it).
- Fonts export as a TrueType file or as a BMFont with its sheet.
- **Expand All**: when nothing in the Explorer is left to fold, the Collapse All button unfolds every type, folder and collection.
- The **GML Reference** panel (was Function Reference) lists every name code can use: variables, macros, enums and assets of the game, every built-in constant with its value, and built-in functions that had no entry. Any name can be starred as a favourite.
- Right-clicking a resource name in a string or a number in code offers to go to that resource.
- Touch screens and pens: the canvases take touch gestures, a long press opens menus, hints speak of tapping, and pen pressure changes the brush size (**Settings** can turn it off). Two fingers pan or zoom the canvas. In the image editor, tap with two fingers to undo or three to redo.

### Changed

- Updated to G3MLib 1.2.1: compares no longer mark every sprite and sound as changed when the files next to a data file are missing, copied scripts and objects work in the game, and scripts can use `dynamic`.
- Notifications show as cards with their level, scroll when they are long and are dismissed with a check mark.
- **Find Dead Resources** calls nothing safe to delete in a game whose code cannot be read (YYC).
- A compare of data files lists pictures and audio it could not read as not compared, and matches sounds by their audio.
- The creation order of the first room lists every instance.
- A long xdelta run stops at once when it is cancelled.
- Every border follows the border width setting.
- **Open Recent** and **Recent Projects** show the end of the path of entries that share a name.

### Fixed

- Patches that add creation code to rooms or instances could fail to apply.
- Updating asks about unsaved changes once, also after "Do it later" or "Don't save".
- An update replaces only the program, under the name you gave it. Other files in its folder stay as they are.
- When the new version does not start, the previous one comes back.
- Downloading an update shows progress with a Cancel button, and a stalled download gives up.
- A newer version whose download cannot be checked is no longer reported as "up to date".
- On macOS an update replaces the whole app, and an app running from a temporary copy says to move it to Applications.
- Checking for updates works behind a proxy that asks for a login, and says when to try again after too many checks.
- Scripts made in Studio work when the game calls them: a new global script and the functions in it run instead of always returning 0, also from code that was written before the function. Copied and imported scripts keep functions of their own, and a deleted script leaves no function behind.
- New data files work in GameMaker 2026 games with fonts and with assets placed on a layer. A file made by an older Studio is repaired when it is saved.
- New rooms have the shape of the game's GameMaker version.
- Dragging a handle inward now shrinks the canvas of a sprite with several frames. Turn off **All frames** to crop only the selected frame.
- The canvas size handles of the sprite editor work with a press near them, not only on the small square. The page no longer jumps when a drag starts on a picture that is partly out of view, which gave a wrong size or no change. A finger can drag them, and also the origin, the collision box, nine-slice guides, curve and path points, keyframes and room handles, without scrolling the page.
- Pressing **Tab** in a completed call after deleting one of its parameters no longer stops Studio.
- The list of suggestions in code opens above a line near the bottom of the window instead of covering it.
- Typing `(` or `,` in a call shows the parameter hint. Only **Ctrl+Shift+Space** opened it before.
- The unified view of a compare shows the lines around a change. They were invisible.
- **Included Files** shows the size of small files. It said 0 KB.
- **Play This Room** also starts a room that is not in the room order.
- Files without code, strings or audio and files with empty places in their resource lists open and can be edited.
- Studio waits for project files that another program holds, does not block programs that write to the project folder, and says when a file could not be deleted.
- The free space check before a save looks at the drive that holds the file.
- **Save As** with an open project says that it cannot move the file before it asks for a place.
- Saving edited pictures or saving to a slow drive no longer stops the window.
- Saving, closing and the search index no longer hold up or break an edit made at the same time.
- A missing audio device or audio library shows a message instead of stopping Studio. On Android, you can open a sound in another app if Studio cannot play it.
- Stopping a run no longer hangs when a program the game started keeps running.
- Patched data keeps its file extension, and mod builds suggest a file name. Built packages and saved files appear in Android's file pickers.
- On Android, the file-access prompt remembers **Don't ask again**, and Studio keeps its panel layout when you turn the device.
- The hang report is no longer sent when the whole computer was asleep or stalled.
- Changing the density, sizes or colors no longer stops the window for seconds.
- The bottom panel of a short window folds instead of covering the editor.
- A panel made small and then large again no longer keeps scroll bars with nothing to scroll.
- Side panels at their smallest width no longer slide sideways.
- The window for a missing data file shows the whole path of every file it found.
- Opening a file no longer says another window has it when a scanner held it for a moment.
- More texts are translated: font weights, size units, dock menus, plugin and save errors.

## [1.2.2] - 2026-12-11

### Added

- **Settings > Code editor > Check all code after opening a file** (off by default). Studio checks every code entry and the data file links in the background and fills the Problems panel, so problems show up without opening each entry. Edits check the entries they touch again, and closing the file stops the check.
- Sprite, texture, tile set, font and image views zoom below 100%, down to 10%.
- **Collapse All** button at the top left of the Explorer folds every type, folder and collection in one click.
- **Go to Definition** (F12 or Ctrl+click) reaches every name in code: a resource opens its tab, a function, macro, enum, global or instance variable opens the code that declares it at that line, and a built-in name opens the Function Reference. **Settings > Code editor** picks Ctrl+click, a plain click or F12 only, can open resources in a preview tab, and underlines the name a click goes to.
- Right-clicking a number in code lists the built-in constants (colours, `vk_` keys and the rest) and the enum members with that value next to the assets with that ID. A click writes the name in place of the number.
- **Export** button in Find Usages, Find Unreferenced Assets and Find Dead Resources saves the list as CSV or Markdown, with the kind, name, ID and place of each row.
- **Edit > Move to Top** and **Move to Bottom**, and dragging a resource onto another of its type in the Explorer (turn it on in **Settings > Explorer**). A move changes IDs, so Studio asks first and refuses while code holds a number that stands for one of those IDs. Code it cannot read is named in the question. Text typed in an open code tab is applied before the check. Undo puts the old order back. Move Up and Move Down get the shortcuts `Ctrl+Alt+Up` and `Ctrl+Alt+Down`.
- **Edit > Replace Sprite Frame...** with a picture of another size asks how to place it: stretch it into the frame's spot, keep its pixels 1:1, or give the frame the picture's own size (and grow the sprite when it needs to). "Remember my choice" and **Settings > Files** keep the answer. A picture of the frame's size or of the full sprite size is placed as before, without asking.
- Pictures of another size no longer break the collision of a sprite or where the game draws it. **Sprite > Replace Frames from Files**, **Import Sheet**, **Import Resources** and **Edit > Replace Sprite Frame** ask what happens when the sprite changes size: keep the current collision box (the default, so the game collides as before) or fit it to the new pictures, and where the old art and the origin go (bottom center by default, so the feet of a character stay on the origin). Resize canvas in Edit Image keeps the collision box too. **Settings > Files** keeps the answer.

### Changed

- **Settings > Keyboard shortcuts** opens at once: the first rows show right away and the rest follow.
- Updated to G3MLib 1.1.10: patches keep sounds that live in audio group files, the order of new resources, external texture pages, room effects and the local variables of code, and merges no longer lose the audio of new sounds or empty events.
- UndertaleModTool scripts run more like in UndertaleModTool: helper files loaded with `#load`, `using UndertaleModTool;`, Newtonsoft.Json and scripts that run other scripts from their Scripts folder work. A script that builds its own Windows window says why it cannot run here instead of listing compiler errors.
- Opening a file that is not a data file (a ZIP or patch, an archive, an xdelta file, a program, an empty or cut-short file) says what it is and which file to pick.

### Fixed

- Fixed the crashes from the crash reports: search matches inside the indent of a line, closing a file while room pictures are cut, Go To previews of functions inside other entries, a cleared frame size in the sheet import, saving after resources were copied from another data file with masks of another size, missing native OpenAL libraries on audio playback, and GameMaker 2024.6+ sprites with zero collision masks and an inverted bounding box.
- Studio no longer stops answering while a save holds the file and the memory check packs idle texture pages.
- Undo and redo of sprite edits that add texture pages, fit pictures to pages or create sprites and fonts bring back exactly what the edit made, so later redo steps no longer point at the wrong pages.

## [1.2.1] - 2026-12-05

### Added

- **Settings > Files > Check the data file for broken links before Save and Save As** (off by default). Problems found go to the Problems panel, and the save asks before it goes on.
- Sound properties show the **Data Length** of the embedded audio.

### Changed

- An open file takes much less memory: embedded audio waits in a temporary file until it is played or exported, code takes less room, and sprite, font, tile set and sequence tabs keep only their own frames instead of whole texture pages. DELTARUNE chapter 5 uses about 355 MB after opening instead of 509 MB.
- Editing code or a property updates Find Usages and the other reference lists for the changed resources instead of building them again.
- Updated to G3MLib 1.1.9 and Avalonia 12.2.1.

### Fixed

- In a project, resources created or deleted from the list are written to the project files. Before, they were left out until the next full write.
- Deleting a sound also deletes the embedded audio only that sound plays, and the other sounds keep playing their own audio.
- Replace Frames from files: a `_stripN` picture is split into frames unless it is named like the sprite being replaced, a picture named like another sprite stays one frame, and a different number of pictures is refused for trimmed frames.
- Closing or reopening a file waits for checks and other background work instead of pulling the file out from under them. Reopening a file that was being saved opens the saved file.
- The journal keeps a copy and warns when replaying it drops edits.
- Delta projects follow the new game file when it is overwritten.
- Plugin choices are kept while plugins are switched off.
- Changing a sprite's size or margins in Properties rebuilds the collision masks that no longer fit. Before, the file could not be saved afterwards.
- The empty-data mark of a shader's PSSL and Cg data can no longer be cleared on data that has no bytes. That made the file impossible to save.
- A project whose texture folder is missing a page now shows why it cannot be built instead of closing the progress bar without a word.
- The sprite preview builds its frames off the UI thread, so opening a big file no longer freezes Studio for seconds.
- A code tab no longer crashes its live check when the file closes during the check (Save As reopens it).
- A cut-off data file (an unfinished download or copy) fails to open with the usual message and is not sent as a crash report.
- More edits work on a data file whose resource lists have empty slots: UI layers, texture page fitting, sprites from an area, extension functions, new sprites and code entries.

## [1.2.0] - 2026-12-02

### Added

- **Sprite > Export Frames to a Folder...** asks for the size: Full sprite size (the default) writes every frame at the sprite's size, Trimmed writes only the drawn part.
- Import Resources takes strip pictures: `hero_strip8.png` becomes sprite `hero` with 8 frames, as in **Import Sheet**.
- The close prompt has **Don't save**: it closes without the edits and empties the journal, so they do not come back at the next open.
- Settings terms (Onion skin, Density, Mod base, the code checks and more) and every color in **Colors** explain themselves when the pointer rests on them.
- **Free Transform** (`Shift+T`) in the image editor: drag the handles to resize the selection or the layer, drag outside the box to turn it, drag inside to move it. Shift keeps the shape or turns in 15° steps, Alt resizes from the center. You see the result while dragging; Enter applies, Escape cancels.

### Changed

- Settings and the Transfer window show their group titles larger, with a line between groups.
- **Keyboard shortcuts** shades every other row and lights up the row under the pointer, so a command name is easy to follow to its keys. The list of included files is shaded the same way.
- Pictures numbered from 1 (`walk_1.png`, `walk_2.png`) still import as separate sprites, and the import now says to number the frames from 0.
- Room editor: the pointer shows what a drag does over the handles and the selection, a drag just outside a corner turns the selection, the angle, size or move shows next to the pointer while dragging, and Escape cancels a drag.

### Fixed

- Room editor: moving a rotated instance shows it where it will land, instead of somewhere off to the side.
- Frames that a game stores trimmed (only the drawn part, at an offset) import again. They are placed by the `.json` of the export or by the frames of the sprite with that name, and a frame that does not fit is refused with the reason.
- Replace Frame with a picture of the whole sprite no longer stretches or moves the frame.
- **Edit Image...** opens a trimmed frame on the whole sprite, so paint outside the old trimmed part stays where you put it, and a new size no longer moves the frame.
- Resize and Stretch of a whole sprite, Add Frame and GIF export treat trimmed frames as they are drawn in the game. Paint layers come back on undo.
- A sprite folder whose pictures still carry an old name imports its frames by number instead of being refused.
- A broken `.json` among loose files refuses only its own resource, not the whole import.
- A `gml_Object_...` file for a code entry the game does not have is refused instead of becoming a new script.
- A folder picked with a separator at the end, or a drive root, no longer counts as "outside the copy folder".
- A runner path in quotes, as Windows **Copy as path** gives it, is found.
- Dragging in the color picker no longer stalls: the color is applied when you let go.
- Failed GIF export, frame export and tile export show their own messages.
- **Revert to Saved** also removes the pictures the journal kept for the dropped edits.
- Import Resources and UTMT project conversion give their reasons and notes in your language.

## [1.1.0] - 2026-11-30

### Added

- **Import Resources from Another Data File...** brings resources of a data file that is not open into the file in front. You tick the resources (filter by type or name, or select all shown), the next step shows what they use and what happens to names the file has already, and the import is one undo step. It is in **File > Transfer Resources...** and in the Explorer right-click menus.
- **Import Resources from a Folder...** sits next to Export in the Explorer right-click menus. After an export, the message says where to find it.
- One import for folders, packages and loose files, with a preview of what is added, replaced or refused, as one undo step. You can pick the folder an export wrote, one type folder such as `Rooms`, the folder of one resource, or the `.json` of a room, object or other resource. Loose pictures named `name_0.png`, `name_1.png` become the frames of sprite `name`, as UndertaleModTool exports them.
- GameMaker IDE assets (`.yy`) import into the same preview and export from the Explorer menu (**Export as GameMaker Asset (.yy)...**) for sprites, sounds, scripts, objects and rooms.
- **Sprite > Replace Frames from Files...** and **Sprite > Export Frames to a Folder...**.
- **Tools > Check Data File** and **Tools > Repair Data File...**, which also recompute the variable counters.
- Replace the audio of sounds that live in audio group files. The group files are written when the data file is saved.
- **Repack Texture Pages...** shows its options and a plan before it runs, with progress, and remembers your choices.
- **Find Dead Resources...** lists whole unused chains (a sprite used only by an unused object counts as unused too), and the tile palette menu finds the rooms that use a tile.
- Mods: progress for long operations, an analysis cache that makes a second run on the same game faster, reports, and xdelta and BPS patches (**Apply XDelta Patch...**, **Create XDelta Patch...**, **Apply BPS Patch...**).
- Rename works for code that cannot be decompiled and for swapping the names of two resources. The preview says when an entry keeps the old name.
- The live code check compiles against the open game, so unknown names and other errors show before you apply.
- A new font made from a font file takes every character the file has.
- Single code checks can be turned off, and checks for deprecated functions are skipped in GameMaker 1 games.
- Every decompiler setting has a name and an explanation in all seven languages, and the code tab updates at once when one changes.
- Changes made outside G3MStudio to a project folder, such as a git pull in any app, are taken in without a command.
- New default keys: `Ctrl+Shift+Z` for redo, `Ctrl+PageDown` and `Ctrl+PageUp` to switch tabs, numpad keys to zoom.

### Changed

- Rooms use much less memory: they keep only the small pieces of texture pages they draw instead of whole decoded pages.
- **Count uses** in the Inspector counts on request until the reference index is ready, so opening a file stays fast.
- Bulk sprite export decodes each texture page once.
- The Explorer starts with its types folded.
- Mod packs compare resources by their content, so layers, tiles, audio, events and more count as changes. Packs made by older versions are marked "not checked".
- Texture pages are saved without date and time chunks, so saving the same pictures twice gives the same file.
- Uses G3MLib 1.1.8 and Sentry 7.1.0.

### Fixed

- macOS: the app no longer opens as "damaged". The whole bundle is signed and ships its file types and link scheme.
- macOS default keys no longer clash with system keys, and the Control key is recorded apart from Cmd.
- Rebound undo, redo, select all, save and zoom keys work in every editor and floating window.
- GameMaker 1 games: strings follow the game's own version in colors, completion, checks, rename, search and asset numbers.
- Removing an event or an object no longer deletes code that another event, script or room still runs.
- Undo of a collision mask recalculation restores the mask size too.
- Undo and redo with nothing left to undo or redo no longer show an error.
- A full disk during save is told plainly and is not sent as a crash report.
- A settings file locked by another program is retried, and the setting is kept for this session when it still cannot be written.
- A folder removed while its file was open, a journal another G3MStudio holds, and files that are not data files are no longer reported as crashes.
- Files with empty resource slots, resources without a name or no code list no longer crash lookups, resizes, the shader editor or the property grid.
- Sprite format fields that cannot be changed safely are read only in the property grid.
- Copying a picture in the image editor no longer fails when another copy is still on its way to the clipboard.
- The Strings window no longer fails when its file closes while the list is being built.
- The image tab no longer fails on a frame number the sprite no longer has.
- Texture pages kept outside the data file are not counted as unknown formats before they are loaded.
- A sprite created in a data file with no texture page of its own gets a new page instead of failing.
- The tab strip scrolls with the mouse wheel also when the pointer is between two tabs.

## [1.0.0] - 2026-11-27

First release.
