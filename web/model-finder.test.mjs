// Run with: node --test web/model-finder.test.mjs   (test-model-finder.ps1 runs it too)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as finder from './model-finder.js';

const { filterModels, sortModels, defaultFilters, whyHidden, parseContext, formatContext, formatBytes, loadedIds,
  thinkingName, scoreOf, benchmarkColumns, benchOf,
  startValues, readSettings, describeSettings, settingsBadge, settingsNotes } = finder;

const entries = [
  { id: 'big-vision', engine: 'router', context: 262144, vision: true, gpus: 'both', thinking: 'on', speed: { code: 57, prose: 50 } },
  { id: 'short-vision', engine: 'router', context: 65536, vision: true, gpus: 'both', thinking: 'off', speed: { code: 36, prose: 36 } },
  { id: 'single-text', engine: 'router', context: 131072, vision: false, gpus: 'gpu1', thinking: 'on', speed: { code: 39, prose: 30 } },
  { id: 'coder-dflash', engine: 'router', context: 262144, vision: false, gpus: 'both', thinking: 'none', codeOnly: true, speed: { code: 190, prose: 56 } },
  { id: 'strata-big', engine: 'strata', context: 262144, vision: true, gpus: 'both', thinking: 'on', speed: { code: 126, prose: 94 } },
  { id: 'ninfer-untimed', engine: 'ninfer', context: 786432, vision: true, gpus: 'both', thinking: 'on' },
];
const ids = list => list.map(e => e.id);
const filters = overrides => ({ ...defaultFilters(), ...overrides });

test('32K shows every entry', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ minContext: 32768 }))), ids(entries));
});

test('an entry shows when its context equals the value, and drops one token above', () => {
  assert.ok(ids(filterModels(entries, filters({ minContext: 131072 }))).includes('single-text'));
  assert.ok(!ids(filterModels(entries, filters({ minContext: 131073 }))).includes('single-text'));
});

test('262K drops the short ones', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ minContext: 262144 }))),
    ['big-vision', 'coder-dflash', 'strata-big', 'ninfer-untimed']);
});

test('images required keeps only vision entries', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ vision: true }))),
    ['big-vision', 'short-vision', 'strata-big', 'ninfer-untimed']);
});

test('GPU 1 only keeps the single-card entries', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ gpu1Only: true }))), ['single-text']);
});

test('engine filter', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ engines: ['strata', 'ninfer'] }))), ['strata-big', 'ninfer-untimed']);
});

test('thinking filter: thinks by default, and answers without thinking', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ thinking: 'thinks' }))),
    ['big-vision', 'single-text', 'strata-big', 'ninfer-untimed']);
  assert.deepEqual(ids(filterModels(entries, filters({ thinking: 'direct' }))), ['short-vision', 'coder-dflash']);
});

test('hide code-only drafter lanes', () => {
  assert.ok(!ids(filterModels(entries, filters({ hideCodeOnly: true }))).includes('coder-dflash'));
});

test('a minimum speed hides slower and unmeasured entries; zero hides none', () => {
  assert.deepEqual(ids(filterModels(entries, filters({ minSpeed: 100 }))), ['coder-dflash', 'strata-big']);
  assert.equal(filterModels(entries, filters({ minSpeed: 0 })).length, entries.length);
});

test('sort by code speed, fastest first, unmeasured last', () => {
  assert.deepEqual(ids(sortModels(entries, 'speed')),
    ['coder-dflash', 'strata-big', 'big-vision', 'single-text', 'short-vision', 'ninfer-untimed']);
});

test('sort by context, largest first, ties in id order', () => {
  assert.deepEqual(ids(sortModels(entries, 'context')),
    ['ninfer-untimed', 'big-vision', 'coder-dflash', 'strata-big', 'single-text', 'short-vision']);
});

test('sort by name', () => {
  assert.deepEqual(ids(sortModels(entries, 'name')),
    ['big-vision', 'coder-dflash', 'ninfer-untimed', 'short-vision', 'single-text', 'strata-big']);
});

test('sort by code speed ascending: slowest first, unmeasured still last', () => {
  assert.deepEqual(ids(sortModels(entries, 'speed', 'asc')),
    ['short-vision', 'single-text', 'big-vision', 'strata-big', 'coder-dflash', 'ninfer-untimed']);
});

test('sort by name descending', () => {
  assert.deepEqual(ids(sortModels(entries, 'name', 'desc')),
    ['strata-big', 'single-text', 'short-vision', 'ninfer-untimed', 'coder-dflash', 'big-vision']);
});

test('a text column starts A to Z: engine by its shown name, ties in id order', () => {
  assert.deepEqual(ids(sortModels(entries, 'engine')),
    ['ninfer-untimed', 'big-vision', 'coder-dflash', 'short-vision', 'single-text', 'strata-big']);
});

test('images starts with the models that read them', () => {
  assert.deepEqual(ids(sortModels(entries, 'images')),
    ['big-vision', 'ninfer-untimed', 'short-vision', 'strata-big', 'coder-dflash', 'single-text']);
});

test('a missing location sorts last in both directions', () => {
  const placed = [{ id: 'a', location: 'F:\\b' }, { id: 'b' }, { id: 'c', location: 'F:\\a' }];
  assert.deepEqual(ids(sortModels(placed, 'location')), ['c', 'a', 'b']);
  assert.deepEqual(ids(sortModels(placed, 'location', 'desc')), ['a', 'c', 'b']);
});

test('sorting does not reorder the input', () => {
  const before = ids(entries);
  sortModels(entries, 'speed');
  assert.deepEqual(ids(entries), before);
});

