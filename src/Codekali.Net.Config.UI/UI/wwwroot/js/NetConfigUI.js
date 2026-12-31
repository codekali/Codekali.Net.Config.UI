// ── State ─────────────────────────────────────────────────────────────────
let files = [];
let currentFile = null;
let currentEntries = [];
let expandedPaths = new Set();
let revealedPaths = new Set();
let activeEditorPath = null;
let autoSaveOnBlur = true;
let searchQuery = '';
let lastSavedContent = '';
let editorMode = 'tree';
let currentView = 'editor';
const revealedValues = {};
const _token = window.CONFIG_UI_ACCESS_TOKEN || '';

// ── Monaco state ──────────────────────────────────────────────────────────
let _monacoInstance = null;
let _monacoModels = {};
let _monacoFallback = false;
let _monacoInitPromise = null;



// ── Boot ──────────────────────────────────────────────────────────────────
const preferenceKey = key => 'config-ui:' + window.CONFIG_UI_API_BASE + ':' + key;
function preference(key, value) {
   try {
      if (value === undefined) return localStorage.getItem(preferenceKey(key));
      localStorage.setItem(preferenceKey(key), value);
   } catch { /* Storage may be disabled. Keep the in-memory setting. */ }
}

let selectedPath = '';
let schemaMessages = new Map();

function updateRowHints() {
   for (const row of document.querySelectorAll('#tree-view .tree-row')) {
      const hint = schemaMessages.get(row.dataset.path);
      row.title = hint || (row.hasAttribute('ondblclick') ? 'Double-click to edit' : '');
      row.classList.toggle('schema-error', !!hint);
      if (hint) row.setAttribute('aria-description', hint);
      else row.removeAttribute('aria-description');
   }
}

function selectTreeRow(row, focus = false) {
   const nav = document.getElementById('key-path');
   nav.replaceChildren();
   nav.hidden = !row || editorMode !== 'tree';
   if (!row) { selectedPath = ''; renderAudit(); return; }
   const previous = document.querySelector('#tree-view [tabindex="0"]');
   if (previous) previous.tabIndex = -1;
   row.tabIndex = 0;
   selectedPath = row.dataset.path;
   const parts = selectedPath.split(':');
   parts.forEach((key, i) => {
      const button = document.createElement('button');
      button.type = 'button';
      button.textContent = key;
      if (i === parts.length - 1) button.setAttribute('aria-current', 'location');
      button.onclick = () => focusPath(parts.slice(0, i + 1).join(':'));
      if (i) nav.append(' / ');
      nav.append(button);
   });
   renderAudit();
   nav.scrollLeft = nav.scrollWidth;
   if (focus) row.focus();
}

function focusPath(path, focus = true) {
   const rows = Array.from(document.querySelectorAll('#tree-view .tree-row'));
   selectTreeRow(rows.find(r => r.dataset.path === path) || rows[0], focus);
}

function navigateTree(event) {
   const row = event.target;
   if (!row.matches('.tree-row') || event.altKey || event.ctrlKey || event.metaKey) return;
   const rows = Array.from(row.closest('[role="tree"]').querySelectorAll('.tree-row'));
   const index = rows.indexOf(row);
   const expanded = row.getAttribute('aria-expanded');
   let next;
   switch (event.key) {
      case 'Home': next = rows[0]; break;
      case 'End': next = rows[rows.length - 1]; break;
      case 'ArrowDown': next = rows[index + 1]; break;
      case 'ArrowUp': next = rows[index - 1]; break;
      case 'ArrowRight':
         if (expanded === 'false') row.click();
         else if (expanded === 'true' && rows[index + 1]?.dataset.path.startsWith(row.dataset.path + ':'))
            next = rows[index + 1];
         break;
      case 'ArrowLeft':
         if (expanded === 'true') row.click();
         else if (row.dataset.path.includes(':')) focusPath(row.dataset.path.slice(0, row.dataset.path.lastIndexOf(':')));
         break;
      case 'Enter':
         if (expanded !== null) row.click();
         else if (row.hasAttribute('ondblclick')) row.dispatchEvent(new MouseEvent('dblclick'));
         break;
      default: return;
   }
   event.preventDefault();
   if (next) selectTreeRow(next, true);
}

document.addEventListener('DOMContentLoaded', async () => {
   if (preference('theme') === 'light') toggleTheme();
   if (preference('mode') === 'raw') setEditorMode('raw');
   autoSaveOnBlur = preference('save-on-blur') !== 'false';
   document.getElementById('blur-save-toggle').setAttribute('aria-checked', autoSaveOnBlur);
   const tree = document.getElementById('tree-view');
   tree.addEventListener('keydown', navigateTree);
   document.getElementById('raw-editor-ta').addEventListener('keydown', event => {
      if ((event.ctrlKey || event.metaKey) && event.shiftKey && !event.altKey && event.key.toLowerCase() === 's') {
         event.preventDefault();
         if (!event.repeat && !window.READONLY) saveRaw();
      }
   });
   tree.addEventListener('focusin', e => {
      if (e.target.matches('.tree-row') && e.target.dataset.path !== selectedPath) selectTreeRow(e.target);
   });
   tree.addEventListener('click', e => {
      const row = e.target.closest('.tree-row');
      if (row && !e.target.closest('button')) selectTreeRow(row);
   }, true);
   if (window.READONLY) {
      document.getElementById('readonly-badge').classList.remove('hidden');
      document.getElementById('add-btn').disabled = true;
      document.getElementById('blur-save-toggle').disabled = true;
      document.getElementById('new-backup').disabled = true;
      document.querySelector('#view-swap .btn-primary').disabled = true;
   }
   initAudit();
   if (window.SHOW_RELOAD_WARNING) showReloadWarning();
   await loadFileList();
});

// ── IOptions reload warning banner ───────────────────────────────────────
// Reminds the developer that plain IOptions<T> is a startup snapshot, so
// changes written through the Config UI only take effect after a restart
// unless the host consumes IOptionsSnapshot<T> or IOptionsMonitor<T>.

function showReloadWarning() {
   const banner = document.getElementById('reload-warning-banner');
   if (!banner) return;
   banner.classList.remove('hidden');
   banner.style.display = 'flex';
}

function dismissReloadWarning() {
   const banner = document.getElementById('reload-warning-banner');
   if (!banner) return;
   banner.classList.add('hidden');
   banner.style.display = 'none';
}

// ── API ───────────────────────────────────────────────────────────────────
async function api(method, path, body) {
   const url = window.CONFIG_UI_API_BASE + path; 
   const opts = { method, headers: { 'Content-Type': 'application/json' } };
   if (body !== undefined) opts.body = JSON.stringify(body);
   if (window.CONFIG_UI_CSRF_HEADER && method !== 'GET')
      opts.headers[window.CONFIG_UI_CSRF_HEADER] = window.CONFIG_UI_CSRF_TOKEN;
   if (_token) opts.headers['X-Config-Token'] = _token;
   const res = await fetch(url, opts);
   return res.json();
}

// ── Files ─────────────────────────────────────────────────────────────────
async function loadFileList() {
   const r = await api('GET', '/files');
   if (!r.success) { toast('Failed to load files: ' + r.error, 'error'); return; }
   files = r.data;

   _lastKnownTimestamps = Object.fromEntries(files.map(f => [f.fileName, new Date(f.lastModified).getTime()]));
   startHotReloadPolling();

   renderFileList();
   populateDiffSelects();
   populateSwapSelects();
   if (currentView === 'backups') prepareBackups(byId('backup-file').value);
   if (currentView === 'swap') {
      if (document.getElementById('swap-source').value) await loadSwapKeys();
      else document.getElementById('swap-keys').replaceChildren();
   }
   updateWelcomeStats();
}

// ── Hot reload detection ──────────────────────────────────────────────────
let _lastKnownTimestamps = {};
let _hotReloadInterval = null;
let _hotReloadDismissed = false;

function startHotReloadPolling() {
   if (_hotReloadInterval) return;
   _hotReloadInterval = setInterval(checkHotReload, 10000);
}

function stopHotReloadPolling() {
   clearInterval(_hotReloadInterval);
   _hotReloadInterval = null;
}

async function checkHotReload() {
   if (!currentFile) return;
   try {
      const r = await api('GET', '/hot-reload-status');
      if (!r.success) return;

      const changed = Object.entries(r.data).filter(([name, ts]) =>
         _lastKnownTimestamps[name] !== undefined &&
         _lastKnownTimestamps[name] !== ts
      ).map(([name]) => name);

      _lastKnownTimestamps = { ...r.data };

      if (changed.length === 0) return;

      if (!_hotReloadDismissed)
         showHotReloadBanner(changed);

      const editing = activeEditorPath || (editorMode === 'raw' && getRawEditorContent() !== lastSavedContent);
      if (!editing && changed.includes(currentFile?.fileName))
         await loadEntries();

   } catch { /* network blip — ignore */ }
}

function showHotReloadBanner(changedFiles) {
   document.getElementById('hot-reload-banner')?.remove();

   const banner = document.createElement('div');
   banner.id = 'hot-reload-banner';
   banner.className = 'hot-reload-banner';
   banner.innerHTML = `
      <span>File changed on disk: <strong>${escHtml(changedFiles.join(', '))}</strong>. Unsaved edits are kept.</span>
      <button class="btn btn-ghost btn-sm" onclick="dismissHotReloadBanner()" style="margin-left:auto">✕ Dismiss</button>
   `;

   const panel = document.getElementById('view-editor');
   if (panel) panel.insertAdjacentElement('afterbegin', banner);

   setTimeout(dismissHotReloadBanner, 8000);
}

function dismissHotReloadBanner() {
   document.getElementById('hot-reload-banner')?.remove();
   _hotReloadDismissed = true;
   setTimeout(() => { _hotReloadDismissed = false; }, 30000);
}



function updateWelcomeStats() {
   const count = files.length;
   const envs = new Set(files.map(f => f.environment)).size;
   const sorted = [...files].sort((a, b) => new Date(b.lastModified) - new Date(a.lastModified));
   const modText = sorted.length
      ? `${sorted[0].fileName} · ${timeAgo(sorted[0].lastModified)}`
      : '–';

   _setText('ws-files', count);
   _setText('ws-envs', envs);
   _setText('ws-modified', modText);
   _setText('gs-files', count);
   _setText('gs-envs', envs);
   _setText('gs-modified', modText);
}

