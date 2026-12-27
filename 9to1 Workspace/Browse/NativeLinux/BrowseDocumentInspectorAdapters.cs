using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Browse;

/// <summary>Shared bounded page observation/edit script and strict result parsing
/// for both owned engine adapters. All page-produced data is treated as untrusted
/// bounded data; no result here grants authority or writes outside this tab.</summary>
internal static class BrowseDocumentInspectorSupport
{
    internal static readonly string[] SafeStyleProperties =
    [
        "display", "position", "color", "background-color", "font-family", "font-size", "font-weight",
        "font-style", "line-height", "letter-spacing", "text-align", "text-decoration-line",
        "text-transform", "white-space", "overflow-x", "overflow-y", "opacity", "visibility", "z-index",
        "box-sizing", "width", "height", "min-width", "min-height", "max-width", "max-height",
        "margin", "padding", "border-color", "border-radius",
        "margin-top", "margin-right", "margin-bottom", "margin-left",
        "padding-top", "padding-right", "padding-bottom", "padding-left",
        "border-top-width", "border-right-width", "border-bottom-width", "border-left-width",
        "border-top-style", "border-right-style", "border-bottom-style", "border-left-style",
        "border-top-color", "border-right-color", "border-bottom-color", "border-left-color",
        "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius",
        "border-bottom-left-radius", "flex-direction", "flex-wrap", "justify-content", "align-items",
        "align-self", "align-content", "gap", "row-gap", "column-gap", "grid-template-columns",
        "grid-template-rows", "transform", "order", "flex-grow", "flex-shrink", "flex-basis"
    ];

    internal static readonly HashSet<string> SafeStylePropertySet = new(SafeStyleProperties, StringComparer.OrdinalIgnoreCase);

    internal static readonly string[] SafeAttributeNames =
    [
        "id", "class", "role", "aria-label", "aria-labelledby", "aria-describedby", "alt", "title",
        "href", "src", "rel", "target", "lang", "dir", "tabindex", "disabled",
        "readonly", "required", "multiple", "type", "colspan", "rowspan", "for"
    ];

    internal static readonly HashSet<string> SafeAttributeSet = new(SafeAttributeNames, StringComparer.OrdinalIgnoreCase);