test('whyHidden names the first filter an entry fails, or null', () => {
  assert.equal(whyHidden(entries[1], filters({ minContext: 131072 })), 'context');
  assert.equal(whyHidden(entries[2], filters({ vision: true })), 'images');
  assert.equal(whyHidden(entries[0], filters({ gpu1Only: true })), 'gpus');
  assert.equal(whyHidden(entries[0], filters()), null);
});

// The docs say both "262k" and "256K" for 262144, so a typed K is read as 1000: the threshold then never drops a
// model whose context someone wrote either way.
test('parseContext reads what people type, K and M as decimal thresholds', () => {
  assert.equal(parseContext('32k'), 32000);
  assert.equal(parseContext('262K'), 262000);
  assert.equal(parseContext('256K'), 256000);
  assert.equal(parseContext('1M'), 1000000);
  assert.equal(parseContext(' 131072 '), 131072);
  assert.equal(parseContext('1.5m'), 1500000);
  assert.equal(parseContext('32,768'), 32768);
  assert.equal(parseContext('abc'), null);
  assert.equal(parseContext(''), null);
});

test('formatContext writes tokens in binary K and M, as the tray menu does', () => {
  assert.equal(formatContext(32768), '32K');
  assert.equal(formatContext(262144), '256K');
  assert.equal(formatContext(8192), '8K');
  assert.equal(formatContext(65536), '64K');
  assert.equal(formatContext(368640), '360K');
  assert.equal(formatContext(1048576), '1M');
  assert.equal(formatContext(786432), '768K');
  assert.equal(formatContext(188416), '184K');
});

test('formatBytes writes GB with one decimal in binary units, as Explorer does', () => {
  assert.equal(formatBytes(18982458624), '17.7 GB');   // qwen3_8_27b.ninfer: 18,982,458,624 bytes
  assert.equal(formatBytes(1610612736), '1.5 GB');
  assert.equal(formatBytes(1073741824), '1.0 GB');
  assert.equal(formatBytes(0), '0.0 GB');
  assert.equal(formatBytes(undefined), '–');
});

const running = [
  { id: 'qwen3.8-27b', engine: 'router', modelId: 'qwen3.8-27b' },
  { id: 'swift-iq3_s', engine: 'strata', modelId: 'swift-1.5-iq3_s' },
  { id: 'sq-20', engine: 'strata', modelId: 'inkling-sq' },
  { id: 'sq-20-gpu1', engine: 'strata', modelId: 'inkling-sq' },
  { id: 'inkling2-mini', engine: 'ninfer', modelId: 'inkling-2-mini' },
];

test('loadedIds: the router model only once loaded, Strata when Loaded, ninfer when Ready', () => {
  const ids = loadedIds({
    router: { state: 'Loaded', model: 'qwen3.8-27b', model_status: 'loaded' },
    strata: { state: 'Unloaded', model: 'swift-1.5-iq3_s' },
    ninfer: { state: 'Ready', model: 'inkling-2-mini' },
  }, running);
  assert.deepEqual([...ids].sort(), ['inkling2-mini', 'qwen3.8-27b']);
  const loading = loadedIds({ router: { model: 'qwen3.8-27b', model_status: 'loading' },
    strata: { state: 'Loaded', model: 'swift-1.5-iq3_s' }, ninfer: { state: 'Stopped' } }, running);
  assert.deepEqual([...loading], ['swift-iq3_s']);
  assert.equal(loadedIds(null, running).size, 0);
});

test('loadedIds: a Strata size the tray started marks only that size, not every size with its model id', () => {
  const status = size => ({ strata: { state: 'Loaded', model: 'inkling-sq', size } });
  assert.deepEqual([...loadedIds(status('sq-20'), running)], ['sq-20']);
  assert.deepEqual([...loadedIds(status(null), running)], ['sq-20', 'sq-20-gpu1']);
});

test('thinkingName: a value the page has no name for is shown as it is', () => {
  assert.equal(thinkingName('on'), 'Thinks');
  assert.equal(thinkingName('budgeted'), 'budgeted');
});

// ---- Benchmark scores ----

const families = {
  alpha: { scores: { swe: { value: 70.1 }, gpqa: { value: 80 } } },
  beta: { scores: { swe: { value: 75 }, gpqa: { value: 80 }, rare: { value: 9 } } },
  gamma: { scores: { swe: { value: 70.1 } } },
  delta: { scores: { gpqa: { value: 0 } } },
};
const scored = [
  { id: 'zeta', family: 'alpha' },
  { id: 'alpha-lane', family: 'alpha' },
  { id: 'beta-one', family: 'beta' },
  { id: 'gamma-one', family: 'gamma' },
  { id: 'finetune', family: 'no-such-family' },
  { id: 'delta-one', family: 'delta' },
];

test('sort by a benchmark: highest first, ties in name order, missing scores last in name order', () => {
  assert.deepEqual(ids(sortModels(scored, 'bench:swe', undefined, families)),
    ['beta-one', 'alpha-lane', 'gamma-one', 'zeta', 'delta-one', 'finetune']);
});

test('sort by a benchmark ascending: lowest first, missing scores still last', () => {
  assert.deepEqual(ids(sortModels(scored, 'bench:swe', 'asc', families)),
    ['alpha-lane', 'gamma-one', 'zeta', 'beta-one', 'delta-one', 'finetune']);
});

test('sort by a benchmark: a score of 0 is a score, not a missing one', () => {
  assert.deepEqual(ids(sortModels(scored, 'bench:gpqa', undefined, families)),
    ['alpha-lane', 'beta-one', 'zeta', 'delta-one', 'finetune', 'gamma-one']);
});