function _setText(id, val) {
   const el = document.getElementById(id);
   if (el) el.textContent = val;
}

function timeAgo(isoString) {
   const diff = Math.floor((Date.now() - new Date(isoString).getTime()) / 1000);
   if (diff < 60) return `${diff}s ago`;
   if (diff < 3600) return `${Math.floor(diff / 60)}m ago`;
   if (diff < 86400) return `${Math.floor(diff / 3600)}h ago`;
   return `${Math.floor(diff / 86400)}d ago`;
}

function toggleAutoSave(btn) {
   autoSaveOnBlur = !autoSaveOnBlur;
   btn.setAttribute('aria-checked', autoSaveOnBlur);
   preference('save-on-blur', autoSaveOnBlur);
}

function showSaveStatus() {
   if (!autoSaveOnBlur) return;
   const status = document.getElementById('save-status');
   status.textContent = 'Saving...';
   status.style.opacity = '1';
   setTimeout(() => {
      status.textContent = 'Saved';
      setTimeout(() => { status.style.opacity = '0'; }, 2000);
   }, 600);
}

const environmentClasses = new Map([['base', 'base'], ['development', 'dev'], ['production', 'prod'], ['staging', 'stg']]);
function renderFileList() {
   const el = document.getElementById('file-list');
   if (!files.length) {
      el.innerHTML = '<div class="text-muted" style="padding:12px;font-size:12px">No appsettings files found.</div>';
      return;
   }
   el.innerHTML = files.map(f => {
      const env = f.environment;
      const cls = environmentClasses.get(env.toLowerCase()) || '';
      const active = currentFile && currentFile.fileName === f.fileName;
      return `<button type="button" class="file-item ${active ? 'active' : ''}" onclick="selectFile('${escHandlerArg(f.fileName)}')">
              <span class="file-env-pill ${cls}">${escHtml(env.slice(0, 4))}</span>
              <span class="file-name" title="${escAttr(f.fileName)}">${escHtml(f.fileName)}</span>
            </button>`;
   }).join('');
}

async function selectFile(fileName) {
   // Returning from a tool must preserve the current draft, filter and expanded keys.
   if (currentView !== 'editor' && currentFile?.fileName === fileName) {
      setView('editor');
      return;
   }
   selectedPath = '';
   schemaMessages.clear();
   currentFile = files.find(f => f.fileName === fileName);
   expandedPaths.clear();
   revealedPaths.clear();
   Object.keys(revealedValues).forEach(k => delete revealedValues[k]);
   activeEditorPath = null;
   searchQuery = '';
   document.getElementById('search-input').value = '';

   renderFileList();

   document.getElementById('editor-toolbar-row1').classList.remove('hidden');
   document.getElementById('editor-toolbar-row2').classList.remove('hidden');
   document.getElementById('toolbar-title').innerHTML =
      `<strong>${escHtml(fileName)}</strong> <span class="text-muted monospace" style="font-size:11px">— ${escHtml(currentFile.environment)}</span>`;

   document.getElementById('editor-no-file').classList.add('hidden');

   setView('editor');
   await loadEntries();

}

function _showNoFileState() {
   document.getElementById('editor-toolbar-row1').classList.add('hidden');
   document.getElementById('editor-toolbar-row2').classList.add('hidden');
   document.getElementById('editor-no-file').classList.remove('hidden');
   document.getElementById('tree-view').classList.add('hidden');
   document.getElementById('raw-view').classList.add('hidden');
   document.getElementById('editor-loading').style.display = 'none';
}

// ── Load entries ──────────────────────────────────────────────────────────
let editorRequest = 0;
async function loadEntries() {
   const request = ++editorRequest;
   showEditorLoading(true);
   loadAuditLog();
   if (editorMode === 'tree') {
      const r = await api('GET', `/files/${enc(currentFile.fileName)}/entries`);
      if (request !== editorRequest) return;
      if (!r.success) { toast(r.error, 'error'); showEditorLoading(false); return; }
      currentEntries = r.data;
      renderTree();
   } else {
      const r = await api('GET', `/files/${enc(currentFile.fileName)}/raw`);
      if (request !== editorRequest) return;
      if (!r.success) { toast(r.error, 'error'); showEditorLoading(false); return; }
      await setRawEditorContent(r.data);
      lastSavedContent = getRawEditorContent();
      showEditorLoading(false);
      document.getElementById('raw-view').classList.remove('hidden');
   }
   await validateCurrentFile();
}

async function refreshFile() {
   if (currentFile) { activeEditorPath = null; await loadEntries(); }
}

// ── Tree rendering ────────────────────────────────────────────────────────
function renderTree() {
   const container = document.getElementById('tree-view');
   const entries = searchQuery ? filterEntries(currentEntries, searchQuery, '') : currentEntries;
   container.innerHTML = entries.length
      ? renderNodes(entries, 0, '')
      : '<div class="text-muted" style="padding:16px;font-size:13px">No keys match your search.</div>';
   showEditorLoading(false);
   container.classList.remove('hidden');
   focusPath(selectedPath, false);
   updateRowHints();
   if (activeEditorPath) {
      const slot = document.getElementById('slot-' + pathToId(activeEditorPath));
      if (slot) openInlineEditor(slot, activeEditorPath);
   }
}

function renderNodes(nodes, depth, parentPath) {
   return nodes.map(n => renderNode(n, depth, parentPath)).join('');
}

function renderNode(node, depth, parentPath) {
   const fullPath = parentPath ? `${parentPath}:${node.key}` : node.key;
   const slotId = 'slot-' + pathToId(fullPath);
   const indent = depth * 20;
   const isObj = node.valueType === 'object';
   const isArr = node.valueType === 'array';
   const isArrItem = node.valueType === 'arrayItem';
   const isExpandable = (isObj || isArr) && (node.children?.length > 0 || isArr);
   const isExpanded = expandedPaths.has(fullPath);
   const isRevealed = revealedPaths.has(fullPath);

   let valueHtml = '';
   if (isObj) {
      const count = node.children?.length ?? 0;
      valueHtml = `<span class="tree-type-badge" style="margin-left:4px">{${count}}</span>`;
   } else if (isArr) {
      const count = node.children?.length ?? 0;
      valueHtml = `<span class="tree-type-badge" style="margin-left:4px">[${count}]</span>`;
   } else {
      let rawVal = node.rawValue;
      let displayVal;
      if (node.isMasked && !isRevealed) {
         displayVal = '••••••••';
      } else if (node.isMasked && isRevealed) {
         displayVal = revealedValues[fullPath.trim()] ?? '';
      } else if (rawVal === null || rawVal === undefined || rawVal === 'null') {
         displayVal = 'null';
      } else if (node.valueType === 'string' || node.valueType === 'arrayItem') {
         displayVal = (rawVal.startsWith('"') && rawVal.endsWith('"'))
            ? rawVal.slice(1, -1) : rawVal;
      } else {
         displayVal = rawVal;
      }
      const cls = (node.isMasked && !isRevealed) ? 'masked'
         : isArrItem ? 'string'
            : node.valueType;
      valueHtml = `<span class="tree-colon">:</span><span class="tree-value ${cls}">${escHtml(displayVal)}</span>`;
      if (node.isMasked) {
         valueHtml += ` <button class="btn btn-ghost btn-sm" onclick="toggleReveal('${escHandlerArg(fullPath)}',event)"
                style="padding:1px 5px;font-size:11px">${isRevealed ? '🙈 hide' : '👁 reveal'}</button>`;
      }
   }

   const toggleHtml = isExpandable
      ? `<span class="tree-toggle" onclick="toggleExpand('${escHandlerArg(fullPath)}',event)">${isExpanded ? '▾' : '▸'}</span>`
      : `<span class="tree-toggle"></span>`;

   const rowClick = isExpandable ? `onclick="toggleExpand('${escHandlerArg(fullPath)}',event)"` : '';

   let actions = '';
   if (!window.READONLY) {
      if (isArr) {
         actions = `<span class="row-actions">
            <button class="btn btn-secondary btn-sm" onclick="promptAppendArrayItem('${escHandlerArg(fullPath)}',event)" title="Append item">+ item</button>
            <button class="btn btn-danger btn-sm"    onclick="confirmDelete('${escHandlerArg(fullPath)}',event)" title="Delete array" aria-label="Delete array">✕</button>
         </span>`;
      } else if (isArrItem) {
         const parentArr = parentPath;
         const idx = node.arrayIndex ?? parseInt(node.key, 10);
         actions = `<span class="row-actions">
            <button class="btn btn-danger btn-sm" onclick="confirmDeleteArrayItem('${escHandlerArg(parentArr)}',${idx},event)" title="Remove item" aria-label="Remove item">✕</button>
         </span>`;
      } else {
         actions = `<span class="row-actions">
            <button class="btn btn-danger btn-sm" onclick="confirmDelete('${escHandlerArg(fullPath)}',event)" title="Delete key" aria-label="Delete key">✕</button>
         </span>`;
      }
   }

   let childHtml = '';
   if (isExpanded && node.children?.length) {
      if (isArr) {
         childHtml = `<div>${renderArrayItems(node.children, depth + 1, fullPath)}</div>`;
      } else {
         childHtml = `<div>${renderNodes(node.children, depth + 1, fullPath)}</div>`;
      }
   } else if (isArr && isExpanded && (!node.children || node.children.length === 0)) {
      if (!window.READONLY) {
         childHtml = `<div style="padding-left:${8 + (depth + 1) * 20}px;padding-top:4px">
            <button class="btn btn-secondary btn-sm" onclick="promptAppendArrayItem('${escHandlerArg(fullPath)}',event)">+ Add first item</button>
         </div>`;
      }
   }

   const canEdit = !window.READONLY && !isArr && !(isObj && isArrItem);
   const dblClick = canEdit ? `ondblclick="startEdit('${escHandlerArg(fullPath)}',${isObj || isArrItem && node.valueType === 'object'},event)"` : '';

   return `<div class="tree-node">
            <div class="tree-row" role="treeitem" tabindex="-1" data-path="${escAttr(fullPath)}" aria-level="${depth + 1}" ${isExpandable ? 'aria-expanded="' + isExpanded + '"' : ''} style="padding-left:${8 + indent}px;cursor:${window.READONLY ? 'default' : 'pointer'}" ${rowClick} ${dblClick}
              title="${canEdit ? 'Double-click to edit' : ''}">
              ${toggleHtml}
              <span class="tree-key">${escHtml(node.key)}</span>
              ${valueHtml}
              ${actions}
            </div>
            <div id="${slotId}" class="hidden"></div>
            ${childHtml}
          </div>`;
}