    private const string Prefix = """
        (() => {
        const P = __ARGS__;
        const SAFE_STYLE = __SAFE_STYLE__;
        const SAFE_STYLE_SET = new Set(SAFE_STYLE);
        const SAFE_ATTR = __SAFE_ATTR__;
        const SKIP_TEXT_TAGS = new Set(["script","style","noscript","template","head","meta","link","title","input","textarea","select","option","optgroup","datalist","progress","meter","canvas","embed","object","audio","video","source","track","br","hr","img","picture","map","area","base","col","param","wbr","output"]);
        const SKIP_CHILDREN_TAGS = new Set(["script","style","noscript","template","head","select","textarea"]);
        const TEXT_EDIT_DISALLOWED_TAGS = new Set(["script","style","noscript","template","head","meta","link","title","input","textarea","select","option","optgroup","datalist","progress","meter","canvas","embed","object","audio","video","source","track","br","hr","img","picture","map","area","base","col","param","wbr","output","iframe","frame","svg","math"]);
        const BAD_STYLE_VALUE = /(?:url\s*\(|expression\s*\(|javascript\s*:|@import|behavior\s*:|-moz-binding|!|[;{}<>\\])/i;
        const CONTROL = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g;
        const round = v => Number.isFinite(v) ? Math.round(v * 100) / 100 : 0;
        const finite = (v, fallback) => { const n = Number(v); return Number.isFinite(n) ? n : fallback; };
        const clean = (s, max) => {
          if (typeof s !== 'string') return '';
          let t = s.slice(0, max * 4).replace(CONTROL, ' ').replace(/\s+/g, ' ').trim();
          if (t.length > max) t = t.slice(0, max);
          return t;
        };
        const schemeOk = () => location.protocol === 'http:' || location.protocol === 'https:';
        const sanitizeUrl = raw => {
          if (typeof raw !== 'string' || raw.length === 0 || raw.length > 8192) return '';
          try {
            const u = new URL(raw, document.baseURI);
            if (u.protocol !== 'https:' && u.protocol !== 'http:') return '';
            return (u.origin + u.pathname).slice(0, 300);
          } catch { return ''; }
        };
        const styleValueSafe = v => typeof v === 'string' && v.length <= 160 &&
          !/[\u0000-\u001f\u007f]/.test(v) && !BAD_STYLE_VALUE.test(v);
        const cssEscape = s => {
          try { if (window.CSS && typeof CSS.escape === 'function') return CSS.escape(s); } catch (e) {}
          return String(s).replace(/[^a-zA-Z0-9_-]/g, c => '\\' + c);
        };
        const selectorFor = el => {
          try {
            if (el.id && el.id.length <= 96) {
              const candidate = '#' + cssEscape(el.id);
              if (document.querySelectorAll(candidate).length === 1) return candidate.slice(0, 512);
            }
          } catch (e) {}
          const parts = [];
          let cur = el;
          while (cur && cur.nodeType === 1) {
            if (cur === document.documentElement) { parts.unshift('html'); break; }
            const tag = (cur.tagName || '').toLowerCase();
            const parent = cur.parentElement;
            if (!parent || parent === document) { parts.unshift(tag); break; }
            let index = 1;
            let sib = cur.previousElementSibling;
            while (sib) { if ((sib.tagName || '').toLowerCase() === tag) index++; sib = sib.previousElementSibling; }
            parts.unshift(tag + ':nth-of-type(' + index + ')');
            if (parts.length >= 48) break;
            cur = parent;
          }
          return parts.join(' > ').slice(0, 512);
        };
        const visibleCheck = el => {
          let node = el;
          while (node && node.nodeType === 1) {
            let s; try { s = getComputedStyle(node); } catch (e) { return false; }
            if (!s) return false;
            if (s.display === 'none' || s.visibility === 'hidden' || s.visibility === 'collapse') return false;
            const op = Number.parseFloat(s.opacity);
            if (Number.isFinite(op) && op <= 0) return false;
            node = node.parentElement;
          }
          return true;
        };
        const visibleRects = el => {
          if (!el || !el.isConnected || !visibleCheck(el)) return [];
          const vw = Math.max(0, finite(window.innerWidth, 0));
          const vh = Math.max(0, finite(window.innerHeight, 0));
          if (vw <= 0 || vh <= 0) return [];
          let list;
          try { list = el.getClientRects(); } catch (e) { return []; }
          const out = [];
          for (const r of list) {
            if (!r || r.width <= 0 || r.height <= 0 || r.right <= 0 || r.bottom <= 0 || r.left >= vw || r.top >= vh) continue;
            const x = Math.max(0, r.left), y = Math.max(0, r.top);
            const right = Math.min(vw, r.right), bottom = Math.min(vh, r.bottom);
            if (right > x && bottom > y) out.push({ x: round(x), y: round(y), width: round(right - x), height: round(bottom - y) });
            if (out.length >= 8) break;
          }
          return out;
        };
        const sanitizeAttrValue = (name, value) => {
          if (typeof value !== 'string') return null;
          if (name === 'href' || name === 'src') return sanitizeUrl(value);
          const v = clean(value, name === 'class' || name === 'aria-label' || name === 'title' || name === 'alt' ? 160 : 80);
          return v.length > 0 ? v : null;
        };
        const safeAttributes = el => {
          const out = {};
          let count = 0;
          for (const name of SAFE_ATTR) {
            if (count >= 16) break;
            let raw;
            try { raw = el.getAttribute(name); } catch (e) { raw = null; }
            if (raw === null) continue;
            const value = sanitizeAttrValue(name, raw);
            if (value === null) continue;
            out[name] = value;
            count++;
          }
          return out;
        };
        const styleSnapshot = (el, includeComputed) => {
          const inline = {};
          const computed = {};
          for (const name of SAFE_STYLE) {
            let iv = '';
            try { iv = el.style && typeof el.style.getPropertyValue === 'function' ? el.style.getPropertyValue(name) : ''; } catch (e) {}
            if (iv && styleValueSafe(iv)) inline[name] = clean(iv, 160);
          }
          if (includeComputed) {
            let cs = null;
            try { cs = getComputedStyle(el); } catch (e) {}
            if (cs) {
              for (const name of SAFE_STYLE) {
                let cv = '';
                try { cv = cs.getPropertyValue(name); } catch (e) {}
                if (cv && styleValueSafe(cv)) computed[name] = clean(cv, 160);
              }
            }
          }
          return { inline, computed };
        };
        const boxModel = el => {
          let r; let cs;
          try { r = el.getBoundingClientRect(); cs = getComputedStyle(el); } catch (e) { return null; }
          if (!r || !cs) return null;
          const edge = name => {
            const n = Number.parseFloat(cs.getPropertyValue(name));
            return Number.isFinite(n) ? round(name.startsWith('margin-') ? n : Math.max(0, n)) : 0;
          };
          const margin = { top: edge('margin-top'), right: edge('margin-right'), bottom: edge('margin-bottom'), left: edge('margin-left') };
          const border = { top: edge('border-top-width'), right: edge('border-right-width'), bottom: edge('border-bottom-width'), left: edge('border-left-width') };
          const padding = { top: edge('padding-top'), right: edge('padding-right'), bottom: edge('padding-bottom'), left: edge('padding-left') };
          const box = (left, top, right, bottom, w, h) => ({
            x: round(left), y: round(top), width: round(Math.max(0, w)), height: round(Math.max(0, h))
          });
          const borderBox = box(r.left, r.top, r.right, r.bottom, r.width, r.height);
          const paddingBox = box(r.left + border.left, r.top + border.top, r.right - border.right, r.bottom - border.bottom,
            r.width - border.left - border.right, r.height - border.top - border.bottom);
          const contentBox = box(r.left + border.left + padding.left, r.top + border.top + padding.top,
            r.right - border.right - padding.right, r.bottom - border.bottom - padding.bottom,
            r.width - border.left - border.right - padding.left - padding.right,
            r.height - border.top - border.bottom - padding.top - padding.bottom);
          return {
            borderBox, paddingBox, contentBox, margin, border, padding,
            scrollWidth: Math.max(0, Math.min(10000000, Math.round(finite(el.scrollWidth, 0)))),
            scrollHeight: Math.max(0, Math.min(10000000, Math.round(finite(el.scrollHeight, 0))))
          };
        };
        const plainLeaf = el =>
          el.namespaceURI === 'http://www.w3.org/1999/xhtml' && !el.isContentEditable &&
          !el.closest('[contenteditable],input,textarea,select,option,datalist,output,[role="textbox"],[role="searchbox"],[role="combobox"],[role="spinbutton"]') &&
          el.childNodes.length === 1 && el.firstChild.nodeType === Node.TEXT_NODE;
        const leafText = (el, max) => {
          const tag = (el.tagName || '').toLowerCase();
          if (!max || SKIP_TEXT_TAGS.has(tag) || TEXT_EDIT_DISALLOWED_TAGS.has(tag) || !plainLeaf(el)) return null;
          const text = el.firstChild.data;
          if (!text || text.length > max || /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/.test(text)) return null;
          return text.trim() ? text : null;
        };
        const stateForCapture = P => {
          const key = P.stateKey;
          let st = globalThis[key];
          if (!st || typeof st !== 'object' || !st.doc || st.doc !== document || !st.idToNode || !st.nodeToId || typeof st.docId !== 'string') {
            st = { doc: document, docId: P.newDocumentId, rev: 0, nodeToId: new WeakMap(), idToNode: new Map(), nextNode: 1, edits: new Map(), nextEdit: 1 };
            try { Object.defineProperty(globalThis, key, { value: st, configurable: true, writable: true, enumerable: false }); }
            catch (e) { globalThis[key] = st; }
          }
          return st;
        };
        const nodeIdFor = (st, el) => {
          let id = st.nodeToId.get(el);
          if (!id) {
            id = 'n' + (st.nextNode++) + '-' + st.docId.slice(0, 8);
            st.nodeToId.set(el, id);
          }
          st.idToNode.set(id, el);
          return id;
        };
        const resourceKind = initiator => {
          switch ((initiator || '').toLowerCase()) {
            case 'script': return 'Script'; case 'link': return 'Stylesheet'; case 'css': return 'Stylesheet';
            case 'img': case 'image': return 'Image'; case 'font': return 'Font'; case 'fetch': return 'Fetch';
            case 'xmlhttprequest': return 'XmlHttpRequest'; case 'navigation': return 'Document'; default: return 'Other';
          }
        };
        const resourceSummary = (include, max) => {
          const out = { totalEntries: 0, truncated: false, entries: [] };
          if (!include) return out;
          let list = [];
          try { list = performance.getEntriesByType ? performance.getEntriesByType('resource') : []; } catch (e) { list = []; }
          if (!Array.isArray(list)) list = [];
          out.totalEntries = list.length;
          const take = Math.min(list.length, max);
          out.truncated = list.length > take;
          for (let i = 0; i < take; i++) {
            const e = list[i];
            if (!e || typeof e.name !== 'string') continue;
            const url = sanitizeUrl(e.name);
            if (!url) continue;
            const entry = { kind: resourceKind(e.initiatorType), sanitizedUrl: url, initiatorType: clean(e.initiatorType || '', 40) || null };
            const st = Number(e.startTime); if (Number.isFinite(st) && st >= 0) entry.startTimeMs = round(st);
            const du = Number(e.duration); if (Number.isFinite(du) && du >= 0) entry.durationMs = round(du);
            const ts = Number(e.transferSize); if (Number.isFinite(ts) && ts >= 0) entry.transferSizeBytes = Math.round(ts);
            const eb = Number(e.encodedBodySize); if (Number.isFinite(eb) && eb >= 0) entry.encodedBodySizeBytes = Math.round(eb);
            const db = Number(e.decodedBodySize); if (Number.isFinite(db) && db >= 0) entry.decodedBodySizeBytes = Math.round(db);
            out.entries.push(entry);
          }
          return out;
        };
        const timingSummary = include => {
          const out = { timingAvailable: false };
          try { out.readyState = clean(document.readyState || '', 20) || null; } catch (e) {}
          if (!include) return out;
          try {
            const nav = performance.getEntriesByType ? performance.getEntriesByType('navigation')[0] : null;
            const timing = performance.timing || null;
            const value = (name, navName, timingName) => {
              let v = undefined;
              if (nav && navName in nav) v = Number(nav[navName]);
              if ((!Number.isFinite(v) || v < 0) && timing && timingName && timing[timingName]) v = Number(timing[timingName]) - Number(timing.navigationStart || 0);
              return Number.isFinite(v) && v >= 0 ? round(v) : undefined;
            };
            const dom = value('domContentLoaded', 'domContentLoadedEventEnd', 'domContentLoadedEventEnd');
            const load = value('load', 'loadEventEnd', 'loadEventEnd');
            const interactive = value('domInteractive', 'domInteractive', 'domInteractive');
            const responseStart = value('responseStart', 'responseStart', 'responseStart');
            const responseEnd = value('responseEnd', 'responseEnd', 'responseEnd');
            if ([dom, load, interactive, responseStart, responseEnd].some(x => x !== undefined)) out.timingAvailable = true;
            if (dom !== undefined) out.domContentLoadedMs = dom;
            if (load !== undefined) out.loadEventMs = load;
            if (interactive !== undefined) out.domInteractiveMs = interactive;
            if (responseStart !== undefined) out.responseStartMs = responseStart;
            if (responseEnd !== undefined) out.responseEndMs = responseEnd;
            const paints = performance.getEntriesByType ? performance.getEntriesByType('paint') : [];
            for (const p of paints || []) {
              if (!p || typeof p.name !== 'string') continue;
              const st = Number(p.startTime);
              if (!Number.isFinite(st) || st < 0) continue;
              if (p.name === 'first-paint') { out.firstPaintMs = round(st); out.timingAvailable = true; }
              else if (p.name === 'first-contentful-paint') { out.firstContentfulPaintMs = round(st); out.timingAvailable = true; }
            }
          } catch (e) {}
          return out;
        };
        const sourceSummary = (st, include, max) => {
          const out = [];
          if (!include) return out;
          const add = (kind, rawUrl, el, label) => {
            if (out.length >= max) return;
            const url = sanitizeUrl(rawUrl);
            if (!url) return;
            let nodeId = null;
            try { if (el) nodeId = st.nodeToId.get(el) || null; } catch (e) {}
            out.push({ kind, sanitizedUrl: url, nodeId, label: clean(label || '', 80) || null });
          };
          add('Document', location.href, null, 'Document');
          let list = [];
          try { list = document.querySelectorAll('script[src], link[rel~="stylesheet"][href], iframe[src], frame[src]'); } catch (e) { list = []; }
          for (const el of list || []) {
            if (out.length >= max) break;
            const tag = (el.tagName || '').toLowerCase();
            const url = tag === 'script' ? el.getAttribute('src') : el.getAttribute(tag === 'link' ? 'href' : 'src');
            add(tag === 'script' ? 'Script' : tag === 'link' ? 'Stylesheet' : 'Frame', url, el, el.id || tag);
          }
          return out;
        };
        const capture = P => {
          if (!schemeOk()) return { status: 'Unsupported', message: 'This tab is not an active HTTP or HTTPS page.' };
          if (!document.documentElement) return { status: 'Unsupported', message: 'The page has no document element.' };
          if (P.expectedOrigin && P.expectedOrigin !== location.origin) return { status: 'DocumentChanged', message: 'The active page origin changed.' };
          const st = stateForCapture(P);
          if (P.expectedDocumentId && P.expectedDocumentId !== st.docId) return { status: 'DocumentChanged', message: 'The active page document changed.' };
          // Nodes from a previous viewport must not accumulate or become
          // fresh targets after their selectors are recycled.
          const point = P.hitPoint;
          const hit = point ? document.elementFromPoint(point[0] * window.innerWidth, point[1] * window.innerHeight) : null;
          const focus = hit || st.idToNode.get(P.revealNodeId);
          const branch = new Map();
          if (focus && focus.isConnected && focus.ownerDocument === document) {
            let child = focus;
            for (let i = 0; i < P.maxDepth && child.parentElement; i++) {
              branch.set(child.parentElement, child);
              child = child.parentElement;
            }
            if (child !== document.documentElement || branch.size >= P.maxNodes) branch.clear();
          }
          st.idToNode.clear();
          st.leaf = new WeakMap();
          const nodes = [];
          let truncated = false;
          let limitReason = null;
          const maxNodes = Math.max(1, P.maxNodes | 0);
          const maxDepth = Math.max(0, P.maxDepth | 0);
          const maxText = Math.max(0, P.maxTextLength | 0);
          const visit = (el, parentId, depth) => {
            if (nodes.length >= maxNodes) { truncated = true; limitReason = 'node-limit'; return; }
            if (depth > maxDepth) { truncated = true; limitReason = 'depth-limit'; return; }
            const tag = (el.tagName || '').toLowerCase();
            if (!tag) return;
            const nodeId = nodeIdFor(st, el);
            const rects = visibleRects(el);
            const visible = rects.length > 0;
            const text = visible ? leafText(el, maxText) : null;
            if (text !== null) st.leaf.set(el, { node: el.firstChild, value: text });
            const domId = clean(el.getAttribute('id') || '', 80);
            let label = tag;
            if (domId) label += '#' + domId.replace(/[^A-Za-z0-9_-]/g, '_').slice(0, 32);
            let cls = '';
            try { cls = clean(el.getAttribute('class') || '', 80).split(/\s+/)[0] || ''; } catch (e) {}
            if (cls) label += '.' + cls.replace(/[^A-Za-z0-9_-]/g, '_').slice(0, 32);
            label = label.slice(0, 80);
            const styles = styleSnapshot(el, P.includeComputedStyles);
            nodes.push({
              nodeId: nodeId, parentNodeId: parentId, depth: depth, tagName: tag.slice(0, 48), label,
              stableSelector: selectorFor(el), domId: domId || null, isVisible: visible,
              viewportRectangles: rects, safeText: text, safeTextTruncated: false,
              safeAttributes: safeAttributes(el), styles, boxModel: P.includeBoxModel ? boxModel(el) : null
            });
            if (tag === 'head') return;
            if (SKIP_CHILDREN_TAGS.has(tag)) return;
            let children = [];
            try { children = el.children || []; } catch (e) {}
            // Keep the original hit path even when a long page exhausts
            // the snapshot budget before reaching the requested element.
            const wanted = branch.get(el);
            for (const child of children) {
              if (nodes.length + branch.size >= maxNodes && branch.size > 0) {
                truncated = true; limitReason = 'node-limit';
                if (wanted && branch.delete(el)) visit(wanted, nodeId, depth + 1);
                break;
              }
              if (wanted === child) branch.delete(el);
              if (nodes.length >= maxNodes) { truncated = true; limitReason = 'node-limit'; break; }
              if (depth + 1 > maxDepth) { truncated = true; limitReason = 'depth-limit'; break; }
              visit(child, nodeId, depth + 1);
            }
          };
          visit(document.documentElement, null, 0);
          const title = clean(document.title || '', 200);
          return {
            status: 'Ok',
            snapshot: {
              documentId: st.docId, origin: location.origin, sanitizedUrl: sanitizeUrl(location.href), title,
              viewportWidth: round(finite(window.innerWidth, 0)), viewportHeight: round(finite(window.innerHeight, 0)),
              devicePixelRatio: round(Math.max(0.01, finite(window.devicePixelRatio, 1))), documentRevision: st.rev,
              nodes, resources: resourceSummary(P.includeResources, P.maxResources),
              timing: timingSummary(P.includeResources),
              sources: sourceSummary(st, P.includeSources, P.maxSources),
              hitNodeId: focus && st.idToNode.get(st.nodeToId.get(focus)) === focus ? st.nodeToId.get(focus) : null,
              truncated, limitReason
            }
          };
        };
        const failure = (status, message, rev) => ({ status, message, documentRevision: typeof rev === 'number' && rev >= 0 ? rev : 0 });
        const targetState = P => {
          if (!schemeOk()) return { failure: failure('Unsupported', 'This tab is not an active HTTP or HTTPS page.') };
          const target = P.target;
          if (!target || typeof target !== 'object') return { failure: failure('StaleSelection', 'The selected element is no longer current.') };
          const st = globalThis[P.stateKey];
          if (!st || typeof st !== 'object' || !st.doc || st.doc !== document || !st.idToNode || !st.nodeToId || typeof st.docId !== 'string')
            return { failure: failure('DocumentChanged', 'The active page document changed.') };
          if (target.documentId !== st.docId) return { failure: failure('DocumentChanged', 'The active page document changed.', st.rev) };
          if (target.origin !== location.origin) return { failure: failure('DocumentChanged', 'The active page origin changed.', st.rev) };
          if (target.documentRevision !== st.rev) return { failure: failure('StaleSelection', 'The inspector snapshot is stale; capture again.', st.rev) };
          let el = st.idToNode.get(target.nodeId);
          if (!el || el.nodeType !== 1) return { failure: failure('StaleSelection', 'The selected element is no longer current.', st.rev) };
          if (!el.isConnected || el.ownerDocument !== document) return { failure: failure('StaleSelection', 'The selected element left the document.', st.rev) };
          if (st.nodeToId.get(el) !== target.nodeId) return { failure: failure('StaleSelection', 'The selected element instance changed.', st.rev) };
          let resolved = null;
          try { resolved = document.querySelector(target.stableSelector); } catch (e) { resolved = null; }
          if (resolved !== el) return { failure: failure('StaleSelection', 'The selected element selector no longer matches.', st.rev) };
          return { st, el };
        };
        const okTarget = (P, st) => ({
          documentId: st.docId, origin: location.origin, nodeId: P.target.nodeId,
          stableSelector: P.target.stableSelector, documentRevision: st.rev
        });
        const trimHistory = st => {
          while (st.edits.size > 32) {
            const first = st.edits.keys().next();
            if (first.done) break;
            st.edits.delete(first.value);
          }
        };
        const applyStyle = P => {
          const resolved = targetState(P);
          if (resolved.failure) return resolved.failure;
          const { st, el } = resolved;
          const property = String(P.property || '').toLowerCase();
          if (!SAFE_STYLE_SET.has(property)) return failure('Rejected', 'That style property is not in the safe allowlist.', st.rev);
          const kind = P.kind === 'Remove' ? 'Remove' : 'Set';
          let value = '';
          if (kind === 'Set') {
            if (typeof P.value !== 'string') return failure('Rejected', 'A style value is required.', st.rev);
            value = P.value.trim();
            if (value.length === 0 || value.length > 240 || CONTROL.test(value) || BAD_STYLE_VALUE.test(value))
              return failure('Rejected', 'That style value is not safe or bounded.', st.rev);
          }
          if (kind === 'Set' && !CSS.supports(property, value))
            return failure('Rejected', 'The browser does not support this property value.', st.rev);
          // Before replacing a shorthand, require an unambiguous, restorable
          // prior value. A mix of inline longhands needs individual edits.
          const parts = {
            margin: ['margin-top','margin-right','margin-bottom','margin-left'],
            padding: ['padding-top','padding-right','padding-bottom','padding-left'],
            'border-color': ['border-top-color','border-right-color','border-bottom-color','border-left-color'],
            'border-radius': ['border-top-left-radius','border-top-right-radius','border-bottom-right-radius','border-bottom-left-radius'],
            gap: ['row-gap', 'column-gap']
          }[property];
          const before = { value: String(el.style.getPropertyValue(property) || ''), priority: String(el.style.getPropertyPriority(property) || '') };
          if ((parts && !before.value && parts.some(x => el.style.getPropertyValue(x))) ||
              before.value.length > 240 || before.priority.length > 16)
            return failure('Rejected', 'Use individual properties so this change can be undone.', st.rev);
          try {
            if (kind === 'Remove') el.style.removeProperty(property);
            else el.style.setProperty(property, value, '');
          } catch (e) { return failure('Rejected', 'The browser rejected that style value.', st.rev); }
          const after = { value: String(el.style.getPropertyValue(property) || ''), priority: String(el.style.getPropertyPriority(property) || '') };
          if (after.value.length > 240 || after.priority.length > 16 || (kind === 'Set' && !after.value)) {
            try { if (before.value) el.style.setProperty(property, before.value, before.priority); else el.style.removeProperty(property); } catch (e) {}
            return failure('Rejected', 'The resulting style value exceeded the safe bound.', st.rev);
          }
          const editId = 'e' + (st.nextEdit++) + '-' + st.docId.slice(0, 8);
          st.edits.set(editId, { kind: 'StyleProperty', el, nodeId: P.target.nodeId, property, before, after });
          trimHistory(st);
          st.rev++;
          return {
            status: 'Ok', message: 'Style property updated.', documentRevision: st.rev, target: okTarget(P, st),
            editId, editKind: 'StyleProperty', property, styleBefore: before, styleAfter: after
          };
        };
        const applyText = P => {
          const resolved = targetState(P);
          if (resolved.failure) return resolved.failure;
          const { st, el } = resolved;
          const tag = (el.tagName || '').toLowerCase();
          if (!plainLeaf(el) || TEXT_EDIT_DISALLOWED_TAGS.has(tag))
            return failure('Unsupported', 'Text editing is available only for a visible plain leaf element.', st.rev);
          if (visibleRects(el).length === 0) return failure('Unsupported', 'The selected element is not visibly rendered.', st.rev);
          if (typeof P.text !== 'string' || P.text.length > 2000 || /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/.test(P.text))
            return failure('Rejected', 'The replacement text is not safe or bounded.', st.rev);
          const saved = st.leaf.get(el);
          if (!saved || saved.node !== el.firstChild || saved.value !== el.firstChild.data)
            return failure('Conflict', 'This text has changed. Refresh the inspector first.', st.rev);
          const beforeExact = saved.value;
          const afterExact = P.text;
          try { saved.node.data = afterExact; } catch (e) { return failure('Unsupported', 'The browser refused this text edit.', st.rev); }
          const editId = 'e' + (st.nextEdit++) + '-' + st.docId.slice(0, 8);
          st.edits.set(editId, { kind: 'TextContent', el, nodeId: P.target.nodeId, textNode: saved.node, beforeExact, afterExact });
          trimHistory(st);
          st.rev++;
          const before = beforeExact.length > 2000 ? beforeExact.slice(0, 2000) : beforeExact;
          const after = afterExact.length > 2000 ? afterExact.slice(0, 2000) : afterExact;
          return {
            status: 'Ok', message: 'Text content updated.', documentRevision: st.rev, target: okTarget(P, st),
            editId, editKind: 'TextContent', textBefore: before, textAfter: after,
            textTruncated: beforeExact.length > 2000 || afterExact.length > 2000
          };
        };
        const undo = P => {
          const resolved = targetState(P);
          if (resolved.failure) return resolved.failure;
          const { st, el } = resolved;
          if (typeof P.editId !== 'string' || !P.editId) return failure('NotFound', 'The edit handle is missing.', st.rev);
          const edit = st.edits.get(P.editId);
          if (!edit) return failure('NotFound', 'The edit handle is no longer available.', st.rev);
          if (edit.el !== el || edit.nodeId !== P.target.nodeId) return failure('StaleSelection', 'The edit targeted a different element instance.', st.rev);
          if (edit.kind === 'StyleProperty') {
            const current = { value: String(el.style.getPropertyValue(edit.property) || ''), priority: String(el.style.getPropertyPriority(edit.property) || '') };
            if (current.value !== edit.after.value || current.priority !== edit.after.priority)
              return failure('Conflict', 'The style property changed outside the inspector edit.', st.rev);
            try {
              if (edit.before.value.length > 0 || edit.before.priority.length > 0)
                el.style.setProperty(edit.property, edit.before.value, edit.before.priority);
              else el.style.removeProperty(edit.property);
            } catch (e) { return failure('Unsupported', 'The browser refused to undo that style edit.', st.rev); }
            const after = { value: String(el.style.getPropertyValue(edit.property) || ''), priority: String(el.style.getPropertyPriority(edit.property) || '') };
            st.edits.delete(P.editId);
            st.rev++;
            return {
              status: 'Ok', message: 'Style edit undone.', documentRevision: st.rev, target: okTarget(P, st),
              editId: P.editId, editKind: 'StyleProperty', property: edit.property, styleBefore: current, styleAfter: after
            };
          }
          if (edit.kind === 'TextContent') {
            if (!plainLeaf(el) || edit.textNode !== el.firstChild)
              return failure('Conflict', 'The page replaced this text. Its current contents were kept.', st.rev);
            const currentExact = edit.textNode.data;
            if (currentExact !== edit.afterExact) return failure('Conflict', 'The text changed outside the inspector edit.', st.rev);
            try { edit.textNode.data = edit.beforeExact; } catch (e) { return failure('Unsupported', 'The browser refused to undo that text edit.', st.rev); }
            const restoredExact = edit.textNode.data;
            st.edits.delete(P.editId);
            st.rev++;
            const before = currentExact.length > 2000 ? currentExact.slice(0, 2000) : currentExact;
            const after = restoredExact.length > 2000 ? restoredExact.slice(0, 2000) : restoredExact;
            return {
              status: 'Ok', message: 'Text edit undone.', documentRevision: st.rev, target: okTarget(P, st),
              editId: P.editId, editKind: 'TextContent', textBefore: before, textAfter: after,
              textTruncated: currentExact.length > 2000 || restoredExact.length > 2000
            };
          }
          return failure('NotFound', 'The edit handle is no longer available.', st.rev);
        };
        try {
          let result;
          if (P.op === 'capture') result = capture(P);
          else if (P.op === 'style') result = applyStyle(P);
          else if (P.op === 'text') result = applyText(P);
          else if (P.op === 'undo') result = undo(P);
          else result = failure('Unsupported', 'Unknown inspector operation.');
          return JSON.stringify(result);
        } catch (e) {
          return JSON.stringify(failure('Unsupported', 'The page inspector could not complete this operation.'));
        }
        })()
        """;

