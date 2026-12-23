const { invoke } = window.__TAURI__.core;
const { listen } = window.__TAURI__.event;
const $ = (id) => document.getElementById(id);

/** Tiny element builder: el('button', { class: 'go', onclick }, 'Text', child) */
function el(tag, props = {}, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k.startsWith('on')) e[k] = v;
    else if (v === true) e.setAttribute(k, '');
    else if (v !== false && v != null) e.setAttribute(k, v);
  }
  e.append(...kids.filter((k) => k != null && k !== false));
  return e;
}

const MODES = {
  prefire: ['Prefire', 'Clear angles against bots'],
  nades: ['Nades', 'Learn, save and replay lineups'],
  dm: ['Bot deathmatch', 'Warm up with constant fights'],
};

const LEVELS = [
  ['easy', 'Easy', 500, 'Bots take half a second to react'],
  ['normal', 'Normal', 300, 'Bots react about like a decent player'],
  ['hard', 'Hard', 180, 'Bots react like a very fast player'],
  ['nightmare', 'Nightmare', 50, 'Bots snap to your head right away'],
  ['adaptive', 'Adaptive', null, 'Starts normal, gets faster when you clear a route and slower when you keep dying'],
];

const KINDS = ['Smoke', 'Flash', 'Molly', 'HE'];
const KIND_LABEL = { Smoke: 'Smoke', Flash: 'Flash', Molly: 'Molotov', HE: 'HE', Decoy: 'Decoy' };

let info, opts;
let status = { state: 'stopped' };
let session = null;     // { mode, map } the server is running
let autoJoin = false;
let lineups = [];
let filter = { kind: '', text: '' };
let openMore = false;

const mapName = (m) => { const n = m.replace(/^de_/, '').replace(/_/g, ' '); return n[0].toUpperCase() + n.slice(1); };
const maps = () => info.maps.filter((m) => opts.mode !== 'prefire' || m.routes.length);
const running = () => status.state === 'starting' || status.state === 'ready';
const sameSession = () => session && session.mode === opts.mode && session.map === opts.map;
/** You're in the game, in the mode and map shown on screen: buttons act right away. */
const live = () => status.state === 'ready' && status.live?.playing && sameSession();

function note(text) { $('note').textContent = text || ''; $('note').hidden = !text; }
async function run(fn) { note(''); try { await fn(); } catch (e) { note(String(e)); } }
const send = (line) => run(() => invoke('send_command', { line }));
let saving;
function save() { clearTimeout(saving); saving = setTimeout(() => invoke('save_options', { options: opts }).catch(() => {}), 300); }

// ------------------------------------------------------------ building blocks

function choices(label, items, picked, pick, cls) {
  return el('div', { class: cls, role: 'radiogroup', 'aria-label': label }, ...items.map(([id, ...kids]) =>
    el('button', { role: 'radio', 'aria-checked': String(id === picked), onclick: () => { pick(id); save(); draw(); } }, ...kids)));
}

/** A setting row. `cmd` turns the value into the command that applies it mid-game. */
function setting(key, label, kind, cmd) {
  const apply = (v) => { opts[key] = v; save(); if (cmd && live()) send(`css_freefrag ${cmd(v)}`); };
  let input;
  if (kind === true) input = el('input', { type: 'checkbox', onchange: () => apply(input.checked) });
  else input = el('select', { onchange: () => apply(JSON.parse(input.value)) }, ...kind.map(([v, t]) => new Option(t, JSON.stringify(v))));
  if (kind === true) input.checked = opts[key]; else input.value = JSON.stringify(opts[key]);
  return el('label', {}, label, input);
}

const onOff = (v) => (v ? 'on' : 'off');
const mapPicker = () => [el('h2', {}, 'Map'), choices('Map', maps().map((m) => [m.id, mapName(m.id)]), opts.map, (m) => { opts.map = m; opts.route = ''; }, 'chips')];

// ------------------------------------------------------------ prefire

const levelNow = () => (opts.adaptive ? 'adaptive' : LEVELS.find((l) => l[2] === opts.reaction)?.[0]);

function setLevel(id) {
  const ms = LEVELS.find((l) => l[0] === id)[2];
  opts.adaptive = id === 'adaptive';
  opts.reaction = ms ?? 300;
  if (live()) { send(`css_freefrag adapt ${onOff(opts.adaptive)}`); send(`css_freefrag react ${opts.reaction}`); }
}