function renderArrayItems(items, depth, arrayPath) {
   return items.map(item => {
      return renderNode(item, depth, arrayPath);
   }).join('');
}

function pathToId(path) { return path.replace(/[^a-zA-Z0-9]/g, '_'); }

function toggleExpand(fullPath, e) {
   e.stopPropagation();
   if (expandedPaths.has(fullPath)) expandedPaths.delete(fullPath); else expandedPaths.add(fullPath);
   renderTree();
   focusPath(fullPath);
}

async function toggleReveal(fullPath, e) {
   e.stopPropagation();
   if (revealedPaths.has(fullPath)) { revealedPaths.delete(fullPath); renderTree(); return; }
   if (!revealedValues[fullPath.trim()]) {
      const r = await api('GET', `/files/${enc(currentFile.fileName)}/value?key=${enc(fullPath)}`);
      if (!r.success) { toast('Could not reveal value: ' + r.error, 'error'); return; }
      revealedValues[fullPath.trim()] = r.data;
   }
   revealedPaths.add(fullPath.trim());
   renderTree();
}

function onSearch() {
   searchQuery = document.getElementById('search-input').value.trim().toLowerCase();
   if (currentFile) renderTree();
}

function filterEntries(entries, q, parentPath) {
   const result = [];
   for (const e of entries) {
      const fullPath = parentPath ? `${parentPath}:${e.key}` : e.key;
      const keyMatch = e.key.toLowerCase().includes(q);
      const valMatch = (e.rawValue ?? '').toLowerCase().includes(q);
      if (keyMatch || valMatch) {
         result.push(e);
      } else if (e.children?.length) {
         const fc = filterEntries(e.children, q, fullPath);
         if (fc.length) { expandedPaths.add(fullPath); result.push({ ...e, children: fc }); }
      }
   }
   return result;
}

// ── Inline editor ─────────────────────────────────────────────────────────
async function startEdit(fullPath, isObj, e) {
   e.stopPropagation();
   if (activeEditorPath === fullPath) return;
   const entry = findEntry(currentEntries, fullPath);
   if (entry?.isMasked && !revealedValues[fullPath.trim()]) {
      const r = await api('GET', `/files/${enc(currentFile.fileName)}/value?key=${enc(fullPath)}`);
      if (!r.success) { toast('Could not load value for editing: ' + r.error, 'error'); return; }
      revealedValues[fullPath.trim()] = r.data;
   }
   activeEditorPath = fullPath;
   if (isObj) expandedPaths.add(fullPath);
   renderTree();
}

function openInlineEditor(slot, fullPath) {
   const entry = findEntry(currentEntries, fullPath);
   const isObj = entry?.valueType === 'object';
   let prefill = '';
   if (isObj && entry?.children) {
      prefill = entriesToJson(entry.children);
   } else if (entry?.isMasked) {
      prefill = revealedValues[fullPath.trim()] ?? '';
   } else {
      const raw = entry?.rawValue ?? '';
      if (raw === 'null' || raw === null || raw === undefined) {
         prefill = '';
      } else if ((entry?.valueType === 'string' || entry?.valueType === 'arrayItem')
         && raw.startsWith('"') && raw.endsWith('"')) {
         prefill = raw.slice(1, -1);
      } else {
         prefill = raw;
      }
   }
   const inputId = 'ei-' + pathToId(fullPath);
   const indentPx = 8 + (fullPath.split(':').length - 1) * 20;
   const isMultiline = prefill.includes('\n') || prefill.length > 80;
   slot.innerHTML = `
      <div class="inline-editor" tabindex="-1" style="margin:2px 8px 4px ${indentPx}px;flex-wrap:wrap">
        <span class="tree-key monospace" style="font-size:11px;flex-shrink:0;margin-right:4px;color:var(--accent2);width:100%;margin-bottom:4px">${escHtml(fullPath)}</span>
        ${isMultiline
         ? `<textarea class="inline-input" id="${inputId}" rows="3"
               style="resize:vertical;width:100%;min-height:60px"
               onkeydown="handleEditKeyTextarea(event,'${escHandlerArg(fullPath)}')">${escHtml(prefill)}</textarea>`
         : `<input class="inline-input" id="${inputId}" value="${escAttr(prefill)}"
               placeholder="${entry?.valueType === 'null' ? 'null' : ''}"
               onkeydown="handleEditKey(event,'${escHandlerArg(fullPath)}')" />`
      }
        <button class="btn btn-primary btn-sm" onclick="_actionTaken=true;submitEdit('${escHandlerArg(fullPath)}')">Save</button>
        <button class="btn btn-ghost btn-sm"   onclick="cancelEdit()">✕</button>
      </div>`;
   slot.classList.remove('hidden');
   const inp = document.getElementById(inputId);
   if (inp) {
      inp.focus(); inp.select();
      let _actionTaken = false;
      inp.addEventListener('keydown', e => {
         if (e.key === 'Enter' || e.key === 'Escape') _actionTaken = true;
      });
      inp.parentElement.parentElement.addEventListener('focusout', (event) => {
         const container = event.currentTarget;
         const newFocus = event.relatedTarget;

         // If focus moved to the container itself OR something inside it, do nothing
         if (newFocus && (container === newFocus || container.contains(newFocus))) {
            return;
         }

         // Your existing logic...
         setTimeout(() => {
            const capturedValue = inp.value;
            if (_actionTaken) return;

            if (capturedValue !== prefill && autoSaveOnBlur) {
               showSaveStatus();
               submitEditWithValue(fullPath, capturedValue);
            } else {
               cancelEdit();
            }
         }, 100);
      });
   }
}

function handleEditKey(e, fullPath) {
   if (e.key === 'Enter') { showSaveStatus(); submitEdit(fullPath); }
   if (e.key === 'Escape') cancelEdit();
}

function handleEditKeyTextarea(e, fullPath) {
   if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') { showSaveStatus(); submitEdit(fullPath); }
   if (e.key === 'Escape') cancelEdit();
}

async function submitEdit(fullPath) {
   const inputId = 'ei-' + pathToId(fullPath);
   const inp = document.getElementById(inputId);
   if (!inp) return;
   await submitEditWithValue(fullPath, inp.value);
}

async function submitEditWithValue(fullPath, rawValue) {
   const entry = findEntry(currentEntries, fullPath);
   const isObj = entry?.valueType === 'object';
   let jsonValue = rawValue;
   if (!isObj) {
      if (jsonValue === '' || jsonValue.toLowerCase() === 'null') {
         jsonValue = 'null';
      } else if (entry?.valueType === 'string' || entry?.valueType === 'arrayItem') {
         try { JSON.parse(jsonValue); } catch { jsonValue = JSON.stringify(jsonValue); }
      }
   }
   const r = await api('PUT', `/files/${enc(currentFile.fileName)}/entries`, { keyPath: fullPath, jsonValue });
   if (r.success) { toast('Saved ✓', 'success'); activeEditorPath = null; await loadEntries(); }
   else toast(r.error, 'error');
}

function cancelEdit() { activeEditorPath = null; renderTree(); }

function findEntry(entries, fullPath) {
   const parts = fullPath.split(':');
   let current = entries;
   let found = null;
   for (let i = 0; i < parts.length; i++) {
      const part = parts[i];
      found = (current ?? []).find(e => e.key === part || String(e.arrayIndex) === part);
      if (!found) return null;
      current = found.children;
   }
   return found;
}

function entriesToJson(children) {
   if (!children) return '{}';
   const obj = {};
   for (const c of children) {
      if (c.valueType === 'object') obj[c.key] = JSON.parse(entriesToJson(c.children));
      else { try { obj[c.key] = JSON.parse(c.rawValue ?? 'null'); } catch { obj[c.key] = c.rawValue; } }
   }
   return JSON.stringify(obj, null, 2);
}

// ── Add key ───────────────────────────────────────────────────────────────
function showAddForm() { document.getElementById('add-form').classList.remove('hidden'); }
function hideAddForm() { document.getElementById('add-form').classList.add('hidden'); }

async function submitAdd() {
   const key = document.getElementById('add-key').value.trim();
   const val = document.getElementById('add-value').value.trim();
   if (!key) { toast('Key path is required', 'warn'); return; }
   if (!currentFile) { toast('Select a file first', 'warn'); return; }
   const r = await api('POST', `/files/${enc(currentFile.fileName)}/entries`, { keyPath: key, jsonValue: val });
   if (r.success) {
      toast('Key added ✓', 'success');
      document.getElementById('add-key').value = '';
      document.getElementById('add-value').value = '';
      hideAddForm();
      await loadEntries();
   } else toast(r.error, 'error');
}

// ── Delete ────────────────────────────────────────────────────────────────
function confirmDelete(fullPath, e) {
   e.stopPropagation();
   showModal(
      'Delete key?',
      `Delete <strong class="monospace">${escHtml(fullPath)}</strong> from <strong>${escHtml(currentFile.fileName)}</strong>?`,
      async () => {
         const r = await api('DELETE', `/files/${enc(currentFile.fileName)}/entries/${enc(fullPath)}`);
         if (r.success) { toast('Key deleted ✓', 'success'); activeEditorPath = null; await loadEntries(); }
         else toast(r.error, 'error');
      }
   );
}

