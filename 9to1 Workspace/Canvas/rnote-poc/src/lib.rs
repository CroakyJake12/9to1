//! Approved migration proof of concept for a renderer-neutral Rnote core.
//!
//! This crate deliberately depends on `rnote-engine` with default features disabled.
//! It must not enable Rnote's `ui` feature or depend on GTK/Libadwaita.

pub mod ffi;

use std::collections::{HashMap, HashSet};
use std::fs::{self, File};
use std::path::Path;
use std::time::Instant;
#[cfg(test)]
use std::time::{SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result};
use nalgebra::Vector2;
use rnote_compose::penevent::PenEvent;
use rnote_compose::penpath::Element;
use rnote_compose::style::smooth::SmoothOptions;
use rnote_compose::style::textured::TexturedOptions;
use rnote_compose::utils::{add_xml_header, wrap_svg_root};
use rnote_compose::builders::{PenPathBuilderType, ShapeBuilderType};
use rnote_compose::Color;
use rnote_engine::engine::export::{DocExportFormat, DocExportPrefs};
use rnote_engine::engine::{EngineConfig, EngineConfigShared};
use rnote_engine::engine::EngineSnapshot;
use rnote_engine::engine::import::{PdfImportPagesType, PdfImportPrefs, XoppImportPrefs};
use rnote_engine::store::chrono_comp::StrokeLayer;
use rnote_engine::strokes::{BitmapImage, VectorImage, resize::ImageSizeOption};
use rnote_engine::document::Layout;
use rnote_engine::store::StrokeKey;
use rnote_engine::fileformats::{FileFormatLoader, xoppformat::XoppFile};
use rnote_engine::strokes::Stroke;
use rnote_compose::shapes::Shapeable;
use slotmap::Key;
use std::sync::Arc;
use std::io::Read;
use rnote_engine::pens::pensconfig::brushconfig::BrushStyle;
use rnote_engine::pens::pensconfig::eraserconfig::{EraserConfig, EraserStyle};
use rnote_engine::pens::{PenMode, PenStyle};
use rnote_engine::Engine;

/// One normalized CakeOS/HUI pointer sample in Canvas document coordinates.
///
/// Tilt remains in the CakeOS boundary because Rnote 0.14.2 only accepts position
/// and pressure in its core `Element` type. Keeping tilt here prevents a lossy
/// public API if the engine is extended later.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CanvasPointerSample {
    pub x: f64,
    pub y: f64,
    pub pressure: f64,
    pub tilt_x: f64,
    pub tilt_y: f64,
}

impl CanvasPointerSample {
    pub fn new(x: f64, y: f64, pressure: f64) -> Self {
        Self {
            x,
            y,
            pressure: pressure.clamp(0.0, 1.0),
            tilt_x: 0.0,
            tilt_y: 0.0,
        }
    }

    fn rnote_element(self) -> Element {
        Element::new(Vector2::new(self.x, self.y), self.pressure)
    }
}

/// Rnote tool styles exposed at the CakeOS boundary.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum CanvasTool {
    #[default]
    Pen,
    Highlighter,
    Eraser,
    Selector,
    Shape,
}

impl CanvasTool {
    fn rnote_pen_style(self) -> PenStyle {
        match self {
            Self::Pen | Self::Highlighter => PenStyle::Brush,
            Self::Eraser => PenStyle::Eraser,
            Self::Selector => PenStyle::Selector,
            Self::Shape => PenStyle::Shaper,
        }
    }
}

/// Rnote's concrete shape builders. The shape pen is not emulated by CakeOS.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum CanvasShape {
    #[default]
    Rectangle,
    Ellipse,
    Line,
    Arrow,
}

impl CanvasShape {
    fn rnote_builder(self) -> ShapeBuilderType {
        match self {
            Self::Rectangle => ShapeBuilderType::Rectangle,
            Self::Ellipse => ShapeBuilderType::Ellipse,
            Self::Line => ShapeBuilderType::Line,
            Self::Arrow => ShapeBuilderType::Arrow,
        }
    }
}

/// Per-tool stroke appearance owned by CakeOS and applied to Rnote's live pen
/// configuration. Only tools with a real engine style slot are configurable;
/// anything else is rejected at the boundary rather than silently ignored.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CanvasPenStyle {
    /// sRGB + alpha, each channel in 0.0..=1.0.
    pub color: [f64; 4],
    /// Stroke width in Rnote document units, 0.5..=200.0.
    pub width: f64,
}

impl CanvasPenStyle {
    pub const MIN_WIDTH: f64 = 0.5;
    pub const MAX_WIDTH: f64 = 200.0;

    fn from_smooth(options: &SmoothOptions) -> Self {
        let color = options.stroke_color.unwrap_or(Color::BLACK);
        Self {
            color: [color.r, color.g, color.b, color.a],
            width: options.stroke_width,
        }
    }

    pub(crate) fn validate(self) -> Result<()> {
        for channel in self.color {
            if !channel.is_finite() || !(0.0..=1.0).contains(&channel) {
                anyhow::bail!("Canvas pen color channels must be finite and within 0.0..=1.0");
            }
        }
        if !self.width.is_finite() || !(Self::MIN_WIDTH..=Self::MAX_WIDTH).contains(&self.width) {
            anyhow::bail!("Canvas pen width must be finite and within 0.5..=200.0");
        }
        Ok(())
    }

    fn apply_to(&self, options: &mut SmoothOptions) {
        options.stroke_color = Some(Color {
            r: self.color[0],
            g: self.color[1],
            b: self.color[2],
            a: self.color[3],
        });
        options.stroke_width = self.width;
        options.update_piet_stroke_style();
    }
}

/// Camera state expressed in Canvas document coordinates.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CanvasViewport {
    pub center_x: f64,
    pub center_y: f64,
    pub zoom: f64,
}

/// Coordinate space used by all stable Canvas bridge geometry in this PoC.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasCoordinateSpace {
    Document,
}

/// Renderer-neutral format exposed to HUI.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasRenderFormat {
    Svg,
}

impl CanvasRenderFormat {
    pub const fn mime_type(self) -> &'static str {
        match self {
            Self::Svg => "image/svg+xml",
        }
    }
}

/// Document-space bounds represented by a render frame.
///
/// Rnote normalizes exported SVG coordinates to a zero-based viewBox. These
/// bounds retain the corresponding original Canvas document-space rectangle so
/// HUI can map input and viewport state to the normalized renderer payload.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CanvasDocumentBounds {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

/// Stable renderer-neutral payload for HUI composition.
///
/// HUI owns viewport pan/zoom and surface-to-document transforms. The bytes are
/// intentionally whole-document SVG for this first slice; dirty-region/tile
/// output is a later performance boundary.
#[derive(Debug, Clone, PartialEq)]
pub struct CanvasRenderFrame {
    pub format: CanvasRenderFormat,
    pub coordinate_space: CanvasCoordinateSpace,
    pub bounds: CanvasDocumentBounds,
    pub bytes: Vec<u8>,
}

impl CanvasRenderFrame {
    pub const fn mime_type(&self) -> &'static str {
        self.format.mime_type()
    }
}

/// Style slots mirrored from Rnote's live pen configuration.
struct SeededStyles {
    pen: CanvasPenStyle,
    marker: CanvasPenStyle,
    shaper: CanvasPenStyle,
    eraser_width: f64,
    eraser_split_colliding: bool,
}

fn seed_styles(config: &EngineConfigShared) -> SeededStyles {
    let config = config.read();
    SeededStyles {
        pen: CanvasPenStyle::from_smooth(&config.pens_config.brush_config.solid_options),
        marker: CanvasPenStyle::from_smooth(&config.pens_config.brush_config.marker_options),
        shaper: CanvasPenStyle::from_smooth(&config.pens_config.shaper_config.smooth_options),
        eraser_width: config.pens_config.eraser_config.width,
        eraser_split_colliding: matches!(
            config.pens_config.eraser_config.style,
            EraserStyle::SplitCollidingStrokes
        ),
    }
}
/// Smallest engine boundary intended to prove that Rnote can run beneath HUI
/// without embedding `rnote-ui`.
#[derive(Debug)]
pub struct HeadlessCanvasEngine {
    engine: Engine,
    stroke_active: bool,
    tool: CanvasTool,
    shape: CanvasShape,
    texture_seed: Option<u32>,
    pen_style: CanvasPenStyle,
    marker_style: CanvasPenStyle,
    shaper_style: CanvasPenStyle,
    eraser_width: f64,
    eraser_split_colliding: bool,
    config: EngineConfigShared,
}

impl Default for HeadlessCanvasEngine {
    fn default() -> Self {
        Self::new()
    }
}

impl HeadlessCanvasEngine {
    /// Bound immutable bridge enumeration independently of caller-supplied counts.
    pub const MAXIMUM_STROKE_KEYS: usize = 1_000_000;
    pub const MAXIMUM_IMPORT_PAYLOAD_BYTES: usize = 256 * 1024 * 1024;