    internal static string Build(Dictionary<string, object?> arguments)
    {
        var prefix = Prefix
            .Replace("__SAFE_STYLE__", JsonSerializer.Serialize(SafeStyleProperties), StringComparison.Ordinal)
            .Replace("__SAFE_ATTR__", JsonSerializer.Serialize(SafeAttributeNames), StringComparison.Ordinal);
        return prefix.Replace("__ARGS__", JsonSerializer.Serialize(arguments), StringComparison.Ordinal);
    }

    internal static Dictionary<string, object?> CaptureArguments(string stateKey, string newDocumentId,
        BrowseInspectorCaptureRequest request) => new()
    {
        ["op"] = "capture",
        ["stateKey"] = stateKey,
        ["newDocumentId"] = newDocumentId,
        ["expectedDocumentId"] = request.ExpectedDocumentId,
        ["expectedOrigin"] = request.ExpectedOrigin,
        ["hitPoint"] = request.HitPoint is { X: >= 0 and < 1, Y: >= 0 and < 1 } point
            ? new[] { point.X, point.Y } : null,
        ["revealNodeId"] = request.RevealNodeId is { Length: > 0 and <= 64 } ? request.RevealNodeId : null,
        ["maxNodes"] = Math.Clamp(request.MaxNodes, 1, BrowseInspectorLimits.MaximumNodes),
        ["maxDepth"] = Math.Clamp(request.MaxDepth, 0, BrowseInspectorLimits.MaximumDepth),
        ["maxTextLength"] = Math.Clamp(request.MaxTextLength, 0, BrowseInspectorLimits.MaximumTextLength),
        ["maxResources"] = Math.Clamp(request.MaxResources, 0, BrowseInspectorLimits.MaximumResources),
        ["maxSources"] = Math.Clamp(request.MaxSources, 0, BrowseInspectorLimits.MaximumSources),
        ["includeComputedStyles"] = request.IncludeComputedStyles,
        ["includeBoxModel"] = request.IncludeBoxModel,
        ["includeResources"] = request.IncludeResources,
        ["includeSources"] = request.IncludeSources
    };