// ── Monaco Editor ─────────────────────────────────────────────────────────
async function initMonaco() {
   if (_monacoInitPromise) return _monacoInitPromise;
   _monacoInitPromise = (async () => {
      let monaco;
      try { monaco = await window.monacoReady; }
      catch { _monacoFallback = true; showMonacoFallback(); updateMonacoStatusBadge(false); return; }

      monaco.editor.defineTheme('configui-dark', {
         base: 'vs-dark', inherit: true,
         rules: [
            { token: 'string.key.json', foreground: '7dd3fc' },
            { token: 'string.value.json', foreground: '4ade80' },
            { token: 'number', foreground: 'fb923c' },
            { token: 'keyword.json', foreground: 'c084fc' },
         ],
         colors: {
            'editor.background': '#161b27',
            'editor.foreground': '#e2e8f0',
            'editorLineNumber.foreground': '#2a3347',
            'editorLineNumber.activeForeground': '#8899aa',
            'editor.lineHighlightBackground': '#1e2535',
            'editorCursor.foreground': '#83d2d2',
            'editor.selectionBackground': '#38bdf833',
            'editorIndentGuide.background1': '#2a3347',
            'editorWidget.background': '#1e2535',
            'editorSuggestWidget.background': '#1e2535',
         }
      });
      monaco.editor.defineTheme('configui-light', {
         base: 'vs', inherit: true,
         rules: [
            { token: 'string.key.json', foreground: '0284c7' },
            { token: 'string.value.json', foreground: '16a34a' },
            { token: 'number', foreground: 'ea580c' },
            { token: 'keyword.json', foreground: '7c3aed' },
         ],
         colors: {
            'editor.background': '#ffffff',
            'editor.foreground': '#1e293b',
            'editorLineNumber.foreground': '#cbd5e1',
            'editor.lineHighlightBackground': '#e8edf4',
            'editorCursor.foreground': '#174b58',
            'editor.selectionBackground': '#0284c722',
         }
      });

      const isDark = document.documentElement.getAttribute('data-theme') !== 'light';
      _monacoInstance = monaco.editor.create(
         document.getElementById('monaco-editor-container'),
         {
            language: 'json', theme: isDark ? 'configui-dark' : 'configui-light',
            automaticLayout: true, minimap: { enabled: false },
            scrollBeyondLastLine: false, fontSize: 13,
            fontFamily: "'JetBrains Mono', 'Fira Code', 'Cascadia Code', monospace",
            lineNumbers: 'on', renderWhitespace: 'selection',
            bracketPairColorization: { enabled: true }, formatOnPaste: true,
            tabSize: 2, wordWrap: 'off',
            quickSuggestions: { other: false, comments: false, strings: false },
            parameterHints: { enabled: false }, suggestOnTriggerCharacters: false,
            readOnly: window.READONLY,
         }
      );
      if (!window.READONLY)
         _monacoInstance.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyMod.Shift | monaco.KeyCode.KeyS, () => saveRaw());
      window.__monacoNs = monaco;

      monaco.languages.json.jsonDefaults.setDiagnosticsOptions({
         validate: true,
         allowComments: true,
         trailingCommas: 'ignore',
      });

      updateMonacoStatusBadge(true);
   })();
   return _monacoInitPromise;
}

async function setRawEditorContent(content) {
   await initMonaco();
   if (_monacoFallback) { document.getElementById('raw-editor-ta').value = content; return; }
   const monaco = window.__monacoNs;
   if (!_monacoModels[currentFile.fileName]) {
      const uri = monaco.Uri.parse(`file:///${currentFile.fileName}`);
      const model = monaco.editor.createModel(content, 'json', uri);
      _monacoModels[currentFile.fileName] = model;
   } else {
      const existing = _monacoModels[currentFile.fileName];
      if (existing.getValue() !== content) existing.setValue(content);
   }
   _monacoInstance.setModel(_monacoModels[currentFile.fileName]);
   syncMonacoTheme();
}

function getRawEditorContent() {
   return _monacoFallback
      ? document.getElementById('raw-editor-ta').value
      : (_monacoInstance?.getValue() ?? '');
}

function showMonacoFallback() {
   document.getElementById('monaco-editor-container').classList.add('hidden');
   document.getElementById('raw-editor-ta').classList.remove('hidden');
   toast('Monaco Editor could not initialize — using basic editor.', 'warn', 6000);
}

function updateMonacoStatusBadge(loaded) {
   const badge = document.getElementById('monaco-status');
   if (!badge) return;
   if (loaded) {
      badge.textContent = '⚡ Monaco';
      badge.title = 'Monaco Editor — VS Code engine';
      badge.classList.add('monaco-loaded');
   } else {
      badge.textContent = '⚠ Basic editor';
      badge.title = 'Monaco could not initialize';
      badge.classList.add('monaco-fallback');
   }
}

function syncMonacoTheme() {
   if (!_monacoInstance || _monacoFallback || !window.__monacoNs) return;
   const isDark = document.documentElement.getAttribute('data-theme') !== 'light';
   window.__monacoNs.editor.setTheme(isDark ? 'configui-dark' : 'configui-light');
}

// ── Raw editor actions ────────────────────────────────────────────────────
function formatRaw() {
   if (_monacoFallback) {
      const ta = document.getElementById('raw-editor-ta');
      try { ta.value = JSON.stringify(JSON.parse(ta.value), null, 2); }
      catch { toast('Invalid JSON — cannot format', 'error'); }
      return;
   }
   _monacoInstance?.getAction('editor.action.formatDocument')?.run();
}

async function saveRaw() {
   const content = getRawEditorContent();
   const result = await api('PUT', `/files/${enc(currentFile.fileName)}/raw`, { content });
   if (result.success) {
      lastSavedContent = content;
      toast('Saved', 'success');
      await validateCurrentFile();
   } else toast(result.error, 'error');
}

// ── Editor mode switching ─────────────────────────────────────────────────
function setEditorMode(mode) {
   editorMode = mode;
   preference('mode', mode);
   document.getElementById('key-path').hidden = true;
   activeEditorPath = null;
   document.getElementById('toggle-tree').classList.toggle('active', mode === 'tree');
   document.getElementById('toggle-raw').classList.toggle('active', mode === 'raw');
   document.getElementById('tree-view').classList.add('hidden');
   document.getElementById('raw-view').classList.add('hidden');
   document.getElementsByClassName('search-wrap')[0].classList.toggle('hidden', mode === 'raw');
   if (currentFile) loadEntries();
}

// ── View switching ────────────────────────────────────────────────────────
function setView(v) {
   const previous = currentView;
   currentView = v;
   ['editor', 'swap', 'diff', 'guide', 'tests', 'backups'].forEach(id => {
      document.getElementById('view-' + id).classList.toggle('hidden', id !== v);
      const navEl = document.getElementById('nav-' + id);
      if (navEl) navEl.classList.toggle('active', id === v || (id === 'diff' && v === 'swap'));
   });

   if (v === 'editor' && !currentFile) {
      _showNoFileState();
   }

   if (v !== 'editor') {
      document.getElementById('editor-toolbar-row1').classList.add('hidden');
      document.getElementById('editor-toolbar-row2').classList.add('hidden');
   } else if (currentFile) {
      document.getElementById('editor-toolbar-row1').classList.remove('hidden');
      document.getElementById('editor-toolbar-row2').classList.remove('hidden');
   }

   if (v === 'backups') prepareBackups(currentFile?.fileName);
   if (v === 'editor' && currentFile && previous !== 'editor') loadAuditLog();
   clearComparison();
   if (v === 'swap') {
      document.getElementById('swap-keys').replaceChildren();
      document.getElementById('swap-overwrite').checked = false;
      document.getElementById('swap-op').value = 'Copy';
      const source = document.getElementById('swap-source');
      source.value = previous === 'diff' ? document.getElementById('diff-source').value : '';
      document.getElementById('swap-target').value = previous === 'diff' ? document.getElementById('diff-target').value : '';
      if (source.value) loadSwapKeys();
   } else if (v === 'diff') {
      document.getElementById('diff-source').value = previous === 'swap'
         ? document.getElementById('swap-source').value : currentFile?.fileName || '';
      document.getElementById('diff-target').value = previous === 'swap'
         ? document.getElementById('swap-target').value : '';
   }
}

// ── Swap ──────────────────────────────────────────────────────────────────
function populateSwapSelects() {
   populateFileOptions(['swap-source', 'swap-target']);
}

function populateDiffSelects() {
   clearComparison();
   populateFileOptions(['diff-source', 'diff-target']);
}

function populateFileOptions(ids) {
   for (const id of ids) {
      const select = document.getElementById(id);
      const previous = select.value;
      select.replaceChildren(new Option('Choose a file', '', true, true));
      select.options[0].disabled = true;
      for (const file of files) select.add(new Option(file.fileName, file.fileName));
      if (files.some(file => file.fileName === previous)) select.value = previous;
   }
}

async function loadSwapKeys() {
   const source = document.getElementById('swap-source').value;
   const container = document.getElementById('swap-keys');
   container.replaceChildren();
   const r = await api('GET', `/files/${enc(source)}/entries`);
   if (source !== document.getElementById('swap-source').value) return;
   if (!r.success) { container.innerHTML = `<span class="text-red">${escHtml(r.error)}</span>`; return; }
   const flat = flattenEntries(r.data, '');
   if (!flat.length) { container.innerHTML = '<span class="text-muted">No keys found.</span>'; return; }
   container.innerHTML = flat.map(k =>
      `<label class="key-checkbox">
         <input type="checkbox" value="${escAttr(k)}" />
         <span class="key-checkbox-label">${escHtml(k)}</span>
       </label>`).join('');
}

function flattenEntries(entries, prefix) {
   const result = [];
   for (const e of entries) {
      const fp = prefix ? `${prefix}:${e.key}` : e.key;
      if (e.valueType === 'object' && e.children?.length) result.push(...flattenEntries(e.children, fp));
      else result.push(fp);
   }
   return result;
}

