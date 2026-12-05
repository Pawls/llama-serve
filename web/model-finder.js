// The model finder's filter and sort rules, and the page that uses them. Usage: README.md § Using the model finder.
// The rules are pure exports so web/model-finder.test.mjs can run them under node; the page code at the end runs
// only in a browser.

export const ENGINES = ['router', 'strata', 'ninfer'];

export function defaultFilters() {
  return { minContext: 0, vision: false, gpu1Only: false, engines: [...ENGINES],
    thinking: 'any', hideCodeOnly: false, minSpeed: 0 };
}

const THINKS = new Set(['on', 'always']);

// The first filter an entry fails, or null when it fits. The order is the order of the filter panel.
export function whyHidden(e, filters) {
  if (e.context < filters.minContext) return 'context';
  if (filters.vision && !e.vision) return 'images';
  if (filters.gpu1Only && e.gpus !== 'gpu1') return 'gpus';
  if (!filters.engines.includes(e.engine)) return 'engine';
  if (filters.thinking !== 'any' && (filters.thinking === 'thinks') !== THINKS.has(e.thinking)) return 'thinking';
  if (filters.hideCodeOnly && e.codeOnly) return 'codeOnly';
  if (filters.minSpeed && (e.speed?.code ?? 0) < filters.minSpeed) return 'speed';
  return null;
}

export function filterModels(entries, filters) {
  return entries.filter(e => whyHidden(e, filters) === null);
}

// A model's lanes share its family's published scores (model-catalog.json "families"); a fine-tune nobody scored
// has none.
export function scoreOf(e, bench, families) {
  return families?.[e.family]?.scores?.[bench];
}

// The benchmarks that get a column: reported by at least three families, the most reported first.
export function benchmarkColumns(families) {
  const counts = {};
  for (const row of Object.values(families ?? {})) {
    for (const bench of Object.keys(row.scores ?? {})) counts[bench] = (counts[bench] ?? 0) + 1;
  }
  return Object.keys(counts).filter(bench => counts[bench] >= 3)
    .sort((a, b) => counts[b] - counts[a] || a.localeCompare(b));
}

// Each key reads one number, larger first; a missing number sorts last. Name sorts by id.
const SORT_VALUES = {
  speed: e => e.speed?.code,
  context: e => e.context,
};
const BENCH_SORT = 'bench:';   // a sort key for a benchmark is this plus its id

// The benchmark a sort key names, or null for the other sorts.
export function benchOf(key) {
  return key?.startsWith(BENCH_SORT) ? key.slice(BENCH_SORT.length) : null;
}

export function sortModels(entries, key, families) {
  const byId = (a, b) => a.id.localeCompare(b.id);
  const bench = benchOf(key);
  const value = bench ? e => scoreOf(e, bench, families)?.value : SORT_VALUES[key];
  if (!value) return [...entries].sort(byId);
  return [...entries].sort((a, b) => {
    const va = value(a), vb = value(b);
    if (va == null || vb == null) return (va == null) - (vb == null) || byId(a, b);
    return vb - va || byId(a, b);
  });
}

// A typed K or M is read as 1000 or 1,000,000: the docs write 262144 both as "262k" and "256K", and a decimal
// threshold keeps the model either way.
export function parseContext(text) {
  const m = String(text).trim().replace(/[,_\s]/g, '').match(/^(\d+(?:\.\d+)?)([km]?)$/i);
  if (!m) return null;
  const scale = { '': 1, k: 1000, m: 1000000 }[m[2].toLowerCase()];
  return Math.round(parseFloat(m[1]) * scale);
}

export function formatContext(tokens) {
  const trim = n => String(Math.round(n * 10) / 10);
  if (tokens >= 1048576) return trim(tokens / 1048576) + 'M';
  return trim(tokens / 1024) + 'K';
}

// Binary units labelled GB, as Explorer shows them, so a size here matches the one in a file's Properties.
export function formatBytes(bytes) {
  if (bytes == null) return '–';
  return (bytes / 1073741824).toFixed(1) + ' GB';
}

// The ids of the entries an engine is serving now, from the tray's status.json. Strata sizes can share a model id,
// so a size the tray reports picks one of them; without it every size with that id is marked.
export function loadedIds(status, entries) {
  const ids = new Set();
  if (!status) return ids;
  const { router, strata, ninfer } = status;
  const serving = {
    router: router?.model_status === 'loaded' ? router.model : null,
    strata: strata?.state === 'Loaded' ? strata.model : null,
    ninfer: ninfer?.state === 'Ready' ? ninfer.model : null,
  };
  for (const e of entries) {
    if (!serving[e.engine] || e.modelId !== serving[e.engine]) continue;
    if (e.engine === 'strata' && strata.size && e.id !== strata.size) continue;
    ids.add(e.id);
  }
  return ids;
}