    internal static Dictionary<string, object?> StyleArguments(string stateKey, BrowseInspectorStyleEditRequest request,
        string property, string? value) => new()
    {
        ["op"] = "style",
        ["stateKey"] = stateKey,
        ["target"] = TargetObject(request.Target),
        ["kind"] = request.Kind == BrowseInspectorStyleEditKind.Remove ? "Remove" : "Set",
        ["property"] = property,
        ["value"] = value
    };

    internal static Dictionary<string, object?> TextArguments(string stateKey, BrowseInspectorTextEditRequest request) => new()
    {
        ["op"] = "text",
        ["stateKey"] = stateKey,
        ["target"] = TargetObject(request.Target),
        ["text"] = request.Text
    };

    internal static Dictionary<string, object?> UndoArguments(string stateKey, BrowseInspectorUndoRequest request) => new()
    {
        ["op"] = "undo",
        ["stateKey"] = stateKey,
        ["target"] = TargetObject(request.Target),
        ["editId"] = request.EditId
    };

    private static Dictionary<string, object?> TargetObject(BrowseInspectorTarget target) => new()
    {
        ["documentId"] = target.DocumentId,
        ["origin"] = target.Origin,
        ["nodeId"] = target.NodeId,
        ["stableSelector"] = target.StableSelector,
        ["documentRevision"] = target.DocumentRevision
    };

    internal static bool TryValidateTarget(BrowseInspectorTarget? target, out string message)
    {
        if (target is null) { message = "A selected document element is required."; return false; }
        if (string.IsNullOrWhiteSpace(target.DocumentId) || target.DocumentId.Length > 64 ||
            string.IsNullOrWhiteSpace(target.Origin) || target.Origin.Length > 256 ||
            !(target.Origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              target.Origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) ||
            string.IsNullOrWhiteSpace(target.NodeId) || target.NodeId.Length > 64 ||
            string.IsNullOrWhiteSpace(target.StableSelector) || target.StableSelector.Length > 512 ||
            target.DocumentRevision < 0)
        {
            message = "The selected document target is not valid.";
            return false;
        }
        message = string.Empty;
        return true;
    }

