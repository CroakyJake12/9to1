#!/usr/bin/env python3
"""Create a deterministic one-slide ODP covering the tdf#168910 visual matrix:
a red-to-blue linear gradient, a 50% transparent overlay over that gradient,
and a shape clipped by the slide edge.
"""

from __future__ import annotations

import sys
import zipfile
from pathlib import Path

MIMETYPE = "application/vnd.oasis.opendocument.presentation"

CONTENT = """<?xml version="1.0" encoding="UTF-8"?>
<office:document-content
 xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
 xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
 xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
 xmlns:presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0"
 xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
 xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
 office:version="1.3">
 <office:styles>
  <draw:gradient draw:name="HavenRedBlue" draw:style="linear"
    draw:start-color="#d32f2f" draw:end-color="#1565c0"
    draw:start-intensity="100%" draw:end-intensity="100%"
    draw:angle="0" draw:border="0%"/>
 </office:styles>
 <office:automatic-styles>
  <style:style style:name="grGradient" style:family="graphic">
   <style:graphic-properties draw:stroke="none" draw:fill="gradient"
     draw:fill-gradient-name="HavenRedBlue"/>
  </style:style>
  <style:style style:name="grOverlay" style:family="graphic">
   <style:graphic-properties draw:stroke="none" draw:fill="solid"
     draw:fill-color="#00c853" draw:opacity="50%"/>
  </style:style>
  <style:style style:name="grEdge" style:family="graphic">
   <style:graphic-properties draw:stroke="none" draw:fill="solid"
     draw:fill-color="#ffd600"/>
  </style:style>
 </office:automatic-styles>
 <office:body>
  <office:presentation>
   <draw:page draw:name="Visual regression" draw:style-name="dp1" draw:master-page-name="Default">
    <draw:rect draw:name="Gradient panel" draw:style-name="grGradient"
      svg:x="1cm" svg:y="1cm" svg:width="13cm" svg:height="8cm"/>
    <draw:rect draw:name="Transparent overlay" draw:style-name="grOverlay"
      svg:x="5cm" svg:y="3cm" svg:width="7cm" svg:height="4cm"/>
    <draw:rect draw:name="Clipped edge panel" draw:style-name="grEdge"
      svg:x="26cm" svg:y="7cm" svg:width="8cm" svg:height="6cm"/>
    <draw:frame presentation:class="title" svg:x="1cm" svg:y="11cm" svg:width="22cm" svg:height="2cm">
     <draw:text-box><text:p>Haven Present visual regression fixture</text:p></draw:text-box>
    </draw:frame>
   </draw:page>
  </office:presentation>
 </office:body>
</office:document-content>
"""

STYLES = """<?xml version="1.0" encoding="UTF-8"?>
<office:document-styles
 xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
 xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
 xmlns:presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0"
 xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
 xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
 xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0"
 office:version="1.3">
 <office:styles>
  <draw:gradient draw:name="HavenRedBlue" draw:style="linear"
    draw:start-color="#d32f2f" draw:end-color="#1565c0"
    draw:start-intensity="100%" draw:end-intensity="100%"
    draw:angle="0" draw:border="0%"/>
 </office:styles>
 <office:automatic-styles>
  <style:style style:name="dp1" style:family="drawing-page"/>
  <style:page-layout style:name="PM1">
   <style:page-layout-properties fo:page-width="28cm" fo:page-height="15.75cm" style:print-orientation="landscape"/>
  </style:page-layout>
 </office:automatic-styles>
 <office:master-styles>
  <style:master-page style:name="Default" style:page-layout-name="PM1" draw:style-name="dp1"/>
 </office:master-styles>
</office:document-styles>
"""

META = """<?xml version="1.0" encoding="UTF-8"?>
<office:document-meta xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" office:version="1.3">
 <office:meta/>
</office:document-meta>
"""

SETTINGS = """<?xml version="1.0" encoding="UTF-8"?>
<office:document-settings xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" office:version="1.3">
 <office:settings/>
</office:document-settings>
"""

MANIFEST = """<?xml version="1.0" encoding="UTF-8"?>
<manifest:manifest
 xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0"
 manifest:version="1.3">
 <manifest:file-entry manifest:full-path="/" manifest:version="1.3" manifest:media-type="application/vnd.oasis.opendocument.presentation"/>
 <manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>
 <manifest:file-entry manifest:full-path="styles.xml" manifest:media-type="text/xml"/>
 <manifest:file-entry manifest:full-path="meta.xml" manifest:media-type="text/xml"/>
 <manifest:file-entry manifest:full-path="settings.xml" manifest:media-type="text/xml"/>
</manifest:manifest>
"""


def main() -> int:
    if len(sys.argv) != 2:
        print("usage: make_visual_regression_fixture.py OUTPUT.odp", file=sys.stderr)
        return 2

    output = Path(sys.argv[1])
    output.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(output, "w") as archive:
        archive.writestr("mimetype", MIMETYPE, compress_type=zipfile.ZIP_STORED)
        archive.writestr("content.xml", CONTENT, compress_type=zipfile.ZIP_DEFLATED)
        archive.writestr("styles.xml", STYLES, compress_type=zipfile.ZIP_DEFLATED)
        archive.writestr("meta.xml", META, compress_type=zipfile.ZIP_DEFLATED)
        archive.writestr("settings.xml", SETTINGS, compress_type=zipfile.ZIP_DEFLATED)
        archive.writestr("META-INF/manifest.xml", MANIFEST, compress_type=zipfile.ZIP_DEFLATED)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