async function executeSwap() {
   if (window.READONLY || transferring) return;
   const sourceEl = document.getElementById('swap-source');
   const targetEl = document.getElementById('swap-target');
   const opEl = document.getElementById('swap-op');
   const source = sourceEl.value;
   const target = targetEl.value;
   const op = opEl.value;
   const overwrite = document.getElementById('swap-overwrite').checked;
   const keys = [...document.querySelectorAll('#swap-keys input:checked')].map(i => i.value);

   if (!source || !target) return toast('Choose both files', 'warn');
   if (!keys.length) { toast('Select at least one key', 'warn'); return; }
   if (source === target) { toast('Source and target must be different', 'warn'); return; }

   showModal(
      `${op} ${keys.length} key(s)?`,
      `<strong>${op}</strong> selected keys from <strong>${escHtml(source)}</strong> to <strong>${escHtml(target)}</strong>?`,
      async () => {
         const r = await api('POST', '/swap', { sourceFile: source, targetFile: target, keys, operation: op, overwriteExisting: overwrite });
         if (r.success) {
            toast(`${op} complete ✓`, 'success');

            const savedSource = source;
            const savedTarget = target;
            const savedOp = op;

            const filesR = await api('GET', '/files');
            if (filesR.success) {
               files = filesR.data;
               renderFileList();
               populateDiffSelects();
               updateWelcomeStats();
            }

            sourceEl.value = savedSource;
            targetEl.value = savedTarget;
            opEl.value = savedOp;

            await loadSwapKeys();
         } else {
            toast(r.error, 'error');
         }
      }
   );
}

// ── Diff ──────────────────────────────────────────────────────────────────
let comparisonVersion = 0;
let transferring = false;

function clearComparison() {
   comparisonVersion++;
   document.getElementById('diff-result').replaceChildren();
}

function reverseComparison() {
   const left = document.getElementById('diff-source');
   const right = document.getElementById('diff-target');
   [left.value, right.value] = [right.value, left.value];
   clearComparison();
   if (left.value && right.value) runDiff();
}

// /diff returns flattened paths, including numeric array indexes. /swap writes
// complete keys. Keep the array together and never render its unmasked raw JSON.
function comparisonEntries(entries, prefix = '', index = new Map()) {
   for (const entry of entries) {
      const path = prefix ? prefix + ':' + entry.key : entry.key;
      index.set(path.toLowerCase(), { path, entry });
      if (entry.valueType === 'object') comparisonEntries(entry.children || [], path, index);
   }
   return index;
}

function containsMaskedValue(entry) {
   return entry?.isMasked || entry?.children?.some(containsMaskedValue);
}

function comparisonValue(item) {
   if (!item) return 'Missing';
   const e = item.entry;
   if (e.isMasked) return '••••••••';
   if (e.valueType === 'array') return (e.children || []).map(child =>
      child.isMasked ? '••••••••' : child.valueType === 'object' || child.valueType === 'array'
         ? '[' + child.valueType + ']' : child.rawValue ?? 'null').join(', ') || '[]';
   if (e.valueType === 'object') return '{…}';
   return e.rawValue ?? 'null';
}

function revealIcon(visible) {
   const paths = visible
      ? '<path d="M2 2l20 20M6.7 6.7A16 16 0 0 0 2 12s3 7 10 7a10 10 0 0 0 5.3-1.7M10 5.2a10 10 0 0 1 2-.2c7 0 10 7 10 7a16 16 0 0 1-2.3 3.3M10 10a3 3 0 0 0 4 4"/>'
      : '<path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7Z"/><circle cx="12" cy="12" r="3"/>';
   return `<svg class="icon" aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor"
      stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${paths}</svg>`;
}

async function toggleComparisonValues(button, source, target, left, right, version) {
   const cells = button.closest('tr').querySelectorAll('.comparison-value > span');
   const items = [left, right];
   const visible = button.getAttribute('aria-pressed') === 'true';
   button.disabled = true;
   try {
      if (visible) {
         cells.forEach((cell, index) => { cell.textContent = comparisonValue(items[index]); });
      } else {
         const values = await Promise.all([source, target].map(async (file, index) => {
            const item = items[index];
            if (!containsMaskedValue(item?.entry)) return null;
            const result = await api('GET', `/files/${enc(file)}/value?key=${enc(item.path)}`);
            if (!result.success) throw new Error(result.error);
            return result.data;
         }));
         if (version !== comparisonVersion) return;
         values.forEach((value, index) => {
            if (value !== null) cells[index].textContent = value;
         });
      }
      button.setAttribute('aria-pressed', String(!visible));
      button.title = `${visible ? 'Reveal' : 'Hide'} values for ${button.closest('tr').dataset.key}`;
      button.setAttribute('aria-label', button.title);
      button.innerHTML = revealIcon(!visible);
   } catch (error) {
      if (version === comparisonVersion) toast('Could not reveal values: ' + error.message, 'error');
   } finally {
      button.disabled = false;
   }
}

async function runDiff() {
   const source = document.getElementById('diff-source').value;
   const target = document.getElementById('diff-target').value;
   clearComparison();
   if (!source || !target) return toast('Choose both files', 'warn');
   const version = comparisonVersion;
   const container = document.getElementById('diff-result');
   container.textContent = 'Comparing files…';
   try {
      const results = await Promise.all([
         api('GET', `/diff?source=${enc(source)}&target=${enc(target)}`),
         api('GET', `/files/${enc(source)}/entries`),
         api('GET', `/files/${enc(target)}/entries`)
      ]);
      if (version !== comparisonVersion) return;
      for (const r of results) if (!r.success) throw new Error(r.error);
      const d = results[0].data;
      const left = comparisonEntries(results[1].data);
      const right = comparisonEntries(results[2].data);
      const changed = new Set();
      const same = new Set();
      function collect(path, group) {
         let key = path.toLowerCase();
         const parent = key.slice(0, key.lastIndexOf(':'));
         if (key.includes(':') && [left, right].some(side => side.get(parent)?.entry.valueType === 'array'))
            key = parent;
         if (!changed.has(key)) group.add(key);
      }
      d.onlyInSource.forEach(k => collect(k, changed));
      d.onlyInTarget.forEach(k => collect(k, changed));
      d.valueDifferences.forEach(e => collect(e.key, changed));
      d.identical.forEach(k => collect(k, same));
      // Empty arrays have no indexed paths in the diff.
      for (const [key, item] of [...left, ...right]) {
         if (item.entry.valueType !== 'array' || changed.has(key) || same.has(key)) continue;
         (left.has(key) && right.has(key) ? same : changed).add(key);
      }
      const rows = [...changed, ...same].map(key => {
         const a = left.get(key), b = right.get(key);
         const path = (a || b)?.path || key;
         const equal = same.has(key);
         const canWrite = !window.READONLY && source !== target && !equal;
         function arrow(reverse) {
            const from = reverse ? b : a;
            const to = reverse ? a : b;
            if (!canWrite || !from || from.entry.valueType === 'null') return '';
            // A differently cased path or a conflicting parent could create a
            // duplicate key or replace an entire section instead of a leaf.
            if ((to && from.path !== to.path) || from.entry.valueType === 'object' || to?.entry.valueType === 'object') return '';
            const destination = reverse ? left : right;
            const parts = from.path.split(':');
            for (let i = 1; i < parts.length; i++) {
               const prefix = parts.slice(0, i).join(':');
               const existing = destination.get(prefix.toLowerCase());
               if (existing && (existing.entry.valueType !== 'object' || existing.path !== prefix)) return '';
            }
            const title = escAttr(`Transfer ${path} to ${reverse ? source : target}`);
            return `<button class="transfer-arrow" data-reverse="${reverse}" title="${title}" aria-label="${title}">
               <svg class="icon" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 12h16m-6-6 6 6-6 6"/></svg>
            </button>`;
         }
         function cell(item, reverse) {
            return `<td><div class="comparison-value">
               <span class="${item ? '' : 'text-muted'}">${escHtml(comparisonValue(item))}</span>
               ${arrow(reverse)}
            </div></td>`;
         }
         const title = escAttr(`Reveal values for ${path}`);
         const reveal = containsMaskedValue(a?.entry) || containsMaskedValue(b?.entry)
            ? `<button class="reveal-value" aria-pressed="false" title="${title}" aria-label="${title}">${revealIcon(false)}</button>` : '';
         return `<tr class="${equal ? 'diff-same' : 'diff-change'}" data-key="${escAttr(path)}">
            <th scope="row"><div class="comparison-key"><span>${escHtml(path)}</span>${reveal}</div></th>
            ${cell(a, false)}${cell(b, true)}
         </tr>`;
      });
      const summary = `${changed.size} ${changed.size === 1 ? 'difference' : 'differences'} · ${same.size} identical`;
      container.innerHTML = `<div class="line comparison-summary"><span role="status">${summary}</span>
         ${same.size ? '<label><input type="checkbox" id="include-same"> Show identical</label>' : ''}</div>
         <table class="diff-table comparison"><thead><tr><th>Key</th><th>${escHtml(source)}</th><th>${escHtml(target)}</th></tr></thead>
         <tbody>${rows.join('')}</tbody></table>`;
      const checkbox = container.querySelector('#include-same');
      if (checkbox) checkbox.checked = !changed.size;
      container.querySelector('tbody').onclick = event => {
         const reveal = event.target.closest('.reveal-value');
         if (reveal && version === comparisonVersion) {
            const key = reveal.closest('tr').dataset.key.toLowerCase();
            return toggleComparisonValues(reveal, source, target, left.get(key), right.get(key), version);
         }
         const button = event.target.closest('.transfer-arrow');
         if (!button || transferring || version !== comparisonVersion) return;
         const reverse = button.dataset.reverse === 'true';
         const key = button.closest('tr').dataset.key;
         const overwrite = (reverse ? left : right).has(key.toLowerCase());
         confirmTransfer(reverse ? target : source, reverse ? source : target, key, overwrite, version);
      };
   } catch (error) {
      if (version === comparisonVersion) container.textContent = 'Comparison failed. ' + error.message;
   }
}

function confirmTransfer(source, target, key, overwrite, version) {
   showModal('Transfer key', `<code>${escHtml(key)}</code>
      <dl class="transfer-files"><dt>From</dt><dd>${escHtml(source)}</dd><dt>To</dt><dd>${escHtml(target)}</dd></dl>
      <p>${overwrite ? 'This replaces the existing value in the destination.' : 'This adds the key to the destination.'}</p>
      <label class="line"><input type="checkbox" id="move-key">Move and remove the key from the source</label>`,
      async () => {
         if (transferring || window.READONLY || version !== comparisonVersion) return;
         const operation = document.getElementById('move-key').checked ? 'Move' : 'Copy';
         transferring = true;
         try {
            const r = await api('POST', '/swap', {
               sourceFile: source, targetFile: target, keys: [key], operation, overwriteExisting: overwrite
            });
            if (!r.success) throw new Error(r.error);
            toast(operation + ' complete', 'success');
            const affected = currentFile?.fileName === target ||
               (operation === 'Move' && currentFile?.fileName === source);
            if (affected && !activeEditorPath && (editorMode === 'tree' || getRawEditorContent() === lastSavedContent))
               await loadEntries();
         } catch (error) {
            toast(error.message, 'error');
         } finally {
            transferring = false;
            if (version === comparisonVersion) await runDiff();
         }
      });
   const move = document.getElementById('move-key');
   const confirm = document.getElementById('modal-confirm');
   confirm.textContent = 'Copy';
   move.onchange = () => { confirm.textContent = move.checked ? 'Move' : 'Copy'; };
}