    pub fn new() -> Self {
        let mut engine = Engine::default();
        let config = EngineConfigShared::from(EngineConfig::default());
        // Keep Rnote's configuration private to the engine while retaining the
        // shared handle needed to select its real marker and shape builders.
        let _ = engine.install_config(&config, None);
        // Seed CakeOS style slots from the live engine configuration so the
        // defaults render exactly as before any explicit style change.
        let seeded = seed_styles(&config);
        let mut canvas = Self {
            engine,
            stroke_active: false,
            tool: CanvasTool::Pen,
            shape: CanvasShape::Rectangle,
            texture_seed: None,
            pen_style: seeded.pen,
            marker_style: seeded.marker,
            shaper_style: seeded.shaper,
            eraser_width: seeded.eraser_width,
            eraser_split_colliding: seeded.eraser_split_colliding,
            config,
        };
        canvas.configure_tool();
        canvas
    }

    fn send_pen_event(&mut self, event: PenEvent) {
        let _ = self.engine.handle_pen_event(event, Some(PenMode::Pen), Instant::now());
    }

    pub fn tool(&self) -> CanvasTool {
        self.tool
    }

    /// Change the tool used by subsequent stroke events. Tool changes are kept
    /// outside an active stroke so one gesture cannot change interpretation midway.
    pub fn set_tool(&mut self, tool: CanvasTool) -> Result<()> {
        if self.stroke_active {
            anyhow::bail!("cannot change Canvas stroke tool while a stroke is active");
        }
        self.tool = tool;
        self.texture_seed = None;
        self.configure_tool();
        Ok(())
    }

    /// Select the builder used by Rnote's shape pen.
    pub fn set_shape(&mut self, shape: CanvasShape) -> Result<()> {
        if self.stroke_active {
            anyhow::bail!("cannot change Canvas shape while a stroke is active");
        }
        self.shape = shape;
        if self.tool == CanvasTool::Shape {
            self.configure_tool();
        }
        Ok(())
    }

    /// Set a repeatable grain for this pen or shape only. Selecting another
    /// instrument returns to its ordinary style, including on an older client.
    pub fn set_texture(&mut self, seed: u32) -> Result<()> {
        if self.stroke_active || !matches!(self.tool, CanvasTool::Pen | CanvasTool::Shape) {
            anyhow::bail!("Texture needs an idle pen or shape");
        }
        self.texture_seed = Some(seed);
        self.configure_tool();
        Ok(())
    }

    fn configure_tool(&mut self) {
        {
            let mut config = self.config.write();
            // The host replays captured document samples in one batch. Rnote's
            // modeled builder derives velocity from delivery times, which are
            // unrelated to the original pointer times here. Use the donor's
            // point-preserving builder for new ink. Existing native paths, tool
            // styles, pressure samples, erasers and shapes are unchanged.
            config.pens_config.brush_config.builder_type = PenPathBuilderType::Simple;
            config.pens_config.brush_config.style = if self.tool == CanvasTool::Highlighter {
                BrushStyle::Marker
            } else {
                BrushStyle::Solid
            };
            config.pens_config.shaper_config.builder_type = self.shape.rnote_builder();
            self.pen_style
                .apply_to(&mut config.pens_config.brush_config.solid_options);
            self.marker_style
                .apply_to(&mut config.pens_config.brush_config.marker_options);
            self.shaper_style
                .apply_to(&mut config.pens_config.shaper_config.smooth_options);
            config.pens_config.brush_config.replay_seed = None;
            config.pens_config.shaper_config.textured_options = None;
            if let Some(seed) = self.texture_seed {
                let style = if self.tool == CanvasTool::Shape {
                    &config.pens_config.shaper_config.smooth_options
                } else {
                    &config.pens_config.brush_config.solid_options
                };
                let texture = TexturedOptions {
                    stroke_color: style.stroke_color,
                    stroke_width: style.stroke_width,
                    seed: Some(u64::from(seed)),
                    ..TexturedOptions::default()
                };
                if self.tool == CanvasTool::Shape {
                    config.pens_config.shaper_config.textured_options = Some(texture);
                } else {
                    let pen = &mut config.pens_config.brush_config;
                    pen.style = BrushStyle::Textured;
                    pen.replay_seed = texture.seed;
                    pen.textured_options = texture;
                }
            }
            config.pens_config.eraser_config.width = self.eraser_width;
            config.pens_config.eraser_config.style = if self.eraser_split_colliding {
                EraserStyle::SplitCollidingStrokes
            } else {
                EraserStyle::TrashCollidingStrokes
            };
        }
        let _ = self.engine.change_pen_mode(PenMode::Pen);
        let _ = self.engine.change_pen_style(self.tool.rnote_pen_style());
    }

    /// Current style slot for a configurable tool (pen, highlighter, shape).
    pub fn pen_style(&self, tool: CanvasTool) -> Option<CanvasPenStyle> {
        match tool {
            CanvasTool::Pen => Some(self.pen_style),
            CanvasTool::Highlighter => Some(self.marker_style),
            CanvasTool::Shape => Some(self.shaper_style),
            _ => None,
        }
    }

    /// Change the stroke color/width used by subsequent strokes of a
    /// configurable tool. Rejected for tools without an engine style slot,
    /// while a stroke is active, or for out-of-range values.
    pub fn set_pen_style(&mut self, tool: CanvasTool, style: CanvasPenStyle) -> Result<()> {
        if !matches!(
            tool,
            CanvasTool::Pen | CanvasTool::Highlighter | CanvasTool::Shape
        ) {
            anyhow::bail!("Canvas tool has no configurable stroke style");
        }
        if self.stroke_active {
            anyhow::bail!("cannot change Canvas pen style while a stroke is active");
        }
        style.validate()?;
        match tool {
            CanvasTool::Pen => self.pen_style = style,
            CanvasTool::Highlighter => self.marker_style = style,
            CanvasTool::Shape => self.shaper_style = style,
            _ => unreachable!("tool checked above"),
        }
        self.configure_tool();
        Ok(())
    }

    /// Current eraser width and split-colliding behaviour.
    pub fn eraser(&self) -> (f64, bool) {
        (self.eraser_width, self.eraser_split_colliding)
    }

    /// Change eraser width (1.0..=500.0, matching Rnote limits) and whether
    /// colliding strokes are split instead of trashed. Applies to subsequent
    /// eraser strokes; rejected while a stroke is active.
    pub fn set_eraser(&mut self, width: f64, split_colliding: bool) -> Result<()> {
        if self.stroke_active {
            anyhow::bail!("cannot change Canvas eraser while a stroke is active");
        }
        if !width.is_finite()
            || !(EraserConfig::WIDTH_MIN..=EraserConfig::WIDTH_MAX).contains(&width)
        {
            anyhow::bail!("Canvas eraser width must be finite and within 1.0..=500.0");
        }
        self.eraser_width = width;
        self.eraser_split_colliding = split_colliding;
        self.configure_tool();
        Ok(())
    }

    /// Begin a freehand stroke. Device arbitration (mouse/touch/stylus/palm
    /// rejection) intentionally stays above this adapter in HUI.
    pub fn begin_stroke(&mut self, sample: CanvasPointerSample) -> Result<()> {
        if self.stroke_active {
            anyhow::bail!("a Canvas stroke is already active");
        }

        self.send_pen_event(PenEvent::Down {
            element: sample.rnote_element(),
            modifier_keys: HashSet::new(),
        });
        self.stroke_active = true;
        Ok(())
    }

    /// Append a pressure-sensitive sample to the active stroke.
    pub fn update_stroke(&mut self, sample: CanvasPointerSample) -> Result<()> {
        if !self.stroke_active {
            anyhow::bail!("cannot update a Canvas stroke before begin_stroke");
        }

        self.send_pen_event(PenEvent::Down {
            element: sample.rnote_element(),
            modifier_keys: HashSet::new(),
        });
        Ok(())
    }

    /// Finalize the active stroke at the supplied release sample.
    pub fn end_stroke(&mut self, sample: CanvasPointerSample) -> Result<()> {
        if !self.stroke_active {
            anyhow::bail!("cannot end a Canvas stroke before begin_stroke");
        }

        self.send_pen_event(PenEvent::Up {
            element: sample.rnote_element(),
            modifier_keys: HashSet::new(),
        });
        self.stroke_active = false;
        Ok(())
    }

    pub fn stroke_active(&self) -> bool {
        self.stroke_active
    }

    pub fn can_undo(&self) -> bool {
        self.engine.can_undo()
    }

    pub fn can_redo(&self) -> bool {
        self.engine.can_redo()
    }

    /// Undo one completed Canvas operation. History changes are rejected while a
    /// stroke is active so HUI cannot create an ambiguous partial-stroke state.
    pub fn undo(&mut self) -> Result<bool> {
        if self.stroke_active {
            anyhow::bail!("cannot undo while a Canvas stroke is active");
        }
        if !self.engine.can_undo() {
            return Ok(false);
        }

        let _ = self.engine.undo(Instant::now());
        Ok(true)
    }

