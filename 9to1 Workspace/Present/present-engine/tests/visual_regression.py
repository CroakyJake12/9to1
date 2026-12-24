#!/usr/bin/env python3
"""Render the tdf#168910 visual fixture through the real Present worker at
multiple zoom levels, verify gradient/transparency/clipping pixels, record
render timings and verify PDF/ODP export persistence.
"""

from __future__ import annotations

import sys
import time
from pathlib import Path

from worker_protocol_smoke import WorkerClient

SIZES = [(320, 180), (640, 360), (1280, 720), (1920, 1080)]
MAX_RENDER_SECONDS = 30.0


def pixel(payload: bytes, width: int, height: int, fmt: str, x_cm: float, y_cm: float) -> tuple[int, int, int]:
    x = max(0, min(width - 1, int(width * x_cm / 28.0)))
    y = max(0, min(height - 1, int(height * y_cm / 15.75)))
    offset = (y * width + x) * 4
    first, second, third = payload[offset], payload[offset + 1], payload[offset + 2]
    if fmt == "RGBA":
        return first, second, third
    return third, second, first


def region_mean(payload: bytes, width: int, height: int, fmt: str,
                x0: float, x1: float, y0: float, y1: float) -> tuple[float, float, float]:
    left = int(width * x0 / 28.0)
    right = max(left + 1, int(width * x1 / 28.0))
    top = int(height * y0 / 15.75)
    bottom = max(top + 1, int(height * y1 / 15.75))
    totals = [0, 0, 0]
    count = 0
    for y in range(top, min(bottom, height)):
        for x in range(left, min(right, width)):
            offset = (y * width + x) * 4
            first, second, third = payload[offset], payload[offset + 1], payload[offset + 2]
            rgb = (first, second, third) if fmt == "RGBA" else (third, second, first)
            for index in range(3):
                totals[index] += rgb[index]
            count += 1
    return tuple(total / max(1, count) for total in totals)


def verify_render(payload: bytes, width: int, height: int, fmt: str) -> tuple[int, float]:
    if len(payload) != width * height * 4:
        raise RuntimeError(f"render payload size {len(payload)} != {width * height * 4}")
    if fmt not in {"RGBA", "BGRA"}:
        raise RuntimeError(f"unexpected pixel format: {fmt}")
    unique = {payload[index:index + 4] for index in range(0, len(payload), 4)}
    if len(unique) < 32:
        raise RuntimeError(f"zoom {width}x{height}: only {len(unique)} RGBA values; gradient/background likely missing")

    gtop = pixel(payload, width, height, fmt, 8.0, 1.5)
    gbottom = pixel(payload, width, height, fmt, 8.0, 8.4)
    if gtop[0] - gtop[2] < 25:
        raise RuntimeError(f"zoom {width}x{height}: gradient start not red-dominant: {gtop}")
    if gbottom[2] - gbottom[0] < 20:
        raise RuntimeError(f"zoom {width}x{height}: gradient end not blue-dominant: {gbottom}")

    overlay = region_mean(payload, width, height, fmt, 6.0, 11.0, 4.5, 6.5)
    if overlay[1] - max(overlay[0], overlay[2]) < 12:
        raise RuntimeError(f"zoom {width}x{height}: transparent overlay not green-dominant: {overlay}")
    if overlay[0] < 10:
        raise RuntimeError(
            f"zoom {width}x{height}: overlay appears opaque rather than blended with gradient: {overlay}"
        )

    edge = pixel(payload, width, height, fmt, 27.2, 10.0)
    if not (edge[0] > 190 and edge[1] > 160 and edge[2] < 100):
        raise RuntimeError(f"zoom {width}x{height}: clipped edge shape not rendered at slide boundary: {edge}")
    interior = pixel(payload, width, height, fmt, 23.0, 10.0)
    if interior[0] > 190 and interior[1] > 160 and interior[2] < 100:
        raise RuntimeError(f"zoom {width}x{height}: edge shape bled outside its clipped bound: {interior}")

    return len(unique), overlay[1] - max(overlay[0], overlay[2])


def main() -> int:
    if len(sys.argv) != 4:
        print(
            "usage: visual_regression.py WORKER NORMALIZED.odp OUTPUT_DIR",
            file=sys.stderr,
        )
        return 2

    worker = Path(sys.argv[1]).resolve()
    fixture = Path(sys.argv[2]).resolve()
    output_dir = Path(sys.argv[3]).resolve()
    output_dir.mkdir(parents=True, exist_ok=True)
    export_pdf = output_dir / "present-visual-regression.pdf"
    export_odp = output_dir / "present-visual-regression.odp"
    export_pdf.unlink(missing_ok=True)
    export_odp.unlink(missing_ok=True)

    client = WorkerClient(worker)
    try:
        opened, _ = client.require_ok("open", path=str(fixture))
        slides = opened["result"]["slides"]
        if len(slides) != 1:
            raise RuntimeError(f"visual fixture did not open as one slide: {slides}")
        for width, height in SIZES:
            started = time.monotonic()
            rendered, payload = client.require_ok(
                "renderSlide", slideIndex=0, pixelWidth=width, pixelHeight=height
            )
            elapsed = time.monotonic() - started
            if elapsed > MAX_RENDER_SECONDS:
                raise RuntimeError(f"render {width}x{height} exceeded {MAX_RENDER_SECONDS}s: {elapsed:.2f}s")
            result = rendered["result"]
            unique, green_lead = verify_render(
                payload, result["pixelWidth"], result["pixelHeight"], result["pixelFormat"]
            )
            print(
                f"zoom_{width}x{height}=passed unique_rgba={unique} "
                f"overlay_green_lead={green_lead:.1f} render_seconds={elapsed:.3f}"
            )

        client.require_ok("saveAs", path=str(export_pdf), format="pdf")
        if not export_pdf.exists() or export_pdf.stat().st_size == 0:
            raise RuntimeError("PDF export from visual fixture is missing or empty")
        header = export_pdf.read_bytes()[:5]
        if header != b"%PDF-":
            raise RuntimeError(f"PDF export does not have a PDF header: {header!r}")
        print(f"pdf_export=passed bytes={export_pdf.stat().st_size}")

        client.require_ok("saveAs", path=str(export_odp), format="odp")
        if not export_odp.exists() or export_odp.stat().st_size == 0:
            raise RuntimeError("ODP export from visual fixture is missing or empty")
        client.require_ok("close")
        reopened, _ = client.require_ok("open", path=str(export_odp))
        if len(reopened["result"]["slides"]) != 1:
            raise RuntimeError("reopened exported visual fixture does not contain one slide")
        client.require_ok("close")
        print(f"odp_roundtrip=passed bytes={export_odp.stat().st_size}")
        print("visual_regression=passed")
        return 0
    finally:
        client.close()


if __name__ == "__main__":
    raise SystemExit(main())