function prefire() {
  const routes = maps().find((m) => m.id === opts.map)?.routes || [];
  const start = (id) => { opts.route = id; if (live() && id) send(`css_freefrag prac ${id}`); };
  const level = LEVELS.find((l) => l[0] === levelNow());
  const more = el('details', { open: openMore, ontoggle: () => { openMore = more.open; } },
    el('summary', {}, 'More settings'),
    el('div', { class: 'settings' },
      setting('gun', 'Your gun', [['ak', 'AK-47'], ['m4', 'M4A4'], ['m4a1s', 'M4A1-S'], ['awp', 'AWP'], ['deagle', 'Desert Eagle'], ['usp', 'USP-S'], ['glock', 'Glock'], ['none', 'Pistol only']], (v) => `gun ${v}`),
      setting('botWeapon', 'Bot guns', [[2, 'AK-47'], [1, 'UMP-45'], [3, 'Scout'], [4, 'AWP'], [5, 'Pistols'], [6, 'Eco round'], [7, 'Force buy'], [0, 'Random']], (v) => `bw ${['rand', 'ump', 'ak', 'sct', 'awp', 'pistol', 'eco', 'force'][v]}`),
      setting('full', 'Angles', [[false, 'Random ones each run'], [true, 'Every angle']], (v) => `mode ${v ? 'full' : 'rand'}`),
      setting('jitter', 'Bot positions', [[0, 'Always the same'], [16, 'Shift a little'], [32, 'Shift more'], [64, 'Shift a lot']], (v) => `jitter ${v}`),
      setting('heal', 'Your health', [[0, 'No healing'], [2, '+25 per kill'], [3, 'Back to 100 per kill'], [4, '+100 per kill'], [1, 'Start with 500'], [5, '+500 per kill']], (v) => `df ${6 - v}`),
      setting('botHealth', 'Bot health', [[1, '1 HP'], [50, '50 HP'], [100, '100 HP'], [200, '200 HP']], (v) => `bothp ${v}`),
      setting('repeat', 'When a route ends', [[0, 'Stop'], [3, 'Repeat 3 times'], [-1, 'Keep repeating']], (v) => `repeat ${v === -1 ? 'inf' : v || 'off'}`),
      setting('autoSkip', 'If you keep dying', [[0, 'Stay on the route'], [3, 'Skip it after 3 deaths'], [5, 'Skip it after 5 deaths']], (v) => `autoskip ${v || 'off'}`),
      setting('headshot', 'Headshots only', true, (v) => `hs ${onOff(v)}`),
      setting('xray', 'See bots through walls', true, (v) => `xray ${onOff(v)}`),
      setting('simpleBots', 'Standard CS2 bots, if these act strangely (restart to apply)', true)));
  return [
    ...mapPicker(),
    el('h2', {}, 'Route'),
    choices('Route', [['', 'Pick in game'], ...routes.map((r) => [r.id, r.name])], opts.route, start, 'list'),
    el('h2', {}, 'Difficulty'),
    choices('Difficulty', LEVELS.map(([id, name]) => [id, name]), levelNow(), setLevel, 'segments'),
    el('p', { class: 'small' }, opts.simpleBots ? 'Standard CS2 bots are on, so this has no effect.' : level?.[3] || ''),
    more,
    live() && el('div', { class: 'remote' }, el('button', { class: 'quiet', onclick: () => send('css_freefrag exit') }, 'End route'), el('button', { class: 'quiet', onclick: () => send('css_freefrag top') }, 'Show best times in chat')),
  ];
}

// ------------------------------------------------------------ nades

async function loadLineups() { lineups = await invoke('lineup_list'); }

function lineupRow(n) {
  let sure = false;
  const del = el('button', { class: 'quiet', onclick: () => {
    if (!sure) { sure = true; del.textContent = 'Really delete?'; setTimeout(() => { sure = false; del.textContent = 'Delete'; }, 3000); return; }
    run(async () => { await invoke('lineup_delete', { name: n.name }); await loadLineups(); draw(); });
  } }, 'Delete');
  const copy = el('button', { class: 'quiet', title: 'Copies a code a friend can paste here', onclick: async () => {
    await navigator.clipboard.writeText(n.code).catch(() => {}); copy.textContent = 'Copied'; setTimeout(() => { copy.textContent = 'Share'; }, 1500);
  } }, 'Share');
  return el('li', {}, el('span', { class: `tag ${n.kind}` }, KIND_LABEL[n.kind] || 'Nade'),
    el('span', { class: 'name', title: n.note }, n.name.replace(/-/g, ' ')),
    el('button', { class: 'quiet strong', disabled: !live(), title: live() ? '' : 'Press Play first', onclick: () => send(`css_loadnade ${n.name}`) }, 'Take me there'), copy, del);
}

function nadeList() {
  const here = lineups.filter((n) => n.map === opts.map);
  const shown = here.filter((n) => (!filter.kind || n.kind === filter.kind) && n.name.toLowerCase().includes(filter.text.toLowerCase().replace(/\s+/g, '-')));
  if (!here.length) return el('p', { class: 'empty' }, `No lineups saved on ${mapName(opts.map)} yet. Stand in the spot in game with the nade in your hand, aim, then save it here.`);
  if (!shown.length) return el('p', { class: 'empty' }, 'Nothing matches that filter.');
  return el('ul', { class: 'lineups' }, ...shown.map(lineupRow));
}