    /// Redo one completed Canvas operation. History changes are rejected while a
    /// stroke is active for the same lifecycle reason as `undo`.
    pub fn redo(&mut self) -> Result<bool> {
        if self.stroke_active {
            anyhow::bail!("cannot redo while a Canvas stroke is active");
        }
        if !self.engine.can_redo() {
            return Ok(false);
        }

        let _ = self.engine.redo(Instant::now());
        Ok(true)
    }

    /// Convenience helper for tests/importers that already have a complete stroke.
    pub fn draw_stroke(&mut self, samples: &[CanvasPointerSample]) -> Result<()> {
        if samples.len() < 2 {
            anyhow::bail!("a stroke requires at least two pointer samples");
        }

        self.begin_stroke(samples[0])?;
        for sample in &samples[1..samples.len() - 1] {
            self.update_stroke(*sample)?;
        }
        self.end_stroke(*samples.last().expect("length checked above"))
    }

    /// Current storage/document extent. This is intentionally distinct from a
    /// render frame's content/page bounds in Rnote Infinite layout.
    pub fn document_bounds(&self) -> CanvasDocumentBounds {
        CanvasDocumentBounds {
            x: self.engine.document.x,
            y: self.engine.document.y,
            width: self.engine.document.width,
            height: self.engine.document.height,
        }
    }

    /// Change the Rnote camera's viewport size without affecting document coordinates.
    pub fn set_viewport_size(&mut self, width: f64, height: f64) -> Result<()> {
        if !width.is_finite() || !height.is_finite() || width <= 0.0 || height <= 0.0 {
            anyhow::bail!("Canvas viewport size must be finite and positive");
        }
        let _ = self.engine.camera.set_size(Vector2::new(width, height));
        Ok(())
    }

    /// Set the real Rnote camera zoom. Rnote clamps supported zoom bounds itself.
    pub fn zoom_to(&mut self, zoom: f64) -> Result<()> {
        if !zoom.is_finite() || zoom <= 0.0 {
            anyhow::bail!("Canvas zoom must be finite and positive");
        }
        let _ = self.engine.camera.zoom_to(zoom);
        Ok(())
    }

    /// Pan the real Rnote camera in Canvas document coordinates.
    pub fn pan_by(&mut self, delta_x: f64, delta_y: f64) -> Result<()> {
        if !delta_x.is_finite() || !delta_y.is_finite() {
            anyhow::bail!("Canvas pan deltas must be finite");
        }
        let center = self.engine.camera.viewport_center();
        let _ = self.engine.camera.set_viewport_center(center + Vector2::new(delta_x, delta_y));
        Ok(())
    }

    pub fn set_viewport_center(&mut self, center_x: f64, center_y: f64) -> Result<()> {
        if !center_x.is_finite() || !center_y.is_finite() {
            anyhow::bail!("Canvas viewport center must be finite");
        }
        let _ = self.engine.camera.set_viewport_center(Vector2::new(center_x, center_y));
        Ok(())
    }

    pub fn viewport(&self) -> CanvasViewport {
        let center = self.engine.camera.viewport_center();
        CanvasViewport {
            center_x: center.x,
            center_y: center.y,
            zoom: self.engine.camera.zoom(),
        }
    }

    /// Produce renderer-neutral SVG bytes using the engine export path.
    /// This is the first HUI-consumable rendering proof; viewport tile exposure
    /// remains a later optimization rather than importing GTK/GSK into HUI.
    pub async fn export_svg(&self) -> Result<Vec<u8>> {
        let prefs = DocExportPrefs {
            export_format: DocExportFormat::Svg,
            ..DocExportPrefs::default()
        };

        self.engine
            .export_doc("CakeOS Canvas PoC".to_string(), Some(prefs))
            .await
            .context("Rnote SVG export channel closed")?
            .context("Rnote SVG export failed")
    }

    /// The Canvas document includes the paper, grid and original page origin.
    pub async fn render_frame(&self) -> Result<CanvasRenderFrame> {
        self.render_content(false)
    }

    /// A shared selection must not paint opaque paper over other objects.
    /// Preserve its document origin while Rnote normalizes the SVG view box.
    fn render_content(&self, selection: bool) -> Result<CanvasRenderFrame> {
        let prefs = DocExportPrefs {
            export_format: DocExportFormat::Svg,
            ..DocExportPrefs::default()
        };
        let mut content = self.engine.extract_document_content();
        if selection {
            // StrokeContent computes the union of its non-trashed strokes when
            // no document bounds are supplied. This includes the actual nib.
            content.bounds = None;
            content.background = None;
        }
        let source_bounds = content
            .bounds()
            .context("Rnote document content has no renderable bounds")?;
        let generated = content
            .gen_svg(
                !selection && prefs.with_background,
                !selection && prefs.with_pattern,
                !selection && prefs.optimize_printing,
                0.0,
            )?
            .context("Rnote document SVG generation returned no content")?;
        let bytes = add_xml_header(
            wrap_svg_root(
                generated.svg_data.as_str(),
                Some(generated.bounds),
                Some(generated.bounds),
                false,
            )
            .as_str(),
        )
        .into_bytes();
        let bounds = CanvasDocumentBounds {
            x: source_bounds.mins[0],
            y: source_bounds.mins[1],
            width: source_bounds.maxs[0] - source_bounds.mins[0],
            height: source_bounds.maxs[1] - source_bounds.mins[1],
        };

        Ok(CanvasRenderFrame {
            format: CanvasRenderFormat::Svg,
            coordinate_space: CanvasCoordinateSpace::Document,
            bounds,
            bytes,
        })
    }

    /// Paint the document directly with Rnote. This keeps bitmap pages out
    /// of the SVG importer and retains document-space coordinates for input.
    fn paint_pixels(&self, edge: u32, selection: bool) -> Result<(CanvasDocumentBounds, u32, u32, Vec<u8>)> {
        if self.stroke_active || !(1..=4096).contains(&edge) {
            anyhow::bail!("Finish the current stroke before painting a bounded frame");
        }
        let mut content = self.engine.extract_document_content();
        if selection {
            content.bounds = None;
            content.background = None;
        }
        let mut bounds = content.bounds().context("Empty drawing")?;
        let size = bounds.extents();
        if (0..2).any(|i| !bounds.mins[i].is_finite() || !bounds.maxs[i].is_finite()
            || !size[i].is_finite() || !(0.0..=1_000_000.0).contains(&size[i])) {
            anyhow::bail!("Unsupported document bounds");
        }
        // Image::gen_with_cairo pads by one logical unit in each direction.
        let scale = (f64::from(edge) / (size.max() + 2.0)).min(if selection { 3.0 } else { 8.0 });
        for i in 0..2 {
            if (size[i] + 2.0) * scale < 1.0 {
                bounds.maxs[i] = bounds.mins[i] + 1.0 / scale - 2.0;
            }
        }
        let image = rnote_engine::Image::gen_with_cairo(
            |cx| content.draw_to_cairo(cx, !selection, !selection, false, 0.0, scale),
            bounds, scale,
        )?;
        image.assert_valid()?;
        let extent = image.rect.bounds();
        let mut pixels = image.data.to_vec();
        if !matches!(image.memory_format, rnote_engine::image::ImageMemoryFormat::R8g8b8a8Premultiplied)
            || image.pixel_width > edge || image.pixel_height > edge
            || pixels.len() != image.pixel_width as usize * image.pixel_height as usize * 4 {
            anyhow::bail!("Unexpected image format");
        }
        for pixel in pixels.chunks_exact_mut(4) {
            pixel.swap(0, 2);
        }
        let frame = CanvasDocumentBounds {
            x: extent.mins.x, y: extent.mins.y,
            width: extent.extents().x, height: extent.extents().y,
        };
        Ok((frame, image.pixel_width, image.pixel_height, pixels))
    }

    /// Save a native Rnote payload for compatibility/interchange testing.
    pub async fn save_rnote(&self) -> Result<Vec<u8>> {
        self.engine
            .save_as_rnote_bytes("canvas-poc.rnote".to_string())
            .await
            .context("Rnote save channel closed")?
            .context("Rnote save failed")
    }

    /// Native slotmap identities from Rnote's public, non-trashed snapshot.
    /// Reading must never mutate the store or its undo history.
    pub fn stroke_keys(&self) -> Result<Vec<u64>> {
        if self.stroke_active { anyhow::bail!("Cannot enumerate an unfinished stroke"); }
        let snapshot = self.engine.take_snapshot();
        if snapshot.stroke_components.len() > Self::MAXIMUM_STROKE_KEYS {
            anyhow::bail!("Rnote snapshot exceeds the native stroke-key budget");
        }
        let mut keys: Vec<_> = snapshot.stroke_components.keys()
            .map(|key| key.data().as_ffi()).collect();
        keys.sort_unstable();
        Ok(keys)
    }