test('sort by a benchmark nobody reports, or with no family table, is name order', () => {
  const byName = ['alpha-lane', 'beta-one', 'delta-one', 'finetune', 'gamma-one', 'zeta'];
  assert.deepEqual(ids(sortModels(scored, 'bench:nope', undefined, families)), byName);
  assert.deepEqual(ids(sortModels(scored, 'bench:swe')), byName);
});

test('benchOf: the benchmark a sort key names, or null for the other sorts', () => {
  assert.equal(benchOf('bench:swe'), 'swe');
  assert.equal(benchOf('bench:swe-bench-pro'), 'swe-bench-pro');
  assert.equal(benchOf('speed'), null);
  assert.equal(benchOf('name'), null);
  assert.equal(benchOf(undefined), null);
});

test('scoreOf reads the family score an entry shares with its lanes', () => {
  assert.equal(scoreOf(scored[0], 'swe', families).value, 70.1);
  assert.equal(scoreOf(scored[4], 'swe', families), undefined);
  assert.equal(scoreOf(scored[3], 'gpqa', families), undefined);
});

test('benchmarkColumns: a column needs two families; the most reported comes first, ties by id', () => {
  const table = structuredClone(families);
  assert.deepEqual(benchmarkColumns(table), ['gpqa', 'swe']);
  table.gamma.scores.extra = { value: 1 };
  assert.deepEqual(benchmarkColumns(table), ['gpqa', 'swe']);
  table.alpha.scores.extra = { value: 1 };
  assert.deepEqual(benchmarkColumns(table), ['gpqa', 'swe', 'extra']);
  table.delta.scores.swe = { value: 1 };
  assert.deepEqual(benchmarkColumns(table), ['swe', 'gpqa', 'extra']);
  assert.deepEqual(benchmarkColumns({}), []);
});

test('a benchmark cell links to the page its score was read from, and shows as many decimals as the benchmark asks for', () => {
  const table = {
    a: { source: 'https://a.example', measuredOn: 'A', scores: { elo: { value: 1547 }, pct: { value: 42 } } },
    b: { source: 'https://b.example', measuredOn: 'B', scores: { elo: { value: 1391, source: 'https://other.example' }, pct: { value: 5.6 } } },
  };
  const cell = (bench, family) => finder.columnList(table, { elo: { name: 'Elo', decimals: 0 }, pct: { name: 'Percent' } })
    .find(c => c.bench === bench).cell({ family }, table);
  assert.deepEqual([cell('elo', 'a').text, cell('elo', 'a').href], ['1547', 'https://a.example']);
  assert.deepEqual([cell('elo', 'b').text, cell('elo', 'b').href], ['1391', 'https://other.example']);
  assert.equal(cell('pct', 'a').text, '42.0');
});

// The shipped table (model-catalog.json): the rules the page and the plan rely on.
const shipped = JSON.parse(readFileSync(new URL('../model-catalog.json', import.meta.url), 'utf8'));

test('model-catalog.json: every scored family names its source page and the model measured, every score a described benchmark', () => {
  const entryFamilies = new Set(Object.values(shipped.entries).map(e => e.family));
  assert.ok(Object.keys(shipped.families).length > 0, 'no families');
  for (const [family, row] of Object.entries(shipped.families)) {
    assert.ok(entryFamilies.has(family), family + ' is no entry\'s family');
    assert.match(row.source, /^https:\/\/\S+$/, family + ': source');
    assert.ok(row.measuredOn, family + ': measuredOn');
    assert.ok(Object.keys(row.scores).length > 0, family + ': no scores');
    for (const [bench, score] of Object.entries(row.scores)) {
      const where = family + ' / ' + bench;
      assert.ok(shipped.benchmarks[bench], where + ': benchmark not described');
      assert.equal(typeof score.value, 'number', where + ': value');
      if (score.source) assert.match(score.source, /^https:\/\/\S+$/, where + ': source');
    }
  }
});

test('model-catalog.json: every benchmark with a column says what it tests and what higher means', () => {
  const columns = benchmarkColumns(shipped.families);
  assert.ok(columns.length > 0, 'no benchmark has two families');
  assert.deepEqual(Object.keys(shipped.benchmarks).sort(), [...columns].sort(), 'a described benchmark has no column');
  for (const bench of columns) {
    const b = shipped.benchmarks[bench];
    assert.ok(b.name && b.name.length <= 24, bench + ': name');
    assert.ok(b.tests && b.higher, bench + ': tests and higher');
  }
});

// ---- Loading a model through the front door ----

const { loadKey, loadBlocker, doorUrl } = finder;

test('a load is keyed by engine and catalog id, the pair the front door reports it under', () => {
  assert.equal(loadKey({ engine: 'strata', id: 'swift-iq3_s' }), 'strata/swift-iq3_s');
  assert.equal(loadKey({ engine: 'router', id: 'qwen3.8-27b' }), 'router/qwen3.8-27b');
});

test('the front door is port 8409 on the host the page came from', () => {
  assert.equal(doorUrl({ protocol: 'http:', hostname: '100.112.21.82' }), 'http://100.112.21.82:8409');
  assert.equal(doorUrl({ protocol: 'http:', hostname: '[fd7a::1]' }), 'http://[fd7a::1]:8409');
});

test('Load is blocked while the front door is off, and not when the tray predates the field', () => {
  const entry = { engine: 'router', id: 'x', gpus: 'gpu1' };
  assert.match(loadBlocker(entry, { front_door: null }, '192.168.1.5'), /front door/i);
  assert.equal(loadBlocker(entry, {}, '192.168.1.5'), null);
  assert.equal(loadBlocker(entry, null, '192.168.1.5'), null);
});