// ── Array operations ──────────────────────────────────────────────────────
function promptAppendArrayItem(arrayPath, e) {
   e.stopPropagation();
   showModal(
      `Append item to array`,
      `<div class="form-field" style="width:100%">
         <span class="field-label">Value (string, number, true/false, null, or JSON object/array)</span>
         <textarea id="modal-array-value" class="form-input" rows="3"
            style="width:100%;resize:vertical;font-family:var(--font);font-size:12px"
            placeholder='e.g.  "https://example.com"  or  42  or  {"key":"val"}'></textarea>
       </div>`,
      async () => {
         const val = document.getElementById('modal-array-value')?.value?.trim() ?? '';
         const r = await api('POST', `/files/${enc(currentFile.fileName)}/array-append`,
            { keyPath: arrayPath, jsonValue: val });
         if (r.success) {
            toast('Item appended ✓', 'success');
            expandedPaths.add(arrayPath);
            await loadEntries();
         } else toast(r.error, 'error');
      }
   );
   setTimeout(() => document.getElementById('modal-array-value')?.focus(), 50);
}

function confirmDeleteArrayItem(arrayPath, index, e) {
   e.stopPropagation();
   showModal(
      'Remove array item?',
      `Remove item at index <strong>${index}</strong> from <strong class="monospace">${escHtml(arrayPath)}</strong>?`,
      async () => {
         const r = await api('DELETE',
            `/files/${enc(currentFile.fileName)}/array-item?key=${enc(arrayPath)}&index=${index}`);
         if (r.success) { toast('Item removed ✓', 'success'); await loadEntries(); }
         else toast(r.error, 'error');
      }
   );
}

let backupRequest = 0;
function prepareBackups(preferred) {
   populateFileOptions(['backup-file']);
   const picker = byId('backup-file');
   if (files.some(f => f.fileName === preferred)) picker.value = preferred;
   if (!picker.value && files.length) picker.selectedIndex = 1;
   loadBackupList();
}

async function loadBackupList() {
   const file = byId('backup-file').value;
   const request = ++backupRequest;
   const container = byId('backup-list');
   byId('new-backup').disabled = !file || window.READONLY;
   if (!file) { container.textContent = 'Choose a configuration file.'; return; }
   container.textContent = 'Loading backups…';
   try {
      const result = await api('GET', `/files/${enc(file)}/backups`);
      if (request !== backupRequest) return;
      if (!result.success) throw new Error(result.error);
      if (!result.data.length) { container.textContent = 'No backups for this file yet.'; return; }
      container.innerHTML = result.data.map((name, index) => `
         <div class="backup-item" data-index="${index}">
            <div class="backup-item-info">
               <strong class="backup-name">${escHtml(parseBackupLabel(name))}</strong>
               <span class="backup-date">${escHtml(parseBackupDate(name) || name)}</span>
            </div>
            <div class="backup-item-actions">
               <button class="btn-secondary" title="Diff">Compare with current</button>
               ${window.READONLY ? '' : '<button title="Restore">Restore</button><button class="btn-danger" title="Delete">Delete</button>'}
            </div>
         </div>`).join('');
      container.onclick = event => {
         const button = event.target.closest('button');
         if (!button || request !== backupRequest) return;
         const name = result.data[button.closest('.backup-item').dataset.index];
         if (button.title === 'Diff') showDiffModal(name);
         if (button.title === 'Restore') confirmRestore(name);
         if (button.title === 'Delete') confirmDeleteBackup(name);
      };
   } catch (error) {
      if (request === backupRequest) container.textContent = error.message;
   }
}

// FIX #3: work with file names only — no full paths needed on the frontend.
// The backend resolves names to paths via ConfigUIOptions.ConfigDirectory.
function parseBackupLabel(fileName) {
   // e.g. "appsettings.json.v1.2.bak" → "v1.2"
   //      "appsettings.json.20240101T120000.bak" → "20240101T120000"
   const withoutBak = fileName.endsWith('.bak') ? fileName.slice(0, -4) : fileName;
   const m = withoutBak.match(/appsettings(?:\.[^.]+)?\.json\.(.+)$/i);
   return m ? m[1] : withoutBak;
}

function parseBackupDate(fileName) {
   const label = parseBackupLabel(fileName);
   const m = label.match(/^(\d{4})(\d{2})(\d{2})[T-](\d{2})(\d{2})(\d{2})$/);
   if (m) {
      const d = new Date(`${m[1]}-${m[2]}-${m[3]}T${m[4]}:${m[5]}:${m[6]}Z`);
      return isNaN(d) ? label : d.toLocaleString();
   }
   return '';
}

// Keep old aliases so any remaining call sites still work
function parseBackupName(p) { return parseBackupLabel(p); }

// ── Named backup dialog ───────────────────────────────────────────────────
async function promptNamedBackup() {
   const file = byId('backup-file').value;
   if (!file || window.READONLY) return;
   const sr = await api('POST', `/files/${enc(file)}/backup/suggest`);
   if (currentView !== 'backups' || file !== byId('backup-file').value) return;
   const suggested = sr.success ? sr.data : new Date().toISOString().slice(0, 10);

   showModal(
      'Create backup',
      `<div class="form-field" style="width:100%">
            <span class="field-label">Backup name / label</span>
            <input class="form-input" id="modal-backup-name" value="${escAttr(suggested)}"
                style="width:100%" placeholder="e.g. v1.2 or before-payment-refactor" />
            <span style="font-size:11px;color:var(--text2);margin-top:4px;display:block">
                File will be saved as: <code>${escHtml(file)}.{name}.bak</code>
            </span>
        </div>`,
      async () => {
         const name = document.getElementById('modal-backup-name')?.value?.trim() ?? suggested;
         const r = await api('POST', `/files/${enc(file)}/backup`, { name });
         if (r.success) { toast('Backup created ✓', 'success'); await loadBackupList(); }
         else toast(r.error, 'error');
      }
   );
   setTimeout(() => {
      const inp = document.getElementById('modal-backup-name');
      if (inp) { inp.focus(); inp.select(); }
   }, 50);
}

// ── Restore ───────────────────────────────────────────────────────────────
function confirmRestore(backupName) {
   const file = byId('backup-file').value;
   if (hasDraft(file)) return toast('Save or cancel your edit before restoring a backup.', 'warn');
   const label = parseBackupLabel(backupName);
   showModal(
      'Restore backup?',
      `Restore <strong>${escHtml(file)}</strong> from backup <strong class="monospace">${escHtml(label)}</strong>?
        <br><br><span style="color:var(--yellow);font-size:12px">⚠ The current file will be backed up automatically before restoring.</span>`,
      async () => {
         const list = document.getElementById('backup-list');
         if (list) list.innerHTML = '<div class="loading-center" style="height:80px" role="status" aria-label="Restoring backup"><div class="spinner"></div></div>';
         toast('Restoring backup…', 'warn', 1500);
         const r = await api('POST', `/files/${enc(file)}/backup/restore`,
            { backupPath: backupName });
         if (r.success) {
            toast('Restored ✓', 'success');
            await loadBackupList();
            if (currentFile?.fileName === file && !hasDraft(file)) {
               revealedPaths.clear();
               Object.keys(revealedValues).forEach(key => delete revealedValues[key]);
               await loadEntries();
            }
         } else { toast(r.error, 'error'); await loadBackupList(); }
      }
   );
}

// ── Delete backup ─────────────────────────────────────────────────────────
function confirmDeleteBackup(backupName) {
   const file = byId('backup-file').value;
   const label = parseBackupLabel(backupName);
   showModal(
      'Delete backup?',
      `Permanently delete backup <strong class="monospace">${escHtml(label)}</strong>? This cannot be undone.`,
      async () => {
         const r = await api('DELETE',
            `/files/${enc(file)}/backup?path=${enc(backupName)}`);
         if (r.success) { toast('Backup deleted ✓', 'success'); await loadBackupList(); }
         else toast(r.error, 'error');
      }
   );
}

// ── FIX #5: Backup diff modal — JSON key-level diff instead of line-by-line ──
async function showDiffModal(backupName) {
   const file = byId('backup-file').value;
   const r = await api('GET',
      `/files/${enc(file)}/backups/diff?backup=${enc(backupName)}`);
   if (currentView !== 'backups' || byId('backup-file').value !== file) return;
   if (!r.success) { toast(r.error, 'error'); return; }

   const { current, backup } = r.data;
   let cur = {}, bak = {};
   try { cur = flattenJson(JSON.parse(stripJsonComments(current))); } catch { }
   try { bak = flattenJson(JSON.parse(stripJsonComments(backup))); } catch { }

   const allKeys = [...new Set([...Object.keys(bak), ...Object.keys(cur)])].sort();
   let rows = '';
   let hasDiff = false;

   for (const k of allKeys) {
      const inBak = k in bak, inCur = k in cur;
      if (inBak && inCur && bak[k] === cur[k]) continue; // skip identical
      hasDiff = true;
      if (inBak && !inCur)
         rows += `<tr>
            <td class="diff-only-src monospace" style="word-break:break-all">${escHtml(k)}</td>
            <td class="diff-only-src" style="word-break:break-all">${escHtml(bak[k])}</td>
            <td style="color:var(--text2);font-style:italic">removed</td>
         </tr>`;
      else if (!inBak && inCur)
         rows += `<tr>
            <td class="diff-only-tgt monospace" style="word-break:break-all">${escHtml(k)}</td>
            <td style="color:var(--text2);font-style:italic">—</td>
            <td class="diff-only-tgt" style="word-break:break-all">${escHtml(cur[k])}</td>
         </tr>`;
      else
         rows += `<tr>
            <td class="diff-changed monospace" style="word-break:break-all">${escHtml(k)}</td>
            <td class="diff-changed" style="word-break:break-all">${escHtml(bak[k])}</td>
            <td class="diff-changed" style="word-break:break-all">${escHtml(cur[k])}</td>
         </tr>`;
   }

   const label = parseBackupLabel(backupName);
   document.getElementById('modal-title').innerHTML =
      `⊞ Diff — <span class="monospace" style="font-size:13px">${escHtml(label)}</span> vs current`;
   document.getElementById('modal-body').innerHTML = hasDiff
      ? `<div style="overflow-y:auto;max-height:60vh">
            <table class="diff-table" style="width:100%;table-layout:fixed">
               <colgroup><col style="width:35%"><col style="width:32.5%"><col style="width:32.5%"></colgroup>
               <thead><tr><th>Key</th><th>Backup (${escHtml(label)})</th><th>Current</th></tr></thead>
               <tbody>${rows}</tbody>
            </table>
         </div>`
      : '<div class="text-muted" style="padding:16px">Files are identical.</div>';

   document.getElementById('modal-backdrop').classList.remove('hidden');
   document.querySelector('.modal').style.width = 'min(90vw, 780px)';
   document.getElementById('modal-confirm').style.display = 'none';
   document.getElementById('modal-cancel').onclick = _origCloseModal;
}

