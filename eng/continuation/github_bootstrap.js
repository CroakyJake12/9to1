// Run in the tools-enabled functions.exec environment, not in Node or a browser.
// Set load("9to1-bootstrap-request") as documented in the companion README.
// This program reads the private repository and creates new scratch directories.
// It does not publish, alter Git refs, start a service or invoke a model.

const request = load("9to1-bootstrap-request");
const repository = "CroakyJake12/9to1-overnight-recovery-20261126";
function requireValue(condition, message) {
  if (!condition) throw new Error(message);
}
requireValue(request && /^[0-9a-f]{40}$/.test(request.commit), "Pin an observed immutable private commit");
requireValue(/^docs\/independence\/bootstrap\/[a-zA-Z0-9_-]+\/index\.json$/.test(request.index_path),
  "Choose the bundle index registered in the latest checkpoint");
for (const path of [request.download_dir, request.destination]) {
  requireValue(typeof path === "string" && path.startsWith("/") && !/[\0\r\n]/.test(path),
    "New absolute scratch paths required");
}
requireValue(request.download_dir !== request.destination, "Download and source directories must differ");
const prefix = request.index_path.slice(0, -"index.json".length);
const api = "https://api.github.com/repos/" + repository;

async function readApi(suffix) {
  const result = await tools.mcp__codex_apps__github_fetch({ url: suffix ? api + "/" + suffix : api });
  requireValue(!result.isError, "GitHub read failed: " + suffix);
  const value = result.structuredContent?.structuredContent ?? result.structuredContent;
  return JSON.parse(value.content);
}
async function readFile(path, expectedBlob) {
  const result = await tools.mcp__codex_apps__github_fetch_file({
    repository_full_name: repository, path, ref: request.commit, encoding: "utf-8"
  });
  requireValue(!result.isError, "GitHub file read failed: " + path);
  const value = result.structuredContent;
  requireValue(value && value.encoding === "utf-8" && typeof value.content === "string"
    && /^[0-9a-f]{40}$/.test(value.sha), "Complete UTF-8 GitHub file required");
  if (expectedBlob) requireValue(value.sha === expectedBlob, "GitHub blob differs: " + path);
  return value;
}
const repo = await readApi("");
requireValue(repo.private === true && repo.full_name === repository, "The canonical repository must be private");
const indexFile = await readFile(request.index_path);
const index = JSON.parse(indexFile.content);
requireValue(index.schema === "9to1-source-bootstrap-v1" && index.source_manifest === "source-manifest.json"
  && Array.isArray(index.parts) && index.parts.length > 0 && index.parts.length <= 683,
  "Unsupported bootstrap index");
const manifestFile = await readFile(prefix + index.source_manifest, index.source_manifest_git_blob_sha1);
const manifest = JSON.parse(manifestFile.content);
requireValue(manifest.repository === repository && Array.isArray(manifest.files)
  && manifest.files.length > 0 && manifest.files.length <= 4096, "Unsupported source manifest");

// The archive can remain useful after unrelated documentation/desktop commits.
// Verify every selected source path AND the complete selected path set at this
// pinned commit. A stale archive must not silently omit a new backend module.
const roots = ["eng/dulche/service", "eng/development/local-swarm",
  "9to1 Models/Dulche Alpha/Training", "eng/continuation"];
requireValue(JSON.stringify(manifest.policy.python_roots) === JSON.stringify(roots)
  && Array.isArray(manifest.policy.donor_files) && Array.isArray(manifest.policy.ancillary_files)
  && Array.isArray(manifest.policy.excluded_directories), "Unknown source selection policy");