test('a front door bound to this PC only is usable from this PC and blocked from another machine', () => {
  const entry = { engine: 'router', id: 'x', gpus: 'gpu1' };
  assert.match(loadBlocker(entry, { front_door: 'local' }, '192.168.1.5'), /share/i);
  for (const host of ['localhost', '127.0.0.1', '[::1]']) assert.equal(loadBlocker(entry, { front_door: 'local' }, host), null, host);
  assert.equal(loadBlocker(entry, { front_door: 'network' }, '192.168.1.5'), null);
});

test('with GPU 0 reserved, only a one-card entry can load', () => {
  const status = { front_door: 'network', reserve_gpu0: true };
  assert.match(loadBlocker({ engine: 'strata', id: 'x', gpus: 'both' }, status, 'pc'), /GPU 0/);
  assert.equal(loadBlocker({ engine: 'router', id: 'y', gpus: 'gpu1' }, status, 'pc'), null);
});

test('an entry the tray has no target for is blocked, and a tray that does not list them blocks nothing', () => {
  const orphan = { engine: 'strata', id: 'inkling-2-mini-sq-20-gpu1', gpus: 'gpu1' };
  const listed = { front_door: 'network', loadable: ['strata/inkling-2-mini-sq-20', 'router/qwen3.8-27b'] };
  assert.match(loadBlocker(orphan, listed, 'pc'), /menu/i);
  assert.equal(loadBlocker({ engine: 'router', id: 'qwen3.8-27b', gpus: 'both' }, listed, 'pc'), null);
  assert.equal(loadBlocker(orphan, { front_door: 'network' }, 'pc'), null);
});

test('with GPU 0 reserved a Strata size on GPU 1 alone can load, and a two-GPU one cannot', () => {
  const status = { front_door: 'network', reserve_gpu0: true };
  assert.equal(loadBlocker({ engine: 'strata', id: 'qwen4-35b-a3b-ud-q4_k_xl', gpus: 'gpu1' }, status, 'pc'), null);
  assert.match(loadBlocker({ engine: 'strata', id: 'qwen4-35b-a3b-custom-ud-q8-k-xl', gpus: 'both' }, status, 'pc'), /GPU 0/);
});

// ---- Columns and search ----

const { columnList, mergeColumnState, resolveSort, fuzzyMatch } = finder;

test('columnList: the name first, the fixed columns in their old order, then one column per benchmark', () => {
  const keys = columnList(families, { gpqa: { name: 'GPQA Diamond' } }).map(c => c.key);
  assert.deepEqual(keys, ['name', 'engine', 'quant', 'context', 'images', 'gpus', 'gpu0room', 'thinking', 'speed', 'prose', 'disk', 'frees',
    'location', 'bench:gpqa', 'bench:swe']);
  const gpqa = columnList(families, { gpqa: { name: 'GPQA Diamond' } }).find(c => c.key === 'bench:gpqa');
  assert.equal(gpqa.label, 'GPQA Diamond');
  assert.equal(columnList(families, {}).find(c => c.key === 'bench:swe').label, 'swe');
});

test('every column draws a cell for an entry that lacks every optional field', () => {
  for (const column of columnList(families, {}).filter(c => c.cell)) {
    assert.equal(typeof column.cell({ id: 'bare', engine: 'router', family: 'none' }, families).text, 'string', column.key);
  }
});

test('mergeColumnState keeps the saved order, appends new columns, and drops gone ones', () => {
  const available = ['engine', 'context', 'disk', 'bench:swe'];
  const merged = mergeColumnState({ v: 1, order: ['disk', 'gone', 'engine'], hidden: ['gone', 'context'],
    sort: 'bench:gone', dir: 'asc' }, available);
  assert.deepEqual(merged, { v: 1, order: ['disk', 'engine', 'context', 'bench:swe'], hidden: ['context'],
    sort: null, dir: null });
});

test('moveKey inserts a column before another, at the end for null, and leaves a column dropped on itself in place', () => {
  const { moveKey } = finder;
  assert.deepEqual(moveKey(['a', 'b', 'c'], 'c', 'a'), ['c', 'a', 'b']);
  assert.deepEqual(moveKey(['a', 'b', 'c'], 'a', null), ['b', 'c', 'a']);
  // Dropped on the Model header, the first column moves before the first column: itself.
  assert.deepEqual(moveKey(['a', 'b', 'c'], 'a', 'a'), ['a', 'b', 'c']);
});

test('mergeColumnState with nothing saved shows every column in the default order and follows the default sort', () => {
  assert.deepEqual(mergeColumnState(null, ['engine', 'context']),
    { v: 1, order: ['engine', 'context'], hidden: [], sort: null, dir: null });
});

test('mergeColumnState keeps a saved name or column sort, and drops a direction it does not know', () => {
  assert.equal(mergeColumnState({ sort: 'name', dir: 'desc' }, ['engine']).dir, 'desc');
  assert.equal(mergeColumnState({ sort: 'name' }, ['engine']).sort, 'name');
  assert.deepEqual(mergeColumnState({ sort: 'engine', dir: 'sideways' }, ['engine']),
    { v: 1, order: ['engine'], hidden: [], sort: 'engine', dir: null });
});

test('resolveSort: no sort picked means the first benchmark column descending, else speed; a picked one keeps its own start', () => {
  const columns = columnList(families, {});
  assert.deepEqual(resolveSort({ sort: null, dir: null }, columns), { key: 'bench:gpqa', dir: 'desc' });
  assert.deepEqual(resolveSort({ sort: null, dir: null }, columnList({}, {})), { key: 'speed', dir: 'desc' });
  assert.deepEqual(resolveSort({ sort: 'name', dir: null }, columns), { key: 'name', dir: 'asc' });
  assert.deepEqual(resolveSort({ sort: 'context', dir: 'asc' }, columns), { key: 'context', dir: 'asc' });
});