// FIX #5 helper: flatten a nested JSON object to colon-separated key paths
function flattenJson(obj, prefix) {
   prefix = prefix || '';
   const result = {};
   for (const [k, v] of Object.entries(obj)) {
      const path = prefix ? `${prefix}:${k}` : k;
      if (v !== null && typeof v === 'object' && !Array.isArray(v))
         Object.assign(result, flattenJson(v, path));
      else
         result[path] = JSON.stringify(v);
   }
   return result;
}

// Override closeModal to reset modal width
const _origCloseModal = function () {
   closeModal();
   document.querySelector('.modal').style.width = '';
   document.getElementById('modal-confirm').style.display = '';
}

// Audit history is cached per open file so arrow-key navigation needs no I/O.
const audit = {
   entries: [], file: '', request: 0, message: '', scope: 'key',
   expanded: preference('audit-expanded') === 'true',
   height: Number(preference('audit-height')) || 218,
   restoring: false
};
const byId = id => document.getElementById(id);

function initAudit() {
   if (!window.AUDIT_ENABLED) return;
   byId('audit-toggle').hidden = false;
   const handle = byId('audit-resizer');
   function resize(height) {
      audit.height = Math.max(136, Math.min(Math.round(height), Math.max(136, Math.floor(innerHeight * .55))));
      byId('audit-panel').style.height = audit.height + 'px';
      handle.setAttribute('aria-valuenow', audit.height);
      handle.setAttribute('aria-valuemin', 136);
      handle.setAttribute('aria-valuemax', Math.max(136, Math.floor(innerHeight * .55)));
   }
   resize(audit.height);
   window.addEventListener('resize', () => resize(audit.height));
   let drag;
   handle.onpointerdown = e => {
      handle.setPointerCapture(e.pointerId);
      drag = { y: e.clientY, height: audit.height };
   };
   handle.onpointermove = e => {
      if (drag) resize(drag.height + drag.y - e.clientY);
   };
   handle.onlostpointercapture = () => {
      drag = null;
      preference('audit-height', audit.height);
   };
   handle.onkeydown = e => {
      if (!['ArrowUp', 'ArrowDown'].includes(e.key)) return;
      e.preventDefault();
      resize(audit.height + (e.key === 'ArrowUp' ? 24 : -24));
      preference('audit-height', audit.height);
   };
   setInterval(() => {
      const time = byId('audit-summary').querySelector('time');
      if (time) time.textContent = timeAgo(time.dateTime);
   }, 30000);
}

function toggleAuditPanel() {
   audit.expanded = !audit.expanded;
   preference('audit-expanded', audit.expanded);
   renderAudit();
   if (audit.expanded) {
      byId('tree-view').querySelector('[tabindex="0"]')?.scrollIntoView({ block: 'nearest' });
      loadAuditLog();
   }
}

function setAuditScope(scope) {
   audit.scope = scope;
   renderAudit();
}

async function loadAuditLog() {
   if (!window.AUDIT_ENABLED || !currentFile || editorMode !== 'tree') return;
   const file = currentFile.fileName;
   const request = ++audit.request;
   if (audit.file !== file) {
      audit.file = file;
      audit.entries = [];
      audit.message = 'Loading history…';
      audit.scope = 'key';
      byId('audit-key-filter').value = '';
      renderAudit();
   }
   try {
      const result = await api('GET', `/files/${enc(file)}/audit`);
      if (request !== audit.request || currentFile?.fileName !== file) return;
      if (!result.success) throw new Error(result.error);
      audit.entries = result.data.sort((a, b) => Date.parse(b.timestamp) - Date.parse(a.timestamp));
      audit.message = '';
   } catch (error) {
      if (request !== audit.request) return;
      audit.entries = [];
      audit.message = 'History unavailable. Refresh to retry.';
   }
   const filter = byId('audit-key-filter');
   const selected = filter.value;
   const keys = [...new Set(audit.entries.map(entry => entry.keyPath))].filter(key => key && key !== '*');
   keys.sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' }));
   filter.replaceChildren(new Option('All keys', ''), ...keys.map(key => new Option(key, key)));
   filter.value = keys.includes(selected) ? selected : '';
   filter.disabled = !keys.length;
   renderAudit();
}

function auditValue(value) {
   if (value == null) return '—';
   try {
      const parsed = JSON.parse(value);
      if (typeof parsed === 'string' && parsed.trim()) return parsed;
   } catch { /* Older entries can be plain text. */ }
   return String(value);
}

function renderAudit() {
   if (!window.AUDIT_ENABLED || !currentFile || editorMode !== 'tree') return;
   const path = selectedPath;
   const entries = audit.file === currentFile.fileName ? audit.entries : [];
   const matching = path ? entries.filter(e => e.keyPath === path || e.keyPath.startsWith(path + ':')) : [];
   const latest = path ? matching[0] : entries[0];
   const fileScope = !path || audit.scope === 'file';
   const filter = byId('audit-key-filter');
   const rows = !fileScope ? matching : filter.value ? entries.filter(e => e.keyPath === filter.value) : entries;
   const toggle = byId('audit-toggle');
   toggle.setAttribute('aria-expanded', String(audit.expanded));
   byId('audit-panel').hidden = byId('audit-resizer').hidden = !audit.expanded;
   const summary = byId('audit-summary');
   summary.hidden = false;
   byId('tree-view').querySelector('[data-was]')?.removeAttribute('data-was');
   if (!latest) {
      summary.textContent = audit.message || (path ? 'No recorded changes' : 'No file activity');
   } else {
      const before = auditValue(latest.oldValue);
      const after = auditValue(latest.newValue);
      const label = latest.keyPath === path ? 'Last change' : latest.keyPath;
      summary.innerHTML = `<span>${escHtml(label)}</span><code>${escHtml(before)}</code>
         <span>→</span><code>${escHtml(after)}</code>
         <time datetime="${escAttr(latest.timestamp)}" title="${escAttr(new Date(latest.timestamp).toLocaleString())}">${timeAgo(latest.timestamp)}</time>`;
      if (latest.keyPath === path && latest.oldValue != null && !latest.isMasked && before.length <= 35) {
         const cell = byId('tree-view').querySelector('[tabindex="0"] .tree-value:not(.masked)');
         if (cell && cell.textContent === after && before !== after) cell.dataset.was = 'was ' + before;
      }
   }
   if (!audit.expanded) return;
   filter.hidden = !fileScope;
   byId('audit-selected').disabled = !path;
   byId('audit-selected').textContent = 'Selected key (' + matching.length + ')';
   for (const [id, active] of [['audit-selected', !fileScope], ['audit-file', fileScope]]) {
      byId(id).classList.toggle('active', active);
      byId(id).setAttribute('aria-pressed', String(active));
   }
   byId('audit-context').textContent = fileScope ? currentFile.fileName : 'Follows tree selection';
   const list = byId('audit-list');
   list.scrollTop = 0;
   if (!rows.length) {
      list.textContent = audit.message || (fileScope ? 'No changes recorded for this file.' : 'No changes recorded for this key or section.');
      return;
   }
   const showPath = fileScope || rows.some(e => e.keyPath !== path);
   list.innerHTML = `<table><thead><tr><th>Time</th><th>Action</th>${showPath ? '<th>Key path</th>' : ''}
      <th>Before</th><th>After</th><th aria-label="Restore"></th></tr></thead><tbody>` +
      rows.map((e, index) => {
         const action = e.operation.replace(/([A-Z])/g, ' $1');
         const restore = !window.READONLY && e.canRestore
            ? `<button class="btn-sm" data-restore="${index}" title="Restore previous value">Restore</button>` : '';
         return `<tr><td>${escHtml(new Date(e.timestamp).toLocaleString())}</td>
            <td class="audit-op">${escHtml(action)}</td>
            ${showPath ? `<td><code>${escHtml(e.keyPath)}</code></td>` : ''}
            <td><code>${escHtml(auditValue(e.oldValue))}</code></td>
            <td><code>${escHtml(auditValue(e.newValue))}</code></td><td>${restore}</td></tr>`;
      }).join('') + '</tbody></table>';
   list.onclick = event => {
      const button = event.target.closest('button[data-restore]');
      if (button) confirmAuditRestore(rows[Number(button.dataset.restore)]);
   };
}

function hasDraft(file) {
   return currentFile?.fileName === file &&
      (activeEditorPath || (editorMode === 'raw' && getRawEditorContent() !== lastSavedContent));
}