function nades() {
  const list = el('div', { id: 'lineups' }, nadeList());
  const relist = () => list.replaceChildren(nadeList());
  const name = el('input', { type: 'text', placeholder: 'Name, like Window from mid', 'aria-label': 'Lineup name' });
  const saveSpot = () => run(async () => {
    await invoke('lineup_save', { name: name.value, map: opts.map });
    name.value = '';
    setTimeout(async () => { await loadLineups(); relist(); }, 900);
  });
  name.onkeydown = (e) => { if (e.key === 'Enter' && live()) saveSpot(); };

  const spot = el('input', { type: 'text', placeholder: 'setpos … or a shared code', 'aria-label': 'Position or shared code' });
  const spotName = el('input', { type: 'text', placeholder: 'Name', 'aria-label': 'Name' });
  const spotKind = el('select', { 'aria-label': 'Grenade' }, ...KINDS.map((k) => new Option(KIND_LABEL[k], k)));
  const add = () => run(async () => {
    await invoke('lineup_import', { spot: spot.value, name: spotName.value, kind: spotKind.value, map: opts.map });
    spot.value = spotName.value = '';
    await loadLineups(); relist();
  });
  const quick = (text, line) => el('button', { class: 'quiet', disabled: !live(), onclick: () => send(line) }, text);

  return [
    ...mapPicker(),
    el('h2', {}, 'Save a lineup'),
    el('div', { class: 'bar' }, name, el('button', { class: 'quiet strong', disabled: !live(), title: live() ? '' : 'Press Play first', onclick: saveSpot }, 'Save where I\'m standing')),
    el('details', {}, el('summary', {}, 'Paste one instead'),
      el('p', { class: 'small' }, 'In CS2, open the console, type getpos and copy the line it prints. Codes from the Share button work too.'),
      el('div', { class: 'bar' }, spot, spotName, spotKind, el('button', { class: 'quiet', onclick: add }, 'Add'))),
    el('h2', {}, 'Your lineups'),
    el('div', { class: 'bar' },
      choices('Type', [['', 'All'], ...KINDS.map((k) => [k, KIND_LABEL[k]])], filter.kind, (k) => { filter.kind = k; }, 'segments'),
      el('input', { type: 'search', placeholder: 'Search', 'aria-label': 'Search lineups', value: filter.text, oninput: (e) => { filter.text = e.target.value; relist(); } })),
    list,
    el('h2', {}, 'While you practice'),
    el('div', { class: 'remote' }, quick('Throw again', 'css_rethrow'), quick('Back to last throw', 'css_last'), quick('Skip 20 seconds', 'css_ff'),
      quick('Clear smokes and fire', 'css_clear'), quick('Flash blindness on/off', 'css_noflash'), quick('Place a bot here', 'css_bot'), quick('Remove bots', 'css_nobots')),
    el('h2', {}, 'Find lineups'),
    el('div', { class: 'remote' },
      el('button', { class: 'quiet', onclick: () => run(() => invoke('open_site', { which: 'cs2app' })) }, 'Browse cs2.app'),
      el('button', { class: 'quiet', onclick: () => run(() => invoke('open_site', { which: 'yprac' })) }, 'Get Yprac Hub on Steam')),
  ];
}

// ------------------------------------------------------------ deathmatch

function dm() {
  return [
    ...mapPicker(),
    el('h2', {}, 'Bots'),
    el('div', { class: 'settings' },
      setting('dmBots', 'How many', [5, 8, 10, 12, 15, 20].map((n) => [n, String(n)])),
      setting('dmSkill', 'Skill', [[0, 'Easy'], [1, 'Normal'], [2, 'Hard'], [3, 'Expert'], [5, 'Hardest']]),
      setting('dmFfa', 'Everyone is an enemy', true),
      setting('dmHeadshot', 'Headshots only', true)),
    el('p', { class: 'small' }, running() && sameSession() ? 'To apply changes, press Stop and then Play.' : 'Press B in game to change guns.'),
  ];
}

// ------------------------------------------------------------ screen

function draw() {
  const { installed, installing } = info;
  $('busy').hidden = !installing;
  $('setup').hidden = installing || installed;
  $('play').hidden = $('foot').hidden = installing || !installed;
  $('update').hidden = $('menu').hidden = installing || !installed;
  $('dir').textContent = info.settings.installDir;
  if (installing || !installed) return;

  if (!maps().some((m) => m.id === opts.map)) { opts.map = maps()[0]?.id || ''; opts.route = ''; }
  $('modes').replaceChildren(...Object.entries(MODES).map(([id, [name, about]]) =>
    el('button', { role: 'radio', 'aria-checked': String(id === opts.mode), onclick: () => { opts.mode = id; save(); draw(); $('panel').scrollTop = 0; } }, el('strong', {}, name), el('span', {}, about))));
  $('panel').replaceChildren(...{ prefire, nades, dm }[opts.mode]().filter(Boolean));
  drawFoot();
}

