# Canvas rendering source

This is the 9to1-maintained part of the Rnote 0.14.2 source tree. The base is
the pinned Canvas/Source/Rnote revision 8cac558fa73ee63d958cec05124ea2fdbd7d608d.
All other files come from that revision with the three existing geometry
and history changes described in [the source record](../PROVENANCE.md).

The modified Rust files retain the [GPL v3 or later](../patches/LICENSE-GPL-3.0-or-later.txt)
terms of the Rnote contributors. For corresponding source, include the
pinned workspace, this directory, the patches, the bridge and its lock,
and the build and staging scripts alongside the notices.

## Changes from 31 December 2026

- Textured shapes use their native outlines and arrowhead lengths. Pressure
  and per-stroke seeds survive replay. A path can close, change subpath and
  follow curved segments. Rough and textured strokes share the same image,
  bounds and vector paths. Dense texture is distributed across each outline
  with a ceiling of 32,000 grains.
- Bitmap PDF pages take their border visibility and colour from Format.
  The frame wraps every rendered pixel before fitting the result into the
  original logical page. A single import can render up to 64 megapixels.
  Opening PDF pages and exporting them converts between PDF points and
  document units at the drawing resolution. Inserting at an explicit width
  retains the existing width-based import contract.
- The bridge supplies transparent, cropped strokes for embedded drawings.
  Full Canvas documents keep their own paper and pattern.

## Updating

Edit the files here directly. Record their exact sizes and SHA-256 hashes
as the after entries in ../patches/source-patches.json. The before entries
identify the unmodified files from the pinned base. Review the changes
against that base. Follow the guarded desktop build in the source record.
Both desktop and ARM builders verify the locked inputs, reject overlaps
with older changes and compile the recorded source in the isolated vendor
tree. Keep generated vendor and target directories out of this fork.