    fn rendered_keys(snapshot: &EngineSnapshot) -> Result<Vec<StrokeKey>> {
        if snapshot.stroke_components.len() > Self::MAXIMUM_STROKE_KEYS {
            anyhow::bail!("Rnote snapshot exceeds the native stroke-key budget");
        }
        let mut keys: Vec<_> = snapshot.stroke_components.keys().collect();
        // The donor orders first by StrokeLayer, then its monotonic chronology.
        // ChronoComponent::Ord exposes the latter without accessing private t.
        // Refuse incomplete/tied chronology rather than inventing a render order.
        for key in &keys {
            if !snapshot.chrono_components.contains_key(*key) {
                anyhow::bail!("Rnote snapshot has no chronology for a live stroke");
            }
        }
        keys.sort_unstable_by(|left, right| {
            let left = &snapshot.chrono_components[*left];
            let right = &snapshot.chrono_components[*right];
            left.layer.cmp(&right.layer).then_with(|| left.cmp(right))
        });
        for pair in keys.windows(2) {
            if snapshot.chrono_components[pair[0]] == snapshot.chrono_components[pair[1]] {
                anyhow::bail!("Rnote snapshot has ambiguous live-stroke chronology");
            }
        }
        Ok(keys)
    }

    /// Retain the donor's layer/chronological rendering order, not slotmap order.
    pub fn rendered_stroke_keys(&self) -> Result<Vec<u64>> {
        if self.stroke_active { anyhow::bail!("Cannot order an unfinished stroke"); }
        Ok(Self::rendered_keys(&self.engine.take_snapshot())?.into_iter()
            .map(|key| key.data().as_ffi()).collect())
    }

    /// Resolve the topmost genuine donor hitbox. A miss is None, not an error.
    pub fn quick_erase_target(&self, x: f64, y: f64) -> Result<Option<u64>> {
        if self.stroke_active { anyhow::bail!("Cannot target an unfinished stroke"); }
        if !x.is_finite() || !y.is_finite() {
            anyhow::bail!("Quick erase coordinates must be finite");
        }
        let snapshot = self.engine.take_snapshot();
        for key in Self::rendered_keys(&snapshot)?.into_iter().rev() {
            if snapshot.stroke_components[key].hitboxes().iter().any(|bounds| {
                // The donor's AABB contains_local_point uses these inclusive bounds.
                bounds.mins[0] <= x && x <= bounds.maxs[0]
                    && bounds.mins[1] <= y && y <= bounds.maxs[1]
            }) {
                return Ok(Some(key.data().as_ffi()));
            }
        }
        Ok(None)
    }

    /// Export selected native entities without changing the original engine.
    /// A detached snapshot retains actual slotmap keys, styles, paths and camera.
    /// Loading that detached EXPORT engine does not replace live store/history.
    pub async fn export_selected_strokes(&self, keys: &[u64]) -> Result<Vec<u8>> {
        if self.stroke_active { anyhow::bail!("Cannot export an unfinished stroke"); }
        if keys.is_empty() || keys.len() > Self::MAXIMUM_STROKE_KEYS {
            anyhow::bail!("Native selection must contain a bounded nonempty key set");
        }
        let requested: HashSet<_> = keys.iter().copied().collect();
        if requested.len() != keys.len() || requested.contains(&0) {
            anyhow::bail!("Native selection requires unique nonzero keys");
        }
        let mut snapshot = self.engine.take_snapshot();
        if snapshot.stroke_components.len() > Self::MAXIMUM_STROKE_KEYS {
            anyhow::bail!("Rnote snapshot exceeds the native stroke-key budget");
        }
        let present: HashSet<_> = snapshot.stroke_components.keys()
            .map(|key| key.data().as_ffi()).collect();
        if !requested.is_subset(&present) {
            anyhow::bail!("Native selection contains a foreign, trashed or stale key");
        }
        Arc::make_mut(&mut snapshot.stroke_components)
            .retain(|key, _| requested.contains(&key.data().as_ffi()));
        Arc::make_mut(&mut snapshot.chrono_components)
            .retain(|key, _| requested.contains(&key.data().as_ffi()));
        Self::from_snapshot(snapshot).save_rnote().await
    }

    /// Mutate the SAME donor store/history; never replace the live snapshot.
    pub fn delete_stroke(&mut self, key: u64) -> Result<()> {
        if self.stroke_active || key == 0 { anyhow::bail!("Finish the gesture and retain a live native key"); }
        self.engine.settle_headless_render_tasks()?;
        let key = StrokeKey::from(slotmap::KeyData::from_ffi(key));
        let _ = self.engine.trash_stroke_key(key, Instant::now())?;
        Ok(())
    }

    /// A genuine zero delta preserves donor redo and records no new history.
    pub fn translate_stroke(&mut self, key: u64, x: f64, y: f64) -> Result<bool> {
        if self.stroke_active || key == 0 || !x.is_finite() || !y.is_finite() {
            anyhow::bail!("Invalid or unfinished native stroke translation");
        }
        self.engine.settle_headless_render_tasks()?;
        let key = StrokeKey::from(slotmap::KeyData::from_ffi(key));
        Ok(self.engine.translate_stroke_key(key, Vector2::new(x, y), Instant::now())?.is_some())
    }

    /// Materialize genuine SplitColliding on a detached COW donor. Lineage is
    /// captured inside the donor's split/insertion, then composed across samples.
    /// The original engine, native keys and undo/redo history remain untouched.
    pub async fn split_erase_candidate(&self, samples: &[CanvasPointerSample], width: f64) -> Result<(Vec<u8>, Vec<u8>)> {
        const MAX_ENTITIES: usize = 16_384;
        const MAX_CHANGES: usize = 1_024;
        const MAX_PATH_SEGMENTS: usize = 8_192;
        const MAX_RECEIPT: usize = 64 * 1024 * 1024;
        if self.stroke_active || samples.len() < 2 || samples.len() > Self::MAXIMUM_STROKE_KEYS
            || !width.is_finite() || !(1.0..=500.0).contains(&width)
            || samples.iter().any(|sample| !sample.x.is_finite() || !sample.y.is_finite()
                || !sample.pressure.is_finite() || !(0.0..=1.0).contains(&sample.pressure)
                || !sample.tilt_x.is_finite() || !sample.tilt_y.is_finite()) {
            anyhow::bail!("Invalid or unfinished bounded split gesture");
        }
        let before = self.engine.take_snapshot();
        let before_order = Self::rendered_keys(&before)?;
        if before_order.len() > MAX_ENTITIES || samples.len().checked_mul(before_order.len().max(1))
            .is_none_or(|work| work > 2_000_000) {
            anyhow::bail!("Split proposal exceeds the native entity/work budget");
        }
        let mut detached = Self::from_snapshot(before.clone());
        let mut origins: HashMap<StrokeKey, (StrokeKey, usize)> = before_order.iter()
            .map(|key| (*key, (*key, 0))).collect();
        for sample in samples {
            let trace = detached.engine.split_strokes_traced_at(sample.rnote_element(), width, Instant::now())?;
            for row in trace {
                let (source, offset) = *origins.get(&row.source_key)
                    .ok_or_else(|| anyhow::anyhow!("Donor split returned an untraced parent"))?;
                let offset = offset.checked_add(row.source_segment_offset)
                    .ok_or_else(|| anyhow::anyhow!("Donor split lineage offset overflow"))?;
                origins.insert(row.native_key, (source, offset));
            }
            if origins.len() > MAX_ENTITIES * 2 {
                anyhow::bail!("Split intermediate lineage budget exceeded");
            }
        }
        // Join the detached donor's genuine pending results before capturing its
        // final bytes; no renderer-ready/native-acceptance claim is inferred.
        detached.engine.settle_headless_render_tasks()?;
        let after = detached.engine.take_snapshot();
        let after_order = Self::rendered_keys(&after)?;
        if after_order.len() > MAX_ENTITIES { anyhow::bail!("Split result entity budget exceeded"); }
        let removed: Vec<u64> = before_order.iter().filter(|key| !after.stroke_components.contains_key(**key))
            .map(|key| key.data().as_ffi()).collect();
        let mut changes = Vec::new();
        let mut segment_budget = 131_072usize;
        for key in &after_order {
            let stroke = &after.stroke_components[*key];
            if let Some(previous) = before.stroke_components.get(*key) {
                if serde_json::to_value(previous.as_ref())? == serde_json::to_value(stroke.as_ref())? { continue; }
            }
            let (source_key, offset) = *origins.get(key)
                .ok_or_else(|| anyhow::anyhow!("Donor split changed an entity without lineage"))?;
            let source = before.stroke_components.get(source_key)
                .ok_or_else(|| anyhow::anyhow!("Donor split source is not an original entity"))?;
            let (Stroke::BrushStroke(brush), Stroke::BrushStroke(original)) = (stroke.as_ref(), source.as_ref()) else {
                anyhow::bail!("Changed split entities must retain genuine donor penpaths");
            };
            let count = brush.path.segments.len();
            let end = offset.checked_add(count).ok_or_else(|| anyhow::anyhow!("Split path offset overflow"))?;
            if count == 0 || count > MAX_PATH_SEGMENTS || end > original.path.segments.len() || count > segment_budget {
                anyhow::bail!("Split retained path budget or source witness is invalid");
            }
            segment_budget -= count;
            let start = if offset == 0 { original.path.start } else { original.path.segments[offset - 1].end() };
            let expected = rnote_compose::PenPath::new_w_segments(start, original.path.segments[offset..end].to_vec());
            let layer = after.chrono_components.get(*key).ok_or_else(|| anyhow::anyhow!("Split result layer missing"))?.layer;
            let source_layer = before.chrono_components.get(source_key).ok_or_else(|| anyhow::anyhow!("Split original layer missing"))?.layer;
            if serde_json::to_value(&expected)? != serde_json::to_value(&brush.path)?
                || serde_json::to_value(&original.style)? != serde_json::to_value(&brush.style)? || layer != source_layer {
                anyhow::bail!("Split path/style/layer does not match its exact retained donor source slice");
            }
            changes.push(serde_json::json!({
                "nativeKey": key.data().as_ffi(), "sourceNativeKey": source_key.data().as_ffi(),
                "isNew": !before.stroke_components.contains_key(*key),
                "matchingSourceSegmentOffsets": [offset], "path": &brush.path, "style": &brush.style, "layer": layer
            }));
        }
        if changes.len() + removed.len() > MAX_CHANGES { anyhow::bail!("Split affected entity budget exceeded"); }
        let before_layers: Result<Vec<_>> = before_order.iter().map(|key| {
            let layer = before.chrono_components.get(*key).ok_or_else(|| anyhow::anyhow!("Original native layer missing"))?.layer;
            Ok(serde_json::json!({"nativeKey": key.data().as_ffi(), "layer": layer}))
        }).collect();
        let receipt = serde_json::to_vec(&serde_json::json!({
            "schemaVersion": 1, "geometry": "exact-retained-donor-penpath",
            "samplesRole": "original-input-provenance-not-fragment-polyline",
            "beforeRenderKeys": before_order.iter().map(|key| key.data().as_ffi()).collect::<Vec<_>>(),
            "beforeLayers": before_layers?,
            "afterRenderKeys": after_order.iter().map(|key| key.data().as_ffi()).collect::<Vec<_>>(),
            "removedKeys": removed, "changes": changes
        }))?;
        if receipt.len() > MAX_RECEIPT { anyhow::bail!("Split receipt byte budget exceeded"); }
        let native = detached.save_rnote().await?;
        if native.len() > Self::MAXIMUM_IMPORT_PAYLOAD_BYTES { anyhow::bail!("Split native payload byte budget exceeded"); }
        Ok((native, receipt))
    }

