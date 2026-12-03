// Prepare the authored residential hub and explicitly mapped station endpoints.
const fs = require('node:fs');
const path = require('node:path');
const yaml = require(require.resolve('js-yaml', { paths: [path.join(__dirname, '../TGUI')] }));
const repo = path.resolve(__dirname, '..');
const resource = name => path.join(repo, 'Resources', name);
class Tagged {
  constructor(data, tag, kind) { this.data = data; this.tag = tag; this.kind = kind; }
}
const tags = ['mapping', 'sequence', 'scalar'].map(kind => new yaml.Type('!type:', {
  kind, multi: true,
  construct: (data, tag) => new Tagged(data, tag, kind),
  predicate: data => data instanceof Tagged && data.kind === kind,
  represent: data => data.data,
  representName: data => data.tag,
}));
const schema = yaml.DEFAULT_SCHEMA.extend(tags);
const load = name => yaml.load(fs.readFileSync(name, 'utf8'), { schema });
const parts = e => Object.fromEntries((e.components || []).map(c => [c.type, c]));
const entries = d => d.entities.flatMap(g => g.entities.map(e => ({ proto: g.proto, e })));
const component = (e, type) => {
  let c = e.components.find(c => c.type === type);
  if (!c) e.components.push(c = { type });
  return c;
};
const prototypes = new Map();
const jobs = new Map();
const stationJobs = new Map();
function read(dir) {
  for (const file of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, file.name);
    if (file.isDirectory()) read(full);
    else if (/\.ya?ml$/.test(file.name)) {
      for (const d of load(full) || []) {
        if (d.type === 'entity') prototypes.set(d.id, d);
        if (d.type === 'job') jobs.set(d.id, d);
        if (d.mapPath && d.stations) {
          const available = stationJobs.get(d.mapPath) || new Set();
          for (const station of Object.values(d.stations)) for (const c of station.components || [])
            if (c.type === 'StationJobs') for (const id of Object.keys(c.availableJobs || {})) available.add(id);
          stationJobs.set(d.mapPath, available);
        }
      }
    }
  }
}
read(resource('Prototypes'));
const resolved = new Map();
function resolve(id) {
  if (resolved.has(id)) return resolved.get(id);
  const d = prototypes.get(id);
  if (!d) throw new Error(`Unknown prototype ${id}`);
  const p = new Map();
  for (const parent of [].concat(d.parent || [])) for (const [type, value] of resolve(parent)) p.set(type, value);
  for (const c of d.components || []) p.set(c.type, { ...p.get(c.type), ...c });
  resolved.set(id, p);
  return p;
}
function floors(d, grid) {
  const result = new Set();
  const root = entries(d).find(({ e }) => e.uid === grid).e;
  for (const [key, chunk] of Object.entries(parts(root).MapGrid.chunks)) {
    const [cx, cy] = key.split(',').map(Number), bytes = Buffer.from(chunk.tiles, 'base64');
    if (chunk.version !== 7) throw new Error('Expected tile format 7');
    for (let y = 0; y < 16; y++) for (let x = 0; x < 16; x++) {
      const tile = d.tilemap[bytes.readInt32LE((y * 16 + x) * 7)];
      if (tile && tile !== 'Space' && !/Chasm|Lava/.test(tile)) result.add(`${cx * 16 + x},${cy * 16 + y}`);
    }
  }
  return result;
}
function freePoint(d, grid, near) {
  const floor = floors(d, grid), occupied = new Set();
  for (const { proto, e } of entries(d)) {
    const c = parts(e), t = c.Transform;
    if (!proto || !t || t.parent !== grid) continue;
    const inherited = resolve(proto);
    // Retain decorations/cables, but do not place a gate on another structure.
    if ((inherited.has('Physics') || inherited.has('Chasm')) && !inherited.has('SpawnPoint') && !inherited.has('NavMapBeacon'))
      occupied.add((t.pos || '0,0').split(',').map(Number).map(Math.floor).join(','));
  }
  const candidates = [...floor].filter(cell => !occupied.has(cell)).map(cell => cell.split(',').map(n => Number(n) + .5));
  candidates.sort((a, b) => Math.hypot(a[0] - near[0], a[1] - near[1]) - Math.hypot(b[0] - near[0], b[1] - near[1]));
  const point = candidates[0];
  if (!point || Math.hypot(point[0] - near[0], point[1] - near[1]) > 12) throw new Error(`No safe cell near arrival area: grid=${grid}, near=${near}, closest=${point}`);
  return point.join(',');
}
function add(d, proto, grid, pos, extras = []) {
  const uid = Math.max(...entries(d).map(({ e }) => e.uid)) + 1;
  const e = { uid, components: [{ type: 'Transform', parent: grid, pos, anchored: true }, ...extras] };
  let g = d.entities.find(g => g.proto === proto);
  if (!g) d.entities.push(g = { proto, entities: [] });
  g.entities.push(e);
  d.meta.entityCount++;
  return e;
}
const authored = resource('Maps/_DeepLagoon/Apartments/apartment_hub.authored.yml');
const hub = load(authored), root = entries(hub).find(({ e }) => e.uid === hub.grids[0]).e;
delete root.mapInit;
delete root.paused;
component(root, 'ApartmentHub');
component(root, 'ApartmentProtectedGrid');
Object.assign(component(root, 'GridEnvironment'), { safeAtmosphere: true, alwaysPowered: true });
const panels = entries(hub).filter(({ proto }) => proto === 'DLApartmentElevatorPanel').sort((a, b) => Number(parts(a.e).Transform.pos.split(',')[0]) - Number(parts(b.e).Transform.pos.split(',')[0]));
if (panels.length !== 3) throw new Error('Expected three elevators');
for (const [index, group] of ['industrial', 'central', 'frontier'].entries()) {
  const panel = panels[index].e;
  if (!parts(panel).ApartmentHubElevator) Object.assign(component(panel, 'ApartmentHubElevator'), { group });
  component(panel, 'WallMount');
}
if (new Set(panels.map(({ e }) => parts(e).ApartmentHubElevator.group)).size !== 3) throw new Error('Duplicate elevator groups');
// Migration of the original named pads; subsequent authored exports retain their explicit routes.
const routes = [
  ['central', 'central', '-5.5,-27.5', 'Центральный'],
  ['tsf', 'central', '6.5,-27.5', 'ТСФ'],
  ['mmc', 'industrial', '-36.5,-33.5', 'ММС'],
  ['camelot', 'industrial', '-42.5,-27.5', 'Камелот'],
  ['zvezda', 'industrial', '-30.5,-27.5', 'Zvezda O.H.'],
  ['pdv', 'frontier', '31.5,-27.5', 'ДФ'],
  ['underground', 'frontier', '43.5,-27.5', 'Чёрный рынок'],
];
const pads = entries(hub).filter(({ proto }) => proto === 'DLApartmentHubGate' || proto === 'Gateway');
const converted = [], removed = new Set();
for (const { proto, e } of pads.sort((a, b) => Number(a.proto === 'Gateway') - Number(b.proto === 'Gateway'))) {
  const c = parts(e), existing = c.ApartmentHubGate?.route;
  const route = routes.find(r => existing ? r[0] === existing : r[2] === c.Transform.pos);
  if (!route || c.Transform.parent !== root.uid) throw new Error(`Unassigned hub gate ${e.uid}: set an explicit route`);
  const [id, group, , name] = route;
  const duplicate = converted.find(p => parts(p).ApartmentHubGate.route === id);
  if (duplicate) {
    if (proto !== 'Gateway' || parts(duplicate).Transform.pos !== c.Transform.pos) throw new Error(`Duplicate route ${id}`);
    removed.add(e.uid); // A legacy gate underneath its new replacement, never a second destination.
    continue;
  }
  Object.assign(component(e, 'ApartmentHubGate'), { group, route: id, station: false });
  if (!c.MetaData?.name) Object.assign(component(e, 'MetaData'), { name: `гейт: ${name}` });
  e.components = e.components.filter(c => !['Gateway', 'Portal', 'LinkedEntity'].includes(c.type));
  converted.push(e);
}
if (converted.length !== routes.length) throw new Error('Expected seven named station pads');
hub.entities = hub.entities.filter(g => !['Gateway', 'DLApartmentHubGate'].includes(g.proto));
hub.entities.push({ proto: 'DLApartmentHubGate', entities: converted });
hub.meta.entityCount -= removed.size;
const markers = entries(hub).filter(({ proto }) => proto === 'DLApartmentHubMarker');
if (markers.length > 1) throw new Error('Duplicate hub markers');
if (!markers.length) add(hub, 'DLApartmentHubMarker', root.uid, parts(panels[1].e).Transform.pos);
const doorRoutes = new Map([
  ['-2.5,-27.5', 'central'], ['3.5,-27.5', 'tsf'], ['-36.5,-30.5', 'mmc'],
  ['-39.5,-27.5', 'camelot'], ['-33.5,-27.5', 'zvezda'],
  ['34.5,-27.5', 'pdv'], ['40.5,-27.5', 'underground'],
]);
for (const { proto, e } of entries(hub)) {
  if (proto) resolve(proto);
  if (proto && resolve(proto).has('PoweredLight')) {
    const light = component(e, 'PoweredLight');
    light.hasLampOnSpawn ??= resolve(proto).get('PoweredLight').bulb === 'Bulb' ? 'LightBulb' : 'LedLightTube';
  }
  if (/^Airlock/.test(proto)) {
    const route = doorRoutes.get(parts(e).Transform.pos);
    Object.assign(component(e, 'AccessReader'), {
      enabled: true, containerAccessProvider: null,
      access: route ? [[`DLApartmentHub_${route}`]] : [], denyTags: [], accessKeys: [],
    });
  }
  e.components = (e.components || []).filter(c => !['AdminProvenance', 'GridCleanupGrid', 'ApartmentElevatorReserved',
    'ApartmentElevatorDoor', 'ApartmentElevatorExitDoor'].includes(c.type));
  const network = parts(e).DeviceNetwork;
  if (network?.configurators) network.configurators = network.configurators.filter(uid => uid !== 'invalid');
}
fs.writeFileSync(resource('Maps/_DeepLagoon/Apartments/apartment_hub.yml'), yaml.dump(hub, { schema, noRefs: true, lineWidth: -1, sortKeys: false }));

