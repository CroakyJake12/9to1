# Shared interface icons

Use the same 24-unit strokes for the platform-neutral catalogue and packaged controls. The app needs no download or build tool at runtime.

The editable source in [interface-icons.tsv](../../../9to1%20Workspace/shared/src/Haven.UI/Resources/interface-icons.tsv) contains normalised outlines from [Hugeicons Free, Stroke Rounded](https://github.com/hugeicons/hugeicons/blob/main/README.md#license). The source package is [@hugeicons/core-free-icons 4.1.1](https://registry.npmjs.org/@hugeicons/core-free-icons/-/core-free-icons-4.1.1.tgz), integrity "sha512-teqIBvPHl90ygIwKyJwTxOH8aNp1X1PjDTcMvLkEwdPxPD+8mssrZ5kXKIAJJFYPsz69a8LYQY0UPid4PAdavg==". See the [upstream licence](https://github.com/hugeicons/hugeicons/blob/main/LICENSE.md) and the bundled copyright notice in Haven.UI/Resources/LICENSE-Hugeicons.md. WindowOutline, WindowPair, Direction, AgentCursor, SimpleLine, WeightLines, SizeAdd, SizeMinus and RaiseText are original 9to1 symbols. No Pro artwork or Studio UI code is included.

Each line contains the design name, space-separated public keys, packaged targets and one or more absolute paths separated by tabs. The first three columns identify the source and its consumers. Paths contain only move, line, quadratic, cubic and close commands. Icons use a 1.75-unit stroke with round joins and caps. The filled bookmark variants use the same closed silhouette.

To regenerate from the repository root, run the following command under the normal development resource guard. Supply an empty output directory for the candidate assets. Review the results before replacing their checked-in equivalents.

    cargo run --locked --manifest-path eng/assets/interface-icons/Cargo.toml -- /tmp/9to1-new-icons < "9to1 Workspace/shared/src/Haven.UI/Resources/interface-icons.tsv"

The utility expands the strokes into filled paths for the restricted packaged-image decoder. Its output is plain current-colour SVG. The decoder still refuses scripts, embedded files and external images. To normalise new authored path data, pass --normalise in place of the output path and supply lines with a label, a tab and a single path.