    /// Preserve Rnote's real Xournal++ importer rather than interpreting its XML here.
    pub async fn from_xopp(bytes: Vec<u8>, dpi: f64) -> Result<Self> {
        if !dpi.is_finite() || !(1.0..=2400.0).contains(&dpi) {
            anyhow::bail!("Xournal++ import DPI must be finite and within 1..=2400");
        }
        // The pinned donor snapshot importer logs and skips failed per-entity
        // conversions. Refuse any such loss before creating/publishing a native
        // engine by running the SAME public donor converters on this owned input.
        // This repeats conversion work for imports; it is not another importer.
        let background = Self::preflight_xopp_entities(&bytes, dpi)?;
        let mut snapshot = EngineSnapshot::load_from_xopp_bytes(bytes, XoppImportPrefs { dpi })
            .await.context("Rnote Xournal++ snapshot load failed")?;
        if !snapshot.document.width.is_finite() || !snapshot.document.height.is_finite()
            || snapshot.document.width <= 0.0 || snapshot.document.height <= 0.0 {
            anyhow::bail!("Xournal++ import requires a nonempty finite page extent");
        }
        // The donor ignores Xopp background colour. Preserve an admitted plain
        // solid colour in the genuine IMPORT snapshot before materialisation.
        snapshot.document.config.background.color = background;
        Ok(Self::from_snapshot(snapshot))
    }

    fn preflight_xopp_entities(bytes: &[u8], dpi: f64) -> Result<Color> {
        Self::validate_xopp_schema(bytes)?;
        let source = XoppFile::load_from_bytes(bytes).context("Validate Xournal++ with donor parser")?;
        if source.xopp_root.pages.len() != 1 {
            anyhow::bail!("Multiple Xournal++ pages require reviewed page-identity conversion");
        }
        let background = match &source.xopp_root.pages[0].background.bg_type {
            rnote_engine::fileformats::xoppformat::XoppBackgroundType::Solid { color, style }
                if matches!(style, rnote_engine::fileformats::xoppformat::XoppBackgroundSolidStyle::Plain) =>
                rnote_engine::utils::color_from_xopp(*color),
            _ => anyhow::bail!("This Xournal++ background needs an explicit compatibility conversion"),
        };
        let mut offset = Vector2::new(0.0, 0.0);
        let mut entities = 0usize;
        for page in source.xopp_root.pages {
            if !page.width.is_finite() || !page.height.is_finite()
                || page.width <= 0.0 || page.height <= 0.0 {
                anyhow::bail!("Xournal++ page dimensions must be finite and positive");
            }
            if !rnote_engine::utils::convert_value_dpi(page.width, XoppFile::DPI, dpi).is_finite()
                || !rnote_engine::utils::convert_value_dpi(page.height, XoppFile::DPI, dpi).is_finite() {
                anyhow::bail!("Xournal++ page dimension conversion overflow");
            }
            for layer in page.layers {
                for count in [layer.strokes.len(), layer.images.len(), layer.texts.len()] {
                    entities = entities.checked_add(count).context("Xournal++ entity count overflow")?;
                    if entities > Self::MAXIMUM_STROKE_KEYS {
                        anyhow::bail!("Xournal++ entities exceed the native stroke budget");
                    }
                }
                for stroke in layer.strokes {
                    if stroke.width.is_empty() || !stroke.width[0].is_finite() || stroke.width[0] <= 0.0
                        || stroke.width.iter().any(|width| !width.is_finite() || *width < 0.0)
                        || (stroke.width.len() > 1 && !stroke.width[1..].iter().any(|width| *width > 0.0))
                        || stroke.coords.iter().any(|point| !point.x.is_finite() || !point.y.is_finite()) {
                        anyhow::bail!("Xournal++ stroke has invalid source geometry");
                    }
                    let (converted, _) = Stroke::from_xoppstroke(stroke, offset, dpi)
                        .context("Xournal++ stroke conversion refused; import is atomic")?;
                    Self::validate_import_bounds(&converted)?;
                }
                for image in layer.images {
                    if [image.left, image.top, image.right, image.bottom].iter().any(|value| !value.is_finite())
                        || image.left >= image.right || image.top >= image.bottom {
                        anyhow::bail!("Xournal++ image has invalid source bounds");
                    }
                    let converted = Stroke::from_xoppimage(image, offset, dpi)
                        .context("Xournal++ image conversion refused; import is atomic")?;
                    Self::validate_import_bounds(&converted)?;
                }
                for text in layer.texts {
                    if !text.size.is_finite() || text.size <= 0.0 || !text.x.is_finite() || !text.y.is_finite() {
                        anyhow::bail!("Xournal++ text has invalid source geometry");
                    }
                    let converted = Stroke::from_xopptext(text, offset, dpi)
                        .context("Xournal++ text conversion refused; import is atomic")?;
                    Self::validate_import_bounds(&converted)?;
                }
            }
            offset.y += rnote_engine::utils::convert_value_dpi(page.height, XoppFile::DPI, dpi);
            if !offset.y.is_finite() {
                anyhow::bail!("Xournal++ page offset overflow");
            }
        }
        Ok(background)
    }

