// SPDX-License-Identifier: GPL-3.0-or-later
// Rnote contributors. Modified by 9to1 on 31 December 2026. See fork/README.md.
// Modules
mod textureddotsdistribution;
mod texturedoptions;

// Re-exports
pub use textureddotsdistribution::TexturedDotsDistribution;
pub use texturedoptions::TexturedOptions;

// Imports
use super::Composer;
use crate::PenPath;
use crate::ext::Vector2Ext;
use crate::shapes::{
    Arrow, CubicBezier, Ellipse, Line, Polygon, Polyline, QuadraticBezier, Rectangle, Shapeable,
};
use kurbo::{BezPath, PathEl, Point, Shape};
use p2d::bounding_volume::{Aabb, BoundingVolume};
use rand_distr::{Distribution, Uniform};

// Limit the amount of vector geometry per outline. Spread the available
// grains over the entire path so long strokes still reach both ends.
const MAX_DOTS: usize = 32_000;

fn margin(options: &TexturedOptions) -> f64 {
    let width = options.stroke_width.max(0.0);
    width * 0.5
        + 1.25
            * TexturedOptions::DOTS_RADII_DEFAULT[0]
            * (1.0 + width * TexturedOptions::STROKE_WIDTH_RADII_WEIGHT)
}

macro_rules! textured_outline {
    ($($shape:ty),+) => {$(
        impl Composer<TexturedOptions> for $shape {
            fn composed_bounds(&self, options: &TexturedOptions) -> Aabb {
                self.bounds().loosened(margin(options))
            }

            fn draw_composed(&self, cx: &mut impl piet::RenderContext, options: &TexturedOptions) {
                draw_path(cx, self.outline_path(), options, None);
            }
        }
    )+};
}

textured_outline!(
    Line,
    Rectangle,
    Ellipse,
    QuadraticBezier,
    CubicBezier,
    Polyline,
    Polygon
);

impl Composer<TexturedOptions> for Arrow {
    fn composed_bounds(&self, options: &TexturedOptions) -> Aabb {
        self.internal_compute_bounds(Some(options.stroke_width))
            .loosened(margin(options))
    }

    fn draw_composed(&self, cx: &mut impl piet::RenderContext, options: &TexturedOptions) {
        draw_path(cx, self.to_kurbo(Some(options.stroke_width)), options, None);
    }
}

impl Composer<TexturedOptions> for PenPath {
    fn composed_bounds(&self, options: &TexturedOptions) -> Aabb {
        self.bounds().loosened(margin(options))
    }

    fn draw_composed(&self, cx: &mut impl piet::RenderContext, options: &TexturedOptions) {
        draw_path(cx, self.outline_path(), options, Some(self));
    }
}