function drawFoot() {
  const on = running();
  const where = session && `${MODES[session.mode][0]} on ${mapName(session.map)}`;
  let title = 'Ready when you are', hint = 'Play starts the server and connects CS2 for you.', go = 'Play';
  if (status.state === 'starting') { title = `Starting ${where}`; hint = 'This can take a minute. CS2 connects by itself.'; go = 'Starting'; }
  if (status.state === 'ready') {
    title = where;
    if (status.live?.playing) hint = 'You\'re in. Changes here apply right away.';
    else if (status.live?.player) hint = 'Pick a team in CS2 to start.';
    else hint = `Waiting for CS2. If it doesn't connect, paste this in its console: ${status.connect}`;
    if (session.mode === 'dm' && status.live?.playing) hint = 'You\'re in. Good luck.';
    go = 'Join again';
  }
  if (on && !sameSession()) { go = 'Switch to this'; hint = `Restarts the server for ${MODES[opts.mode][0]} on ${mapName(opts.map)}.`; }
  $('state').textContent = title;
  $('hint').textContent = hint;
  $('go').textContent = go;
  $('go').hidden = status.state === 'ready' && sameSession() && !!status.live?.player;
  $('go').disabled = !opts.map || (status.state === 'starting' && sameSession());
  $('stop').hidden = !on;
  for (const id of ['update', 'repair']) { $(id).disabled = on; $(id).title = on ? 'Stop the server first' : ''; }
}

async function play() {
  if (running()) {
    if (sameSession()) return join();
    await invoke('stop');
  }
  status = { state: 'stopped' };
  await invoke('start', { options: opts });
  session = { mode: opts.mode, map: opts.map };
  autoJoin = true;
  status = { state: 'starting' };
  draw();
}

async function join() {
  // Also on the clipboard, in case Steam's link doesn't connect.
  await navigator.clipboard.writeText(status.connect).catch(() => {});
  await invoke('join');
}

let polling = false;
async function poll() {
  if (!info?.installed || info.installing || polling) return;
  polling = true;
  try {
    const was = live(), s = await invoke('status');
    if (s.state === 'crashed') note('The server closed while starting. If CS2 just updated, press Update. If it still closes after that, the mods need a day or two to catch up.');
    if (s.modsMissing && $('note').hidden) note('The server is up but the practice mods didn\'t load. This usually follows a CS2 update. Press Stop, then Update.');
    // A poll that started before Play was pressed must not undo it.
    if (s.state === 'stopped' && status.state === 'starting' && !autoJoin) return;
    status = s;
    if (!running()) session = null;
    if (s.state === 'ready' && autoJoin) { autoJoin = false; run(join); }
    if (was !== live()) draw(); else drawFoot();
  } finally { polling = false; }
}

async function refresh() {
  info = await invoke('info');
  opts ||= info.settings.options;
  if (info.installed) await loadLineups().catch((e) => note(String(e)));
  draw();
}

async function install(repair) {
  note('');
  $('menu').open = false;
  info.installing = true;
  $('step').textContent = 'Starting';
  $('bar').removeAttribute('value');
  draw();
  try { await invoke('install', { repair }); } catch (e) { note(String(e)); }
  await refresh();
}

listen('install', ({ payload: { step, pct } }) => {
  $('step').textContent = pct == null ? step : `${step}, ${Math.floor(pct)}%`;
  if (pct == null) $('bar').removeAttribute('value'); else $('bar').value = pct;
});

$('pick').onclick = () => run(async () => { await invoke('pick_folder'); await refresh(); });
$('install').onclick = $('update').onclick = () => install(false);
$('repair').onclick = () => install(true);
$('cancel').onclick = () => { $('step').textContent = 'Cancelling'; invoke('cancel_install'); };
$('folder').onclick = () => { $('menu').open = false; run(() => invoke('open_folder')); };
$('go').onclick = () => { $('go').disabled = true; run(play).then(drawFoot); };
$('stop').onclick = () => run(async () => { autoJoin = false; await invoke('stop'); status = { state: 'stopped' }; session = null; draw(); });
document.addEventListener('click', (e) => { if (!$('menu').contains(e.target)) $('menu').open = false; });
// Lineups saved from chat show up when you come back to this window.
window.addEventListener('focus', () => { if (info?.installed && opts.mode === 'nades' && document.activeElement === document.body) loadLineups().then(draw).catch(() => {}); });

run(refresh);
setInterval(() => poll().catch(() => {}), 1000);
