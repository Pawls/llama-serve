// The model finder's filter and sort rules, and the page that uses them. Usage: README.md § Using the model finder.
// The rules are pure exports so web/model-finder.test.mjs can run them under node; the page code at the end runs
// only in a browser.

export const ENGINES = ['router', 'strata', 'ninfer'];

export function defaultFilters() {
  return { minContext: 0, minQuant: null, vision: false, gpu1Only: false, engines: [...ENGINES],
    thinking: 'any', hideCodeOnly: false, minSpeed: 0, noRefusalsOnly: false,
    boxelRoom: 'any', boxelRoomUnmeasured: false };
}

// BoxelBuilder's gl test tier opens its OpenGL contexts on GPU 0 and needs 1.5 GB there for one lane (-n 1) and
// 2.5 GB for four (-n 4); README § Flash-Next IQ3_XXS with room on GPU 0.
export const BOXEL_ONE_MIB = 1536;
export const BOXEL_FULL_MIB = 2560;
// A figure read right after a load (the engine's start log, nvidia-smi) is an upper bound: with stock IQ3_XXS
// nvidia-smi read 1,791 MiB after load and a lane later saw 265. Until a row is measured after a long request
// (no gpu0FreeEstimate), it must clear each bar by this much.
export const ESTIMATE_MARGIN_MIB = 1024;

// What a loaded entry leaves free on GPU 0 for those lanes: full, one, none, or unknown (nobody measured it). An
// entry on GPU 1 alone never touches GPU 0. gpu0FreeMiB comes from model-catalog.json (an estimate: README says where).
export function gpu0Room(e) {
  if (e.gpus === 'gpu1') return 'full';
  if (e.gpu0FreeMiB == null) return 'unknown';
  const mib = e.gpu0FreeMiB - (e.gpu0FreeEstimate ? ESTIMATE_MARGIN_MIB : 0);
  return mib >= BOXEL_FULL_MIB ? 'full' : mib >= BOXEL_ONE_MIB ? 'one' : 'none';
}

const ROOM_RANK = { one: 1, full: 2 };

// GGUF quants, most accurate first, after three published tables that each measured many quants of one model: Strata's
// docs/QUANTS.md and the cards of ukisai's Swift-1.5-Qwen3.8-27B-GGUF and Swift-Qwen4-35B-A3B-GGUF. The order says how
// closely a file follows its own full-precision model, not which model is better.
const QUANTS = ['BF16', 'F16', 'Q8_K_XL', 'Q8_0', 'Q6_K_XL', 'Q6_K_L', 'Q6_K', 'Q6_K_S', 'Q5_K_XL', 'Q5_K_M', 'Q5_K_S', 'Q4_K_XL', 'Q4_K_L',
  'Q4_K_M', 'Q4_K_S', 'IQ4_NL', 'IQ4_XS', 'Q3_K_XL', 'IQ3_M', 'Q3_K_L', 'Q3_K_M', 'IQ3_S', 'Q3_K_S', 'IQ3_XS', 'IQ3_XXS', 'Q2_K_XL', 'IQ2_M', 'Q2_K', 'IQ2_S', 'IQ2_XS', 'Q2_0', 'IQ2_XXS', 'IQ1_M', 'IQ1_S'];

// A quant's place in that order, 0 the most accurate; null for a name not in it.
export function quantRank(quant) {
  const at = QUANTS.indexOf(quant);
  return at < 0 ? null : at;
}

// The rungs of the quant filter: each ranked quant the entries use, most accurate first.
export function quantLadder(entries) {
  const used = new Set(entries.map(e => e.quant));
  return QUANTS.filter(quant => used.has(quant));
}

// A minimum fitted to the installed quants, so the slider and the filter agree after a model is deleted: the last rung
// it keeps, the top one when it keeps none. The bottom rung, or a ladder too short for a slider, means no minimum.
export function fitQuant(ladder, minQuant) {
  const rank = quantRank(minQuant);
  if (rank === null || ladder.length < 2) return null;
  const at = Math.max(0, ladder.findLastIndex(quant => quantRank(quant) <= rank));
  return at === ladder.length - 1 ? null : ladder[at];
}

function meetsQuant(e, minQuant) {
  const rank = quantRank(e.quant);
  return rank !== null && rank <= quantRank(minQuant);
}

const THINKS = new Set(['on', 'always']);