    /// Schema admission only: use the same XML library as the donor, then let
    /// the actual donor parser/converters interpret every admitted entity.
    /// Unsupported properties must not disappear into its permissive defaults.
    fn validate_xopp_schema(bytes: &[u8]) -> Result<()> {
        let mut xml = String::new();
        flate2::read::MultiGzDecoder::new(bytes)
            .take(Self::MAXIMUM_IMPORT_PAYLOAD_BYTES as u64 + 1).read_to_string(&mut xml)?;
        if xml.len() > Self::MAXIMUM_IMPORT_PAYLOAD_BYTES { anyhow::bail!("Xournal++ XML exceeds its size budget"); }
        let document = roxmltree::Document::parse(&xml).context("Validate Xournal++ XML schema")?;
        let root = document.root_element();
        if root.tag_name().name() != "xournal" || root.attribute("fileversion") != Some("4") {
            anyhow::bail!("Unsupported Xournal++ root or file version");
        }
        if root.children().filter(|node| node.has_tag_name("page")).count() != 1 {
            anyhow::bail!("Xournal++ page identity conversion is required");
        }
        if root.children().filter(|node| node.has_tag_name("title")).count() > 1 {
            anyhow::bail!("Xournal++ has duplicate document metadata");
        }
        for text in document.descendants().filter(|node| node.is_text() && !node.text().unwrap_or_default().trim().is_empty()) {
            if !matches!(text.parent_element().map(|node| node.tag_name().name()), Some("title" | "stroke" | "image" | "text")) {
                anyhow::bail!("Xournal++ contains misplaced text content");
            }
        }
        for (index, node) in document.descendants().filter(|node| node.is_element()).enumerate() {
            if index >= Self::MAXIMUM_STROKE_KEYS || node.tag_name().namespace().is_some() {
                anyhow::bail!("Unsupported Xournal++ namespace or XML entity budget");
            }
            let (parent, attributes): (&str, &[&str]) = match node.tag_name().name() {
                "xournal" => ("", &["creator", "fileversion"]),
                "title" => ("xournal", &[]),
                "page" => ("xournal", &["width", "height"]),
                "background" => ("page", &["type", "color", "style"]),
                "layer" => ("page", &[]),
                "stroke" => ("layer", &["tool", "color", "width"]),
                "image" => ("layer", &["left", "top", "right", "bottom"]),
                "text" => ("layer", &["font", "size", "x", "y", "color"]),
                _ => anyhow::bail!("Xournal++ contains an unsupported entity"),
            };
            if node != root && node.parent_element().map(|node| node.tag_name().name()) != Some(parent) {
                anyhow::bail!("Unsupported Xournal++ entity nesting");
            }
            if node.attributes().any(|attribute| attribute.namespace().is_some() || !attributes.contains(&attribute.name())) {
                anyhow::bail!("Xournal++ contains an unsupported property");
            }
            match node.tag_name().name() {
                "page" if node.children().filter(|child| child.has_tag_name("layer")).count() != 1
                    || node.children().filter(|child| child.has_tag_name("background")).count() != 1 =>
                    anyhow::bail!("Xournal++ layer/background identity conversion is required"),
                "background" if node.attribute("type") != Some("solid") || node.attribute("style") != Some("plain") =>
                    anyhow::bail!("Xournal++ background style requires compatibility conversion"),
                "stroke" => {
                    if node.attribute("tool") != Some("pen") { anyhow::bail!("Xournal++ tool conversion requires compatibility review"); }
                    let values = |text: &str| -> Result<Vec<f64>> {
                        text.split_ascii_whitespace().map(|value| {
                            let value: f64 = value.parse()?;
                            if !value.is_finite() { anyhow::bail!("Xournal++ numbers must be finite"); }
                            Ok(value)
                        }).collect()
                    };
                    let coordinates = values(node.text().unwrap_or_default())?;
                    let widths = values(node.attribute("width").context("Xournal++ stroke width missing")?)?;
                    if coordinates.len() < 2 || coordinates.len() % 2 != 0
                        || !(widths.len() == 1 || widths.len() == coordinates.len() / 2 + 1) {
                        anyhow::bail!("Xournal++ stroke sample/pressure counts would be truncated");
                    }
                }
                _ => {},
            }
        }
        Ok(())
    }

    /// Import a picture on the document layer. The input is owned by the
    /// caller. The native engine never receives a path or a resource resolver.
    fn from_picture(data: &[u8], kind: u32) -> Result<Self> {
        let stroke = Self::picture(data, kind, Vector2::zeros(), ImageSizeOption::RespectOriginalSize)?;
        let mut canvas = Self::new();
        let _ = canvas.engine.import_generated_content(vec![(stroke, Some(StrokeLayer::Document))], true);
        Ok(canvas)
    }

    fn picture(data: &[u8], kind: u32, pos: Vector2<f64>, fit: ImageSizeOption) -> Result<Stroke> {
        let stroke = match kind {
            1 | 2 => {
                let format = if kind == 1 { image::ImageFormat::Png } else { image::ImageFormat::Jpeg };
                if image::guess_format(data)? != format { anyhow::bail!("Image type mismatch"); }
                let (w, h) = image::ImageReader::with_format(std::io::Cursor::new(data), format)
                    .into_dimensions()?;
                if w == 0 || h == 0 || w > 16384 || h > 16384 || u64::from(w) * u64::from(h) > 24_000_000 {
                    anyhow::bail!("Picture dimensions exceed the drawing limits");
                }
                Stroke::BitmapImage(BitmapImage::from_image_bytes(data, pos, fit)?)
            }
            3 => {
                let text = std::str::from_utf8(data)?;
                let parsed = roxmltree::Document::parse(text)?;
                let root = parsed.root_element();
                if !root.has_tag_name(("http://www.w3.org/2000/svg", "svg")) ||
                    parsed.descendants().any(|node| node.is_element() &&
                        (matches!(node.tag_name().name(), "image" | "feImage" | "script" | "style" | "foreignObject") ||
                        node.attributes().any(|a| a.name() == "href" && !a.value().starts_with('#')))) {
                    anyhow::bail!("SVG must contain only local drawing resources");
                }
                Stroke::VectorImage(VectorImage::from_svg_str(text, pos, fit)?)
            }
            _ => anyhow::bail!("Unsupported picture format"),
        };
        Self::validate_import_bounds(&stroke)?;
        let size = stroke.bounds().extents();
        if size.min() < 1.0 || size.max() > 16384.0 {
            anyhow::bail!("Unsupported picture size");
        }
        Ok(stroke)
    }

    // Callers use a detached export snapshot. Rendered Work content is never
    // substituted for the editable objects in an owning Canvas document.
    fn add_export_block(&mut self, data: &[u8], x: f64, y: f64, w: f64, h: f64) -> Result<()> {
        if self.stroke_active || !x.is_finite() || !y.is_finite() || x.abs() > 100_000.0 ||
            y.abs() > 100_000.0 || !(1.0..=16384.0).contains(&w) || !(1.0..=16384.0).contains(&h) {
            anyhow::bail!("Block is outside the printable range");
        }
        let target = ImageSizeOption::ImposeSize(Vector2::new(w, h));
        let stroke = Self::picture(data, 1, Vector2::new(x, y), target)?;
        let _ = self.engine.import_generated_content(vec![(stroke, Some(StrokeLayer::UserLayer(1)))], false);
        let _ = self.engine.change_pen_style(PenStyle::Brush);
        Ok(())
    }

    async fn export_pdf(&self) -> Result<Vec<u8>> {
        if self.stroke_active { anyhow::bail!("Finish the active stroke before exporting"); }
        let prefs = DocExportPrefs {
            export_format: DocExportFormat::Pdf,
            ..DocExportPrefs::default()
        };
        self.engine.export_doc("Canvas".to_string(), Some(prefs)).await
            .context("The PDF renderer closed before exporting")?
    }

    /// Import a detached page range as an annotatable document. Owned input
    /// only, without opening a path, external document links or an editor.
    fn from_pdf(bytes: &[u8], first: u32, last: u32, borders: bool, color: u32) -> Result<Self> {
        let mut canvas = Self::new();
        let format = &mut canvas.engine.document.config.format;
        format.show_borders = borders;
        format.border_color = Color::from(color);
        let options = PdfImportPrefs {
            pages_type: PdfImportPagesType::Bitmap,
            adjust_document: true,
            bitmap_scalefactor: 1.5,
            ..PdfImportPrefs::default()
        };
        let range = (first > 0).then(|| (first - 1) as usize..last as usize);
        let pages = BitmapImage::open_pdf_pages(bytes, options, range, format)?;
        // Native snapshots carry base64 RGBA. Leave headroom for the document
        // and subsequent ink below the existing expanded payload allowance.
        let bytes: usize = pages.iter().map(|page| page.image.data.len()).sum();
        if pages.is_empty() || bytes > 144 * 1024 * 1024 {
            anyhow::bail!("Choose a smaller PDF page range");
        }
        let mut strokes = Vec::with_capacity(pages.len());
        for page in pages {
            let stroke = Stroke::BitmapImage(page);
            Self::validate_import_bounds(&stroke)?;
            strokes.push((stroke, Some(StrokeLayer::Document)));
        }
        let _ = canvas.engine.import_generated_content(strokes, true);
        Ok(canvas)
    }

    fn validate_import_bounds(stroke: &Stroke) -> Result<()> {
        let bounds = stroke.bounds();
        if (0..2).any(|axis| !bounds.mins[axis].is_finite() || !bounds.maxs[axis].is_finite()
            || bounds.mins[axis] > bounds.maxs[axis]) {
            anyhow::bail!("Xournal++ entity has invalid converted donor geometry");
        }
        Ok(())
    }