const FRONT_DOOR_PORT = 8409;   // Switchboard.Port in tray/Switchboard.cs
const LOOPBACK_HOSTS = new Set(['localhost', '127.0.0.1', '[::1]']);

// A load is keyed like the front door's /switchboard/status "loads": engine and catalog id.
export function loadKey(e) {
  return e.engine + '/' + e.id;
}

// The front door is a port beside this page's, on the host the page came from.
export function doorUrl(where) {
  return where.protocol + '//' + where.hostname + ':' + FRONT_DOOR_PORT;
}

// Why no Load can work from this page, or null. `status` is the tray's status.json: a tray that predates the
// front_door field leaves it undefined, and the buttons are then tried rather than blocked.
export function doorBlocker(status, hostname) {
  if (!status) return null;
  if (status.front_door === null) return 'The front door is off. Tick "Front door on :8409" in the tray.';
  if (status.front_door === 'local' && !LOOPBACK_HOSTS.has(hostname)) {
    return 'The front door listens on the PC only. Tick "Share router on the network" in the tray.';
  }
  return null;
}

// Why Load cannot work for this entry, or null.
export function loadBlocker(e, status, hostname) {
  const door = doorBlocker(status, hostname);
  if (door || !status) return door;
  if (status.loadable && !status.loadable.includes(loadKey(e))) return 'The tray has no menu item for this one, so it cannot be started from here.';
  // Strata starts on both cards whatever the entry's config says, and start-strata.ps1 refuses under Reserve GPU 0.
  if (status.reserve_gpu0 && (e.gpus === 'both' || e.engine === 'strata')) return 'GPU 0 is reserved in the tray, and this model needs both cards.';
  return null;
}

const THINKING_NAMES = { on: 'Thinks', always: 'Always reasons', off: 'Off by default', none: 'Never' };

// The label for an entry's thinking value; one the page does not know is shown as written.
export function thinkingName(value) {
  return THINKING_NAMES[value] ?? value;
}

// ---- The page ----

const STORE_KEY = 'model-finder.filters';
const TOKEN_KEY = 'model-finder.token';   // the front door's token, asked once per browser
const LOAD_POLL_MS = 2000;
const CONTEXT_MIN_LOG = 13, CONTEXT_MAX_LOG = 20;   // the slider runs 8K to 1M on a log2 scale
const ENGINE_NAMES = { router: 'Router', strata: 'Strata', ninfer: 'ninfer' };
const HIDDEN_REASONS = {
  context: e => 'context ' + formatContext(e.context),
  images: () => 'no images',
  gpus: () => 'needs both GPUs',
  engine: e => ENGINE_NAMES[e.engine] + ' is unticked',
  thinking: e => 'thinking: ' + thinkingName(e.thinking).toLowerCase(),
  codeOnly: () => 'code-only drafter',
  speed: e => e.speed?.code ? e.speed.code + ' t/s on code' : 'speed not measured',
};

function sliderToContext(position) {
  const log = CONTEXT_MIN_LOG + (CONTEXT_MAX_LOG - CONTEXT_MIN_LOG) * position / 1000;
  return Math.round(2 ** log / 1024) * 1024;   // whole K, so the label reads cleanly
}

function contextToSlider(tokens) {
  if (!tokens) return 0;
  const log = Math.log2(Math.min(Math.max(tokens, 2 ** CONTEXT_MIN_LOG), 2 ** CONTEXT_MAX_LOG));
  return Math.round((log - CONTEXT_MIN_LOG) / (CONTEXT_MAX_LOG - CONTEXT_MIN_LOG) * 1000);
}