    internal static bool TryValidateStyle(BrowseInspectorStyleEditRequest? request, out string property, out string? value, out string message)
    {
        property = string.Empty;
        value = null;
        message = string.Empty;
        if (request is null || !Enum.IsDefined(request.Kind)) { message = "A valid style edit request is required."; return false; }
        if (!TryValidateTarget(request.Target, out message)) return false;
        if (string.IsNullOrWhiteSpace(request.Property) || request.Property.Length > 64) { message = "A safe style property is required."; return false; }
        property = request.Property.Trim().ToLowerInvariant();
        if (!SafeStylePropertySet.Contains(property)) { message = "That style property is not in the safe allowlist."; return false; }
        if (request.Kind == BrowseInspectorStyleEditKind.Remove) return true;
        if (string.IsNullOrWhiteSpace(request.Value) || request.Value.Length > BrowseInspectorLimits.MaximumStyleValueLength) { message = "A bounded style value is required."; return false; }
        value = request.Value.Trim();
        if (value.Length == 0 || value.IndexOfAny(['\0', '\r', '\n', '\t']) >= 0 ||
            Regex.IsMatch(value, @"(?:url\s*\(|expression\s*\(|javascript\s*:|@import|behavior\s*:|-moz-binding|!|[;{}<>\\])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        { message = "That style value is not safe or bounded."; value = null; return false; }
        return true;
    }

    internal static bool TryValidateText(BrowseInspectorTextEditRequest? request, out string message)
    {
        message = string.Empty;
        if (request is null || !TryValidateTarget(request.Target, out message)) return false;
        if (request.Text is null || request.Text.Length > BrowseInspectorLimits.MaximumEditTextLength) { message = "The replacement text is not bounded."; return false; }
        foreach (var c in request.Text)
            if (c < 0x20 && c is not ('\n' or '\r' or '\t') || c == 0x7f) { message = "The replacement text contains unsupported control characters."; return false; }
        return true;
    }

    internal static BrowseInspectorCaptureResult ParseCapture(string? raw, BrowseInspectorCaptureRequest request)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(BrowseInspectorStatus.Unsupported, null, "The page inspector returned no response.");
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(BrowseInspectorStatus.Unsupported, null, "The page inspector returned an invalid response.");
            var status = ParseStatus(GetString(root, "status"));
            var message = CleanText(GetString(root, "message"), 240);
            if (status != BrowseInspectorStatus.Ok || !root.TryGetProperty("snapshot", out var snapshot) || snapshot.ValueKind != JsonValueKind.Object)
                return new(status, null, message.Length > 0 ? message : DefaultStatusMessage(status));
            var parsed = ParseSnapshot(snapshot, request);
            return parsed is null ? new(BrowseInspectorStatus.Unsupported, null, "The page inspector snapshot was incomplete.") : new(BrowseInspectorStatus.Ok, parsed, string.Empty);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            return new(BrowseInspectorStatus.Unsupported, null, "The page inspector returned an invalid response.");
        }
    }