function confirmAuditRestore(entry) {
   if (!entry?.canRestore || window.READONLY || audit.restoring) return;
   const file = audit.file;
   if (hasDraft(file)) return toast('Save or cancel your current edit before restoring.', 'warn');
   showModal('Restore previous value?',
      `<p>Write the value from before ${escHtml(new Date(entry.timestamp).toLocaleString())} to
      <strong>${escHtml(file)}</strong>? This replaces the current value or recreates a deleted key.</p>
      <code>${escHtml(entry.keyPath)}</code><pre>${escHtml(entry.oldValue)}</pre>
      <p>The change will be recorded in the audit log.</p>`,
      async () => {
         if (audit.restoring || file !== currentFile?.fileName || hasDraft(file)) return;
         audit.restoring = true;
         try {
            const r = await api('POST', `/files/${enc(file)}/audit/restore`,
               { keyPath: entry.keyPath, timestamp: entry.timestamp });
            if (!r.success) throw new Error(r.error);
            toast('Previous value restored', 'success');
            if (file === currentFile?.fileName && !hasDraft(file)) {
               revealedPaths.clear();
               Object.keys(revealedValues).forEach(key => delete revealedValues[key]);
               await loadEntries();
            }
         } catch (error) { toast(error.message, 'error'); }
         finally { audit.restoring = false; }
      });
   byId('modal-confirm').textContent = 'Restore value';
}

// ── Keyboard shortcut help (?) ────────────────────────────────────────────
document.addEventListener('keydown', e => {
   if (e.key !== '?' || e.ctrlKey || e.metaKey || e.altKey) return;
   const t = e.target;
   if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName) || (t.closest && t.closest('.monaco-editor')))) return;
   e.preventDefault();
   showShortcutHelp();
});

function showShortcutHelp() {
   const dialog = document.getElementById('shortcut-help');
   if (dialog.open || !document.getElementById('modal-backdrop').classList.contains('hidden')) return;
   if (!dialog.querySelector('table')) {
      const table = document.getElementById('shortcut-table').cloneNode(true);
      table.removeAttribute('id');
      dialog.append(table);
   }
   dialog.showModal();
}

const guideTabs = [...document.querySelectorAll('#view-guide [role="tab"]')];
function selectGuideTab(selected) {
   for (const tab of guideTabs) {
      const active = tab === selected;
      tab.tabIndex = active ? 0 : -1;
      tab.setAttribute('aria-selected', String(active));
      document.getElementById(tab.getAttribute('aria-controls')).hidden = !active;
   }
   selected.focus();
}
guideTabs.forEach((tab, index) => {
   tab.onclick = () => selectGuideTab(tab);
   tab.onkeydown = event => {
      const count = guideTabs.length;
      const next = { ArrowLeft: (index + count - 1) % count, ArrowRight: (index + 1) % count,
         Home: 0, End: count - 1 }[event.key];
      if (next === undefined) return;
      event.preventDefault();
      selectGuideTab(guideTabs[next]);
   };
});



// ── v1.3: Schema Validation ───────────────────────────────────────────────

async function validateCurrentFile() {
   const validatedFile = currentFile;
   if (!currentFile) return;
   const r = await api('GET', `/validate?file=${enc(currentFile.fileName)}`);
   if (currentFile !== validatedFile) return;
   schemaMessages.clear();
   for (const v of (r?.success ? r.data : [])) {
      const path = v.keyPath.replace(/^\$:?/, '');
      schemaMessages.set(path, [schemaMessages.get(path), v.message].filter(Boolean).join('\n'));
   }
   updateRowHints();
   const banner = document.getElementById('schema-violations');
   if (!r || !r.success || !r.data.length) { banner.classList.add('hidden'); banner.innerHTML = ''; return; }
   const items = r.data.map(v =>
      `<span style="display:inline-flex;align-items:center;gap:6px;margin:2px 4px;
            padding:2px 8px;border-radius:4px;font-size:12px;font-family:var(--font);
            background:${v.severity === 'error' ? 'rgba(248,113,113,.15)' : 'rgba(251,191,36,.15)'};
            border:1px solid ${v.severity === 'error' ? 'var(--red)' : 'var(--yellow)'};color:var(--text)">
          <strong style="color:${v.severity === 'error' ? 'var(--red)' : 'var(--yellow)'}">${escHtml(v.keyword)}</strong>
          <span style="color:var(--accent2)">${escHtml(v.keyPath)}</span>
          — ${escHtml(v.message)}
        </span>`
   ).join('');
   banner.innerHTML = `<div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap">
        <span style="font-size:12px;font-weight:600;color:var(--red);flex-shrink:0">⚠ Schema violations:</span>
        ${items}
        <button class="btn btn-ghost btn-sm" style="margin-left:auto" aria-label="Dismiss schema violations" onclick="document.getElementById('schema-violations').classList.add('hidden')">✕</button>
    </div>`;
   banner.classList.remove('hidden');
}

// Call validateCurrentFile() after loadEntries() completes — add at end of loadEntries:
// await validateCurrentFile();

// Also call it before saveRaw() writes — block save on errors:
// (in saveRaw, check violations first)

// ── v1.3: Assertion Runner ────────────────────────────────────────────────

async function runAssertions() {
   document.getElementById('tests-result').innerHTML =
      '<div class="loading-center" style="height:80px"><div class="spinner"></div></div>';
   document.getElementById('tests-no-tests').classList.add('hidden');
   document.getElementById('tests-summary').textContent = '';

   const r = await api('GET', '/assertions/run');
   if (!r.success) { toast(r.error, 'error'); return; }

   if (!r.hasTests || !r.data.length) {
      document.getElementById('tests-result').innerHTML = '';
      document.getElementById('tests-no-tests').classList.remove('hidden');
      return;
   }

   const passed = r.data.filter(t => t.passed).length;
   const total = r.data.length;
   const allPass = passed === total;
   document.getElementById('tests-summary').innerHTML =
      `<span style="color:${allPass ? 'var(--green)' : 'var(--red)'}">
            ${passed}/${total} passed
        </span>`;

   document.getElementById('tests-result').innerHTML = r.data.map(t => `
        <div style="display:flex;align-items:flex-start;gap:10px;padding:10px 12px;
            margin-bottom:6px;border-radius:6px;border:1px solid var(--border);
            background:var(--bg2);border-left:3px solid ${t.passed ? 'var(--green)' : 'var(--red)'}">
            <span style="font-size:16px;flex-shrink:0">${t.passed ? '✓' : '✕'}</span>
            <div style="flex:1;min-width:0">
                <div style="font-weight:600;font-size:13px;color:${t.passed ? 'var(--green)' : 'var(--red)'}">${escHtml(t.name)}</div>
                ${t.description ? `<div style="font-size:12px;color:var(--text2);margin-top:2px">${escHtml(t.description)}</div>` : ''}
                ${!t.passed && t.failureMessage ? `<div style="font-size:12px;color:var(--red);margin-top:4px;font-family:var(--font)">${escHtml(t.failureMessage)}</div>` : ''}
            </div>
            <span style="font-size:11px;color:var(--text2);flex-shrink:0">${t.elapsedMs}ms</span>
        </div>`).join('');
}

// ── Helpers ───────────────────────────────────────────────────────────────
function showEditorLoading(show) {
   document.getElementById('editor-loading').style.display = show ? 'flex' : 'none';
   document.getElementById('tree-view').classList.toggle('hidden', show || editorMode !== 'tree');
   document.getElementById('raw-view').classList.toggle('hidden', show || editorMode !== 'raw');
   if (show) document.getElementById('editor-no-file').classList.add('hidden');
}

function toggleTheme() {
   const html = document.documentElement;
   const dark = html.getAttribute('data-theme') === 'dark';
   html.setAttribute('data-theme', dark ? 'light' : 'dark');
   preference('theme', html.dataset.theme);
   document.querySelector('[onclick="toggleTheme()"]').textContent = dark ? '🌕' : '🌙';
   syncMonacoTheme();
}

function toast(msg, type = 'success', dur = 3200) {
   const c = document.getElementById('toast-container');
   const el = document.createElement('div');
   el.className = `toast ${type}`;
   el.innerHTML = `<span>${type === 'success' ? '✓' : type === 'error' ? '✕' : '⚠'}</span> <span>${escHtml(msg)}</span>`;
   if (type === 'error') {
      el.setAttribute('role', 'alert');
      const copy = document.createElement('button');
      copy.className = 'btn btn-secondary btn-sm';
      copy.textContent = 'Copy error';
      copy.onclick = async () => {
         try {
            await navigator.clipboard.writeText(String(msg));
            copy.textContent = 'Copied';
         } catch {
            const range = document.createRange();
            range.selectNodeContents(el.children[1]);
            window.getSelection().removeAllRanges();
            window.getSelection().addRange(range);
            copy.textContent = 'Press Ctrl+C';
         }
      };
      el.appendChild(copy);
      dur = Math.max(dur, 10000);
   }
   c.appendChild(el);
   setTimeout(() => el.remove(), dur);
}

function showModal(title, body, onConfirm) {
   document.getElementById('modal-confirm').textContent = 'Confirm';
   document.getElementById('modal-title').innerHTML = title;
   document.getElementById('modal-body').innerHTML = body;
   document.getElementById('modal-backdrop').classList.remove('hidden');
   document.getElementById('modal-confirm').onclick = async () => { closeModal(); await onConfirm(); };
}

function stripJsonComments(str) {
   let result = '';
   let i = 0;
   let inString = false;
   while (i < str.length) {
      if (!inString && str[i] === '/' && str[i + 1] === '/') {
         while (i < str.length && str[i] !== '\n') i++;
      } else if (!inString && str[i] === '/' && str[i + 1] === '*') {
         i += 2;
         while (i < str.length && !(str[i] === '*' && str[i + 1] === '/')) i++;
         i += 2;
      } else {
         if (str[i] === '"' && (i === 0 || str[i - 1] !== '\\')) inString = !inString;
         result += str[i++];
      }
   }
   return result;
}

function closeModal() { document.getElementById('modal-backdrop').classList.add('hidden'); }

function enc(s) { return encodeURIComponent(s); }
function escHtml(s) { return String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }
function escAttr(s) { return escHtml(s).replace(/\r/g, '&#13;').replace(/\n/g, '&#10;'); }
// Inline handlers contain a single-quoted JS string inside an HTML attribute.
function escHandlerArg(s) { return escAttr(JSON.stringify(String(s ?? '')).slice(1, -1).replace(/'/g, "\\'")); }
