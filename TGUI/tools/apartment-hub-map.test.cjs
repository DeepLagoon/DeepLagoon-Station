const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const yaml = require('js-yaml');
const root = path.resolve(__dirname, '../../Resources/Maps');
const tags = ['mapping', 'sequence', 'scalar'].map(kind => new yaml.Type('!type:', { kind, multi: true, construct: (value, tag) => ({ value, tag }) }));
const schema = yaml.DEFAULT_SCHEMA.extend(tags);
const load = file => yaml.load(fs.readFileSync(path.join(root, file + '.yml'), 'utf8'), { schema });
const entities = map => map.entities.flatMap(g => g.entities.map(e => ({ ...e, proto: g.proto })));
const component = (e, type) => e.components.find(c => c.type === type);
const source = load('_DeepLagoon/Apartments/apartment_hub.authored');
const hub = load('_DeepLagoon/Apartments/apartment_hub');
const sourceGrid = entities(source).find(e => e.uid === source.grids[0]);
const hubGrid = entities(hub).find(e => e.uid === hub.grids[0]);
for (const type of ['MapGrid', 'DecalGrid', 'Fixtures', 'Gravity', 'ForceAnchor', 'PreventGridAnchorChanges'])
  assert.deepEqual(component(hubGrid, type), component(sourceGrid, type), `${type} must retain authored data and YAML type tags`);
assert(component(hubGrid, 'ApartmentHub'));
assert(component(hubGrid, 'ApartmentProtectedGrid'));
assert.equal(component(hubGrid, 'GridEnvironment').safeAtmosphere, true);
assert.equal(component(hubGrid, 'GridEnvironment').alwaysPowered, true);
const all = entities(hub);
assert.equal(new Set(all.map(e => e.uid)).size, all.length);
assert.equal(hub.meta.entityCount, all.length);
assert.equal(all.filter(e => e.proto === 'DLApartmentHubMarker').length, 1);
const groups = ['central', 'industrial', 'frontier'];
const panels = all.filter(e => e.proto === 'DLApartmentElevatorPanel');
assert.equal(panels.length, 3);
assert.deepEqual(panels.map(e => component(e, 'ApartmentHubElevator').group).sort(), groups.toSorted());
assert(panels.every(e => component(e, 'WallMount')));
const gates = all.filter(e => e.proto === 'DLApartmentHubGate');
assert.equal(gates.length, 7);
const routes = ['central', 'tsf', 'mmc', 'camelot', 'zvezda', 'pdv', 'underground'];
assert.deepEqual(gates.map(e => component(e, 'ApartmentHubGate').route).sort(), routes.toSorted());
assert.deepEqual(gates.map(e => component(e, 'ApartmentHubGate').group).sort(), ['central', 'central', 'frontier', 'frontier', 'industrial', 'industrial', 'industrial']);
assert.equal(all.filter(e => e.proto === 'Gateway').length, 0, 'Legacy gateways must not overlap their routed replacements');
for (const file of ['_Mono/Outpost/caelestinus_central', '_Mono/POI/tsfmchalcyon', '_Mono/POI/tsfmchalcyon_hw',
  '_Mono/Supercapitals/chengdu', '_Mono/POI/hokkaido', '_Mono/POI/camelot', '_Mono/POI/Dungeons/zvezda',
  '_Mono/POI/pdvhelios', '_Mono/POI/pdvhelios_hw', '_Mono/Supercapitals/jupiter', '_Mono/Supercapitals/jupiter_hw', '_Mono/POI/underground']) {
  const endpoints = entities(load(file)).filter(e => e.proto === 'DLApartmentHubGate');
  assert.equal(endpoints.length, 1, file);
  const gate = component(endpoints[0], 'ApartmentHubGate');
  assert.equal(gate.station, true, file);
  assert(groups.includes(gate.group), file);
  assert(routes.includes(gate.route), file);
  assert(!gate.companies.includes('None'), file);
  assert(gate.companies.length || gate.jobs.length, file);
  assert.equal(component(endpoints[0], 'Transform').anchored, true, file);
}
console.log('Apartment hub: authored layout and typed data preserved; three lifts, seven routed gates, twelve station endpoints validated.');