    internal static BrowseInspectorMutationResult ParseMutation(string? raw, BrowseInspectorTarget? fallbackTarget, string fallbackMessage)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new(BrowseInspectorStatus.Unsupported, fallbackMessage, fallbackTarget?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(BrowseInspectorStatus.Unsupported, fallbackMessage, fallbackTarget?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
            var status = ParseStatus(GetString(root, "status"));
            var message = CleanText(GetString(root, "message"), 240);
            var revision = TryGetLong(root, "documentRevision", out var r) ? Math.Max(0, r) : fallbackTarget?.DocumentRevision ?? 0;
            var target = root.TryGetProperty("target", out var targetElement) ? ParseTarget(targetElement) : null;
            if (status == BrowseInspectorStatus.Ok && (target is null || fallbackTarget is null ||
                revision != fallbackTarget.DocumentRevision + 1 || target != (fallbackTarget with { DocumentRevision = revision })))
                return new(BrowseInspectorStatus.DocumentChanged, "The original selection could not be confirmed.",
                    revision, null, null, null, null, null, null, null, null, false);
            var editId = CleanText(GetString(root, "editId"), 64);
            BrowseInspectorEditKind? kind = GetString(root, "editKind") switch
            {
                "StyleProperty" => BrowseInspectorEditKind.StyleProperty,
                "TextContent" => BrowseInspectorEditKind.TextContent,
                _ => null
            };
            var property = CleanText(GetString(root, "property"), 64);
            var styleBefore = ParseStyleValue(root, "styleBefore");
            var styleAfter = ParseStyleValue(root, "styleAfter");
            var textBefore = root.TryGetProperty("textBefore", out var tb) && tb.ValueKind == JsonValueKind.String
                ? BoundExactText(tb.GetString(), BrowseInspectorLimits.MaximumTextLength) : null;
            var textAfter = root.TryGetProperty("textAfter", out var ta) && ta.ValueKind == JsonValueKind.String
                ? BoundExactText(ta.GetString(), BrowseInspectorLimits.MaximumTextLength) : null;
            var textTruncated = root.TryGetProperty("textTruncated", out var tt) && tt.ValueKind == JsonValueKind.True;
            return new(status, message.Length > 0 ? message : DefaultStatusMessage(status), revision, target, editId.Length > 0 ? editId : null,
                kind, property.Length > 0 ? property : null, styleBefore, styleAfter, textBefore, textAfter, textTruncated);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            return new(BrowseInspectorStatus.Unsupported, fallbackMessage, fallbackTarget?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        }
    }

    private static BrowseInspectorSnapshot? ParseSnapshot(JsonElement value, BrowseInspectorCaptureRequest request)
    {
        var documentId = CleanText(GetString(value, "documentId"), 64);
        var origin = CleanText(GetString(value, "origin"), 256);
        if (documentId.Length == 0 || origin.Length == 0 ||
            !(origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return null;
        if ((request.ExpectedDocumentId != null && request.ExpectedDocumentId != documentId) ||
            (request.ExpectedOrigin != null && request.ExpectedOrigin != origin)) return null;
        var maxNodes = Math.Clamp(request.MaxNodes, 1, BrowseInspectorLimits.MaximumNodes);
        var maxDepth = Math.Clamp(request.MaxDepth, 0, BrowseInspectorLimits.MaximumDepth);
        var maxText = Math.Clamp(request.MaxTextLength, 0, BrowseInspectorLimits.MaximumTextLength);
        var maxResources = Math.Clamp(request.MaxResources, 0, BrowseInspectorLimits.MaximumResources);
        var maxSources = Math.Clamp(request.MaxSources, 0, BrowseInspectorLimits.MaximumSources);
        var truncated = value.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
        var nodes = new List<BrowseInspectorNode>();
        if (value.TryGetProperty("nodes", out var nodesElement) && nodesElement.ValueKind == JsonValueKind.Array)
        {
            var count = 0;
            foreach (var node in nodesElement.EnumerateArray())
            {
                if (count >= maxNodes) { truncated = true; break; }
                if (node.ValueKind != JsonValueKind.Object) continue;
                var nodeId = CleanText(GetString(node, "nodeId"), 64);
                var tag = CleanText(GetString(node, "tagName"), 48);
                if (nodeId.Length == 0 || tag.Length == 0) continue;
                var parentId = CleanText(GetString(node, "parentNodeId"), 64);
                var depth = TryGetInt(node, "depth", out var d) ? Math.Clamp(d, 0, maxDepth) : 0;
                var label = CleanText(GetString(node, "label"), 80);
                var selector = CleanText(GetString(node, "stableSelector"), 512);
                if (selector.Length == 0) continue;
                var domId = CleanText(GetString(node, "domId"), 80);
                var isVisible = node.TryGetProperty("isVisible", out var vis) && vis.ValueKind == JsonValueKind.True;
                var rects = new List<BrowseInspectorRect>();
                if (node.TryGetProperty("viewportRectangles", out var rectArray) && rectArray.ValueKind == JsonValueKind.Array)
                    foreach (var rect in rectArray.EnumerateArray())
                    {
                        if (rects.Count >= 8) break;
                        if (ParseRect(rect) is { } parsedRect) rects.Add(parsedRect);
                    }
                string? safeText = null;
                var textTruncated = node.TryGetProperty("safeTextTruncated", out var stt) && stt.ValueKind == JsonValueKind.True;
                if (node.TryGetProperty("safeText", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                {
                    var rawText = textElement.GetString() ?? string.Empty;
                    safeText = BoundExactText(SanitizeControl(rawText), maxText, out var textWasTruncated);
                    if (safeText.Length == 0) safeText = null;
                    textTruncated |= textWasTruncated;
                }
                var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
                if (node.TryGetProperty("safeAttributes", out var attrObject) && attrObject.ValueKind == JsonValueKind.Object)
                    foreach (var property in attrObject.EnumerateObject())
                    {
                        if (attrs.Count >= 16) break;
                        var key = property.Name.ToLowerInvariant();
                        if (!SafeAttributeSet.Contains(key) || property.Value.ValueKind != JsonValueKind.String) continue;
                        var attrValue = CleanText(property.Value.GetString(), key is "class" or "aria-label" or "title" or "alt" ? 160 : 80);
                        if (attrValue.Length > 0) attrs[key] = attrValue;
                    }
                var styles = ParseStyles(node);
                var boxModel = node.TryGetProperty("boxModel", out var boxEl) ? ParseBoxModel(boxEl) : null;
                nodes.Add(new BrowseInspectorNode(nodeId, parentId.Length == 0 ? null : parentId, depth, tag, label, selector,
                    domId.Length == 0 ? null : domId, isVisible, rects, safeText, textTruncated, attrs, styles, boxModel));
                count++;
            }
        }
        var resources = ParseResources(value, maxResources);
        var timing = ParseTiming(value);
        var sources = ParseSources(value, maxSources);
        var sanitizedUrl = CleanText(GetString(value, "sanitizedUrl"), 300);
        var title = CleanText(GetString(value, "title"), 200);
        var viewportWidth = Math.Clamp(TryGetDouble(value, "viewportWidth", out var vw) ? vw : 0, 0, 100000);
        var viewportHeight = Math.Clamp(TryGetDouble(value, "viewportHeight", out var vh) ? vh : 0, 0, 100000);
        var dpr = Math.Clamp(TryGetDouble(value, "devicePixelRatio", out var dp) ? dp : 1, 0.01, 16);
        var revision = TryGetLong(value, "documentRevision", out var rev) ? Math.Max(0, rev) : 0;
        var limitReason = CleanText(GetString(value, "limitReason"), 80);
        return new BrowseInspectorSnapshot(documentId, origin, sanitizedUrl, title, viewportWidth, viewportHeight, dpr,
            revision, DateTimeOffset.UtcNow, nodes, resources, timing, sources, truncated,
            limitReason.Length == 0 ? null : limitReason)
        {
            HitNodeId = GetString(value, "hitNodeId") is { Length: > 0 and <= 64 } id &&
                nodes.Any(node => node.NodeId == id) ? id : null
        };
    }

    private static BrowseInspectorStyles ParseStyles(JsonElement node) =>
        new(ReadInline(node), ReadComputed(node));

    private static Dictionary<string, string> ReadInline(JsonElement node)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!node.TryGetProperty("styles", out var styles) || styles.ValueKind != JsonValueKind.Object ||
            !styles.TryGetProperty("inline", out var obj) || obj.ValueKind != JsonValueKind.Object) return output;
        foreach (var property in obj.EnumerateObject())
        {
            if (output.Count >= SafeStyleProperties.Length) break;
            if (property.Value.ValueKind != JsonValueKind.String || !SafeStylePropertySet.Contains(property.Name)) continue;
            var text = SanitizeControl(property.Value.GetString() ?? string.Empty);
            if (text.Length > 0 && text.Length <= 160) output[property.Name.ToLowerInvariant()] = text;
        }
        return output;
    }

    private static Dictionary<string, string> ReadComputed(JsonElement node)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!node.TryGetProperty("styles", out var styles) || styles.ValueKind != JsonValueKind.Object ||
            !styles.TryGetProperty("computed", out var obj) || obj.ValueKind != JsonValueKind.Object) return output;
        foreach (var property in obj.EnumerateObject())
        {
            if (output.Count >= SafeStyleProperties.Length) break;
            if (property.Value.ValueKind != JsonValueKind.String || !SafeStylePropertySet.Contains(property.Name)) continue;
            var text = SanitizeControl(property.Value.GetString() ?? string.Empty);
            if (text.Length > 0 && text.Length <= 160 &&
                !Regex.IsMatch(text, @"(?:url\s*\(|expression\s*\(|javascript\s*:|@import|behavior\s*:|-moz-binding)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                output[property.Name.ToLowerInvariant()] = text;
        }
        return output;
    }

    private static BrowseInspectorBoxModel? ParseBoxModel(JsonElement box)
    {
        if (box.ValueKind != JsonValueKind.Object) return null;
        if (!box.TryGetProperty("borderBox", out var bb) || !box.TryGetProperty("paddingBox", out var pb) ||
            !box.TryGetProperty("contentBox", out var cb) || !box.TryGetProperty("margin", out var margin) ||
            !box.TryGetProperty("border", out var border) || !box.TryGetProperty("padding", out var padding)) return null;
        var borderBox = ParseRect(bb);
        var paddingBox = ParseRect(pb);
        var contentBox = ParseRect(cb);
        var marginEdges = ParseEdges(margin, signed: true);
        var borderEdges = ParseEdges(border);
        var paddingEdges = ParseEdges(padding);
        if (borderBox is null || paddingBox is null || contentBox is null || marginEdges is null ||
            borderEdges is null || paddingEdges is null) return null;
        var scrollWidth = TryGetInt(box, "scrollWidth", out var sw) ? Math.Clamp(sw, 0, 10_000_000) : 0;
        var scrollHeight = TryGetInt(box, "scrollHeight", out var sh) ? Math.Clamp(sh, 0, 10_000_000) : 0;
        return new BrowseInspectorBoxModel(borderBox, paddingBox, contentBox, marginEdges, borderEdges, paddingEdges, scrollWidth, scrollHeight);
    }

    private static BrowseInspectorResourceSummary ParseResources(JsonElement snapshot, int max)
    {
        var total = 0;
        var truncated = false;
        var entries = new List<BrowseInspectorResourceEntry>();
        if (!snapshot.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Object)
            return new BrowseInspectorResourceSummary(0, false, entries);
        if (TryGetInt(resources, "totalEntries", out var totalRaw)) total = Math.Max(0, totalRaw);
        truncated = resources.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
        if (resources.TryGetProperty("entries", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            var count = 0;
            foreach (var item in array.EnumerateArray())
            {
                if (count >= max) { truncated = true; break; }
                if (item.ValueKind != JsonValueKind.Object) continue;
                var url = CleanText(GetString(item, "sanitizedUrl"), 300);
                if (url.Length == 0) continue;
                var kind = ParseResourceKind(GetString(item, "kind"));
                var initiator = CleanText(GetString(item, "initiatorType"), 40);
                entries.Add(new BrowseInspectorResourceEntry(kind, url, initiator.Length == 0 ? null : initiator,
                    OptionalNumber(item, "startTimeMs"), OptionalNumber(item, "durationMs"), OptionalBytes(item, "transferSizeBytes"),
                    OptionalBytes(item, "encodedBodySizeBytes"), OptionalBytes(item, "decodedBodySizeBytes")));
                count++;
            }
        }
        return new BrowseInspectorResourceSummary(total, truncated, entries);
    }

    private static BrowseInspectorTimingSummary ParseTiming(JsonElement snapshot)
    {
        if (!snapshot.TryGetProperty("timing", out var timing) || timing.ValueKind != JsonValueKind.Object)
            return new BrowseInspectorTimingSummary(false, null, null, null, null, null, null, null, null);
        var ready = CleanText(GetString(timing, "readyState"), 20);
        if (ready is not ("loading" or "interactive" or "complete")) ready = null;
        return new BrowseInspectorTimingSummary(
            timing.TryGetProperty("timingAvailable", out var available) && available.ValueKind == JsonValueKind.True,
            ready, OptionalNumber(timing, "domContentLoadedMs"), OptionalNumber(timing, "loadEventMs"),
            OptionalNumber(timing, "domInteractiveMs"), OptionalNumber(timing, "responseStartMs"),
            OptionalNumber(timing, "responseEndMs"), OptionalNumber(timing, "firstPaintMs"),
            OptionalNumber(timing, "firstContentfulPaintMs"));
    }

    private static IReadOnlyList<BrowseInspectorSourceRef> ParseSources(JsonElement snapshot, int max)
    {
        var sources = new List<BrowseInspectorSourceRef>();
        if (!snapshot.TryGetProperty("sources", out var array) || array.ValueKind != JsonValueKind.Array) return sources;
        foreach (var item in array.EnumerateArray())
        {
            if (sources.Count >= max) break;
            if (item.ValueKind != JsonValueKind.Object) continue;
            var url = CleanText(GetString(item, "sanitizedUrl"), 300);
            if (url.Length == 0) continue;
            var kind = GetString(item, "kind") switch
            {
                "Document" => BrowseInspectorSourceKind.Document,
                "Stylesheet" => BrowseInspectorSourceKind.Stylesheet,
                "Script" => BrowseInspectorSourceKind.Script,
                "Frame" => BrowseInspectorSourceKind.Frame,
                "Image" => BrowseInspectorSourceKind.Image,
                _ => BrowseInspectorSourceKind.Other
            };
            var nodeId = CleanText(GetString(item, "nodeId"), 64);
            var label = CleanText(GetString(item, "label"), 80);
            sources.Add(new BrowseInspectorSourceRef(kind, url, nodeId.Length == 0 ? null : nodeId, label.Length == 0 ? null : label));
        }
        return sources;
    }

    private static BrowseInspectorTarget? ParseTarget(JsonElement target)
    {
        if (target.ValueKind != JsonValueKind.Object) return null;
        var documentId = CleanText(GetString(target, "documentId"), 64);
        var origin = CleanText(GetString(target, "origin"), 256);
        var nodeId = CleanText(GetString(target, "nodeId"), 64);
        var selector = CleanText(GetString(target, "stableSelector"), 512);
        var revision = TryGetLong(target, "documentRevision", out var rev) ? Math.Max(0, rev) : 0;
        if (documentId.Length == 0 || origin.Length == 0 || nodeId.Length == 0 || selector.Length == 0) return null;
        return new BrowseInspectorTarget(documentId, origin, nodeId, selector, revision);
    }

    private static BrowseInspectorStyleValue? ParseStyleValue(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object) return null;
        var value = CleanExactText(GetString(obj, "value"), BrowseInspectorLimits.MaximumStyleValueLength);
        var priority = CleanExactText(GetString(obj, "priority"), 16);
        return new BrowseInspectorStyleValue(value, priority);
    }

    private static BrowseInspectorRect? ParseRect(JsonElement rect)
    {
        if (rect.ValueKind != JsonValueKind.Object) return null;
        if (!TryGetDouble(rect, "x", out var x) || !TryGetDouble(rect, "y", out var y) ||
            !TryGetDouble(rect, "width", out var width) || !TryGetDouble(rect, "height", out var height)) return null;
        return new BrowseInspectorRect(ClampCoordinate(x), ClampCoordinate(y), Math.Max(0, ClampCoordinate(width)), Math.Max(0, ClampCoordinate(height)));
    }

    private static BrowseInspectorEdges? ParseEdges(JsonElement edges, bool signed = false)
    {
        if (edges.ValueKind != JsonValueKind.Object) return null;
        if (!TryGetDouble(edges, "top", out var top) || !TryGetDouble(edges, "right", out var right) ||
            !TryGetDouble(edges, "bottom", out var bottom) || !TryGetDouble(edges, "left", out var left)) return null;
        double Edge(double n) => signed ? ClampCoordinate(n) : Math.Max(0, ClampCoordinate(n));
        return new BrowseInspectorEdges(Edge(top), Edge(right), Edge(bottom), Edge(left));
    }

    private static double ClampCoordinate(double value) => Math.Clamp(double.IsFinite(value) ? value : 0, -1_000_000, 1_000_000);

    private static double? OptionalNumber(JsonElement obj, string name) =>
        TryGetDouble(obj, name, out var value) && value >= 0 ? Math.Clamp(value, 0, 1e12) : null;

    private static long? OptionalBytes(JsonElement obj, string name) =>
        TryGetLong(obj, name, out var value) && value >= 0 ? Math.Clamp(value, 0, long.MaxValue) : null;

    private static BrowseInspectorStatus ParseStatus(string? status) => status switch
    {
        "Ok" => BrowseInspectorStatus.Ok,
        "DocumentChanged" => BrowseInspectorStatus.DocumentChanged,
        "StaleSelection" => BrowseInspectorStatus.StaleSelection,
        "Unsupported" => BrowseInspectorStatus.Unsupported,
        "Rejected" => BrowseInspectorStatus.Rejected,
        "Conflict" => BrowseInspectorStatus.Conflict,
        "NotFound" => BrowseInspectorStatus.NotFound,
        _ => BrowseInspectorStatus.Unsupported
    };

    private static string DefaultStatusMessage(BrowseInspectorStatus status) => status switch
    {
        BrowseInspectorStatus.Ok => string.Empty,
        BrowseInspectorStatus.DocumentChanged => "The active page document changed.",
        BrowseInspectorStatus.StaleSelection => "The inspector selection is no longer current.",
        BrowseInspectorStatus.Unsupported => "This tab cannot be inspected as an active HTTP or HTTPS page.",
        BrowseInspectorStatus.Rejected => "The inspector rejected that value.",
        BrowseInspectorStatus.Conflict => "The inspected value changed outside the inspector edit.",
        BrowseInspectorStatus.NotFound => "The inspected item was not found.",
        _ => "The inspector could not complete this operation."
    };

    private static BrowseInspectorResourceKind ParseResourceKind(string? kind) => kind switch
    {
        "Document" => BrowseInspectorResourceKind.Document,
        "Script" => BrowseInspectorResourceKind.Script,
        "Stylesheet" => BrowseInspectorResourceKind.Stylesheet,
        "Image" => BrowseInspectorResourceKind.Image,
        "Font" => BrowseInspectorResourceKind.Font,
        "Fetch" => BrowseInspectorResourceKind.Fetch,
        "XmlHttpRequest" => BrowseInspectorResourceKind.XmlHttpRequest,
        _ => BrowseInspectorResourceKind.Other
    };

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }

    private static bool TryGetLong(JsonElement obj, string name, out long value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number) return false;
        if (element.TryGetInt64(out value)) return true;
        if (element.TryGetDouble(out var d) && double.IsFinite(d)) { value = (long)Math.Clamp(d, long.MinValue, long.MaxValue); return true; }
        return false;
    }

    private static bool TryGetDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number) return false;
        return element.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static string SanitizeControl(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c < 0x20 && c is not ('\n' or '\r' or '\t') || c == 0x7f) chars[i] = ' ';
        }
        return new string(chars);
    }

    private static string CleanText(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var text = SanitizeControl(value).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > max ? text[..max] : text;
    }

    private static string CleanExactText(string? value, int max)
    {
        var text = SanitizeControl(value);
        return text.Length > max ? text[..max] : text;
    }

    private static string BoundExactText(string? value, int max)
    {
        var text = SanitizeControl(value);
        return text.Length > max ? text[..max] : text;
    }

    private static string BoundExactText(string? value, int max, out bool truncated)
    {
        var text = SanitizeControl(value);
        truncated = text.Length > max;
        return truncated ? text[..max] : text;
    }
}