// Keep each station's original map formatting and modify only its count and the new entity group.
const endpoints = [
  ['_Mono/Outpost/caelestinus_central', 'central', ['Colonial', 'TSFCivilian'], ['CCServiceWorker']],
  ['_Mono/POI/tsfmchalcyon', 'central', ['TSF'], []],
  ['_Mono/POI/tsfmchalcyon_hw', 'central', ['TSF'], []],
  ['_Mono/Supercapitals/chengdu', 'central', ['TSF'], []],
  ['_Mono/POI/hokkaido', 'industrial', ['MMC'], []],
  ['_Mono/POI/camelot', 'industrial', ['USSP', 'TheViperGroup', 'Colonial'], []],
  ['_Mono/POI/Dungeons/zvezda', 'industrial', ['Colonial'], []],
  ['_Mono/POI/pdvhelios', 'frontier', ['PDV', 'PDVCivilian'], []],
  ['_Mono/POI/pdvhelios_hw', 'frontier', ['PDV', 'PDVCivilian'], []],
  ['_Mono/Supercapitals/jupiter_hw', 'frontier', ['PDV'], []],
  ['_Mono/Supercapitals/jupiter', 'frontier', ['PDV'], []],
  ['_Mono/POI/underground', 'frontier', [], ['Godfather', 'Fugitive']],
];
for (const [name, group, companies, explicitJobs] of endpoints) {
  const file = resource(`Maps/${name}.yml`), text = fs.readFileSync(file, 'utf8'), d = load(file);
  const allowedJobs = new Set(explicitJobs);
  const route = name.includes('caelestinus') ? 'central' : name.includes('tsfmc') || name.includes('chengdu') ? 'tsf' :
    name.includes('hokkaido') ? 'mmc' : name.includes('camelot') ? 'camelot' : name.includes('zvezda') ? 'zvezda' :
    name.includes('underground') ? 'underground' : 'pdv';
  for (const id of stationJobs.get(`/Maps/${name}.yml`) || [])
    if (jobs.has(id) && !jobs.get(id).assignedCompany) allowedJobs.add(id);
  for (const { proto } of entries(d)) {
    const job = proto && resolve(proto).get('SpawnPoint')?.job_id;
    if (job && jobs.has(job) && !jobs.get(job).assignedCompany) allowedJobs.add(job);
  }
  const existing = entries(d).find(({ proto }) => proto === 'DLApartmentHubGate');
  if (existing) {
    Object.assign(component(existing.e, 'ApartmentHubGate'), { group, route, station: true, companies, jobs: [...allowedJobs] });
    const start = text.indexOf('\n- proto: DLApartmentHubGate');
    if (start < 0) throw new Error(`Expected separate gate group in ${name}`);
    const next = text.indexOf('\n- proto:', start + 1);
    const end = next < 0 ? text.length : next;
    const replacement = yaml.dump([{ proto: 'DLApartmentHubGate', entities: [existing.e] }], { noRefs: true, lineWidth: -1 }).trimEnd();
    fs.writeFileSync(file, text.slice(0, start) + '\n' + replacement + text.slice(end) + (next < 0 ? '\n' : ''));
    continue;
  }
  const spawn = entries(d).find(({ proto }) => proto === 'SpawnPointLatejoin') || entries(d).find(({ proto }) => proto === 'MachineCryoSleepPod');
  if (!spawn) throw new Error(`No arrival area in ${name}`);
  const t = parts(spawn.e).Transform;
  const gate = add(d, 'DLApartmentHubGate', t.parent, freePoint(d, t.parent, t.pos.split(',').map(Number)), [
    { type: 'ApartmentHubGate', group, route, station: true, companies, jobs: [...allowedJobs] },
  ]);
  const addition = yaml.dump([{ proto: 'DLApartmentHubGate', entities: [gate] }], { noRefs: true, lineWidth: -1 });
  // Format-7 station files end with their entities list.
  if (Object.keys(d).at(-1) !== 'entities') throw new Error(`Unexpected map layout ${name}`);
  fs.writeFileSync(file, text.replace(/entityCount: \d+/, `entityCount: ${d.meta.entityCount}`).replace(/\n\.\.\.\s*$/, '').trimEnd() + '\n' + addition);
  console.log(`${name}: ${t.parent} @ ${parts(gate).Transform.pos}`);
}
console.log(`Hub: ${hub.meta.entityCount} entities; three lifts and seven station gates.`);
