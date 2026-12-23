const { invoke } = window.__TAURI__.core;
const { listen } = window.__TAURI__.event;
const $ = (id) => document.getElementById(id);

const MODES = {
  prefire: {
    name: 'Prefire', about: 'Clear common angles against bots',
    options: [
      ['prefireFull', 'Angles', { false: 'Random picks', true: 'Every angle' }],
      ['prefireWeapon', 'Bot weapon', { 0: 'Random', 1: 'UMP-45', 2: 'AK-47', 3: 'Scout', 4: 'AWP' }],
      ['prefireHeal', 'Your health', { 0: 'No healing', 1: '500 HP, no healing', 2: '+25 per kill', 3: 'Back to 100 per kill', 4: '+100 per kill', 5: '+500 per kill' }],
      ['prefireHardBots', 'Bot aim', { true: 'Hard', false: 'Standard CS2 bots' }],
    ],
    help: [['!prefire', 'open the route menu'], ['!prefire prac 1', 'start a route by number'], ['!prefire exit', 'stop the route']],
  },
  nades: {
    name: 'Nades', about: 'Learn and save lineups',
    options: [],
    help: [
      ['.savenade name', 'save the lineup you are standing on'], ['.loadnade name', 'go back to a saved lineup'], ['.listnades', 'list saved lineups'],
      ['.rethrow', 'throw your last grenade again'], ['.last', 'return to where you last threw'], ['.ff', 'fast-forward 20 seconds'],
      ['.bot', 'place a bot where you stand'], ['.noflash', 'turn off flash blindness'], ['.clear', 'remove smokes and fires'],
    ],
  },
  dm: {
    name: 'Bot deathmatch', about: 'Warm up with constant fights',
    options: [
      ['dmBots', 'Bots', [1, 20]],
      ['dmSkill', 'Bot skill', { 0: 'Easy', 1: 'Normal', 2: 'Hard', 3: 'Expert', 5: 'Hardest' }],
      ['dmFfa', 'Free for all', true],
      ['dmHeadshot', 'Headshots only', true],
    ],
    help: [['B', 'open the buy menu to change weapons']],
  },
};

let info, opts, state = 'stopped';

function note(text) { $('note').textContent = text || ''; $('note').hidden = !text; }
async function run(fn) { note(''); try { await fn(); } catch (e) { note(String(e)); } }

const mapName = (m) => { const n = m.replace(/^de_/, '').replace(/_/g, ' '); return n[0].toUpperCase() + n.slice(1); };
const mapList = () => (opts.mode === 'prefire' ? info.prefireMaps : info.maps);

function choices(box, items, picked, pick) {
  box.replaceChildren(...items.map(([id, fill]) => {
    const b = document.createElement('button');
    b.setAttribute('role', 'radio');
    b.setAttribute('aria-checked', id === picked);
    fill(b);
    b.onclick = () => { pick(id); draw(); };
    return b;
  }));
}

function option([key, label, kind]) {
  const row = document.createElement('label');
  row.append(label);
  let el;
  if (kind === true) {
    el = document.createElement('input'); el.type = 'checkbox'; el.checked = opts[key];
    el.onchange = () => { opts[key] = el.checked; };
  } else if (Array.isArray(kind)) {
    el = document.createElement('input'); el.type = 'number'; [el.min, el.max] = kind; el.value = opts[key];
    el.onchange = () => { el.value = opts[key] = Math.min(kind[1], Math.max(kind[0], Math.round(+el.value) || kind[0])); };
  } else {
    el = document.createElement('select');
    el.append(...Object.entries(kind).map(([v, t]) => new Option(t, v)));
    el.value = String(opts[key]);
    el.onchange = () => { opts[key] = JSON.parse(el.value); };
  }
  row.append(el);
  return row;
}

function draw() {
  const setup = !info.installed;
  $('busy').hidden = !info.installing;
  $('setup').hidden = info.installing || !setup;
  $('play').hidden = $('foot').hidden = info.installing || setup;
  for (const id of ['update', 'repair', 'folder']) $(id).hidden = setup || info.installing;
  $('dir').textContent = info.settings.installDir;
  $('update').title = Object.entries(info.versions).map((v) => v.join(' ')).join('\n');
  if (setup || info.installing) return;

  const mode = MODES[opts.mode];
  if (!mapList().includes(opts.map)) opts.map = mapList()[0] || '';
  choices($('modes'), Object.entries(MODES).map(([id, m]) => [id, (b) => {
    const s = document.createElement('strong'), d = document.createElement('span');
    s.textContent = m.name; d.textContent = m.about; b.append(s, d);
  }]), opts.mode, (id) => { opts.mode = id; });
  choices($('maps'), mapList().map((m) => [m, (b) => { b.textContent = mapName(m); }]), opts.map, (m) => { opts.map = m; });
  $('options').replaceChildren(...mode.options.map(option));
  $('options').previousElementSibling.hidden = $('options').hidden = !mode.options.length;
  $('help').replaceChildren(...mode.help.flatMap(([c, t]) => {
    const dt = document.createElement('dt'), dd = document.createElement('dd');
    dt.textContent = c; dd.textContent = t; return [dt, dd];
  }));
  drawState();
}

function drawState(connect = '') {
  const on = state === 'starting' || state === 'ready';
  $('state').textContent = { starting: 'Starting, this can take a minute', ready: 'Server ready' }[state] || 'Server off';
  $('connect').textContent = on ? connect : '';
  $('start').hidden = on;
  $('stop').hidden = $('join').hidden = !on;
  $('join').disabled = state !== 'ready';
  $('update').disabled = $('repair').disabled = on;
}

async function poll() {
  if (!info?.installed || info.installing) return;
  const s = await invoke('status');
  if (s.state === 'crashed') note('The server closed while starting. A CS2 update may have broken the mods: press Update, and if it still closes, wait for the mods to catch up.');
  if (s.modsMissing && $('note').hidden) note('The server is up but the practice mod did not load. This usually follows a CS2 update. Stop the server and press Update.');
  state = s.state;
  drawState(s.connect);
}

async function refresh() { info = await invoke('info'); opts ||= info.settings.options; draw(); }

async function install(repair) {
  note('');
  info.installing = true; $('step').textContent = 'Starting'; $('bar').removeAttribute('value'); draw();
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
$('folder').onclick = () => run(() => invoke('open_folder'));
$('start').onclick = () => run(async () => { await invoke('start', { options: opts }); state = 'starting'; drawState(); });
$('stop').onclick = () => run(async () => { await invoke('stop'); state = 'stopped'; drawState(); });
$('join').onclick = () => run(async () => {
  // Fallback if Steam's link doesn't connect: the command is ready to paste in the console.
  await navigator.clipboard.writeText($('connect').textContent).catch(() => {});
  await invoke('join');
});

run(refresh);
setInterval(() => poll().catch(() => {}), 1500);