    /// Commit a complete Rnote document by replacing a same-directory temporary
    /// file. A failed write leaves the previous document available for reopen.
    pub async fn save_rnote_atomically(&self, path: impl AsRef<Path>) -> Result<()> {
        let target = path.as_ref();
        let parent = target
            .parent()
            .filter(|path| !path.as_os_str().is_empty())
            .context("Canvas Rnote path must have a parent directory")?;
        let name = target
            .file_name()
            .context("Canvas Rnote path must name a file")?
            .to_string_lossy();
        fs::create_dir_all(parent).context("create Canvas Rnote parent directory")?;
        let temporary = parent.join(format!(".{name}.{}.tmp", std::process::id()));
        let bytes = self.save_rnote().await?;

        let write_result = (|| -> Result<()> {
            let mut file = File::create(&temporary).context("create temporary Canvas Rnote file")?;
            use std::io::Write;
            file.write_all(&bytes).context("write temporary Canvas Rnote file")?;
            file.sync_all().context("sync temporary Canvas Rnote file")?;
            fs::rename(&temporary, target).context("replace Canvas Rnote file")?;
            Ok(())
        })();
        if write_result.is_err() {
            let _ = fs::remove_file(&temporary);
        }
        write_result
    }

    /// Restore a fresh engine from native Rnote bytes.
    pub async fn from_rnote(bytes: Vec<u8>) -> Result<Self> {
        let snapshot = EngineSnapshot::load_from_rnote_bytes(bytes)
            .await
            .context("Rnote snapshot load failed")?;
        Ok(Self::from_snapshot(snapshot))
    }

    fn from_snapshot(mut snapshot: EngineSnapshot) -> Self {
        // File coordinates round separately to 0.001. Reconcile only a fixed
        // sheet count that differs by at most the accumulated rounding error,
        // before the donor expands a two-page document to three pages.
        let doc = &mut snapshot.document;
        if matches!(doc.config.layout, Layout::FixedSize) {
            let format = &mut doc.config.format;
            let fit = |length: f64, unit: f64| {
                let count = (length / unit).round();
                if count >= 2.0 && count.is_finite() &&
                    (length - unit * count).abs() <= (count + 1.0) * 0.00051 {
                    length / count
                } else {
                    unit
                }
            };
            format.set_width(fit(doc.width, format.width()));
            format.set_height(fit(doc.height, format.height()));
        }
        let mut engine = Engine::default();
        let config = EngineConfigShared::from(EngineConfig::default());
        let _ = engine.install_config(&config, None);
        let _ = engine.load_snapshot(snapshot);
        let seeded = seed_styles(&config);
        let mut canvas = Self {
            engine,
            stroke_active: false,
            tool: CanvasTool::Pen,
            shape: CanvasShape::Rectangle,
            texture_seed: None,
            pen_style: seeded.pen,
            marker_style: seeded.marker,
            shaper_style: seeded.shaper,
            eraser_width: seeded.eraser_width,
            eraser_split_colliding: seeded.eraser_split_colliding,
            config,
        };
        canvas.configure_tool();
        canvas
    }

    pub async fn from_rnote_file(path: impl AsRef<Path>) -> Result<Self> {
        let bytes = fs::read(path.as_ref()).context("read Canvas Rnote file")?;
        Self::from_rnote(bytes).await
    }

    /// Expose a debug-only JSON snapshot for mechanical assertions in the PoC.
    pub fn debug_state_json(&self) -> Result<String> {
        self.engine
            .export_state_as_json()
            .context("Rnote state serialization failed")
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use futures::executor::block_on;

    fn sample_stroke() -> [CanvasPointerSample; 5] {
        [
            CanvasPointerSample::new(120.0, 120.0, 0.15),
            CanvasPointerSample::new(150.0, 140.0, 0.35),
            CanvasPointerSample::new(190.0, 160.0, 0.65),
            CanvasPointerSample::new(235.0, 190.0, 0.90),
            CanvasPointerSample::new(280.0, 220.0, 0.55),
        ]
    }

    fn trashed_stroke_count(canvas: &HeadlessCanvasEngine) -> usize {
        canvas
            .debug_state_json()
            .expect("debug engine state")
            .matches("\"trashed\": true")
            .count()
    }

    #[test]
    fn pressure_is_clamped_but_tilt_is_preserved_at_hui_boundary() {
        let mut sample = CanvasPointerSample::new(1.0, 2.0, 2.5);
        sample.tilt_x = 37.0;
        sample.tilt_y = -22.0;
        assert_eq!(sample.pressure, 1.0);
        assert_eq!(sample.tilt_x, 37.0);
        assert_eq!(sample.tilt_y, -22.0);
    }

    #[test]
    fn incremental_stroke_boundary_enforces_event_lifecycle() {
        let samples = sample_stroke();
        let mut canvas = HeadlessCanvasEngine::new();

        assert!(canvas.update_stroke(samples[1]).is_err());
        assert!(canvas.end_stroke(samples[1]).is_err());

        canvas.begin_stroke(samples[0]).unwrap();
        assert!(canvas.stroke_active());
        assert!(canvas.begin_stroke(samples[1]).is_err());
        assert!(canvas.set_tool(CanvasTool::Eraser).is_err());
        assert!(canvas.undo().is_err());
        assert!(canvas.redo().is_err());

        canvas.update_stroke(samples[1]).unwrap();
        canvas.update_stroke(samples[2]).unwrap();
        canvas.end_stroke(samples[3]).unwrap();
        assert!(!canvas.stroke_active());
    }

    #[test]
    fn completed_stroke_participates_in_undo_redo_history() {
        let mut canvas = HeadlessCanvasEngine::new();
        assert!(!canvas.can_undo());
        assert!(!canvas.undo().unwrap());

        canvas.draw_stroke(&sample_stroke()).unwrap();
        assert!(canvas.can_undo());

        assert!(canvas.undo().unwrap());
        assert!(canvas.can_redo());

        assert!(canvas.redo().unwrap());
        assert!(!canvas.can_redo());
        assert!(canvas.can_undo());
    }

    #[test]
    fn renderer_neutral_frame_carries_export_coordinate_metadata() {
        block_on(async {
            let mut canvas = HeadlessCanvasEngine::new();
            canvas.draw_stroke(&sample_stroke()).unwrap();
            let storage_bounds = canvas.document_bounds();

            let frame = canvas.render_frame().await.unwrap();
            assert_eq!(frame.format, CanvasRenderFormat::Svg);
            assert_eq!(frame.coordinate_space, CanvasCoordinateSpace::Document);
            assert_eq!(frame.mime_type(), "image/svg+xml");
            assert!(frame.bounds.width > 0.0);
            assert!(frame.bounds.height > 0.0);
            assert!(frame.bounds.x <= 120.0 && frame.bounds.x + frame.bounds.width >= 280.0);
            assert!(frame.bounds.y <= 120.0 && frame.bounds.y + frame.bounds.height >= 220.0);
            assert!(frame.bounds.width < storage_bounds.width);
            assert!(frame.bounds.height < storage_bounds.height);
            let svg = std::str::from_utf8(&frame.bytes).unwrap();
            assert!(svg.contains("<svg"));
            assert!(svg.contains("viewBox=\"0.000 0.000"));
            assert!(frame.bytes.len() > 200, "render frame unexpectedly empty");
        });
    }

    #[test]
    fn eraser_trashes_stroke_and_history_restores_state() {
        let samples = sample_stroke();
        let mut canvas = HeadlessCanvasEngine::new();
        canvas.draw_stroke(&samples).unwrap();
        assert_eq!(trashed_stroke_count(&canvas), 0);

        canvas.set_tool(CanvasTool::Eraser).unwrap();
        canvas.begin_stroke(samples[2]).unwrap();
        canvas.end_stroke(samples[2]).unwrap();
        assert_eq!(trashed_stroke_count(&canvas), 1, "eraser did not trash the colliding stroke");

        assert!(canvas.undo().unwrap());
        assert!(canvas.can_redo());
        assert_eq!(trashed_stroke_count(&canvas), 0, "undo did not restore the erased stroke");

        assert!(canvas.redo().unwrap());
        assert_eq!(trashed_stroke_count(&canvas), 1, "redo did not reapply the eraser state");
    }

    #[test]
    fn headless_engine_draws_exports_saves_and_reloads() {
        block_on(async {
            let mut canvas = HeadlessCanvasEngine::new();
            canvas.draw_stroke(&sample_stroke()).unwrap();

            let svg_before = canvas.export_svg().await.unwrap();
            let svg_text = std::str::from_utf8(&svg_before).unwrap();
            assert!(svg_text.contains("<svg"));
            assert!(svg_before.len() > 200, "SVG unexpectedly empty");

            let native = canvas.save_rnote().await.unwrap();
            assert!(native.len() > 100, ".rnote payload unexpectedly empty");

            let restored = HeadlessCanvasEngine::from_rnote(native).await.unwrap();
            assert!(!restored.stroke_active());
            assert_eq!(restored.tool(), CanvasTool::Pen);
            let svg_after = restored.export_svg().await.unwrap();
            assert!(svg_after.len() > 200, "reloaded SVG unexpectedly empty");

            let state = restored.debug_state_json().unwrap();
            assert!(state.contains("stroke_components"));
        });
    }

    #[test]
    fn pen_styles_default_to_engine_values_and_round_trip() {
        let mut canvas = HeadlessCanvasEngine::new();

        // Seeded from the live engine: pen is black, marker is wide.
        let pen = canvas.pen_style(CanvasTool::Pen).unwrap();
        assert_eq!(pen.color, [0.0, 0.0, 0.0, 1.0]);
        assert!(pen.width > 0.0);
        let marker = canvas.pen_style(CanvasTool::Highlighter).unwrap();
        assert!(marker.width >= pen.width);
        assert!(canvas.pen_style(CanvasTool::Eraser).is_none());
        assert!(canvas.pen_style(CanvasTool::Selector).is_none());

        let red = CanvasPenStyle {
            color: [1.0, 0.0, 0.0, 1.0],
            width: 5.0,
        };
        canvas.set_pen_style(CanvasTool::Pen, red).unwrap();
        assert_eq!(canvas.pen_style(CanvasTool::Pen).unwrap(), red);

        // Rejections leave the stored style untouched.
        assert!(canvas.set_pen_style(CanvasTool::Eraser, red).is_err());
        assert!(
            canvas
                .set_pen_style(CanvasTool::Pen, CanvasPenStyle {
                    color: [1.0, 0.0, 0.0, 1.0],
                    width: 0.0,
                })
                .is_err()
        );
        assert_eq!(canvas.pen_style(CanvasTool::Pen).unwrap(), red);

        let (width, split) = canvas.eraser();
        assert!(width >= 1.0);
        assert!(!split);
        canvas.set_eraser(30.0, true).unwrap();
        assert_eq!(canvas.eraser(), (30.0, true));
        assert!(canvas.set_eraser(0.0, false).is_err());
        assert_eq!(canvas.eraser(), (30.0, true));
    }

    #[test]
    fn rnote_tools_camera_and_atomic_reopen_preserve_world_coordinates() {
        block_on(async {
            let root = std::env::temp_dir().join(format!(
                "cakeos-rnote-atomic-{}-{}",
                std::process::id(),
                SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos()
            ));
            let path = root.join("canvas.rnote");
            let mut canvas = HeadlessCanvasEngine::new();
            canvas.set_viewport_size(1280.0, 720.0).unwrap();
            canvas.zoom_to(1.75).unwrap();
            canvas.pan_by(320.0, -180.0).unwrap();

            canvas.set_tool(CanvasTool::Pen).unwrap();
            canvas.draw_stroke(&sample_stroke()).unwrap();
            canvas.set_tool(CanvasTool::Highlighter).unwrap();
            canvas.draw_stroke(&[
                CanvasPointerSample::new(140.0, 170.0, 0.5),
                CanvasPointerSample::new(260.0, 170.0, 0.5),
            ]).unwrap();
            canvas.set_shape(CanvasShape::Ellipse).unwrap();
            canvas.set_tool(CanvasTool::Shape).unwrap();
            canvas.draw_stroke(&[
                CanvasPointerSample::new(300.0, 100.0, 0.5),
                CanvasPointerSample::new(380.0, 180.0, 0.5),
            ]).unwrap();
            canvas.set_tool(CanvasTool::Selector).unwrap();
            canvas.draw_stroke(&[
                CanvasPointerSample::new(100.0, 90.0, 0.5),
                CanvasPointerSample::new(410.0, 90.0, 0.5),
                CanvasPointerSample::new(410.0, 240.0, 0.5),
                CanvasPointerSample::new(100.0, 240.0, 0.5),
                CanvasPointerSample::new(100.0, 90.0, 0.5),
            ]).unwrap();

            let before = canvas.render_frame().await.unwrap();
            let viewport = canvas.viewport();
            canvas.save_rnote_atomically(&path).await.unwrap();
            assert!(path.exists());
            assert!(root.read_dir().unwrap().all(|entry| {
                !entry.unwrap().file_name().to_string_lossy().ends_with(".tmp")
            }));

            let restored = HeadlessCanvasEngine::from_rnote_file(&path).await.unwrap();
            let after = restored.render_frame().await.unwrap();
            assert_eq!(before.bounds, after.bounds);
            assert_eq!(restored.viewport(), viewport);
            let _ = fs::remove_dir_all(root);
        });
    }
}

#[cfg(test)]
mod keyed_and_traced_split_tests {
    use super::*;
    use futures::executor::block_on;

