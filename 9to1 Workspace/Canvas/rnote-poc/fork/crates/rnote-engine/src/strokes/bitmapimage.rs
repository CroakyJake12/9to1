// SPDX-License-Identifier: GPL-3.0-or-later
// Rnote contributors. Modified by 9to1 on 31 December 2026. See fork/README.md.
// Imports
use super::resize::{ImageSizeOption, calculate_resize_ratio};
use super::{Content, Stroke};
use crate::Drawable;
use crate::Image;
use crate::document::Format;
use crate::engine::import::{PdfImportPageSpacing, PdfImportPrefs};
use anyhow::anyhow;
use hayro::{hayro_interpret, hayro_syntax, vello_cpu};
use kurbo::Shape;
use p2d::bounding_volume::Aabb;
use rayon::iter::{IntoParallelIterator, ParallelIterator};
use rnote_compose::ext::{AabbExt, Affine2Ext};
use rnote_compose::shapes::Rectangle;
use rnote_compose::shapes::Shapeable;
use rnote_compose::transform::Transform;
use rnote_compose::transform::Transformable;
use serde::{Deserialize, Serialize};
use std::ops::Range;
use std::sync::Arc;

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(default, rename = "bitmapimage")]
pub struct BitmapImage {
    /// The bitmap image.
    ///
    /// The bounds field of the image should not be used to determine the stroke bounds.
    /// Use rectangle.bounds() instead.
    #[serde(rename = "image")]
    pub image: Image,
    #[serde(rename = "rectangle")]
    pub rectangle: Rectangle,
}

impl Default for BitmapImage {
    fn default() -> Self {
        Self {
            image: Image::default(),
            rectangle: Rectangle::default(),
        }
    }
}

impl Content for BitmapImage {
    fn update_geometry(&mut self) {}
}

impl Drawable for BitmapImage {
    fn draw(&self, cx: &mut impl piet::RenderContext, _image_scale: f64) -> anyhow::Result<()> {
        let piet_image_format = piet::ImageFormat::from(self.image.memory_format);

        cx.save().map_err(|e| anyhow::anyhow!("{e:?}"))?;
        cx.transform(self.rectangle.transform.affine.to_kurbo());

        let piet_image = cx
            .make_image(
                self.image.pixel_width as usize,
                self.image.pixel_height as usize,
                &self.image.data,
                piet_image_format,
            )
            .map_err(|e| {
                anyhow::anyhow!("Make piet image in BitmapImage draw impl failed, Err: {e:?}")
            })?;
        let dest_rect = self.rectangle.cuboid.local_aabb().to_kurbo_rect();
        cx.draw_image(&piet_image, dest_rect, piet::InterpolationMode::Bilinear);
        cx.restore().map_err(|e| anyhow::anyhow!("{e:?}"))?;

        Ok(())
    }
}

impl Shapeable for BitmapImage {
    fn bounds(&self) -> Aabb {
        self.rectangle.bounds()
    }

    fn hitboxes(&self) -> Vec<Aabb> {
        vec![self.bounds()]
    }

    fn outline_path(&self) -> kurbo::BezPath {
        self.bounds().to_kurbo_rect().to_path(0.25)
    }
}

impl Transformable for BitmapImage {
    fn translate(&mut self, offset: na::Vector2<f64>) {
        self.rectangle.translate(offset);
    }

    fn rotate(&mut self, angle: f64, center: na::Point2<f64>) {
        self.rectangle.rotate(angle, center);
    }

    fn scale(&mut self, scale: na::Vector2<f64>) {
        self.rectangle.scale(scale);
    }
}