// Preserve subpaths, closes, pressure and the original per-segment seed
// sequence. Flatten only the segment currently being drawn. In particular,
// a Bezier that returns to its start is not a zero-length line.
fn draw_path(
    cx: &mut impl piet::RenderContext,
    path: BezPath,
    options: &TexturedOptions,
    pen: Option<&PenPath>,
) {
    let Some(color) = options.stroke_color else {
        return;
    };
    let width = options.stroke_width;
    if !width.is_finite() || width <= 0.0 || !options.density.is_finite() || options.density <= 0.0
    {
        return;
    }
    let length = path.perimeter(0.25);
    if !length.is_finite() {
        return;
    }
    if length <= f64::EPSILON {
        if let Some(stroke) = pen {
            let radius = options
                .pressure_curve
                .apply(width, stroke.start.pressure.clamp(0.0, 1.0))
                * 0.5;
            if radius > 0.0 {
                cx.fill(
                    kurbo::Circle::new(stroke.start.pos.to_kurbo_point(), radius),
                    &Into::<piet::Color>::into(color),
                );
            }
        }
        return;
    }

    let density = (0.1 * options.density).min(MAX_DOTS as f64 / (length * width));
    let mut options = options.clone();
    let mut dots = BezPath::new();
    let mut remaining = MAX_DOTS;
    let mut fraction = 0.5;
    let mut start = Point::ORIGIN;
    let mut previous = start;
    let mut pressure = pen.map_or(1.0, |stroke| stroke.start.pressure);
    let mut segments = pen.into_iter().flat_map(|stroke| stroke.segments.iter());
    for command in path {
        if let PathEl::MoveTo(point) = command {
            start = point;
            previous = start;
            continue;
        }
        let mut part = options.clone();
        if let Some(segment) = segments.next() {
            let next = segment.end().pressure;
            part.stroke_width = options
                .pressure_curve
                .apply(width, ((pressure + next) * 0.5).clamp(0.0, 1.0));
            pressure = next;
        }
        let end = if command == PathEl::ClosePath {
            PathEl::LineTo(start)
        } else {
            command
        };
        kurbo::flatten([PathEl::MoveTo(previous), end], 0.25, |el| {
            if let PathEl::LineTo(point) = el {
                let line = Line::new(
                    na::vector![previous.x, previous.y],
                    na::vector![point.x, point.y],
                );
                let length = point.distance(previous);
                previous = point;
                if length > f64::EPSILON && part.stroke_width > f64::EPSILON && remaining > 0 {
                    fraction += length * part.stroke_width * density;
                    let count = (fraction as usize).min(remaining);
                    fraction -= count as f64;
                    remaining -= count;
                    if count > 0 {
                        append_dots(&mut dots, &line, &part, count);
                    }
                }
                part.advance_seed();
            }
        });
        options.advance_seed();
    }
    if !dots.is_empty() {
        cx.fill(dots, &Into::<piet::Color>::into(color));
    }
}

fn append_dots(bez_path: &mut BezPath, line: &Line, options: &TexturedOptions, count: usize) {
    let mut rng = crate::utils::new_rng_default_pcg64(options.seed);

    let line_vec = line.end - line.start;
    let line_rect = line.line_w_width_to_rect(options.stroke_width);

    // Radii scale with the stroke width, with a weight.
    let dots_radii = TexturedOptions::DOTS_RADII_DEFAULT
        * (1.0 + options.stroke_width * TexturedOptions::STROKE_WIDTH_RADII_WEIGHT);

    // Ranges for randomization
    let range_x = -line_rect.cuboid.half_extents[0]..line_rect.cuboid.half_extents[0];
    let range_y = -line_rect.cuboid.half_extents[1]..line_rect.cuboid.half_extents[1];
    let range_dots_rot = -std::f64::consts::FRAC_PI_8..std::f64::consts::FRAC_PI_8;
    let range_dots_rx = dots_radii[0] * 0.8..dots_radii[0] * 1.25;
    let range_dots_ry = dots_radii[1] * 0.8..dots_radii[1] * 1.25;

    let distr_x = Uniform::try_from(range_x).unwrap();
    let distr_dots_rot = Uniform::try_from(range_dots_rot).unwrap();
    let distr_dots_rx = Uniform::try_from(range_dots_rx).unwrap();
    let distr_dots_ry = Uniform::try_from(range_dots_ry).unwrap();

    let direction = na::Rotation2::rotation_between(&na::Vector2::x(), &line_vec).angle();
    for _ in 0..count {
        let x_pos = distr_x.sample(&mut rng);
        let y_pos = options
            .distribution
            .sample_for_range_symmetrical_clipped(&mut rng, range_y.clone());

        let pos = line_rect.transform.affine * na::point![x_pos, y_pos];

        let rotation_angle = direction + distr_dots_rot.sample(&mut rng);
        let radii = na::vector![
            distr_dots_rx.sample(&mut rng),
            distr_dots_ry.sample(&mut rng)
        ];

        let ellipse = kurbo::Ellipse::new(
            kurbo::Point {
                x: pos[0],
                y: pos[1],
            },
            radii.to_kurbo_vec(),
            rotation_angle,
        );

        bez_path.extend(ellipse.to_path(0.1));
    }
}