    fn long_stroke() -> Vec<CanvasPointerSample> {
        (0..36).map(|index| CanvasPointerSample::new(20.0 + index as f64 * 18.0, 100.0, 0.2 + index as f64 * 0.01)).collect()
    }

    #[test]
    fn real_keyed_edit_preserves_identity_neighbour_undo_and_zero_delta_redo() {
        let mut canvas = HeadlessCanvasEngine::new();
        canvas.draw_stroke(&long_stroke()).unwrap();
        let first = canvas.stroke_keys().unwrap()[0];
        let neighbour: Vec<_> = long_stroke().into_iter().map(|sample| CanvasPointerSample { y: sample.y + 200.0, ..sample }).collect();
        canvas.draw_stroke(&neighbour).unwrap();
        let before = serde_json::to_value(canvas.engine.take_snapshot().stroke_components).unwrap();
        assert!(canvas.translate_stroke(first, 20.0, 30.0).unwrap());
        assert_eq!(canvas.stroke_keys().unwrap().len(), 2);
        assert!(canvas.undo().unwrap());
        assert_eq!(serde_json::to_value(canvas.engine.take_snapshot().stroke_components).unwrap(), before);
        assert!(canvas.can_redo());
        assert!(!canvas.translate_stroke(first, 0.0, 0.0).unwrap());
        assert!(canvas.can_redo());
        assert!(canvas.redo().unwrap());
        canvas.delete_stroke(first).unwrap();
        assert_eq!(canvas.stroke_keys().unwrap().len(), 1);
        assert!(canvas.undo().unwrap());
        assert_eq!(canvas.stroke_keys().unwrap().len(), 2);
    }

    #[test]
    fn genuine_split_retains_exact_lineage_and_does_not_mutate_original_history() {
        block_on(async {
            let mut canvas = HeadlessCanvasEngine::new();
            canvas.draw_stroke(&long_stroke()).unwrap();
            let before = canvas.engine.take_snapshot();
            let before_json = serde_json::to_value(&before).unwrap();
            let undo = canvas.can_undo(); let redo = canvas.can_redo();
            let key = before.stroke_components.keys().next().unwrap();
            let Stroke::BrushStroke(brush) = before.stroke_components[key].as_ref() else { panic!("Actual brush fixture required"); };
            assert!(brush.path.segments.len() > 8);
            let middle = (brush.path.start.pos.x + brush.path.segments.last().unwrap().end().pos.x) * 0.5;
            let endpoint = brush.path.segments.iter().map(|segment| segment.end())
                .min_by(|left, right| (left.pos.x - middle).abs().total_cmp(&(right.pos.x - middle).abs())).unwrap();
            let sample = CanvasPointerSample::new(endpoint.pos.x, endpoint.pos.y, 0.5);
            let (native, receipt) = canvas.split_erase_candidate(&[sample, sample], 1.0).await.unwrap();
            let receipt: serde_json::Value = serde_json::from_slice(&receipt).unwrap();
            assert_eq!(receipt["geometry"], "exact-retained-donor-penpath");
            assert!(receipt["changes"].as_array().unwrap().iter().any(|change| change["isNew"] == true));
            assert!(receipt["changes"].as_array().unwrap().iter().all(|change|
                change["sourceNativeKey"].as_u64() == Some(key.data().as_ffi()) &&
                !change["matchingSourceSegmentOffsets"].as_array().unwrap().is_empty()));
            let reopened = HeadlessCanvasEngine::from_rnote(native).await.unwrap();
            assert_eq!(receipt["afterRenderKeys"], serde_json::to_value(reopened.rendered_stroke_keys().unwrap()).unwrap());
            assert_eq!(serde_json::to_value(canvas.engine.take_snapshot()).unwrap(), before_json);
            assert_eq!((canvas.can_undo(), canvas.can_redo()), (undo, redo));
        });
    }

    #[test]
    fn actual_task_receiver_is_drained_and_invalid_edits_preserve_geometry() {
        let mut canvas = HeadlessCanvasEngine::new();
        canvas.draw_stroke(&long_stroke()).unwrap();
        canvas.engine.engine_tasks_tx().send(rnote_engine::engine::EngineTask::Zoom(1.25));
        canvas.engine.settle_headless_render_tasks().unwrap();
        assert!((canvas.viewport().zoom - 1.25).abs() < 1e-8);
        let before = serde_json::to_value(canvas.engine.take_snapshot()).unwrap();
        assert!(canvas.delete_stroke(0).is_err());
        assert!(canvas.translate_stroke(u64::MAX, 1.0, 2.0).is_err());
        assert!(canvas.translate_stroke(canvas.stroke_keys().unwrap()[0], f64::NAN, 1.0).is_err());
        assert_eq!(serde_json::to_value(canvas.engine.take_snapshot()).unwrap(), before);
    }
}