impl BitmapImage {
    pub fn from_image_bytes(
        bytes: &[u8],
        pos: na::Vector2<f64>,
        size_option: ImageSizeOption,
    ) -> Result<Self, anyhow::Error> {
        let image = Image::try_from_encoded_bytes(bytes)?;

        let initial_size = na::vector![f64::from(image.pixel_width), f64::from(image.pixel_height)];

        let (size, resize_ratio) = match size_option {
            ImageSizeOption::RespectOriginalSize => (initial_size, 1.0f64),
            ImageSizeOption::ImposeSize(given_size) => (given_size, 1.0f64),
            ImageSizeOption::ResizeImage(resize_struct) => (
                initial_size,
                calculate_resize_ratio(resize_struct, initial_size, pos),
            ),
        };

        let mut transform = Transform::default();
        transform.append_scale_mut(na::Vector2::new(resize_ratio, resize_ratio));
        transform.append_translation_mut(pos + size * resize_ratio * 0.5);
        let rectangle = Rectangle {
            cuboid: p2d::shape::Cuboid::new(size * 0.5),
            transform,
        };
        Ok(Self { image, rectangle })
    }

    // The extra pixels are outside the PDF. Retain edge annotations and
    // rasterize the border at print resolution using the configured alpha.
    fn page_border(
        page: vello_cpu::Pixmap,
        pad: u16,
        format: &Format,
    ) -> anyhow::Result<vello_cpu::Pixmap> {
        if pad == 0 {
            return Ok(page);
        }
        let width = page
            .width()
            .checked_add(2 * pad)
            .ok_or_else(|| anyhow!("PDF width overflow"))?;
        let height = page
            .height()
            .checked_add(2 * pad)
            .ok_or_else(|| anyhow!("PDF height overflow"))?;
        let mut framed = vello_cpu::Pixmap::new(width, height);
        let [r, g, b, a] = u32::from(format.border_color).to_be_bytes();
        let premul = |channel: u8| ((u16::from(channel) * u16::from(a) + 127) / 255) as u8;
        let ink = [premul(r), premul(g), premul(b), a];
        let stride = usize::from(width) * 4;
        let row = usize::from(page.width()) * 4;
        let inset = usize::from(pad);
        let pixels = framed.data_as_u8_slice_mut();
        for pixel in pixels.chunks_exact_mut(4) {
            pixel.copy_from_slice(&ink);
        }
        for (y, input) in page.data_as_u8_slice().chunks_exact(row).enumerate() {
            let offset = (y + inset) * stride + inset * 4;
            pixels[offset..offset + row].copy_from_slice(input);
        }
        framed.set_may_have_opacities(a != 255 || page.may_have_opacities());
        Ok(framed)
    }

    pub fn from_pdf_bytes(
        to_be_read: &[u8],
        pdf_import_prefs: PdfImportPrefs,
        insert_pos: na::Vector2<f64>,
        page_range: Option<Range<usize>>,
        format: &Format,
        password: Option<String>,
    ) -> Result<Vec<Self>, anyhow::Error> {
        Self::decode_pages(to_be_read, pdf_import_prefs, insert_pos, page_range, format, password, false)
    }

    /// Open a PDF at the document resolution. Inserting into an existing
    /// canvas can still use the requested width and spacing in from_pdf_bytes.
    pub fn open_pdf_pages(
        data: &[u8],
        prefs: PdfImportPrefs,
        pages: Option<Range<usize>>,
        format: &Format,
    ) -> anyhow::Result<Vec<Self>> {
        Self::decode_pages(data, prefs, na::Vector2::zeros(), pages, format, None, true)
    }

