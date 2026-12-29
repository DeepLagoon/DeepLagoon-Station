// Shipped bundle/bridge interaction test; real world/financial validation lives in the C# suites.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const root = path.resolve(__dirname, '../..');
const resources = path.join(root, 'Resources/Web/DeepLagoon');
const bundle = path.resolve(process.env.PARKING_REPAIR_BUNDLE_DIR || resources);
const image = 'data:image/png;base64,' + fs.readFileSync(path.join(root, 'Resources/Textures/Objects/Materials/Sheets/metal.rsi/steel.png')).toString('base64');
(async () => {
  const server = http.createServer((req, res) => {
    const relative = new URL(req.url, 'http://localhost').pathname;
    const built = path.resolve(bundle, '.' + relative);
    const fallback = path.resolve(resources, '.' + relative);
    const file = built.startsWith(bundle + path.sep) && fs.existsSync(built) ? built : fallback;
    if (!file.startsWith(bundle + path.sep) && !file.startsWith(resources + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) return res.writeHead(404).end();
    res.setHeader('Content-Type', ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.woff2': 'font/woff2', '.svg': 'image/svg+xml' })[path.extname(file)] || 'application/octet-stream');
    res.end(fs.readFileSync(file));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge', headless: true });
    const page = await browser.newPage({ viewport: { width: 1050, height: 760 } });
    page.setDefaultTimeout(5000);
    const errors = []; page.on('pageerror', error => errors.push(String(error)));
    await page.addInitScript(() => {
      window.__sent = []; const Original = window.Image;
      window.Image = class extends Original { set src(value) {
        if (!value.startsWith('res://deeplagoon/Web/DeepLagoon/bridge?')) { super.src = value; return; }
        const [type, payload] = value.split('?')[1].split('&');
        window.__sent.push({ type: decodeURIComponent(type), payload: JSON.parse(decodeURIComponent(payload)) });
        queueMicrotask(() => this.onload?.(new Event('load')));
      } };
    });
    await page.goto(`http://127.0.0.1:${server.address().port}/interface.html`);
    await page.waitForFunction(() => window.__tguiAppBooted__);
    const repair = { ship: 'owned-ship', parked: true, working: false, remaining: 0, token: '', selectionVersion: 'v1', selected: '',
      parts: [{ id: 't:0:0', name: 'Палуба', kind: 'tiles', geometry: 'floor', x: .5, y: .5, rotation: 0, tile: true, visual: 'steel' },
        { id: 'e:0:0:0', name: 'Стена шаттла', kind: 'structures', geometry: 'wall', x: .5, y: 1.5, rotation: 0, visual: 'steel' }],
      current: [{ id: '', x: 1.5, y: 1.5, rotation: 0, tile: true, geometry: 'floor', visual: 'steel' },
        { id: '', x: 2.5, y: 1.5, rotation: 0, geometry: 'equipment', visual: 'steel' }], visuals: [{ id: 'steel', images: [{ url: image }] }] };
    const data = { id: true, hasShip: true, parked: true, busy: false, shipName: 'Повреждённый корабль', credits: '50000', coins: '100', repairEnabled: false, repair };
    const publish = async () => page.evaluate(data => window.update(JSON.stringify({ type: 'update', payload: {
      replaceData: true, replaceStaticData: true, resetPartialData: true,
      config: { interface: 'ShuttleParking', title: 'Парковка шаттлов', status: 2, window: { key: 'deeplagoon', fancy: false } }, static_data: {}, data,
    } })), data);
    const sent = async action => page.evaluate(action => {
      const { _sequence, _page, ...payload } = window.__sent.filter(m => m.type === 'act/' + action).at(-1)?.payload || {};
      return payload;
    }, action);
    await publish();
    assert.equal(await page.getByRole('button', { name: 'Ремонт шаттла', exact: true }).count(), 0);
    data.repairEnabled = true;
    await publish();
    await page.getByRole('button', { name: 'Ремонт шаттла', exact: true }).click();
    const schematic = page.locator('.ParkingRepair__viewport svg');
    await schematic.waitFor();
    assert.equal(await schematic.locator('image').count(), 0, 'The entire repair map uses navigation geometry without sprites.');
    for (const name of ['−', '+', 'Центр']) assert.equal(await page.getByRole('button', { name, exact: true }).count(), 0);
    assert.equal(await page.locator('.ParkingRepair aside').getByRole('button', { name: 'Починить всё', exact: true }).count(), 1);
    const initialView = await schematic.getAttribute('viewBox');
    await schematic.hover();
    await page.mouse.wheel(0, -100);
    await page.waitForFunction(initial => document.querySelector('.ParkingRepair__viewport svg').getAttribute('viewBox') !== initial, initialView);
    const zoomedView = await schematic.getAttribute('viewBox');
    const mapBox = await schematic.boundingBox();
    await page.mouse.move(mapBox.x + 30, mapBox.y + 30);
    await page.mouse.down({ button: 'right' });
    await page.mouse.move(mapBox.x + 70, mapBox.y + 60);
    await page.mouse.up({ button: 'right' });
    assert.notEqual(await schematic.getAttribute('viewBox'), zoomedView, 'Right-drag pans the schematic.');
    repair.parked = false;
    await publish();
    await page.setViewportSize({ width: 714, height: 760 });
    const hint = await page.locator('.ParkingRepair__parking p').boundingBox();
    const park = await page.locator('.ParkingRepair__parking button').boundingBox();
    const parking = await page.locator('.ParkingRepair__parking').boundingBox();
    assert.ok(park.y >= hint.y + hint.height, 'Parking button sits below the hint.');
    assert.ok(Math.abs(park.x + park.width / 2 - parking.x - parking.width / 2) < 2, 'Parking button is centered.');
    const map = await page.locator('.ParkingRepair__map').boundingBox();
    const actions = await page.locator('.ParkingRepair aside .ShuttleParking__actions').boundingBox();
    assert.ok(actions.x >= map.x + map.width, 'Repair actions remain to the right of the map at the game window width.');
    if (process.env.PARKING_REPAIR_SCREENSHOT) await page.screenshot({ path: process.env.PARKING_REPAIR_SCREENSHOT });
    repair.parked = true;
    await publish();
    await page.getByRole('checkbox', { name: 'Палуба', exact: true }).check();
    assert.equal(await schematic.locator('.ghost.selected').count(), 1);
    assert.equal(await schematic.locator('.ghost:not(.selected)').count(), 1);
    const calculate = page.getByRole('button', { name: 'Рассчитать', exact: true });
    await calculate.click();
    assert.deepEqual(await sent('repairQuote'), { ranges: '0', selectionVersion: 'v1' });
    Object.assign(repair, { token: 'quote-1', selected: 't:0:0', materials: '1000', credits: '3750', coins: '2', seconds: 45 });
    await publish();
    await page.getByRole('dialog', { name: 'Подтверждение ремонта' }).getByRole('radio', { name: /2 LC/ }).check();
    await page.getByRole('button', { name: 'Подтвердить ремонт', exact: true }).click();
    assert.deepEqual(await sent('repairConfirm'), { token: 'quote-1', coins: true });
    await page.getByRole('checkbox', { name: /Стена шаттла/ }).check();
    assert.equal(await page.getByRole('button', { name: 'Подтвердить ремонт' }).count(), 0);
    await calculate.click();
    assert.equal((await sent('repairQuote')).ranges, '0-1');
    Object.assign(repair, { token: 'quote-2', selectionVersion: 'v2', selected: 't:0:0|e:0:0:0' });
    await publish();
    await page.getByRole('dialog', { name: 'Подтверждение ремонта' }).waitFor();
    await page.getByRole('button', { name: 'Отмена', exact: true }).click();
    const confirmedBefore = await page.evaluate(() => window.__sent.filter(m => m.type === 'act/repairConfirm').length);
    await page.getByRole('button', { name: 'Починить всё', exact: true }).click();
    assert.deepEqual(await sent('repairQuote'), { ranges: '0-1', selectionVersion: 'v2' });
    assert.equal(await page.evaluate(() => window.__sent.filter(m => m.type === 'act/repairConfirm').length), confirmedBefore, 'Repair all only requests a quote.');
    Object.assign(repair, { token: 'quote-all', selectionVersion: 'v3', materials: '7999', credits: '29997', coins: '10', seconds: 3600 });
    await publish();
    const dialog = page.getByRole('dialog', { name: 'Подтверждение ремонта' });
    await dialog.waitFor();
    assert.equal(await dialog.getByRole('button', { name: 'Подтвердить ремонт', exact: true }).isDisabled(), true, 'Currency must be chosen before confirmation.');
    assert.match(await dialog.innerText(), /29\s997 кр\./);
    assert.match(await dialog.innerText(), /Работы и комиссия верфи · 21\s998 кр\./);
    assert.match(await dialog.innerText(), /60:00/);
    assert.match(await dialog.innerText(), /10 LC/);
    for (const width of [1050, 580, 360]) {
      await page.setViewportSize({ width, height: 760 });
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `No horizontal document overflow at ${width}px`);
      const box = await dialog.boundingBox();
      assert.ok(box.x >= 0 && box.x + box.width <= width, `Floating confirmation stays inside ${width}px viewport`);
    }
    await dialog.getByRole('radio', { name: /29 997 кр/ }).check();
    await dialog.getByRole('button', { name: 'Подтвердить ремонт', exact: true }).click();
    assert.deepEqual(await sent('repairConfirm'), { token: 'quote-all', coins: false });
    await page.setViewportSize({ width: 714, height: 678 });
    Object.assign(repair, { ship: 'overlap', token: '', selected: '', selectionVersion: 'v4', parts: [
      { id: 'a', name: 'Палуба', kind: 'tiles', geometry: 'floor', x: -1.5, y: .5 },
      { id: 'b', name: 'Шлюз', kind: 'equipment', geometry: 'door', x: -1.5, y: .5, floorId: 'a' },
      { id: 'c', name: 'Кабель', kind: 'equipment', x: -1.25, y: .4, floorId: 'a' },
      { id: 'd', name: 'Окно', kind: 'structures', x: 2.5, y: 1.5 },
    ] });
    await publish();
    const overlap = schematic.locator('[data-cell="-2, 0"]');
    const single = schematic.locator('[data-cell="2, 1"]');
    await single.click();
    await page.getByText('Выбрано 1 из 4').waitFor();
    await single.click();
    assert.ok(await calculate.isDisabled());
    await overlap.hover();
    assert.match(await page.locator('.ParkingRepair__readout').innerText(), /Шлюз.*Кабель.*-2, 0/);
    assert.equal(await page.locator('.ParkingRepair__item.active').count(), 3);
    await overlap.click();
    const door = page.getByRole('checkbox', { name: /Шлюз/ });
    const wire = page.getByRole('checkbox', { name: /Кабель/ });
    await door.check();
    await page.getByText('Выбрано 2 из 4').waitFor();
    assert.ok(await page.getByRole('checkbox', { name: /авто/ }).isDisabled());
    assert.equal(await schematic.locator('.partial').count(), 1);
    await wire.check();
    await door.uncheck();
    await page.getByText('Выбрано 2 из 4').waitFor();
    await wire.uncheck();
    assert.ok(await calculate.isDisabled(), 'The last dependent releases its floor.');
    await page.getByRole('button', { name: 'Выбрать все', exact: true }).click();
    await door.uncheck();
    await wire.uncheck();
    await page.getByText('Выбрано 1 из 4').waitFor();
    await page.getByRole('button', { name: 'Сбросить', exact: true }).click();
    await page.getByRole('button', { name: /Список/ }).click();
    const search = page.getByRole('searchbox');
    await search.fill('шЛюЗ');
    assert.equal(await page.locator('.ParkingRepair__item').count(), 1);
    await door.hover();
    assert.equal(await schematic.locator('.ParkingRepair__highlight').count(), 1);
    await door.check();
    await calculate.click();
    assert.deepEqual(await sent('repairQuote'), { ranges: '0-1', selectionVersion: 'v4' });
    Object.assign(repair, { selected: 'a|b', token: 'quote-door', selectionVersion: 'v5' });
    await publish();
    await dialog.waitFor();
    assert.match(await dialog.innerText(), /палуба.*1/);
    await dialog.getByRole('button', { name: 'Отмена' }).click();
    await calculate.click();
    await door.uncheck();
    Object.assign(repair, { token: 'quote-late', selectionVersion: 'v6' });
    await publish();
    await page.getByText('Выбрано 0 из 4').waitFor();
    assert.equal(await dialog.count(), 0, 'Late quote cannot confirm a changed choice.');
    await search.fill('');
    const saved = repair.parts;
    repair.parts = Array.from({ length: 350 }, (_, x) => ({ id: 'bulk-' + x, kind: 'tiles', name: 'Палуба', x, y: 1 }));
    await publish();
    await page.getByText('Выбрано 0 из 350').waitFor();
    const list = page.locator('.ParkingRepair__selection');
    await list.getByRole('button', { name: /Палуба.*350/ }).click();
    assert.ok(await list.evaluate(el => el.scrollHeight > el.clientHeight), 'Long lists scroll inside the panel.');
    assert.ok((await calculate.boundingBox()).y < 630, 'Actions fit without scrolling the whole console.');
    assert.equal(await list.locator('.ParkingRepair__item').count(), 60);
    await list.getByRole('button', { name: 'Показать ещё' }).click();
    assert.equal(await list.locator('.ParkingRepair__item').count(), 120);
    repair.parts = saved;
    Object.assign(repair, { working: true, token: '', finishAtMs: Date.now() + 70000 });
    await publish();
    await page.getByText(/Идёт ремонт/).waitFor();
    assert.ok(await door.isDisabled());
    Object.assign(repair, { working: false, selected: '', parts: [] });
    await publish();
    await page.getByText(/Нет доступных/).waitFor();
    assert.equal(await calculate.count(), 0);
    data.repairEnabled = false;
    await publish();
    await page.getByRole('button', { name: 'Ремонт шаттла', exact: true }).waitFor({ state: 'detached' });
    assert.equal(await page.getByRole('button', { name: 'Ремонт шаттла', exact: true }).count(), 0);
    assert.equal(await page.locator('.ParkingRepair').count(), 0);
    assert.deepEqual(errors, []);
    console.log('Parking repair shipped bundle: selection, compact ranges, exact confirmation, stale-choice lock and responsive layout passed.');
  } finally { if (browser) await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