internal sealed partial class ChromiumEngineTab : IBrowseDocumentInspector
{
    private readonly SemaphoreSlim _inspectorGate = new(1, 1);
    private readonly string _inspectorStateKey = "__9to1_browse_inspector_" + Guid.NewGuid().ToString("N");
    private readonly string _inspectorWorldName = "9to1-browse-inspector-" + Guid.NewGuid().ToString("N");
    private long _inspectorWorldGeneration = -1;
    private int? _inspectorExecutionContextId;

    public long? CommittedInspectorGeneration
    {
        get
        {
            lock (_gate) return InspectorAvailable() ? Interlocked.Read(ref _documentGeneration) : null;
        }
    }

    private bool InspectorAvailable()
    {
        lock (_gate)
            return !_retiring && !_disposed && _sessionId is not null && !string.IsNullOrWhiteSpace(_mainFrameId) &&
                CompletedMainFrame is { Scheme: "http" or "https" };
    }

    private async Task<int> EnsureInspectorContextAsync(long generation, CancellationToken cancellationToken)
    {
        string? frameId;
        lock (_gate)
        {
            if (_inspectorWorldGeneration == generation && _inspectorExecutionContextId is int existing) return existing;
            frameId = _mainFrameId;
        }
        if (string.IsNullOrWhiteSpace(frameId))
            throw new InvalidOperationException("The active main frame is unavailable for inspection.");
        var result = await SendCommandAsync("Page.createIsolatedWorld", new Dictionary<string, object?>
        {
            ["frameId"] = frameId,
            ["worldName"] = _inspectorWorldName,
            ["grantUniveralAccess"] = false
        }, cancellationToken).ConfigureAwait(false);
        if (!result.TryGetProperty("executionContextId", out var idElement) || !idElement.TryGetInt32(out var contextId))
            throw new InvalidOperationException("Chromium did not create an isolated inspector world.");
        lock (_gate)
        {
            if (generation == Interlocked.Read(ref _documentGeneration) && !_retiring && !_disposed)
            {
                _inspectorWorldGeneration = generation;
                _inspectorExecutionContextId = contextId;
            }
        }
        return contextId;
    }

    private bool InspectorCurrent(long generation)
    {
        lock (_gate)
            return !_retiring && !_disposed && generation == Interlocked.Read(ref _documentGeneration) &&
                CompletedMainFrame is { Scheme: "http" or "https" };
    }

    private async Task<string?> EvaluateInspectorAsync(int contextId, string script, CancellationToken cancellationToken)
    {
        var result = await SendCommandAsync("Runtime.evaluate", new Dictionary<string, object?>
        {
            ["expression"] = script,
            ["contextId"] = contextId,
            ["returnByValue"] = true,
            ["awaitPromise"] = true,
            ["userGesture"] = false
        }, cancellationToken).ConfigureAwait(false);
        if (result.TryGetProperty("exceptionDetails", out _)) return null;
        if (result.TryGetProperty("result", out var value) && value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("value", out var primitive) && primitive.ValueKind == JsonValueKind.String)
            return primitive.GetString();
        return null;
    }

