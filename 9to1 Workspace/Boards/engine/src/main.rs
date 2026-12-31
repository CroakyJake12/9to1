use collab::core::collab::Collab;
use collab_database::fields::date_type_option::DateCellData;
use collab_database::rows::Cell;
use collab_database::template::csv::CSVTemplate;
use collab_document::blocks::{Block, DocumentData, DocumentMeta};
use collab_document::document::Document;
use collab_document::importer::md_importer::MDImporter;
use collab_folder::{CollabOrigin, Folder, FolderData, View, ViewLayout, Workspace};
use serde::Deserialize;
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::io::{Read, Write};

#[path = "../fork/frontend/rust-lib/flowy-database2/src/services/database/calendar_query.rs"]
mod calendar_query;
#[path = "../fork/frontend/rust-lib/flowy-folder/src/workspace_query.rs"]
mod workspace_query;

const LIMIT: usize = 4 * 1024 * 1024;

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "camelCase", deny_unknown_fields)]
enum Request {
    ImportMarkdown {
        page: String,
        text: String,
    },
    ImportTable {
        text: String,
        separator: char,
    },
    Undated {
        events: Vec<CalendarRow>,
    },
    MovePage {
        parent: String,
        ids: Vec<String>,
        from: usize,
        to: usize,
    },
    EditBlocks {
        page: String,
        rows: Vec<Row>,
        edit: Edit,
    },
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct CalendarRow {
    id: String,
    timestamp: Option<i64>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Row {
    id: String,
    kind: String,
}

#[derive(Deserialize)]
#[serde(tag = "action", rename_all = "camelCase", deny_unknown_fields)]
enum Edit {
    Insert {
        after: Option<String>,
        rows: Vec<Row>,
    },
    Move {
        id: String,
        after: Option<String>,
    },
    Delete {
        id: String,
    },
}

fn main() {
    let response = run().unwrap_or_else(|_| json!({"ok": false}));
    let output = serde_json::to_vec(&response).expect("JSON values are serializable");
    if output.len() > LIMIT || std::io::stdout().lock().write_all(&output).is_err() {
        std::process::exit(1);
    }
}

fn run() -> Result<Value, Box<dyn std::error::Error>> {
    let mut input = Vec::new();
    std::io::stdin()
        .take(LIMIT as u64 + 1)
        .read_to_end(&mut input)?;
    if input.len() > LIMIT {
        return Err("Selection too large".into());
    }
    let request: Request = serde_json::from_slice(&input)?;
    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_time()
        .build()?;
    let _context = runtime.enter();
    let result = match request {
        Request::ImportMarkdown { page, text } => {
            let data = MDImporter::new(None).import(&page, text)?;
            let document = Document::create(&page, data)?;
            document.validate()?;
            serde_json::to_value(document.get_document_data()?)?
        }
        Request::ImportTable { text, separator } => import_table(text, separator)?,
        Request::Undated { events } => undated(events)?,
        Request::MovePage {
            parent,
            ids,
            from,
            to,
        } => move_page(parent, ids, from, to)?,
        Request::EditBlocks { page, rows, edit } => edit_blocks(page, rows, edit)?,
    };
    Ok(json!({"ok":true,"result":result}))
}

type Outcome = Result<Value, Box<dyn std::error::Error>>;

fn import_table(text: String, separator: char) -> Outcome {
    if !matches!(separator, ',' | '\t' | ';') {
        return Err("Unsupported delimiter".into());
    }
    // Validate the whole rectangular input before invoking the importer's permissive
    // reader. Escape literal percent signs in body cells for its URL decoding step.
    let mut reader = csv::ReaderBuilder::new()
        .delimiter(separator as u8)
        .from_reader(text.as_bytes());
    let header = reader.headers()?.clone();
    if header.is_empty() || header.len() > 50 {
        return Err("Unsupported column count".into());
    }
    let mut csv = csv::Writer::from_writer(Vec::new());
    csv.write_record(&header)?;
    let mut count = 1;
    for record in reader.records() {
        if count == 100 {
            return Err("Too many rows".into());
        }
        let row = record?;
        csv.write_record(row.iter().map(|cell| cell.replace('%', "%25")))?;
        count += 1;
    }
    let bytes = csv.into_inner()?;
    let table = CSVTemplate::try_from_reader(bytes.as_slice(), false, None)?;
    if table.fields.len() != header.len()
        || table.rows.len() + 1 != count
        || table.rows.iter().any(|row| row.len() != header.len())
    {
        return Err("Incomplete table".into());
    }
    Ok(json!({"header": header.iter().collect::<Vec<_>>(), "rows": table.rows}))
}

fn valid_id(id: &str) -> bool {
    !id.is_empty() && id.len() <= 128 && !id.chars().any(char::is_control)
}

fn undated(events: Vec<CalendarRow>) -> Outcome {
    let mut seen = HashSet::new();
    if events.len() > 4096
        || events.iter().any(|row| !valid_id(&row.id) || !seen.insert(&row.id))
    {
        return Err("Invalid calendar rows".into());
    }
    // Only the selected view's record ids and optional dates cross this boundary.
    // Do not copy names or other Data fields into the calendar worker.
    let ids = calendar_query::get_no_date_calendar_events_handler(
        events,
        |row| {
            let date = row.timestamp.map(DateCellData::from_timestamp).unwrap_or_default();
            DateCellData::from(&Cell::from(&date)).timestamp
        },
        |row| row.id,
    );
    Ok(json!({"order": ids}))
}

fn move_page(parent: String, ids: Vec<String>, from: usize, to: usize) -> Outcome {
    if !valid_id(&parent)
        || ids.len() > 4096
        || from >= ids.len()
        || to >= ids.len()
        || ids.iter().any(|id| !valid_id(id) || id == &parent)
        || ids.iter().collect::<HashSet<_>>().len() != ids.len()
    {
        return Err("Invalid folder move".into());
    }
    // A detached projection has one local actor and no cloud source, plugins or grants.
    let actor = 1i64;
    let collab = Collab::new_with_origin(CollabOrigin::Empty, &parent, vec![], false);
    let data = FolderData::new(Workspace::new(parent.clone(), String::new(), actor));
    let mut folder = Folder::create(actor, collab, None, data);
    for (index, id) in ids.iter().enumerate() {
        let view = View::new(
            id.clone(),
            parent.clone(),
            String::new(),
            ViewLayout::Document,
            Some(actor),
        );
        folder.insert_view(view, Some(index as u32));
    }
    folder
        .move_view(&ids[from], from as u32, to as u32)
        .ok_or("Unknown view")?;
    folder.validate()?;
    let current = folder.get_workspace_id().ok_or("No workspace")?;
    let workspace = folder.get_workspace_info(&current).ok_or("Unknown workspace")?;
    let workspaces = workspace_query::get_all_workspace_handler(
        (&parent, actor),
        (&current, actor),
        workspace,
        |item| &item.id,
    )
    .ok_or("The workspace changed")?;
    let workspace = workspaces.first().ok_or("Missing workspace")?;
    let ordered = folder.get_views_belong_to(&workspace.id);
    if !workspace.child_views.items.iter().map(|child| &child.id)
        .eq(ordered.iter().map(|child| &child.id))
    {
        return Err("Incomplete workspace".into());
    }
    let ids: Vec<_> = ordered.iter().map(|item| &item.id).collect();
    Ok(json!({"order":ids}))
}

fn block(id: String, kind: String, parent: String) -> Block {
    Block {
        children: id.clone(),
        id,
        ty: kind,
        parent,
        data: HashMap::new(),
        external_id: None,
        external_type: None,
    }
}

fn edit_blocks(page: String, rows: Vec<Row>, edit: Edit) -> Outcome {
    if !valid_id(&page) || rows.len() > 4096 {
        return Err("Unsupported page".into());
    }
    let mut blocks = HashMap::new();
    blocks.insert(
        page.clone(),
        block(page.clone(), "page".into(), String::new()),
    );
    let mut ids = Vec::with_capacity(rows.len());
    for row in rows {
        if !valid_id(&row.id) || !valid_id(&row.kind) || blocks.contains_key(&row.id) {
            return Err("Invalid block".into());
        }
        ids.push(row.id.clone());
        blocks.insert(row.id.clone(), block(row.id, row.kind, page.clone()));
    }
    let mut children = HashMap::new();
    children.insert(page.clone(), ids);
    let mut doc = Document::create(
        &page,
        DocumentData {
            page_id: page.clone(),
            blocks,
            meta: DocumentMeta {
                children_map: children,
                text_map: Some(HashMap::new()),
            },
        },
    )?;
    let exists = |id: &str| id != page && doc.get_block(id).is_some();
    match edit {
        Edit::Insert { mut after, rows } => {
            if rows.is_empty() || rows.len() > 256 || after.as_deref().is_some_and(|id| !exists(id))
            {
                return Err("Invalid insertion point".into());
            }
            for row in rows {
                if !valid_id(&row.id) || !valid_id(&row.kind) || doc.get_block(&row.id).is_some() {
                    return Err("Invalid new block".into());
                }
                let inserted = doc.insert_block(block(row.id, row.kind, page.clone()), after)?;
                after = Some(inserted.id);
            }
        }
        Edit::Move { id, after } => {
            if !exists(&id) || after.as_deref().is_some_and(|a| !exists(a) || a == id) {
                return Err("Invalid move".into());
            }
            doc.move_block(&id, Some(page.clone()), after)?;
        }
        Edit::Delete { id } => {
            if !exists(&id) {
                return Err("Unknown block".into());
            }
            doc.delete_block(&id)?;
        }
    }
    doc.validate()?;
    Ok(json!({"order": doc.get_block_children_ids(&page)}))
}