const qwen4 = { id: 'qwen4-35b-a3b-ud-q4_k_xl', modelId: 'qwen4-35b-a3b-ud-q4_k_xl', engine: 'strata',
  description: 'Qwen4 35B MoE', family: 'qwen4-35b-a3b', location: 'F:\\AI\\Strata-data\\models\\qwen4-35b-a3b' };
const swift = { id: 'inkling2-mini-swift', modelId: 'inkling-2-mini-swift', engine: 'ninfer',
  description: 'Fine-tune that thinks less', family: 'inkling-2-mini', location: 'F:\\AI\\ninfer-3090\\models\\x' };

test('fuzzyMatch: every word is a letter-order match within one of the fields, case ignored', () => {
  assert.ok(fuzzyMatch('q4 qwen', qwen4));
  assert.ok(fuzzyMatch('ink swft', swift));
  assert.ok(fuzzyMatch('INK', swift));
  assert.ok(!fuzzyMatch('ink swft', qwen4));
  assert.ok(!fuzzyMatch('zzz', qwen4));
  assert.ok(!fuzzyMatch('zzz', swift));
});

test('fuzzyMatch: an empty query matches everything, and an entry without the optional fields does not throw', () => {
  assert.ok(fuzzyMatch('', qwen4));
  assert.ok(fuzzyMatch('   ', { id: 'bare' }));
  assert.ok(fuzzyMatch('bre', { id: 'bare' }));
});

// Letters in order turn up in almost any sentence, so a description matches only where one of its words starts
// with the query word: "ink" is not found in "thinks".
test('fuzzyMatch: a description matches by word start, not letters in order', () => {
  const swiftLane = { id: 'swift-iq3_s', description: 'Thinks less than the base model' };
  assert.ok(!fuzzyMatch('ink swft', swiftLane));
  assert.ok(fuzzyMatch('less swft', swiftLane));
  assert.ok(fuzzyMatch('BASE', swiftLane));
});

test('fuzzyMatch searches the model id, family and location too', () => {
  assert.ok(fuzzyMatch('strata-data', qwen4));
  assert.ok(fuzzyMatch('2-mini-swift', swift));
});

test('the page-wide notice is about the front door only, so a tray that lists loadable entries does not trip it', () => {
  const { doorBlocker } = finder;
  assert.equal(doorBlocker({ front_door: 'network', loadable: ['router/x'], reserve_gpu0: true }, 'pc'), null);
  assert.match(doorBlocker({ front_door: null }, 'pc'), /front door/i);
  assert.match(doorBlocker({ front_door: 'local' }, '192.168.1.5'), /share/i);
  assert.equal(doorBlocker(null, 'pc'), null);
});

// ---- Deleting a model through the front door ----

const { deleteBlocker, formatSize, confirmLabel, deleteRows } = finder;

test('Delete is blocked while the entry is loaded, and like Load while the front door cannot be reached', () => {
  const entry = { engine: 'router', id: 'x', gpus: 'both' };
  assert.match(deleteBlocker(entry, { front_door: 'network' }, 'pc', new Set(['x'])), /loaded/i);
  assert.equal(deleteBlocker(entry, { front_door: 'network' }, 'pc', new Set(['y'])), null);
  assert.match(deleteBlocker(entry, { front_door: null }, 'pc', new Set()), /front door/i);
  assert.match(deleteBlocker(entry, { front_door: 'local' }, '192.168.1.5', new Set()), /share/i);
});

test('Delete is not blocked by Reserve GPU 0 or a missing menu item: removing needs no GPU', () => {
  const status = { front_door: 'network', reserve_gpu0: true, loadable: [] };
  assert.equal(deleteBlocker({ engine: 'strata', id: 'big', gpus: 'both' }, status, 'pc', new Set()), null);
});

test('dialog sizes pick a unit a person reads at a glance', () => {
  assert.equal(formatSize(0), '0 B');
  assert.equal(formatSize(512), '512 B');
  assert.equal(formatSize(20480), '20 KB');
  assert.equal(formatSize(5 * 1048576), '5 MB');
  assert.equal(formatSize(18897856102), '17.6 GB');
});

test('the confirm button names what the deletion frees', () => {
  assert.equal(confirmLabel({ bytesFreed: 18897856102 }), 'Delete 17.6 GB');
  assert.equal(confirmLabel({ bytesFreed: 0 }), 'Delete (frees nothing)');
});

test('each file to delete shows its size and the other paths that name it', () => {
  const plan = { delete: [
    { path: 'F:/m/a.gguf', bytes: 1073741824, links: ['F:/hub/blobs/x', 'F:/m/a.gguf', 'F:/hub/snapshots/r/a.gguf'] },
    { path: 'F:/s/run-a.bat', bytes: 20, links: ['F:/s/run-a.bat'] },
  ] };
  assert.deepEqual(deleteRows(plan), [
    { path: 'F:/m/a.gguf', size: '1.0 GB', also: ['F:/hub/blobs/x', 'F:/hub/snapshots/r/a.gguf'] },
    { path: 'F:/s/run-a.bat', size: '20 B', also: [] },
  ]);
});

// ---- Files no model uses and context caches ----

const { sortUnused, cacheBlocker } = finder;

test('unused rows sort by size, largest first by default, then by path', () => {
  const rows = [{ path: 'F:/b', bytes: 5 }, { path: 'F:/a', bytes: 900 }, { path: 'F:/c', bytes: 5 }];
  assert.deepEqual(sortUnused(rows, 'desc').map(r => r.path), ['F:/a', 'F:/b', 'F:/c']);
  assert.deepEqual(sortUnused(rows, 'asc').map(r => r.path), ['F:/b', 'F:/c', 'F:/a']);
  assert.deepEqual(rows.map(r => r.path), ['F:/b', 'F:/a', 'F:/c'], 'the catalog list itself is not reordered');
});