const explicit = new Set([...manifest.policy.donor_files, ...manifest.policy.ancillary_files]);
const excluded = new Set(manifest.policy.excluded_directories);
function ordinary(path) {
  return !path.split("/").some(part => excluded.has(part));
}
function selected(path) {
  return ordinary(path) && (explicit.has(path)
    || (path.endsWith(".py") && roots.some(root => path.startsWith(root + "/"))));
}
function neededDirectory(path) {
  return ordinary(path) && (roots.some(root => path === root || path.startsWith(root + "/")
    || root.startsWith(path + "/")) || [...explicit].some(file => file.startsWith(path + "/")));
}
const commit = await readApi("git/commits/" + request.commit);
const observed = new Map();
let queue = [{ path: "", sha: commit.tree.sha }];
let treeReads = 0;
while (queue.length) {
  const batch = queue.splice(0, 8);
  const results = await Promise.allSettled(batch.map(async item => ({
    ...item, value: await readApi("git/trees/" + item.sha)
  })));
  for (const result of results) {
    if (result.status !== "fulfilled") throw result.reason;
    const item = result.value;
    requireValue(!item.value.truncated && Array.isArray(item.value.tree), "Complete Git tree required");
    treeReads++;
    for (const entry of item.value.tree) {
      const path = item.path ? item.path + "/" + entry.path : entry.path;
      if (entry.type === "tree" && neededDirectory(path)) queue.push({ path, sha: entry.sha });
      else if (selected(path)) observed.set(path, entry);
    }
  }
}
requireValue(observed.size === manifest.files.length, "Source set differs; regenerate the bootstrap or recover changed source explicitly");
for (const file of manifest.files) {
  const entry = observed.get(file.path);
  requireValue(entry && entry.type === "blob" && entry.sha === file.git_blob_sha1 && entry.mode === file.mode,
    "Stale or mismatched bootstrap source: " + file.path);
}
const toolPath = "eng/continuation/source_bootstrap.py";
const toolEntry = manifest.files.find(file => file.path === toolPath);
requireValue(toolEntry, "Bootstrap restorer source is absent");
const restorer = await readFile(toolPath, toolEntry.git_blob_sha1);

// JSON is parsed inside a single-quoted Python heredoc. It is never interpolated
// into executable shell text; embedded $, quotes and newlines remain data.
async function python(body, payload) {
  const literal = JSON.stringify(JSON.stringify(payload));
  const command = "/usr/bin/python3 - <<'BOOTSTRAP_PY'\nimport json, os\nfrom pathlib import Path\n"
    + "value = json.loads(" + literal + ")\n" + body + "\nBOOTSTRAP_PY";
  const result = await tools.exec_command({ cmd: command, max_output_tokens: 2000, yield_time_ms: 1000 });
  requireValue(result.exit_code === 0, "Scratch operation failed: " + result.output);
  return result;
}
await python("Path(value['directory']).mkdir(mode=0o700)", { directory: request.download_dir });
async function writeFresh(name, content) {
  requireValue(/^[a-zA-Z0-9_.-]+$/.test(name), "Ordinary download filename required");
  await python("fd = os.open(value['path'], os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)\n"
    + "with os.fdopen(fd, 'w', encoding='utf-8', newline='') as stream:\n"
    + "    stream.write(value['content'])\n    stream.flush()\n    os.fsync(stream.fileno())",
    { path: request.download_dir + "/" + name, content });
}
await writeFresh("index.json", indexFile.content);
await writeFresh("source-manifest.json", manifestFile.content);
await writeFresh("source_bootstrap.py", restorer.content);
for (let offset = 0; offset < index.parts.length; offset += 6) {
  const batch = index.parts.slice(offset, offset + 6);
  const results = await Promise.allSettled(batch.map(async (part, position) => {
    const expectedName = "source-" + String(offset + position + 1).padStart(4, "0") + ".tar.gz.b64";
    requireValue(part.path === expectedName, "Unexpected archive part path/order");
    const file = await readFile(prefix + part.path, part.git_blob_sha1);
    requireValue(/^[A-Za-z0-9+/=]+\n$/.test(file.content), "Complete base64 part required");
    return { part, file };
  }));
  for (const result of results) {
    if (result.status !== "fulfilled") throw result.reason;
    await writeFresh(result.value.part.path, result.value.file.content);
  }
}
function shellQuote(value) {
  return "'" + value.replace(/'/g, "'\\''") + "'";
}
let run = await tools.exec_command({
  cmd: "/usr/bin/python3 " + shellQuote(request.download_dir + "/source_bootstrap.py")
    + " restore --bundle-dir " + shellQuote(request.download_dir)
    + " --index-blob " + shellQuote(indexFile.sha)
    + " --destination " + shellQuote(request.destination),
  max_output_tokens: 3000, yield_time_ms: 1000
});
let output = run.output;
while (run.session_id) {
  run = await tools.write_stdin({ session_id: run.session_id, chars: "", yield_time_ms: 1000, max_output_tokens: 3000 });
  output += run.output;
}
requireValue(run.exit_code === 0, "Source restoration failed: " + output);
const receipt = { pinned_commit: request.commit, tree: commit.tree.sha, selected_source_files: observed.size,
  source_tree_reads: treeReads, index_path: request.index_path, restoration: JSON.parse(output) };
await writeFresh("recovery-receipt.json", JSON.stringify(receipt, null, 2) + "\n");
store("9to1-bootstrap-result", receipt);
text(receipt);