    fn decode_pages(
        to_be_read: &[u8],
        pdf_import_prefs: PdfImportPrefs,
        insert_pos: na::Vector2<f64>,
        page_range: Option<Range<usize>>,
        format: &Format,
        password: Option<String>,
        physical_size: bool,
    ) -> anyhow::Result<Vec<Self>> {
        // Hayro owns the input through the page tree and the renderer.
        let data = Arc::new(to_be_read.to_vec());
        let pdf = if let Some(password) = password {
            hayro_syntax::Pdf::new_with_password(data, &password)
                .map_err(|err| anyhow!("Creating Pdf instance failed, Err: {err:?}"))?
        } else {
            hayro_syntax::Pdf::new(data)
                .map_err(|err| anyhow!("Creating Pdf instance failed, Err: {err:?}"))?
        };
        let interpreter_settings = hayro_interpret::InterpreterSettings::default();
        let pages = pdf.pages();
        let page_range = page_range.unwrap_or(0..pages.len());
        let page_width = if pdf_import_prefs.adjust_document {
            format.width()
        } else {
            format.width() * (pdf_import_prefs.page_width_perc / 100.0)
        };

        let page_zoom = if physical_size {
            format.dpi() / 72.0
        } else if let Some(first_page) = pages.first() {
            page_width / first_page.render_dimensions().0 as f64
        } else {
            return Ok(vec![]);
        };
        let x = insert_pos[0];
        let mut y = insert_pos[1];

        let scale = pdf_import_prefs.bitmap_scalefactor;
        if !scale.is_finite()
            || !(0.1..=16.0).contains(&scale)
            || !page_zoom.is_finite()
            || page_zoom <= 0.0
            || !((scale * page_zoom) as f32).is_finite()
            || page_range.start > page_range.end
            || page_range.end > pages.len()
        {
            return Err(anyhow!("Invalid PDF page geometry, range or scale"));
        }
        let pad = if format.show_borders {
            scale.ceil() as u16
        } else {
            0
        };
        let mut pixels_left = 64_u64 * 1024 * 1024;

        let pngs = page_range
            .map(|page_i| {
                let page = pages
                    .get(page_i)
                    .ok_or_else(|| anyhow::anyhow!("no page at index '{page_i}"))?;
                let (intrinsic_width, intrinsic_height) = {
                    let dimensions = page.render_dimensions();
                    (dimensions.0 as f64, dimensions.1 as f64)
                };
                let width = intrinsic_width * page_zoom;
                let height = intrinsic_height * page_zoom;
                let dimension = |extent: f64| -> anyhow::Result<u16> {
                    let value = (extent * scale).ceil();
                    if !(1.0..=f64::from(u16::MAX - 2 * pad)).contains(&value) {
                        return Err(anyhow!("Unsupported PDF page size"));
                    }
                    Ok(value as u16)
                };
                let w = dimension(width)?;
                let h = dimension(height)?;
                let pixels = u64::from(w + 2 * pad) * u64::from(h + 2 * pad);
                pixels_left = pixels_left
                    .checked_sub(pixels)
                    .ok_or_else(|| anyhow!("Import fewer PDF pages together"))?;
                let render_settings = hayro::RenderSettings {
                    x_scale: (scale * page_zoom) as f32,
                    y_scale: (scale * page_zoom) as f32,
                    width: Some(w),
                    height: Some(h),
                    bg_color: vello_cpu::color::AlphaColor::WHITE,
                };

                let pixmap = hayro::render(page, &interpreter_settings, &render_settings);
                let framed = Self::page_border(pixmap, pad, format)?;
                let png_data = framed.into_png()?;

                // Keep the page's logical footprint and aspect unchanged. Fit
                // all pixels, including the outside frame, inside that footprint.
                let image_pos = na::vector![x, y];
                let image_size = na::vector![width, height];

                if pdf_import_prefs.adjust_document {
                    y += height
                } else {
                    y += match pdf_import_prefs.page_spacing {
                        PdfImportPageSpacing::Continuous => {
                            height + Stroke::IMPORT_OFFSET_DEFAULT[1] * 0.5
                        }
                        PdfImportPageSpacing::OnePerDocumentPage => format.height(),
                    };
                }

                Ok((png_data, image_pos, image_size))
            })
            .collect::<anyhow::Result<Vec<(Vec<u8>, na::Vector2<f64>, na::Vector2<f64>)>>>()?;

        pngs.into_par_iter()
            .map(|(png_data, pos, size)| {
                Self::from_image_bytes(&png_data, pos, ImageSizeOption::ImposeSize(size))
            })
            .collect()
    }
}