function startPage() {
  const $ = id => document.getElementById(id);
  const saved = JSON.parse(localStorage.getItem(STORE_KEY) || 'null');
  // Until a sort is picked by hand the list follows the default: the benchmark the most families report.
  // State saved before benchmarks existed has no sortChosen: its sort counts as picked unless it is the old default.
  const sortChosen = saved?.sortChosen ?? (saved?.sort != null && saved.sort !== 'speed');
  const state = { filters: { ...defaultFilters(), ...(saved?.filters ?? {}) }, sort: sortChosen ? saved.sort : 'speed',
    sortChosen, gpuChosen: saved?.gpuChosen ?? false, entries: [], families: {}, benchmarks: {}, columns: [],
    loaded: new Set(), status: null, loads: {} };

  function save() {
    localStorage.setItem(STORE_KEY, JSON.stringify({ filters: state.filters, sort: state.sort,
      sortChosen: state.sortChosen, gpuChosen: state.gpuChosen }));
  }

  function cell(tag, text, className) {
    const el = document.createElement(tag);
    if (text != null) el.textContent = text;
    if (className) el.className = className;
    return el;
  }

  // A score links to the publisher's page it was read from; its tooltip has the full number, the model and the setting.
  function scoreCell(e, bench) {
    const score = scoreOf(e, bench, state.families);
    const sorted = benchOf(state.sort) === bench ? ' sorted' : '';
    if (!score) return cell('td', '–', 'num bench muted' + sorted);
    const td = cell('td', null, 'num bench' + sorted);
    const family = state.families[e.family];
    const link = cell('a', score.value.toFixed(1));
    link.href = family.source;
    link.target = '_blank';
    link.rel = 'noopener';
    link.title = score.value + ' measured on ' + family.measuredOn + (score.setting ? '; ' + score.setting : '') + '. Opens the publisher\'s page.';
    td.append(link);
    return td;
  }

  // The benchmark columns and their sort options follow the catalog, so a new benchmark needs no page edit.
  function showBenchmarks() {
    const name = bench => state.benchmarks[bench]?.name ?? bench;
    for (const head of document.querySelectorAll('thead tr')) {
      head.querySelectorAll('th.bench').forEach(th => th.remove());
      head.append(...state.columns.map(bench => {
        const th = cell('th', name(bench), 'num bench');
        th.dataset.bench = bench;
        return th;
      }));
    }
    $('sort').querySelectorAll('option.bench').forEach(option => option.remove());
    $('sort').prepend(...state.columns.map(bench => {
      const option = cell('option', name(bench), 'bench');
      option.value = BENCH_SORT + bench;
      return option;
    }));
    const known = [...$('sort').options].some(option => option.value === state.sort);
    if (!state.sortChosen || !known) state.sort = state.columns.length ? BENCH_SORT + state.columns[0] : 'speed';
  }

  // Marks the column the list is sorted by and explains its benchmark.
  function explainSort() {
    const bench = benchOf(state.sort);
    for (const th of document.querySelectorAll('th.bench')) {
      const active = th.dataset.bench === bench;
      th.classList.toggle('sorted', active);
      if (active) th.setAttribute('aria-sort', 'descending'); else th.removeAttribute('aria-sort');
    }
    const b = bench ? state.benchmarks[bench] : null;
    $('explain').hidden = !b;
    if (!b) return;
    $('explain-name').textContent = b.name;
    $('explain-text').textContent = b.tests + ' ' + b.higher;
    $('explain-about').hidden = !b.about;
    if (b.about) $('explain-about').href = b.about;
  }

  function loadButton(e) {
    const record = state.loads[loadKey(e)];
    const blocker = loadBlocker(e, state.status, location.hostname);
    const loading = record?.state === 'loading';
    const button = cell('button', loading ? 'Loading…' : 'Load', 'load');
    button.type = 'button';
    button.disabled = loading || blocker !== null;
    if (blocker) button.title = blocker;
    button.addEventListener('click', () => load(e));
    return button;
  }

  function row(e, reason) {
    const tr = cell('tr');
    const name = cell('td', null, 'name');
    const title = cell('div', null, 'id');
    title.append(cell('span', e.id));
    if (state.loaded.has(e.id)) title.append(cell('span', 'loaded', 'loaded'));
    else title.append(loadButton(e));
    name.append(title, cell('div', e.description, 'desc'));
    if (reason) name.append(cell('div', HIDDEN_REASONS[reason](e), 'reason'));
    const attempt = state.loads[loadKey(e)];
    if (attempt?.state === 'failed' && !state.loaded.has(e.id)) name.append(cell('div', 'Could not load: ' + attempt.error, 'reason'));
    tr.append(name,
      cell('td', ENGINE_NAMES[e.engine]),
      cell('td', formatContext(e.context), 'num'),
      cell('td', e.vision ? 'yes' : 'no', e.vision ? '' : 'muted'),
      cell('td', e.gpus === 'gpu1' ? 'GPU 1' : 'both'),
      cell('td', thinkingName(e.thinking)),
      cell('td', e.speed?.code ?? '–', 'num'),
      cell('td', e.speed?.prose ?? '–', 'num'),
      ...diskCells(e),
      ...state.columns.map(bench => scoreCell(e, bench)));
    if (e.codeOnly) tr.classList.add('code-only');
    return tr;
  }

  // Disk counts each file once however many hardlinks name it; Frees leaves out files another entry uses.
  function diskCells(e) {
    const exact = bytes => bytes == null ? '' : bytes.toLocaleString('en-US') + ' bytes';
    const disk = cell('td', formatBytes(e.bytes), 'num');
    disk.title = exact(e.bytes);
    const frees = cell('td', formatBytes(e.freeBytes), 'num' + (e.freeBytes ? '' : ' muted'));
    frees.title = exact(e.freeBytes);
    const where = cell('td', e.location ?? '–', 'path');
    where.title = (e.files ?? []).map(f => f.path + (f.missing ? ' (missing)'
      : '  ' + formatBytes(f.bytes) + (f.sharedWith?.length ? ', also ' + f.sharedWith.join(', ') : ''))).join('\n');
    return [disk, frees, where];
  }

  function render() {
    const f = state.filters;
    state.loaded = loadedIds(state.status, state.entries);
    // What was typed stays as typed ("262k"); the slider writes its own label.
    const typed = $('context-value').value.trim();
    if ((parseContext(typed) ?? 0) !== f.minContext) {
      $('context-value').value = f.minContext ? formatContext(f.minContext) : '';
      $('context-value').setCustomValidity('');   // the text it replaces may have been invalid
    }
    $('context-slider').value = contextToSlider(f.minContext);
    $('vision').checked = f.vision;
    $('gpu-any').checked = !f.gpu1Only;
    $('gpu-1').checked = f.gpu1Only;
    for (const engine of ENGINES) $('engine-' + engine).checked = f.engines.includes(engine);
    $('thinking-' + f.thinking).checked = true;
    $('code-only').checked = f.hideCodeOnly;
    $('min-speed').value = f.minSpeed || '';
    $('sort').value = state.sort;
    // A saved benchmark sort has no option until the catalog arrives; the list is in name order meanwhile.
    if ($('sort').selectedIndex < 0) $('sort').value = 'name';
    $('reserved').hidden = !state.status?.reserve_gpu0;
    const door = doorBlocker(state.status, location.hostname);
    $('door').hidden = door === null;
    $('door').textContent = door ?? '';
    $('forget-token').hidden = !localStorage.getItem(TOKEN_KEY);

    explainSort();

    const fitting = sortModels(filterModels(state.entries, f), state.sort, state.families);
    const rest = sortModels(state.entries.filter(e => whyHidden(e, f) !== null), state.sort, state.families);
    $('fit').replaceChildren(...fitting.map(e => row(e)));
    $('nofit').replaceChildren(...rest.map(e => row(e, whyHidden(e, f))));
    $('count').textContent = fitting.length + ' of ' + state.entries.length + ' fit';
    $('empty').hidden = fitting.length > 0;
    $('nofit-section').hidden = rest.length === 0;
    $('nofit-count').textContent = rest.length;
  }

  function update(change) {
    change(state.filters);
    save();
    render();
  }

  $('context-slider').addEventListener('input', ev => {
    const position = Number(ev.target.value);
    update(f => { f.minContext = position === 0 ? 0 : sliderToContext(position); });
  });
  $('context-value').addEventListener('change', ev => {
    const text = ev.target.value.trim();
    const tokens = text === '' || /^any$/i.test(text) ? 0 : parseContext(text);
    if (tokens === null) { ev.target.setCustomValidity('Type a size such as 32k, 262144 or 1M.'); ev.target.reportValidity(); return; }
    ev.target.setCustomValidity('');
    update(f => { f.minContext = tokens; });
  });
  $('vision').addEventListener('change', ev => update(f => { f.vision = ev.target.checked; }));
  for (const id of ['gpu-any', 'gpu-1']) {
    $(id).addEventListener('change', () => { state.gpuChosen = true; update(f => { f.gpu1Only = $('gpu-1').checked; }); });
  }
  for (const engine of ENGINES) {
    $('engine-' + engine).addEventListener('change', () =>
      update(f => { f.engines = ENGINES.filter(name => $('engine-' + name).checked); }));
  }
  for (const value of ['any', 'thinks', 'direct']) {
    $('thinking-' + value).addEventListener('change', () => update(f => { f.thinking = value; }));
  }
  $('code-only').addEventListener('change', ev => update(f => { f.hideCodeOnly = ev.target.checked; }));
  $('min-speed').addEventListener('input', ev => update(f => { f.minSpeed = Math.max(0, Number(ev.target.value) || 0); }));
  $('sort').addEventListener('change', ev => { state.sort = ev.target.value; state.sortChosen = true; save(); render(); });
  $('reset').addEventListener('click', () => {
    state.gpuChosen = false;
    update(f => Object.assign(f, defaultFilters(), { gpu1Only: Boolean(state.status?.reserve_gpu0) }));
  });

  // Asks for the front-door token in the page's dialog; null when it is dismissed.
  function askToken(message) {
    const dialog = $('token-dialog');
    $('token-prompt').textContent = message;
    $('token-input').value = '';
    dialog.returnValue = '';
    return new Promise(resolve => {
      dialog.addEventListener('close', () => resolve(dialog.returnValue === 'ok' ? $('token-input').value.trim() || null : null),
        { once: true });
      dialog.showModal();
    });
  }

  // One call to the front door with the saved token. A token is kept only once the door has accepted it, and a
  // refused one is dropped and asked for again once.
  async function callDoor(path, options = {}, refused = false) {
    let token = localStorage.getItem(TOKEN_KEY);
    if (!token) {
      token = await askToken(refused ? 'The front door refused that token. Paste logs\\switchboard-token from the PC again.'
        : 'Paste the front-door token (logs\\switchboard-token on the PC). It stays in this browser.');
      if (!token) throw Object.assign(new Error('No token given.'), { cancelled: true });
    }
    const headers = { Authorization: 'Bearer ' + token };
    if (options.body) headers['Content-Type'] = 'application/json';
    let response;
    try {
      response = await fetch(doorUrl(location) + path, { ...options, headers });
    } catch {
      throw new Error('The front door at ' + doorUrl(location) + ' did not answer. Is it on in the tray?');
    }
    if (response.status === 401) {
      localStorage.removeItem(TOKEN_KEY);
      if (refused) throw new Error('The front door refused the token.');
      return callDoor(path, options, true);
    }
    localStorage.setItem(TOKEN_KEY, token);   // any other answer, even an error, means the door took it
    const body = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(body.error?.message ?? 'The front door answered ' + response.status + '.');
    return body;
  }

  // Asks the front door to start this entry, then follows its status until the load ends.
  async function load(e) {
    const key = loadKey(e);
    state.loads[key] = { state: 'loading' };
    render();
    try {
      await callDoor('/switchboard/load', { method: 'POST', body: JSON.stringify({ engine: e.engine, id: e.id }) });
      while (state.loads[key].state === 'loading') {
        await new Promise(resolve => setTimeout(resolve, LOAD_POLL_MS));
        const result = (await callDoor('/switchboard/status')).loads?.[key];
        if (!result) throw new Error('The front door lost track of this load. Did the tray restart?');
        state.loads[key] = result;
      }
    } catch (err) {
      if (err.cancelled) delete state.loads[key];
      else state.loads[key] = { state: 'failed', error: err.message };
    }
    await poll();
  }

  $('forget-token').addEventListener('click', () => { localStorage.removeItem(TOKEN_KEY); render(); });
  $('token-cancel').addEventListener('click', () => $('token-dialog').close('cancel'));

  async function poll() {
    try {
      const response = await fetch('status.json', { cache: 'no-store' });
      state.status = await response.json();
      // While GPU 0 is reserved only GPU 1 models can start, until the GPU choice is made by hand.
      if (!state.gpuChosen) state.filters.gpu1Only = Boolean(state.status.reserve_gpu0);
      $('offline').hidden = true;
    } catch {
      $('offline').hidden = false;
    }
    render();
  }

  async function loadCatalog() {
    try {
      const response = await fetch('catalog.json', { cache: 'no-store' });
      if (!response.ok) throw new Error(await response.text());
      const catalog = await response.json();
      state.entries = catalog.entries;
      state.families = catalog.families ?? {};
      state.benchmarks = catalog.benchmarks ?? {};
      state.columns = benchmarkColumns(state.families);
      showBenchmarks();
      $('error').hidden = true;
    } catch (err) {
      $('error').textContent = 'The model list could not be loaded: ' + err.message;
      $('error').hidden = false;
    }
    render();
  }

  render();
  loadCatalog();
  poll();
  setInterval(poll, 5000);
}

if (typeof document !== 'undefined') startPage();