test('the confirm button takes the dialog verb', () => {
  assert.equal(confirmLabel({ bytesFreed: 22011707392 }, 'Clear'), 'Clear 20.5 GB');
});

test('Clear is blocked while ninfer is up in any state, and like Delete while the front door cannot be reached', () => {
  assert.equal(cacheBlocker({ front_door: 'network', ninfer: { state: 'Stopped' } }, 'pc'), null);
  assert.match(cacheBlocker({ front_door: 'network', ninfer: { state: 'Ready' } }, 'pc'), /ninfer/);
  assert.match(cacheBlocker({ front_door: 'network', ninfer: { state: 'Starting' } }, 'pc'), /ninfer/);
  assert.match(cacheBlocker({ front_door: null, ninfer: { state: 'Stopped' } }, 'pc'), /front door/i);
  assert.equal(cacheBlocker(null, 'pc'), null);
});

test('"no refusals only" keeps the tagged entries and says why the others are hidden', () => {
  const list = [...entries, { ...entries[0], id: 'no-refusals', noRefusals: true }];
  assert.deepEqual(ids(filterModels(list, filters({ noRefusalsOnly: true }))), ['no-refusals']);
  assert.equal(whyHidden(entries[0], filters({ noRefusalsOnly: true })), 'noRefusals');
  assert.equal(whyHidden(entries[0], defaultFilters()), null);
});

// ---- Room for BoxelBuilder's gl tier on GPU 0 ----
// Source figures: README § Flash-Next IQ3_XXS with room on GPU 0 (a lane needs 1.5 GB at -n 1, 2.5 GB at -n 4).

const { BOXEL_ONE_MIB, BOXEL_FULL_MIB, ESTIMATE_MARGIN_MIB, gpu0Room } = finder;
const roomEntries = [
  { id: 'roomy', engine: 'strata', context: 262144, gpus: 'both', gpu0FreeMiB: 4556 },
  { id: 'edge-full', engine: 'strata', context: 262144, gpus: 'both', gpu0FreeMiB: 2560 },
  { id: 'one-lane', engine: 'strata', context: 262144, gpus: 'both', gpu0FreeMiB: 1557 },
  { id: 'edge-one', engine: 'strata', context: 262144, gpus: 'both', gpu0FreeMiB: 1536 },
  { id: 'tight', engine: 'strata', context: 262144, gpus: 'both', gpu0FreeMiB: 636 },
  { id: 'single-card', engine: 'router', context: 262144, gpus: 'gpu1' },
  { id: 'unmeasured', engine: 'router', context: 262144, gpus: 'both' },
];

test('gpu0Room: thresholds are 1.5 and 2.5 GB, a one-card entry never touches GPU 0, no figure is unknown', () => {
  assert.equal(BOXEL_ONE_MIB, 1536);
  assert.equal(BOXEL_FULL_MIB, 2560);
  const room = id => gpu0Room(roomEntries.find(e => e.id === id));
  assert.deepEqual(['roomy', 'edge-full', 'one-lane', 'edge-one', 'tight', 'single-card', 'unmeasured'].map(room),
    ['full', 'full', 'one', 'one', 'none', 'full', 'unknown']);
});

test('gpu0Room: a start-log estimate must clear each bar by the margin; a measured figure need not', () => {
  assert.equal(ESTIMATE_MARGIN_MIB, 1024);
  const room = (mib, estimate) => gpu0Room({ gpus: 'both', gpu0FreeMiB: mib, gpu0FreeEstimate: estimate });
  assert.equal(room(1557, true), 'none');            // 1,557 - 1,024 is under 1,536
  assert.equal(room(1557, false), 'one');
  assert.equal(room(2560 + 1024, true), 'full');
  assert.equal(room(2560 + 1023, true), 'one');
  assert.equal(room(1536 + 1023, true), 'none');
});

test('the room filter: "one" keeps entries with room for a lane, "full" for four; unmeasured hide until asked for', () => {
  assert.deepEqual(ids(filterModels(roomEntries, filters({ boxelRoom: 'any' }))), ids(roomEntries));
  assert.deepEqual(ids(filterModels(roomEntries, filters({ boxelRoom: 'one' }))),
    ['roomy', 'edge-full', 'one-lane', 'edge-one', 'single-card']);
  assert.deepEqual(ids(filterModels(roomEntries, filters({ boxelRoom: 'full' }))),
    ['roomy', 'edge-full', 'single-card']);
  assert.deepEqual(ids(filterModels(roomEntries, filters({ boxelRoom: 'one', boxelRoomUnmeasured: true }))),
    ['roomy', 'edge-full', 'one-lane', 'edge-one', 'single-card', 'unmeasured']);
  assert.equal(whyHidden(roomEntries[4], filters({ boxelRoom: 'one' })), 'room');
});

test('the gpu0room column sorts most room first; unmeasured last; one-card entries first', () => {
  const column = finder.columnList({}, {}).find(c => c.key === 'gpu0room');
  assert.ok(column);
  assert.deepEqual(ids(sortModels(roomEntries, 'gpu0room')),
    ['single-card', 'roomy', 'edge-full', 'one-lane', 'edge-one', 'tight', 'unmeasured']);
  assert.match(column.cell(roomEntries[0]).text, /4,?556/);
  assert.equal(column.cell(roomEntries[5]).text, 'all');
  assert.equal(column.cell(roomEntries[6]).text, '–');
});