// The first filter an entry fails, or null when it fits. The order is the order of the filter panel.
export function whyHidden(e, filters) {
  if (filters.noRefusalsOnly && !e.noRefusals) return 'noRefusals';
  if (e.context < filters.minContext) return 'context';
  if (filters.minQuant && !meetsQuant(e, filters.minQuant)) return 'quant';
  if (filters.vision && !e.vision) return 'images';
  if (filters.gpu1Only && e.gpus !== 'gpu1') return 'gpus';
  if (!filters.engines.includes(e.engine)) return 'engine';
  if (filters.thinking !== 'any' && (filters.thinking === 'thinks') !== THINKS.has(e.thinking)) return 'thinking';
  if (filters.hideCodeOnly && e.codeOnly) return 'codeOnly';
  if (filters.minSpeed && (e.speed?.code ?? 0) < filters.minSpeed) return 'speed';
  if (filters.boxelRoom !== 'any') {
    const room = gpu0Room(e);
    const fits = (ROOM_RANK[room] ?? 0) >= ROOM_RANK[filters.boxelRoom];
    if (!fits && !(room === 'unknown' && filters.boxelRoomUnmeasured)) return 'room';
  }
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

// The benchmarks that get a column: reported by at least two families (one score compares with nothing), the most reported first.
export function benchmarkColumns(families) {
  const counts = {};
  for (const row of Object.values(families ?? {})) {
    for (const bench of Object.keys(row.scores ?? {})) counts[bench] = (counts[bench] ?? 0) + 1;
  }
  return Object.keys(counts).filter(bench => counts[bench] >= 2)
    .sort((a, b) => counts[b] - counts[a] || a.localeCompare(b));
}

const BENCH_SORT = 'bench:';   // a benchmark column's key is this plus its id

// The benchmark a column key names, or null for the other columns.
export function benchOf(key) {
  return key?.startsWith(BENCH_SORT) ? key.slice(BENCH_SORT.length) : null;
}

const ENGINE_NAMES = { router: 'Router', strata: 'Strata', ninfer: 'ninfer' };
const exactBytes = bytes => bytes == null ? '' : bytes.toLocaleString('en-US') + ' bytes';

// A quant and, where someone published it, how closely that file follows the full model (families' "quants" in
// model-catalog.json).
function quantCell(e, families) {
  if (!e.quant) return { text: '–', className: 'muted', title: 'the file name does not say' };
  const figure = families?.[e.family]?.quants?.[e.quant];
  if (!figure) return { text: e.quant, title: 'no published accuracy figure for this file' };
  const agreement = figure.topToken ? 'picks the same next token ' + figure.topToken + '% of the time, ' : '';
  return { text: e.quant, href: figure.source,
    title: 'Against ' + figure.against + ': ' + agreement + 'KL divergence ' + figure.kl + ' (0 is identical). Test: ' + figure.test
      + '. Other models were tested differently, so their figures do not compare. Opens the source.' };
}

// The table's columns. `value(e, families)` is what a column sorts by (null or undefined sorts last both ways);
// `first` is the direction a first click sorts in, numbers largest first and text A to Z; `cell(e, families)` is
// what a row shows: {text, className, title, href}. The name column is drawn by the page, with its Load button.
export const COLUMNS = [
  { key: 'name', label: 'Model', value: e => e.id, first: 'asc' },
  { key: 'engine', label: 'Engine', value: e => ENGINE_NAMES[e.engine] ?? e.engine, first: 'asc',
    cell: e => ({ text: ENGINE_NAMES[e.engine] ?? String(e.engine) }) },
  { key: 'quant', label: 'Quant', value: e => quantRank(e.quant), first: 'asc',
    title: 'How far the weights are compressed, most accurate first. A link opens a published measurement of that file.',
    cell: quantCell },
  { key: 'context', label: 'Context', numeric: true, value: e => e.context, first: 'desc',
    cell: e => ({ text: e.context ? formatContext(e.context) : '–' }) },
  { key: 'images', label: 'Images', value: e => e.vision ? 1 : 0, first: 'desc',
    cell: e => ({ text: e.vision ? 'yes' : 'no', className: e.vision ? '' : 'muted' }) },
  { key: 'gpus', label: 'GPUs', value: e => e.gpus === 'gpu1' ? 'GPU 1' : 'both', first: 'asc',
    cell: e => ({ text: e.gpus === 'gpu1' ? 'GPU 1' : 'both' }) },
  { key: 'gpu0room', label: 'GPU 0 free', numeric: true, first: 'desc',
    title: 'VRAM left free on GPU 0 once the model is loaded (an estimate; the tooltip says where it came from). '
      + 'BoxelBuilder\'s gl tests need 1.5 GB for one lane, 2.5 GB for four.',
    value: e => e.gpus === 'gpu1' ? Number.MAX_SAFE_INTEGER : e.gpu0FreeMiB,
    cell: e => {
      const room = gpu0Room(e);
      if (room === 'unknown') return { text: '–', className: 'muted', title: 'not measured' };
      const text = e.gpus === 'gpu1' ? 'all' : (e.gpu0FreeEstimate ? '~' : '') + e.gpu0FreeMiB.toLocaleString('en-US') + ' MiB';
      const title = e.gpus === 'gpu1' ? 'GPU 1 only: GPU 0 is untouched' : (e.gpu0FreeNote ?? '') + (e.gpu0FreeEstimate ? ' (read after load, so the filter takes ' + ESTIMATE_MARGIN_MIB + ' MiB off)' : '');
      return { text, className: 'room-' + room, title };
    } },
  { key: 'thinking', label: 'Thinking', value: e => e.thinking == null ? null : thinkingName(e.thinking), first: 'asc',
    cell: e => ({ text: e.thinking == null ? '–' : thinkingName(e.thinking) }) },
  { key: 'speed', label: 'Code t/s', numeric: true, value: e => e.speed?.code, first: 'desc',
    cell: e => ({ text: String(e.speed?.code ?? '–') }) },
  { key: 'prose', label: 'Prose t/s', numeric: true, value: e => e.speed?.prose, first: 'desc',
    cell: e => ({ text: String(e.speed?.prose ?? '–') }) },
  // Disk counts each file once however many hardlinks name it; Frees leaves out files another entry uses.
  { key: 'disk', label: 'Disk', numeric: true, value: e => e.bytes, first: 'desc',
    title: 'On disk, each file once however many hardlinks name it',
    cell: e => ({ text: formatBytes(e.bytes), title: exactBytes(e.bytes) }) },
  { key: 'frees', label: 'Frees', numeric: true, value: e => e.freeBytes, first: 'desc',
    title: 'What removing it frees: its files no other model uses',
    cell: e => ({ text: formatBytes(e.freeBytes), className: e.freeBytes ? '' : 'muted', title: exactBytes(e.freeBytes) }) },
  { key: 'location', label: 'Location', value: e => e.location, first: 'asc',
    cell: e => ({ text: e.location ?? '–', className: 'path', title: (e.files ?? []).map(f => f.path + (f.missing ? ' (missing)'
      : '  ' + formatBytes(f.bytes) + (f.sharedWith?.length ? ', also ' + f.sharedWith.join(', ') : ''))).join('\n') }) },
];

// A benchmark's column. A score links to the publisher's page it was read from; its tooltip has the full number,
// the model and the setting.
function benchColumn(bench, benchmarks) {
  return { key: BENCH_SORT + bench, label: benchmarks?.[bench]?.name ?? bench, numeric: true, bench, first: 'desc',
    value: (e, families) => scoreOf(e, bench, families)?.value,
    cell: (e, families) => {
      const score = scoreOf(e, bench, families);
      if (!score) return { text: '–', className: 'bench muted' };
      const family = families[e.family];
      return { text: score.value.toFixed(benchmarks?.[bench]?.decimals ?? 1), className: 'bench', href: score.source ?? family.source,
        title: score.value + ' measured on ' + family.measuredOn + (score.setting ? '; ' + score.setting : '')
          + '. Opens the publisher\'s page.' };
    } };
}

// Every column the catalog supports: the fixed ones, then a benchmark column for each benchmark two families report.
export function columnList(families, benchmarks) {
  return [...COLUMNS, ...benchmarkColumns(families).map(bench => benchColumn(bench, benchmarks))];
}

function columnOf(key) {
  const bench = benchOf(key);
  return bench ? benchColumn(bench) : COLUMNS.find(c => c.key === key);
}

// `dir` is 'asc' or 'desc'; without one a column sorts the way a first click on it does. Ties go by id.
export function sortModels(entries, key, dir, families) {
  const byId = (a, b) => a.id.localeCompare(b.id);
  const column = columnOf(key);
  if (!column) return [...entries].sort(byId);
  const sign = (dir ?? column.first) === 'desc' ? -1 : 1;
  return [...entries].sort((a, b) => {
    const va = column.value(a, families), vb = column.value(b, families);
    if (va == null || vb == null) return (va == null) - (vb == null) || byId(a, b);
    const order = typeof va === 'number' && typeof vb === 'number' ? va - vb : String(va).localeCompare(String(vb));
    return sign * order || byId(a, b);
  });
}

const DIRS = new Set(['asc', 'desc']);

// The saved column state `{v, order, hidden, sort, dir}` fitted to the columns the catalog has now (`available`,
// every key but the name, in default order): the saved order first, new columns after it, gone ones dropped. A
// null sort means no sort was picked: the page then follows the default (resolveSort).
export function mergeColumnState(saved, available) {
  const known = new Set(available);
  const kept = [...new Set(saved?.order ?? [])].filter(key => known.has(key));
  const order = [...kept, ...available.filter(key => !kept.includes(key))];
  const hidden = [...new Set(saved?.hidden ?? [])].filter(key => known.has(key));
  const sort = saved?.sort === 'name' || known.has(saved?.sort) ? saved.sort : null;
  const dir = sort && DIRS.has(saved.dir) ? saved.dir : null;
  return { v: 1, order, hidden, sort, dir };
}

// `order` with `key` moved to just before `before`, or to the end when `before` is null. A key moved before itself
// stays where it is (the first column dropped on the Model header).
export function moveKey(order, key, before) {
  if (key === before) return [...order];
  const moved = order.filter(k => k !== key);
  const at = before === null ? moved.length : moved.indexOf(before);
  moved.splice(at < 0 ? moved.length : at, 0, key);
  return moved;
}

// The sort in force: the picked one, else the benchmark the most families report, else code speed.
export function resolveSort(columnState, columns) {
  const key = columnState.sort ?? columns.find(c => c.bench)?.key ?? 'speed';
  const column = columns.find(c => c.key === key) ?? columnOf(key);
  return { key, dir: columnState.dir ?? column?.first ?? 'asc' };
}

function inOrder(word, text) {
  let at = 0;
  for (const ch of text) if (ch === word[at]) at++;
  return at === word.length;
}

// True when every space-separated word of the query has its letters, in order, in one of the entry's id, model id,
// family or location, or starts a word of its description; case is ignored. "ink swft" finds inkling2-mini-swift.
// Letters in order turn up in almost any sentence, hence the stricter rule for the description.
export function fuzzyMatch(query, e) {
  const fields = [e.id, e.modelId, e.family, e.location].filter(Boolean).map(s => s.toLowerCase());
  const words = (e.description ?? '').toLowerCase().split(/[^\p{L}\p{N}]+/u).filter(Boolean);
  return query.toLowerCase().split(/\s+/).filter(Boolean)
    .every(word => fields.some(field => inOrder(word, field)) || words.some(w => w.startsWith(word)));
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

// The delete dialog lists config files of a few bytes beside model files of many GB, so it picks a unit per file.
export function formatSize(bytes) {
  if (bytes < 1024) return bytes + ' B';
  if (bytes < 1048576) return Math.round(bytes / 1024) + ' KB';
  if (bytes < 1073741824) return Math.round(bytes / 1048576) + ' MB';
  return formatBytes(bytes);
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
  if (status.front_door === null) return 'The front door is off. Tick Settings, "Front door on :8409" in the tray.';
  if (status.front_door === 'local' && !LOOPBACK_HOSTS.has(hostname)) {
    return 'The front door listens on the PC only. Tick Settings, "Share router on the network" in the tray.';
  }
  return null;
}

// Why Load cannot work for this entry, or null.
export function loadBlocker(e, status, hostname) {
  const door = doorBlocker(status, hostname);
  if (door || !status) return door;
  if (status.loadable && !status.loadable.includes(loadKey(e))) return 'The tray has no menu item for this one, so it cannot be started from here.';
  // A Strata config on GPU 1 alone (catalog gpus 'gpu1') starts under Reserve GPU 0, as in start-strata.ps1.
  if (status.reserve_gpu0 && e.gpus === 'both') return 'GPU 0 is reserved in the tray, and this model needs both cards.';
  return null;
}

// Why Delete cannot work for this entry, or null. Unlike Load it needs no GPU and no tray menu item; the front door
// refuses as well (409) while the entry is loaded or a switch runs.
export function deleteBlocker(e, status, hostname, loaded) {
  const door = doorBlocker(status, hostname);
  if (door) return door;
  if (loaded.has(e.id)) return 'It is loaded now. Stop it in the tray, then delete it.';
  return null;
}

// Why Clear cannot work on a context cache, or null: a running ninfer writes its cache when it stops, over a cleared
// one, so the front door refuses (409) while it is up in any state.
export function cacheBlocker(status, hostname) {
  const door = doorBlocker(status, hostname);
  if (door || !status) return door;
  if (status.ninfer && status.ninfer.state !== 'Stopped') return 'ninfer is running and writes its cache when it stops. Stop ninfer in the tray first.';
  return null;
}

// The catalog's unused rows by size, then path; a new array.
export function sortUnused(rows, dir) {
  const sign = dir === 'asc' ? 1 : -1;
  return [...rows].sort((a, b) => sign * (a.bytes - b.bytes) || a.path.localeCompare(b.path));
}

// The confirm button of the delete dialog; `plan` is remove-model.ps1's answer to a preview.
export function confirmLabel(plan, verb = 'Delete') {
  return plan.bytesFreed ? verb + ' ' + formatSize(plan.bytesFreed) : verb + ' (frees nothing)';
}

// One row per file the removal deletes: its size, and the other paths (hardlinks, hub snapshot links) that go with it.
export function deleteRows(plan) {
  return plan.delete.map(f => ({ path: f.path, size: formatSize(f.bytes), also: f.links.filter(link => link !== f.path) }));
}

const THINKING_NAMES = { on: 'Thinks', always: 'Always reasons', off: 'Off by default', none: 'Never' };

// The label for an entry's thinking value; one the page does not know is shown as written.
export function thinkingName(value) {
  return THINKING_NAMES[value] ?? value;
}

// ---- Changed settings (README.md § Changing a model's settings) ----
// `rows` are a catalog entry's settings: key, value (built-in; null leaves it to the engine), saved, label, type, ...
// The front door checks what is sent again; these rules fill the dialog and word the badges.

const CONTEXT_KEYS = new Set(['ctx-size', '--max-context', 'context']);
const SHORT_CONTEXT = 262144;   // agents here are set up for at least this

function valuesOf(rows, pick) {
  return Object.fromEntries(rows.map(r => [r.key, r.type === 'switch' ? Boolean(pick(r)) : pick(r) == null ? '' : String(pick(r))]));
}

// What the dialog's fields start with: text, or true/false for a switch.
export function startValues(rows) {
  return valuesOf(rows, r => r.saved ?? r.value);
}

export function builtInValues(rows) {
  return valuesOf(rows, r => r.value);
}

// A typed value in its setting's type, or undefined. K and M are binary here, as the context column shows them.
function readValue(row, text) {
  if (row.type === 'switch') return text;
  if (row.type === 'choice') return row.options.includes(text) ? text : undefined;
  if (row.type === 'ratio') return /^\d+(\.\d+)?(,\d+(\.\d+)?)+$/.test(text) ? text : undefined;
  const m = text.replace(/[,_\s]/g, '').match(CONTEXT_KEYS.has(row.key) ? /^(\d+(?:\.\d+)?)([km]?)$/i : /^(-?\d*\.?\d+)()$/);
  if (!m) return undefined;
  const number = Number(m[1]) * { '': 1, k: 1024, m: 1048576 }[m[2].toLowerCase()];
  if (row.type === 'int' && !Number.isInteger(number)) return undefined;
  return number === row.value || (number >= row.min && number <= row.max) ? number : undefined;
}

function wanted(row) {
  if (row.type === 'choice') return 'one of ' + row.options.join(', ');
  if (row.type === 'ratio') return 'numbers with commas, e.g. 0.45,0.55';
  return (row.type === 'int' ? 'a whole number' : 'a number') + ' from ' + shownValue(row.min) + ' to ' + shownValue(row.max);
}

// The settings to send for the dialog's fields (only what differs from the built-in values; an empty field is the
// built-in value) and, by key, what is wrong with the rest.
export function readSettings(rows, values) {
  const settings = {}, errors = {};
  for (const row of rows) {
    const text = typeof values[row.key] === 'string' ? values[row.key].trim() : values[row.key];
    if (text === '') continue;
    const value = readValue(row, text);
    if (value === undefined) errors[row.key] = 'Must be ' + wanted(row) + '.';
    else if (value !== row.value) settings[row.key] = value;
  }
  return { settings, errors };
}

export function shownValue(value) {
  if (value == null) return 'engine default';
  if (typeof value === 'boolean') return value ? 'on' : 'off';
  return typeof value === 'number' ? value.toLocaleString('en-US', { maximumFractionDigits: 6 }) : value;
}

export function describeSettings(rows, settings) {
  return rows.filter(r => r.key in settings).map(r => r.label + ': ' + shownValue(r.value) + ' → ' + shownValue(settings[r.key]));
}

export function savedSettings(rows) {
  return Object.fromEntries(rows.filter(r => r.saved != null).map(r => [r.key, r.saved]));
}

function sameSettings(a, b) {
  return Object.keys(a).length === Object.keys(b).length && Object.keys(a).every(key => a[key] === b[key]);
}

// The mark on a model whose settings differ from the built-in ones, or null: what it runs with while it is loaded,
// else what is saved for it. The title lists each change.
export function settingsBadge(e, status) {
  const rows = e.settings ?? [];
  const saved = savedSettings(rows);
  const engine = status?.[e.engine];
  const running = engine?.settings && loadedIds(status, [e]).has(e.id) ? engine.settings : null;
  const mark = (text, settings) => ({ text, title: 'Differs from the built-in settings:\n' + describeSettings(rows, settings).join('\n') });
  if (running && engine.once) return mark('custom, this load', running);
  if (running && !sameSettings(running, saved)) {
    return Object.keys(saved).length ? mark('custom at next load', saved)
      : { ...mark('custom', running), title: 'Loaded with settings that are no longer saved; the next load uses the built-in ones.' };
  }
  return Object.keys(saved).length ? mark('custom', saved) : null;
}

// What to know before loading with these settings.
export function settingsNotes(e, settings) {
  const key = Object.keys(settings).find(k => CONTEXT_KEYS.has(k));
  if (!key) return [];
  const notes = [];
  if (settings[key] < SHORT_CONTEXT) notes.push('Under 262,144 tokens, long agent sessions run out of context.');
  // Strata's start passes its context on every time (sync-strata-size.ps1).
  if (e.engine !== 'strata') notes.push('Loaded once, a new context is not passed on to opencode and VS Code. Saving it is.');
  return notes;
}

// ---- The page ----

const STORE_KEY = 'model-finder.filters';
const TOKEN_KEY = 'model-finder.token';   // the front door's token, asked once per browser
const LOAD_POLL_MS = 2000;
const COLUMNS_KEY = 'model-finder.columns';   // {v: 1, order, hidden, sort, dir}; see mergeColumnState
const CONTEXT_MIN_LOG = 13, CONTEXT_MAX_LOG = 20;   // the slider runs 8K to 1M on a log2 scale
const HIDDEN_REASONS = {
  noRefusals: () => 'can refuse requests',
  context: e => 'context ' + formatContext(e.context),
  quant: e => e.quant ? 'quant ' + e.quant : 'quant not known',
  images: () => 'no images',
  gpus: () => 'needs both GPUs',
  engine: e => ENGINE_NAMES[e.engine] + ' is unticked',
  thinking: e => 'thinking: ' + thinkingName(e.thinking).toLowerCase(),
  codeOnly: () => 'code-only drafter',
  room: e => gpu0Room(e) === 'unknown' ? 'GPU 0 room not measured'
    : 'leaves ' + (e.gpu0FreeMiB ?? 0).toLocaleString('en-US') + ' MiB on GPU 0',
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
  // The sort lived with the filters before the column state had its own key: a sort picked there carries over.
  // State saved before benchmarks existed has no sortChosen: its sort counts as picked unless it is the old default.
  const legacyChosen = saved?.sortChosen ?? (saved?.sort != null && saved.sort !== 'speed');
  const savedColumns = JSON.parse(localStorage.getItem(COLUMNS_KEY) || 'null') ?? (legacyChosen ? { sort: saved.sort } : null);
  const state = { filters: { ...defaultFilters(), ...(saved?.filters ?? {}) }, gpuChosen: saved?.gpuChosen ?? false,
    query: '', entries: [], families: {}, benchmarks: {}, columns: columnList({}, {}), savedColumns, view: null,
    headSignature: null, dragging: null, loaded: new Set(), status: null, loads: {}, unused: [], caches: [], unusedDir: 'desc' };
  fitColumns();

  function save() {
    localStorage.setItem(STORE_KEY, JSON.stringify({ filters: state.filters, gpuChosen: state.gpuChosen }));
  }

  // The view is the saved column state fitted to the columns the catalog has. Before the catalog arrives a saved
  // benchmark column is missing from it, so the view is saved only when the user changes it.
  function fitColumns() {
    state.view = mergeColumnState(state.savedColumns, state.columns.filter(c => c.key !== 'name').map(c => c.key));
  }

  function changeColumns(change) {
    change(state.view);
    state.savedColumns = state.view;
    localStorage.setItem(COLUMNS_KEY, JSON.stringify(state.view));
    render();
  }

  function columnByKey(key) {
    return state.columns.find(c => c.key === key);
  }

  // The name column first, then the shown columns in the chosen order.
  function visibleColumns() {
    const hidden = new Set(state.view.hidden);
    return [columnByKey('name'), ...state.view.order.filter(key => !hidden.has(key)).map(columnByKey)];
  }

  // Clicking the sorted column flips it; another column sorts the way that column starts.
  function sortBy(key) {
    const current = resolveSort(state.view, state.columns);
    const dir = current.key === key ? (current.dir === 'asc' ? 'desc' : 'asc') : columnByKey(key).first;
    changeColumns(view => { view.sort = key; view.dir = dir; });
  }

  function moveColumn(key, before) {
    changeColumns(view => { view.order = moveKey(view.order, key, before); });
  }

  function cell(tag, text, className) {
    const el = document.createElement(tag);
    if (text != null) el.textContent = text;
    if (className) el.className = className;
    return el;
  }

  const classes = (...names) => names.filter(Boolean).join(' ');

  // A data cell from its column's description of it; a benchmark score is a link to its source.
  function dataCell(column, e, sortKey) {
    const shown = column.cell(e, state.families);
    const td = cell('td', shown.href ? null : shown.text,
      classes(column.numeric && 'num', shown.className, column.key === sortKey && 'sorted'));
    if (!shown.href) {
      if (shown.title) td.title = shown.title;
      return td;
    }
    const link = cell('a', shown.text);
    link.href = shown.href;
    link.target = '_blank';
    link.rel = 'noopener';
    link.title = shown.title;
    td.append(link);
    return td;
  }

  // A header sorts on click and moves by drag: dropped on another header it goes just before that one.
  function headerCell(column, sort) {
    const sorted = column.key === sort.key;
    const th = cell('th', null, classes(column.numeric && 'num', column.bench && 'bench', sorted && 'sorted'));
    if (column.title) th.title = column.title;
    if (sorted) th.setAttribute('aria-sort', sort.dir === 'asc' ? 'ascending' : 'descending');
    const button = cell('button', column.label, 'head');
    button.type = 'button';
    if (sorted) button.append(cell('span', sort.dir === 'asc' ? ' ▲' : ' ▼', 'arrow'));
    button.addEventListener('click', () => sortBy(column.key));
    th.append(button);
    if (column.key !== 'name') {
      th.draggable = true;
      th.addEventListener('dragstart', ev => {
        state.dragging = column.key;
        ev.dataTransfer.effectAllowed = 'move';
        ev.dataTransfer.setData('text/plain', column.key);
      });
      th.addEventListener('dragend', () => { state.dragging = null; render(); });
    }
    th.addEventListener('dragover', ev => {
      if (!state.dragging || state.dragging === column.key) return;
      ev.preventDefault();
      th.classList.add('drop');
    });
    th.addEventListener('dragleave', () => th.classList.remove('drop'));
    th.addEventListener('drop', ev => {
      ev.preventDefault();
      const key = state.dragging;
      state.dragging = null;
      if (key && key !== column.key) moveColumn(key, column.key === 'name' ? state.view.order[0] : column.key);
    });
    return th;
  }

  // Headers are rebuilt only when the columns or the sort change, so a poll does not take focus off a header or
  // drop a drag in progress.
  function showHeaders(columns, sort) {
    const signature = JSON.stringify([columns.map(c => c.key + '=' + c.label), sort]);
    if (signature === state.headSignature || state.dragging) return;
    state.headSignature = signature;
    for (const head of [$('fit'), $('nofit')].map(body => body.parentElement.tHead)) {
      const tr = cell('tr');
      tr.append(...columns.map(column => headerCell(column, sort)));
      head.replaceChildren(tr);
    }
  }

  // The Columns panel: a checkbox to show each column and buttons to move it. `focusAfter` puts the focus back on
  // the control that was used, since the list is drawn again.
  function showColumnPanel(focusAfter) {
    const hidden = new Set(state.view.hidden);
    const last = state.view.order.length - 1;
    $('columns-list').replaceChildren(...state.view.order.map((key, i) => {
      const column = columnByKey(key);
      const li = cell('li');
      const label = cell('label', null, 'check');
      const box = cell('input');
      box.type = 'checkbox';
      box.checked = !hidden.has(key);
      box.dataset.focus = key + ':show';
      box.addEventListener('change', () => {
        changeColumns(view => {
          view.hidden = box.checked ? view.hidden.filter(k => k !== key) : [...view.hidden, key];
        });
        showColumnPanel(box.dataset.focus);
      });
      label.append(box, ' ' + column.label);
      const move = (text, name, to, disabled) => {
        const button = cell('button', text, 'move');
        button.type = 'button';
        button.disabled = disabled;
        button.dataset.focus = key + ':' + name;
        button.setAttribute('aria-label', 'Move ' + column.label + ' ' + name);
        button.addEventListener('click', () => {
          moveColumn(key, to);
          showColumnPanel(button.dataset.focus);
        });
        return button;
      };
      li.append(label, move('↑', 'up', state.view.order[i - 1] ?? null, i === 0),
        move('↓', 'down', state.view.order[i + 2] ?? null, i === last));
      return li;
    }));
    if (!focusAfter) return;
    const again = $('columns-list').querySelector(`[data-focus="${CSS.escape(focusAfter)}"]`);
    // A column moved to an end has that end's button disabled: the focus goes to the other one.
    const other = focusAfter.replace(/:(up|down)$/, (_, way) => ':' + (way === 'up' ? 'down' : 'up'));
    (again?.disabled ? $('columns-list').querySelector(`[data-focus="${CSS.escape(other)}"]`) : again)?.focus();
  }

  function toggleColumnPanel(open) {
    $('columns-panel').hidden = !open;
    $('columns-button').setAttribute('aria-expanded', String(open));
    if (open) showColumnPanel();
  }

  // Explains the benchmark the list is sorted by, if it is one.
  function explainSort(sort) {
    const bench = benchOf(sort.key);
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

  function settingsButton(e) {
    const button = cell('button', 'Settings…', 'load');
    button.type = 'button';
    button.title = 'Change its settings for one load, or save them';
    button.addEventListener('click', () => openSettings(e));
    return button;
  }

  // A Delete or Clear button: disabled with the blocker as its tooltip, else `title`.
  function deletionButton(label, blocker, title, onClick) {
    const button = cell('button', label, 'load delete');
    button.type = 'button';
    button.disabled = blocker !== null;
    button.title = blocker ?? title;
    button.addEventListener('click', onClick);
    return button;
  }

  function deleteButton(e) {
    const blocker = state.loads[loadKey(e)]?.state === 'loading' ? 'It is loading now.'
      : deleteBlocker(e, state.status, location.hostname, state.loaded);
    return deletionButton('Delete', blocker, 'Delete its files and its entry in every client (asks first)', () => removeEntry(e));
  }

  // A row of the unused or caches table: text cells (with their class), then the button.
  function diskRow(cells, button) {
    const tr = cell('tr');
    const action = cell('td');
    action.append(button);
    tr.append(...cells.map(([text, className]) => cell('td', text, className)), action);
    return tr;
  }

  const totalSize = rows => formatSize(rows.reduce((sum, r) => sum + r.bytes, 0));

  function renderDisk(door = doorBlocker(state.status, location.hostname)) {
    const unused = sortUnused(state.unused, state.unusedDir);
    $('unused').replaceChildren(...unused.map(u => diskRow([[formatSize(u.bytes), 'size'], [u.path + (u.folder ? '\\' : ''), 'path'],
      [u.note, 'note']], deletionButton('Delete', door, 'Delete it for good (asks first)', () => removeUnused(u)))));
    $('unused-section').hidden = unused.length === 0;
    $('unused-count').textContent = unused.length;
    // Rows can share a file (a hub blob and its link), so the catalog's own total counts each file once.
    $('unused-total').textContent = state.unusedBytes == null ? totalSize(unused) : formatSize(state.unusedBytes);
    $('unused-sort').textContent = 'Size ' + (state.unusedDir === 'asc' ? '↑' : '↓');
    $('unused-sort').parentElement.setAttribute('aria-sort', state.unusedDir === 'asc' ? 'ascending' : 'descending');

    const blocker = cacheBlocker(state.status, location.hostname);
    $('caches').replaceChildren(...state.caches.map(c => diskRow([[formatSize(c.bytes), 'size'], [c.profile], [c.path, 'path']],
      deletionButton('Clear', blocker, 'Delete this cache file (asks first)', () => clearCache(c)))));
    $('caches-section').hidden = state.caches.length === 0;
    $('caches-count').textContent = state.caches.length;
    $('caches-total').textContent = totalSize(state.caches);
  }

  function row(e, reason, columns, sortKey) {
    const tr = cell('tr');
    const name = cell('td', null, 'name');
    const title = cell('div', null, 'id');
    title.append(cell('span', e.id));
    if (e.noRefusals) title.append(cell('span', 'no refusals', 'no-refusals'));
    if (state.loaded.has(e.id)) title.append(cell('span', 'loaded', 'loaded'));
    const badge = settingsBadge(e, state.status);
    if (badge) {
      const mark = cell('span', badge.text, 'custom');
      mark.title = badge.title;
      title.append(mark);
    }
    if (!state.loaded.has(e.id)) title.append(loadButton(e));
    if (e.settings?.length) title.append(settingsButton(e));
    title.append(deleteButton(e));
    name.append(title, cell('div', e.description, 'desc'));
    if (reason) name.append(cell('div', HIDDEN_REASONS[reason](e), 'reason'));
    const attempt = state.loads[loadKey(e)];
    if (attempt?.state === 'failed' && !state.loaded.has(e.id)) name.append(cell('div', 'Could not load: ' + attempt.error, 'reason'));
    tr.append(name, ...columns.slice(1).map(column => dataCell(column, e, sortKey)));
    if (e.codeOnly) tr.classList.add('code-only');
    return tr;
  }

  // The quant ladder: one rung per installed quant beside the slider, with how many models at that quant pass every
  // other filter. The bottom rung sets no minimum, so a less accurate model added later is not hidden.
  function showLadder(matched) {
    const ladder = quantLadder(state.entries);
    const position = state.filters.minQuant ? ladder.indexOf(state.filters.minQuant) : ladder.length - 1;
    const slider = $('quant-slider');
    $('quant-filter').hidden = ladder.length < 2;
    $('quant-ladder').style.setProperty('--rungs', ladder.length);
    slider.max = Math.max(0, ladder.length - 1);
    slider.value = position;
    slider.setAttribute('aria-valuetext', state.filters.minQuant ? ladder[position] + ' or more accurate' : 'any');
    const others = filterModels(matched, { ...state.filters, minQuant: null });
    // The rungs are rebuilt only when the quants change, so a poll does not swallow a click in progress.
    if (ladder.join() !== state.ladderShown) {
      state.ladderShown = ladder.join();
      $('quant-rungs').replaceChildren(...ladder.map(rung));
    }
    [...$('quant-rungs').children].forEach((li, i) => {
      li.classList.toggle('at', i === position);
      li.classList.toggle('dropped', i > position);
      li.lastChild.textContent = others.filter(e => e.quant === ladder[i]).length;
    });
  }

  function rung(quant, i) {
    const li = cell('li');
    const button = cell('button', quant);
    button.type = 'button';
    button.tabIndex = -1;   // the slider is the keyboard's way in
    button.addEventListener('click', () => { setRung(i); $('quant-slider').focus(); });
    li.append(button, cell('span', null, 'rung-count'));
    return li;
  }

  function setRung(position) {
    const ladder = quantLadder(state.entries);
    update(f => { f.minQuant = fitQuant(ladder, ladder[position]); });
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
    $('no-refusals').checked = f.noRefusalsOnly;
    $('min-speed').value = f.minSpeed || '';
    $('boxel-room-' + f.boxelRoom).checked = true;
    $('boxel-unmeasured').checked = f.boxelRoomUnmeasured;
    $('reserved').hidden = !state.status?.reserve_gpu0;
    const door = doorBlocker(state.status, location.hostname);
    $('door').hidden = door === null;
    $('door').textContent = door ?? '';
    $('forget-token').hidden = !localStorage.getItem(TOKEN_KEY);

    const sort = resolveSort(state.view, state.columns);
    const columns = visibleColumns();
    showHeaders(columns, sort);
    explainSort(sort);

    const matched = state.entries.filter(e => fuzzyMatch(state.query, e));
    showLadder(matched);
    const sorted = list => sortModels(list, sort.key, sort.dir, state.families);
    const fitting = sorted(filterModels(matched, f));
    const rest = sorted(matched.filter(e => whyHidden(e, f) !== null));
    $('fit').replaceChildren(...fitting.map(e => row(e, null, columns, sort.key)));
    $('nofit').replaceChildren(...rest.map(e => row(e, whyHidden(e, f), columns, sort.key)));
    const searching = state.query.trim() !== '';
    $('count').textContent = fitting.length + ' of ' + state.entries.length + ' fit'
      + (searching ? ' · ' + matched.length + ' match the search' : '');
    $('empty').hidden = fitting.length > 0;
    $('empty').textContent = searching && matched.length === 0 ? 'No model matches the search.'
      : 'Nothing fits all of these. Loosen a filter, or open the list below to see what each model misses.';
    $('nofit-section').hidden = rest.length === 0;
    $('nofit-count').textContent = rest.length;
    renderDisk(door);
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
  $('quant-slider').addEventListener('input', ev => setRung(Number(ev.target.value)));
  // Firefox moves a top-to-bottom slider down on Arrow Up, Chromium up, so the page moves the thumb itself.
  $('quant-slider').addEventListener('keydown', ev => {
    const step = { ArrowUp: -1, PageUp: -1, ArrowDown: 1, PageDown: 1 }[ev.key];
    if (!step) return;
    ev.preventDefault();
    setRung(Math.min(Number(ev.target.max), Math.max(0, Number(ev.target.value) + step)));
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
  $('no-refusals').addEventListener('change', ev => update(f => { f.noRefusalsOnly = ev.target.checked; }));
  $('code-only').addEventListener('change', ev => update(f => { f.hideCodeOnly = ev.target.checked; }));
  for (const value of ['any', 'one', 'full']) {
    $('boxel-room-' + value).addEventListener('change', () => update(f => { f.boxelRoom = value; }));
  }
  $('boxel-unmeasured').addEventListener('change', ev => update(f => { f.boxelRoomUnmeasured = ev.target.checked; }));
  $('min-speed').addEventListener('input', ev => update(f => { f.minSpeed = Math.max(0, Number(ev.target.value) || 0); }));
  $('search').addEventListener('input', ev => { state.query = ev.target.value; render(); });
  $('columns-button').addEventListener('click', () => toggleColumnPanel($('columns-panel').hidden));
  $('columns-reset').addEventListener('click', () => {
    changeColumns(view => { view.order = state.columns.filter(c => c.key !== 'name').map(c => c.key); view.hidden = []; });
    showColumnPanel();
  });
  document.addEventListener('keydown', ev => {
    if (ev.key === 'Escape' && !$('columns-panel').hidden) { toggleColumnPanel(false); $('columns-button').focus(); }
  });
  // The path, not ev.target.closest: a button in the panel is redrawn by its own click, and a detached one has no parent.
  document.addEventListener('click', ev => {
    const inside = ev.composedPath().some(el => el.id === 'columns-panel' || el.id === 'columns-button');
    if (!$('columns-panel').hidden && !inside) toggleColumnPanel(false);
  });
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

  // Asks the front door to start this entry, with `settings` or its saved ones, then follows its status until the load ends.
  async function load(e, settings) {
    const key = loadKey(e);
    state.loads[key] = { state: 'loading' };
    render();
    try {
      await callDoor('/switchboard/load', { method: 'POST', body: JSON.stringify({ engine: e.engine, id: e.id, settings }) });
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

  // One setting: its label and hint, the field, and the built-in value with a reset once the field differs from it.
  function settingRow(row, values, changed) {
    const line = cell('div', null, 'setting');
    const label = cell('label', row.label);
    const id = label.htmlFor = 'setting-' + row.key;
    const field = cell(row.type === 'choice' ? 'select' : 'input');
    if (row.type === 'choice') field.append(...row.options.map(option => { const o = cell('option', option); o.value = option; return o; }));
    else if (row.type === 'switch') field.type = 'checkbox';
    else { field.type = 'text'; field.inputMode = row.type === 'ratio' ? 'text' : 'decimal'; field.autocomplete = 'off'; field.placeholder = shownValue(row.value); }
    field.id = id;
    const isSwitch = row.type === 'switch';
    const show = value => { if (isSwitch) field.checked = value; else field.value = value; };
    show(values[row.key]);
    const original = cell('span', null, 'original');
    const reset = cell('button', 'Reset', 'load');
    reset.type = 'button';
    reset.setAttribute('aria-label', 'Reset ' + row.label);
    const builtIn = builtInValues([row])[row.key];
    reset.addEventListener('click', () => { show(builtIn); values[row.key] = builtIn; changed(); field.focus(); });
    original.append(cell('span', 'built-in ' + shownValue(row.value)), reset);
    const problem = cell('p', null, 'problem');
    problem.id = id + '-problem';
    field.setAttribute('aria-describedby', problem.id);
    field.addEventListener(isSwitch || row.type === 'choice' ? 'change' : 'input', () => { values[row.key] = isSwitch ? field.checked : field.value; changed(); });
    line.append(label, field, original);
    if (row.hint) line.append(cell('p', row.hint, 'hint'));
    line.append(problem);
    line.update = (differs, error) => {
      line.classList.toggle('differs', differs);
      original.style.visibility = differs || error ? 'visible' : 'hidden';
      problem.textContent = error ?? '';
      field.setAttribute('aria-invalid', String(Boolean(error)));
    };
    return line;
  }

  // The settings dialog: loads the model once with what is shown, saves it as the model's default, or restores the
  // built-in values. It opens with the saved values, or with the running ones of a one-load change.
  function openSettings(e) {
    const dialog = $('settings-dialog');
    const rows = e.settings;
    const engine = state.status?.[e.engine];
    const once = engine?.once && state.loaded.has(e.id) ? engine.settings : null;
    const values = once ? { ...builtInValues(rows), ...startValues(rows.filter(r => r.key in once).map(r => ({ ...r, saved: once[r.key] }))) } : startValues(rows);
    const lines = new Map();
    let current;
    const update = () => {
      current = readSettings(rows, values);
      for (const row of rows) lines.get(row.key).update(row.key in current.settings, current.errors[row.key]);
      const bad = Object.keys(current.errors).length > 0;
      const door = doorBlocker(state.status, location.hostname);
      const blocker = loadBlocker(e, state.status, location.hostname) ?? (state.loads[loadKey(e)]?.state === 'loading' ? 'It is loading now.' : null);
      const saved = savedSettings(rows);
      $('settings-load').disabled = bad || blocker !== null;
      $('settings-load').title = blocker ?? '';
      $('settings-save').disabled = bad || door !== null || sameSettings(current.settings, saved);
      $('settings-restore').disabled = door !== null || (Object.keys(saved).length === 0 && !bad && Object.keys(current.settings).length === 0);
      const notes = settingsNotes(e, current.settings);
      if (blocker) notes.push(blocker);
      $('settings-notes').replaceChildren(...notes.map(note => cell('li', note)));
    };
    const fill = () => {
      for (const row of rows) lines.set(row.key, settingRow(row, values, update));
      $('settings-common').replaceChildren(...rows.filter(r => r.common).map(r => lines.get(r.key)));
      $('settings-more').replaceChildren(...rows.filter(r => !r.common).map(r => lines.get(r.key)));
      update();
    };
    const status = (text, failed = false) => {
      $('settings-status').textContent = text;
      $('settings-status').classList.toggle('failed', failed);
    };
    // Both saves close the dialog on success: the row then shows the new badge, and the notice says what applies when.
    const keep = async settings => {
      $('settings-save').disabled = $('settings-restore').disabled = $('settings-load').disabled = true;
      status('Saving…');
      try {
        const done = await callDoor('/switchboard/settings', { method: 'POST', body: JSON.stringify({ engine: e.engine, id: e.id, settings }) });
        dialog.close();
        $('notice').textContent = done.note;
        $('notice').hidden = false;
        await loadCatalog();
        await poll();
      } catch (err) {
        update();
        status(err.cancelled ? '' : err.message, !err.cancelled);
      }
    };
    $('settings-title').textContent = 'Settings of ' + e.id;
    $('settings-all').open = rows.some(r => !r.common && r.saved != null);
    $('settings-all').hidden = rows.every(r => r.common);
    status('');
    fill();
    $('settings-load').onclick = () => { dialog.close(); load(e, current.settings); };
    $('settings-save').onclick = () => keep(current.settings);
    $('settings-restore').onclick = () => {
      if (Object.keys(savedSettings(rows)).length) { keep({}); return; }
      Object.assign(values, builtInValues(rows));
      fill();
    };
    dialog.showModal();
  }

  function listItems(id, lines) {
    $(id).replaceChildren(...lines.map(line => cell('li', line)));
    $(id).closest('section').hidden = lines.length === 0;
  }

  function removeEntry(e) {
    return confirmDeletion({ title: 'Delete ' + e.id + '?', name: e.id, path: '/switchboard/remove', body: { engine: e.engine, id: e.id } });
  }

  // A row of "Not used by llama-serve"; the front door deletes it only if a fresh scan still lists it.
  function removeUnused(u) {
    const name = u.path.split('\\').pop();
    return confirmDeletion({ title: 'Delete ' + name + '?', name, path: '/switchboard/delete-unused', body: { path: u.path } });
  }

  function clearCache(c) {
    return confirmDeletion({ title: 'Clear the context cache of ' + c.profile + '?', name: 'the cache of ' + c.profile,
      path: '/switchboard/clear-cache', body: { path: c.path }, verb: 'Clear', pastVerb: 'Cleared' });
  }

  // Shows what a deletion would do (the front door's preview), then runs it when confirmed.
  async function confirmDeletion({ title, name, path, body, verb = 'Delete', pastVerb = 'Deleted' }) {
    const dialog = $('remove-dialog');
    const confirm = $('remove-confirm');
    $('remove-title').textContent = title;
    $('remove-status').textContent = 'Reading what it would delete…';
    $('remove-status').classList.remove('failed');
    for (const id of ['remove-delete', 'remove-keep', 'remove-edits', 'remove-notes']) listItems(id, []);
    confirm.hidden = true;
    confirm.onclick = null;
    dialog.showModal();
    const request = dryRun => ({ method: 'POST', body: JSON.stringify({ ...body, dryRun }) });
    const fail = err => {
      $('remove-status').textContent = err.message;
      $('remove-status').classList.add('failed');
    };
    let plan;
    try {
      plan = await callDoor(path, request(true));
    } catch (err) {
      if (err.cancelled) dialog.close();
      else fail(err);
      return;
    }
    $('remove-status').textContent = '';
    listItems('remove-delete', deleteRows(plan).map(r => r.size + '  ' + r.path + (r.also.length ? '\n    also ' + r.also.join('\n    also ') : '')));
    listItems('remove-keep', plan.keep.map(k => k.path + '\n    used by ' + k.usedBy.join(', ')));
    listItems('remove-edits', plan.edits);
    listItems('remove-notes', plan.notes);
    confirm.textContent = confirmLabel(plan, verb);
    confirm.disabled = false;
    confirm.hidden = false;
    confirm.onclick = async () => {
      confirm.disabled = true;
      confirm.textContent = verb === 'Clear' ? 'Clearing…' : 'Deleting…';
      try {
        const done = await callDoor(path, request(false));
        dialog.close();
        $('notice').textContent = pastVerb + ' ' + name + ', freed ' + formatSize(done.bytesFreed) + '.'
          + (done.notes.length ? ' ' + done.notes.join(' ') : '');
        $('notice').hidden = false;
        await loadCatalog(true);
      } catch (err) {
        confirm.hidden = true;
        fail(err);
      }
    };
  }

  $('settings-cancel').addEventListener('click', () => $('settings-dialog').close('cancel'));
  $('remove-cancel').addEventListener('click', () => $('remove-dialog').close('cancel'));
  $('unused-sort').addEventListener('click', () => {
    state.unusedDir = state.unusedDir === 'asc' ? 'desc' : 'asc';
    renderDisk();
  });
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

  // A rescan rebuilds the catalog whatever the file times say: a deletion deep in a model folder moves none of them.
  async function loadCatalog(rescan = false) {
    try {
      const response = await fetch(rescan ? 'catalog.json?rescan=1' : 'catalog.json', { cache: 'no-store' });
      if (!response.ok) throw new Error(await response.text());
      const catalog = await response.json();
      state.entries = catalog.entries;
      state.filters.minQuant = fitQuant(quantLadder(state.entries), state.filters.minQuant);
      save();
      state.families = catalog.families ?? {};
      state.benchmarks = catalog.benchmarks ?? {};
      state.unused = catalog.unused ?? [];
      state.unusedBytes = catalog.unusedBytes;
      state.caches = catalog.caches ?? [];
      state.columns = columnList(state.families, state.benchmarks);
      fitColumns();
      if (!$('columns-panel').hidden) showColumnPanel();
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