    public async Task<BrowseInspectorCaptureResult> CaptureAsync(BrowseInspectorCaptureRequest request, CancellationToken cancellationToken = default)
    {
        request ??= new();
        cancellationToken.ThrowIfCancellationRequested();
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The shared dock changes the frame before the renderer finishes
            // its emulation update. Never scale old rectangles into the new size.
            Task? viewport;
            lock (_gate) viewport = _viewportUpdate;
            if (viewport != null) await viewport.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!InspectorAvailable()) return new(BrowseInspectorStatus.Unsupported, null, "This tab does not have an active HTTP or HTTPS document.");
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.CaptureArguments(_inspectorStateKey,
                "doc-" + Guid.NewGuid().ToString("N"), request);
            var contextId = await EnsureInspectorContextAsync(generation, cancellationToken).ConfigureAwait(false);
            var raw = await EvaluateInspectorAsync(contextId, BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation)) return new(BrowseInspectorStatus.DocumentChanged, null, "The active page document changed.");
            return BrowseDocumentInspectorSupport.ParseCapture(raw, request);
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, null, "This Chromium page could not be inspected.");
        }
        finally { _inspectorGate.Release(); }
    }

    public async Task<BrowseInspectorMutationResult> ApplyStyleEditAsync(BrowseInspectorStyleEditRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!BrowseDocumentInspectorSupport.TryValidateStyle(request, out var property, out var value, out var rejected))
            return new(BrowseInspectorStatus.Rejected, rejected, request?.Target?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!InspectorAvailable())
                return new(BrowseInspectorStatus.Unsupported, "This tab does not have an active HTTP or HTTPS document.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.StyleArguments(_inspectorStateKey, request!, property, value);
            var contextId = await EnsureInspectorContextAsync(generation, cancellationToken).ConfigureAwait(false);
            var raw = await EvaluateInspectorAsync(contextId, BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation))
                return new(BrowseInspectorStatus.DocumentChanged, "The active page document changed.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            RequestSettledCapture();
            return BrowseDocumentInspectorSupport.ParseMutation(raw, request!.Target, "This Chromium page could not complete the style edit.");
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, "This Chromium page could not complete the style edit.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
        }
        finally { _inspectorGate.Release(); }
    }

    public async Task<BrowseInspectorMutationResult> ApplyTextEditAsync(BrowseInspectorTextEditRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!BrowseDocumentInspectorSupport.TryValidateText(request, out var rejected))
            return new(BrowseInspectorStatus.Rejected, rejected, request?.Target?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!InspectorAvailable())
                return new(BrowseInspectorStatus.Unsupported, "This tab does not have an active HTTP or HTTPS document.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.TextArguments(_inspectorStateKey, request!);
            var contextId = await EnsureInspectorContextAsync(generation, cancellationToken).ConfigureAwait(false);
            var raw = await EvaluateInspectorAsync(contextId, BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation))
                return new(BrowseInspectorStatus.DocumentChanged, "The active page document changed.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            RequestSettledCapture();
            return BrowseDocumentInspectorSupport.ParseMutation(raw, request!.Target, "This Chromium page could not complete the text edit.");
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, "This Chromium page could not complete the text edit.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
        }
        finally { _inspectorGate.Release(); }
    }

    public async Task<BrowseInspectorMutationResult> UndoAsync(BrowseInspectorUndoRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rejected = "A valid edit handle is required.";
        if (request is null || !BrowseDocumentInspectorSupport.TryValidateTarget(request.Target, out rejected) ||
            string.IsNullOrWhiteSpace(request.EditId) || request.EditId.Length > 64)
            return new(BrowseInspectorStatus.Rejected, rejected.Length > 0 ? rejected : "A valid edit handle is required.", request?.Target?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!InspectorAvailable())
                return new(BrowseInspectorStatus.Unsupported, "This tab does not have an active HTTP or HTTPS document.", request.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.UndoArguments(_inspectorStateKey, request);
            var contextId = await EnsureInspectorContextAsync(generation, cancellationToken).ConfigureAwait(false);
            var raw = await EvaluateInspectorAsync(contextId, BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation))
                return new(BrowseInspectorStatus.DocumentChanged, "The active page document changed.", request.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            RequestSettledCapture();
            return BrowseDocumentInspectorSupport.ParseMutation(raw, request.Target, "This Chromium page could not undo that edit.");
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, "This Chromium page could not undo that edit.", request.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
        }
        finally { _inspectorGate.Release(); }
    }
}

internal sealed partial class GeckoEngineTab : IBrowseDocumentInspector
{
    private readonly SemaphoreSlim _inspectorGate = new(1, 1);
    private readonly string _inspectorStateKey = "__9to1_browse_inspector_" + Guid.NewGuid().ToString("N");
    private readonly string _inspectorSandboxName = "9to1-browse-inspector-" + Guid.NewGuid().ToString("N");

    public long? CommittedInspectorGeneration
    {
        get
        {
            lock (_gate) return InspectorAvailable() ? Interlocked.Read(ref _documentGeneration) : null;
        }
    }

    private bool InspectorAvailable()
    {
        lock (_gate)
            return !_retiring && !_disposed && _context is not null &&
                CompletedMainFrame is { Scheme: "http" or "https" };
    }

    private bool InspectorCurrent(long generation)
    {
        lock (_gate)
            return !_retiring && !_disposed && generation == Interlocked.Read(ref _documentGeneration) &&
                CompletedMainFrame is { Scheme: "http" or "https" };
    }

    private async Task<string?> EvaluateInspectorAsync(string script, CancellationToken cancellationToken)
    {
        var result = await SendCommandAsync("script.evaluate", new Dictionary<string, object?>
        {
            ["expression"] = script,
            ["target"] = new Dictionary<string, object?>
            {
                ["context"] = RequireContext(),
                ["sandbox"] = _inspectorSandboxName
            },
            ["awaitPromise"] = true,
            ["resultOwnership"] = "none",
            ["userActivation"] = false
        }, cancellationToken).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object) return null;
        if (result.TryGetProperty("exceptionDetails", out _)) return null;
        JsonElement value;
        if (result.TryGetProperty("result", out var inner) && inner.ValueKind == JsonValueKind.Object) value = inner;
        else if (result.TryGetProperty("value", out var direct)) value = direct;
        else return null;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (!value.TryGetProperty("value", out var primitive)) return null;
        return primitive.ValueKind == JsonValueKind.String ? primitive.GetString() : null;
    }

    public async Task<BrowseInspectorCaptureResult> CaptureAsync(BrowseInspectorCaptureRequest request, CancellationToken cancellationToken = default)
    {
        request ??= new();
        cancellationToken.ThrowIfCancellationRequested();
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // BiDi viewport changes and pointer scrolling use the same queue.
            // Await the work already accepted before this snapshot.
            Task previous;
            lock (_queueGate) previous = _queueTail;
            await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!InspectorAvailable()) return new(BrowseInspectorStatus.Unsupported, null, "This tab does not have an active HTTP or HTTPS document.");
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.CaptureArguments(_inspectorStateKey,
                "doc-" + Guid.NewGuid().ToString("N"), request);
            var raw = await EvaluateInspectorAsync(BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation)) return new(BrowseInspectorStatus.DocumentChanged, null, "The active page document changed.");
            return BrowseDocumentInspectorSupport.ParseCapture(raw, request);
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, null, "This Firefox page could not be inspected.");
        }
        finally { _inspectorGate.Release(); }
    }

    public async Task<BrowseInspectorMutationResult> ApplyStyleEditAsync(BrowseInspectorStyleEditRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!BrowseDocumentInspectorSupport.TryValidateStyle(request, out var property, out var value, out var rejected))
            return new(BrowseInspectorStatus.Rejected, rejected, request?.Target?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!InspectorAvailable())
                return new(BrowseInspectorStatus.Unsupported, "This tab does not have an active HTTP or HTTPS document.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.StyleArguments(_inspectorStateKey, request!, property, value);
            var raw = await EvaluateInspectorAsync(BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation))
                return new(BrowseInspectorStatus.DocumentChanged, "The active page document changed.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            RequestCapture();
            return BrowseDocumentInspectorSupport.ParseMutation(raw, request!.Target, "This Firefox page could not complete the style edit.");
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, "This Firefox page could not complete the style edit.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
        }
        finally { _inspectorGate.Release(); }
    }

    public async Task<BrowseInspectorMutationResult> ApplyTextEditAsync(BrowseInspectorTextEditRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!BrowseDocumentInspectorSupport.TryValidateText(request, out var rejected))
            return new(BrowseInspectorStatus.Rejected, rejected, request?.Target?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!InspectorAvailable())
                return new(BrowseInspectorStatus.Unsupported, "This tab does not have an active HTTP or HTTPS document.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.TextArguments(_inspectorStateKey, request!);
            var raw = await EvaluateInspectorAsync(BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation))
                return new(BrowseInspectorStatus.DocumentChanged, "The active page document changed.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            RequestCapture();
            return BrowseDocumentInspectorSupport.ParseMutation(raw, request!.Target, "This Firefox page could not complete the text edit.");
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, "This Firefox page could not complete the text edit.", request!.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
        }
        finally { _inspectorGate.Release(); }
    }

    public async Task<BrowseInspectorMutationResult> UndoAsync(BrowseInspectorUndoRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rejected = "A valid edit handle is required.";
        if (request is null || !BrowseDocumentInspectorSupport.TryValidateTarget(request.Target, out rejected) ||
            string.IsNullOrWhiteSpace(request.EditId) || request.EditId.Length > 64)
            return new(BrowseInspectorStatus.Rejected, rejected.Length > 0 ? rejected : "A valid edit handle is required.", request?.Target?.DocumentRevision ?? 0, null, null, null, null, null, null, null, null, false);
        await _inspectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!InspectorAvailable())
                return new(BrowseInspectorStatus.Unsupported, "This tab does not have an active HTTP or HTTPS document.", request.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            var generation = Interlocked.Read(ref _documentGeneration);
            var arguments = BrowseDocumentInspectorSupport.UndoArguments(_inspectorStateKey, request);
            var raw = await EvaluateInspectorAsync(BrowseDocumentInspectorSupport.Build(arguments), cancellationToken).ConfigureAwait(false);
            if (!InspectorCurrent(generation))
                return new(BrowseInspectorStatus.DocumentChanged, "The active page document changed.", request.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
            RequestCapture();
            return BrowseDocumentInspectorSupport.ParseMutation(raw, request.Target, "This Firefox page could not undo that edit.");
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            return new(BrowseInspectorStatus.Unsupported, "This Firefox page could not undo that edit.", request.Target.DocumentRevision, null, null, null, null, null, null, null, null, false);
        }
        finally { _inspectorGate.Release(); }
    }
}