// ---- Quant accuracy ----
// The order of Q6_K_XL, Q5_K_XL, Q4_K_XL, IQ4_XS, IQ3_S, IQ3_XXS, Q2_0 is the one Strata measured on one model
// against Q8_0 (docs/QUANTS.md in Niko1221/Strata: same top token 94.61, 94.55, 93.09, 88.91, 87.69, 84.46, 80.60%).

const { quantRank, quantLadder, fitQuant } = finder;
const quantEntries = [
  { id: 'tiny', engine: 'strata', context: 262144, quant: 'IQ3_XXS' },
  { id: 'near-full', engine: 'ninfer', context: 688128, quant: 'Q8_K_XL' },
  { id: 'mid', engine: 'strata', context: 262144, quant: 'Q4_K_XL' },
  { id: 'mid-twin', engine: 'router', context: 65536, quant: 'Q4_K_XL' },
  { id: 'mid-small', engine: 'ninfer', context: 360448, quant: 'IQ4_XS' },
  { id: 'unnamed', engine: 'router', context: 262144, quant: null },
];

test('quantRank follows the measured order, and a name it does not know has no rank', () => {
  const measured = ['Q6_K_XL', 'Q5_K_XL', 'Q4_K_XL', 'IQ4_XS', 'IQ3_S', 'IQ3_XXS', 'Q2_0'];
  assert.deepEqual([...measured].reverse().sort((a, b) => quantRank(a) - quantRank(b)), measured);
  // KL divergence at 32K context on ukisai's Swift-1.5-Qwen3.8-27B-GGUF card.
  const card = { Q8_0: 0.0006, Q6_K_L: 0.0014, Q5_K_M: 0.0061, Q5_K_S: 0.0069, Q4_K_L: 0.0103, Q4_K_M: 0.0134, Q4_K_S: 0.0154,
    IQ4_XS: 0.0173, IQ3_M: 0.0380, Q3_K_L: 0.0410, Q3_K_M: 0.0562, Q3_K_S: 0.0658, IQ2_M: 0.1493, Q2_K: 0.1546, IQ2_S: 0.2589, IQ2_XS: 0.2622 };
  const byKl = Object.keys(card).sort((a, b) => card[a] - card[b]);
  assert.deepEqual([...byKl].reverse().sort((a, b) => quantRank(a) - quantRank(b)), byKl);
  assert.ok(quantRank('BF16') < quantRank('Q8_K_XL'));
  for (const name of ['F16', 'Q6_K_S', 'IQ4_NL', 'IQ3_XS']) assert.notEqual(quantRank(name), null, name);
  for (const unknown of ['Q9_Z', undefined, null]) assert.equal(quantRank(unknown), null);
});

test('quantLadder lists each installed quant once, most accurate first, and leaves out unranked ones', () => {
  assert.deepEqual(quantLadder(quantEntries), ['Q8_K_XL', 'Q4_K_XL', 'IQ4_XS', 'IQ3_XXS']);
  assert.deepEqual(quantLadder([...quantEntries, { quant: 'Q9_Z' }]), ['Q8_K_XL', 'Q4_K_XL', 'IQ4_XS', 'IQ3_XXS']);
});

test('the quant filter keeps that quant and more accurate ones; unset it keeps every entry', () => {
  assert.deepEqual(ids(filterModels(quantEntries, defaultFilters())), ids(quantEntries));
  assert.deepEqual(ids(filterModels(quantEntries, filters({ minQuant: 'Q4_K_XL' }))), ['near-full', 'mid', 'mid-twin']);
  assert.deepEqual(ids(filterModels(quantEntries, filters({ minQuant: 'Q8_K_XL' }))), ['near-full']);
  assert.equal(whyHidden(quantEntries[0], filters({ minQuant: 'Q4_K_XL' })), 'quant');
  assert.equal(whyHidden(quantEntries[5], filters({ minQuant: 'IQ3_XXS' })), 'quant');
});

test('fitQuant: a minimum always stands on a rung above the bottom, or is no minimum', () => {
  const ladder = ['Q8_K_XL', 'Q4_K_XL', 'IQ4_XS', 'IQ3_XXS'];
  assert.equal(fitQuant(ladder, null), null);
  assert.equal(fitQuant(ladder, 'Q4_K_XL'), 'Q4_K_XL');
  assert.equal(fitQuant(ladder, 'Q4_K_M'), 'Q4_K_XL');             // deleted: the last rung it still kept
  assert.equal(fitQuant(['Q5_K_M', 'IQ3_S'], 'Q8_K_XL'), 'Q5_K_M'); // everything it kept is deleted: the top rung
  assert.equal(fitQuant(ladder, 'IQ3_XXS'), null);                  // the bottom rung filters nothing
  assert.equal(fitQuant(ladder, 'Q2_K'), null);
  assert.equal(fitQuant(['Q8_K_XL'], 'Q8_K_XL'), null);             // one rung: the page shows no slider
  assert.equal(fitQuant(ladder, 'Q9_Z'), null);
});

test('the quant column sorts most accurate first with unnamed ones last, and links a published figure to its source', () => {
  assert.deepEqual(ids(sortModels(quantEntries, 'quant')), ['near-full', 'mid', 'mid-twin', 'mid-small', 'tiny', 'unnamed']);
  const column = finder.COLUMNS.find(c => c.key === 'quant');
  const measured = { fam: { quants: { Q4_K_XL: { kl: 0.056, topToken: 93.09, against: 'Q8_0', test: 'a text set', source: 'https://example.test/q' } } } };
  const cell = column.cell({ ...quantEntries[2], family: 'fam' }, measured);
  assert.equal(cell.text, 'Q4_K_XL');
  assert.equal(cell.href, 'https://example.test/q');
  for (const part of ['93.09%', '0.056', 'Q8_0', 'a text set']) assert.ok(cell.title.includes(part), part);
  const klOnly = { fam: { quants: { Q4_K_XL: { kl: 0.1, against: 'BF16', test: 't', source: 'https://example.test/q' } } } };
  assert.doesNotMatch(column.cell({ ...quantEntries[2], family: 'fam' }, klOnly).title, /undefined|%/);
  assert.equal(column.cell({ ...quantEntries[0], family: 'fam' }, measured).href, undefined);
  assert.equal(column.cell(quantEntries[5], {}).text, '–');
});

