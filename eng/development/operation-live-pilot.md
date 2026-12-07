# Operation Live Development pilot (Linux x64)

This is a local, opt-in development session of the real Haven application. It does not use
the installed application, your normal Haven profile, or write to the repository. Use it to
try one real source-to-Haven development flow while the general C# and CUI plumbing is built.

## Start it once

1. Run `./eng/development/operation-live-pilot.sh paths`. Keep the three paths it prints.
2. Run `./eng/development/operation-live-pilot.sh launch /path/to/verified-opt-in-publish`
   from a terminal on the Linux desktop. The verified publish must have been built with
   `-p:EnableOperationLiveDevelopment=true`.
3. In that window choose **Continue locally**. Open the address `9to1://files` and choose the
   new, empty **Files workspace** from step 1 or accept Haven’s default inside the private pilot profile.
   Do not choose your ordinary Files folder. Run `paths` again after setup. If Haven chose the
   pilot default instead of the initial path printed in step 1, close and relaunch the pilot once
   after saving any work so the watcher can follow the correct source.
4. From a second terminal in this checkout, run `./eng/development/operation-live-pilot.sh seed`.
   This uses tracked CUI source. It refuses to replace a previously seeded pilot project.
5. In Haven open `9to1://dev` and use **Open project** with the Build project path from step 1.
   Use **Accept once** for this test project only. Open the relative source shown by `paths`;
   approve the exact source read.

## Make a real edit

Keep a second tab at `9to1://dev` as the actual running target. In the project tab open
**Preview**, then **Problems → Check CUI draft**. In the resulting outline select
`dev-heading-new` (New project). Select **Background** or **Padding**, edit the literal, and
choose **Update property in draft**. In **Code**, use **Review edit → Apply reviewed → Save reviewed**.
Inspect the reviewed request before accepting its exact write and verification reads. Switch
to the separate Build landing tab to see the live app. It does not restart.

An invalid property in one of the two supported target groups stays at its last valid version.
The other supported group can apply independently. A file with unreadable markup, changes to
the shared structure, or ambiguous target IDs is not safe to split and is left unchanged.
The Build workbench status shows the actual saved-source outcome for its matching source tab.
The section titled **Static CUI draft preview** is not the running application.

## Deliberate limits

This pilot covers two existing buttons, New project and Open project, and their bounded
Background and Padding edits. It does not support arbitrary CUI, 9# Hot Reload, post-save
Undo, full component dependencies, multiplayer editing, or publishing. The source remains a
reviewed pilot copy; transfer an intended change to the real checkout separately.
