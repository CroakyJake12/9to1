use kurbo::{stroke, BezPath, PathEl, Point, Stroke, StrokeOpts};
use std::io::{self, BufRead};

fn pair(p: Point) -> String {
    let round = |n: f64| (n * 1000.0).round() / 1000.0;
    format!("{} {}", round(p.x), round(p.y))
}

// The scene renderer uses native Béziers. Strict packaged SVGs use one
// closed filled outline per original stroke, with no runtime stroke parser.
fn encode(path: BezPath) -> String {
    let mut commands = Vec::new();
    for el in path {
        commands.push(match el {
            PathEl::MoveTo(p) => format!("M {}", pair(p)),
            PathEl::LineTo(p) => format!("L {}", pair(p)),
            PathEl::QuadTo(p, q) => format!("Q {} {}", pair(p), pair(q)),
            PathEl::CurveTo(p, q, r) => format!("C {} {} {}", pair(p), pair(q), pair(r)),
            PathEl::ClosePath => "Z".to_string(),
        });
    }
    commands.join(" ")
}

fn main() -> io::Result<()> {
    // Regeneration is an explicit authoring operation. A normal product build
    // consumes the checked-in paths without a Rust dependency or a download.
    let root = std::env::args_os().nth(1).expect("output root");
    let root = std::path::Path::new(&root);
    if root == std::path::Path::new("--normalise") {
        for row in io::stdin().lock().lines() {
            let row = row?;
            let (_, path) = row.split_once('\t').expect("source and path");
            println!("{}", encode(BezPath::from_svg(path).expect("valid path")));
        }
        return Ok(());
    }
    let mut keys = std::collections::HashSet::new();
    for line in io::stdin().lock().lines() {
        let line = line?;
        let fields: Vec<_> = line.split('\t').collect();
        assert!(fields.len() >= 4);
        for alias in fields[2].split_whitespace() {
            assert!(keys.insert(alias.to_owned()), "duplicate asset alias");
            let (dir, stem) = match alias.split_once('/') {
                Some(("B", name)) => ("Browse/NativeUI/Assets", name.to_owned()),
                Some(("H", name)) => (
                    "shared/src/Haven.Desktop/Assets/HomeRail",
                    format!("home-rail-{name}"),
                ),
                Some(("S", name)) => (
                    "shared/src/Haven.Desktop/Assets/SpacesRail",
                    format!("spaces-rail-{name}"),
                ),
                Some(("G", name)) => (
                    "shared/src/Haven.Desktop/Assets/GamesAtlas",
                    name.to_owned(),
                ),
                None => ("shared/src/Haven.Desktop/Assets", alias.to_owned()),
                _ => panic!("unknown icon family"),
            };
            assert!(stem.chars().all(|c| c.is_ascii_alphanumeric() || c == '-'));
            let directory = root.join("9to1 Workspace").join(dir);
            std::fs::create_dir_all(&directory)?;
            let mut svg = String::from("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"currentColor\">\n");
            for path in &fields[3..] {
                let source = BezPath::from_svg(path).expect("valid icon path");
                let geometry = if matches!(alias, "B/chrome-starred" | "B/chrome-favourite") {
                    source
                } else {
                    stroke(source, &Stroke::new(1.75), &StrokeOpts::default(), 0.0125)
                };
                let commands = encode(geometry);
                assert!(
                    !commands.is_empty() && !commands.contains("NaN") && !commands.contains("inf")
                );
                svg.push_str(&format!("  <path d=\"{commands}\"/>\n"));
            }
            svg.push_str("</svg>\n");
            std::fs::write(directory.join(format!("{stem}.svg")), svg)?;
        }
    }
    eprintln!("Wrote {} interface assets", keys.len());
    Ok(())
}