test('model-catalog.json: every published quant figure is for a ranked quant and names its test and source', () => {
  const rows = Object.entries(shipped.families).flatMap(([family, row]) =>
    Object.entries(row.quants ?? {}).map(([quant, figure]) => ({ where: family + ' / ' + quant, quant, figure })));
  assert.ok(rows.length > 0, 'no quant figures');
  for (const { where, quant, figure } of rows) {
    assert.notEqual(quantRank(quant), null, where + ': unranked');
    assert.equal(typeof figure.kl, 'number', where + ': kl');
    assert.ok(figure.against && figure.test, where + ': against and test');
    assert.match(figure.source, /^https:\/\/\S+$/, where + ': source');
  }
});

// ---- Changed settings ----

const settingRows = [
  { key: 'ctx-size', value: 262144, saved: 327680, label: 'Context (tokens)', type: 'int', min: 4096, max: 1048576, common: true },
  { key: 'temp', value: 1, label: 'Temperature', type: 'float', min: 0, max: 2, common: true },
  { key: 'parallel', value: null, label: 'Slots', type: 'int', min: 1, max: 16 },
  { key: 'cache-type-k', value: 'q8_0', label: 'KV cache, keys', type: 'choice', options: ['f16', 'q8_0'] },
  { key: 'vision', value: true, label: 'Reads images', type: 'switch' },
  { key: 'tensor-split', value: '1,1', label: 'Split', type: 'ratio' },
];
const tuned = { engine: 'router', id: 'm', modelId: 'm', context: 327680, settings: settingRows };

test('the dialog starts from the saved values, else the built-in ones', () => {
  assert.deepEqual(startValues(settingRows), { 'ctx-size': '327680', temp: '1', parallel: '', 'cache-type-k': 'q8_0', vision: true, 'tensor-split': '1,1' });
});

test('only what differs from the built-in values is sent, in its own type', () => {
  const values = { ...startValues(settingRows), temp: '0.7', vision: false };
  assert.deepEqual(readSettings(settingRows, values), { settings: { 'ctx-size': 327680, temp: 0.7, vision: false }, errors: {} });
  assert.deepEqual(readSettings(settingRows, { ...values, 'ctx-size': '262144', temp: '1.0', vision: true }).settings, {});
});

test('a context may be typed as 320k or 1M', () => {
  assert.equal(readSettings(settingRows, { ...startValues(settingRows), 'ctx-size': '320k' }).settings['ctx-size'], 327680);
});

test('an empty field means the built-in value', () => {
  assert.deepEqual(readSettings(settingRows, { ...startValues(settingRows), 'ctx-size': '', parallel: ' ' }), { settings: {}, errors: {} });
});

test('a bad value is named, not sent', () => {
  const start = startValues(settingRows);
  for (const [key, bad] of [['ctx-size', '9'], ['ctx-size', 'lots'], ['temp', '3'], ['temp', 'x'], ['parallel', '1.5'], ['tensor-split', '1,1 & x']]) {
    const { settings, errors } = readSettings(settingRows, { ...start, [key]: bad });
    assert.ok(errors[key], key + '=' + bad);
    assert.ok(!(key in settings));
  }
});

test('changes are described as built-in to new', () => {
  assert.deepEqual(describeSettings(settingRows, { 'ctx-size': 327680, parallel: 2, vision: false }),
    ['Context (tokens): 262,144 → 327,680', 'Slots: engine default → 2', 'Reads images: on → off']);
});

test('the badge tells saved changes from one-load ones', () => {
  const running = (settings, once) => ({ router: { model: 'm', model_status: 'loaded', settings, once } });
  assert.equal(settingsBadge({ ...tuned, settings: [settingRows[1]] }, null), null);
  assert.equal(settingsBadge(tuned, null).text, 'custom');
  assert.match(settingsBadge(tuned, null).title, /262,144 → 327,680/);
  assert.equal(settingsBadge(tuned, running({ temp: 0.5 }, true)).text, 'custom, this load');
  assert.match(settingsBadge(tuned, running({ temp: 0.5 }, true)).title, /Temperature: 1 → 0.5/);
  assert.equal(settingsBadge(tuned, running({ 'ctx-size': 327680 }, false)).text, 'custom');
});

test('a model that runs without its newly saved settings says so', () => {
  const badge = settingsBadge(tuned, { router: { model: 'm', model_status: 'loaded', settings: {}, once: false } });
  assert.equal(badge.text, 'custom at next load');
});

test('a tray that reports no settings leaves the saved badge', () => {
  assert.equal(settingsBadge(tuned, { router: { model: 'm', model_status: 'loaded' } }).text, 'custom');
});

test('a short or one-load context comes with a note', () => {
  assert.deepEqual(settingsNotes(tuned, { 'ctx-size': 327680 }), ['Loaded once, a new context is not passed on to opencode and VS Code. Saving it is.']);
  assert.match(settingsNotes(tuned, { 'ctx-size': 131072 })[0], /262,144/);
  assert.deepEqual(settingsNotes(tuned, { temp: 0.5 }), []);
  const strata = { engine: 'strata', id: 's', settings: [{ ...settingRows[0], key: '--max-context' }] };
  assert.deepEqual(settingsNotes(strata, { '--max-context': 327680 }), []);
});
