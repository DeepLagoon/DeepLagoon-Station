const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const resources = path.resolve(__dirname, '../../Resources/Web/DeepLagoon');
(async () => {
  const server = http.createServer((req, res) => {
    const file = path.resolve(resources, '.' + new URL(req.url, 'http://localhost').pathname);
    if (!file.startsWith(resources + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) return res.writeHead(404).end();
    res.setHeader('Content-Type', ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.png': 'image/png', '.webp': 'image/webp' })[path.extname(file)] || 'application/octet-stream');
    res.end(fs.readFileSync(file));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch({ channel: 'msedge', headless: true });
    const page = await browser.newPage({ viewport: { width: 1060, height: 740 } });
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
    const data = { mode: 0, nav: { name: 'Тестовый шаттл', designation: 'TEST', dampener: 1, ports: Array.from({ length: 8 }, (_, id) => ({ id, name: `Порт ${id}` })) },
      weapons: { available: true, hasWeapons: true, status: 'Подключено', entries: Array.from({ length: 100 }, (_, id) => ({ id: `gun${id}`, name: `Орудие ${id}` })) },
      map: { status: 'Готово', search: '', destinations: Array.from({ length: 100 }, (_, id) => ({ id: `destination-${id}`, name: `Объект ${id}` })) } };
    const publish = () => page.evaluate(data => window.update(JSON.stringify({ type: 'update', payload: {
      replaceData: true, replaceStaticData: true, resetPartialData: true,
      config: { interface: 'ShuttleConsole', title: 'Шаттл', status: 2, window: { key: 'deeplagoon', fancy: false } }, static_data: {}, data,
    } })), data);
    await publish();
    await page.getByRole('button', { name: 'Орудия', exact: true }).click();
    for (const width of [1060, 760]) {
      await page.setViewportSize({ width, height: 740 });
      await page.waitForTimeout(100);
      const left = await page.locator('.ShuttleConsole__weapon-dock').boundingBox();
      const radar = await page.locator('.ShuttleConsole__scope').boundingBox();
      const right = await page.locator('.ShuttleConsole__control-dock').boundingBox();
      assert.ok(left.x + left.width <= radar.x + 1 && radar.x + radar.width <= right.x + 1, 'Weapons, radar and piloting controls must be independent columns.');
      assert.ok(right.x + right.width <= width && radar.width > 100);
    }
    const parking = page.getByRole('button', { name: 'Парковка', exact: true });
    const original = await parking.boundingBox();
    await page.locator('.ShuttleConsole__weapon-scroll').evaluate(el => { el.scrollTop = el.scrollHeight; });
    await page.locator('.ShuttleConsole__sidebar-scroll').evaluate(el => { el.scrollTop = el.scrollHeight; });
    assert.deepEqual(await parking.boundingBox(), original);
    await parking.click();
    await page.locator('.ShuttleConsole__weapon-dock').getByRole('button', { name: 'Орудие 99', exact: true }).click();
    assert.equal(await page.evaluate(() => window.__sent.some(m => m.type === 'act/weapon' && m.payload.id === 'gun99')), true);
    await page.getByRole('button', { name: 'Скрыть орудия', exact: true }).click();
    assert.equal(await page.locator('.ShuttleConsole__weapon-dock').count(), 0);
    data.mode = 1; await publish();
    const autopilot = page.getByRole('button', { name: 'Автопилот', exact: true });
    const before = await autopilot.boundingBox();
    await page.locator('.ShuttleConsole__sidebar-scroll').evaluate(el => { el.scrollTop = el.scrollHeight; });
    assert.deepEqual(await autopilot.boundingBox(), before);
    await autopilot.click();
    await page.getByRole('textbox', { name: 'Найти объект сектора', exact: true }).fill('Госпиталь');
    assert.equal(await page.evaluate(() => window.__sent.some(m => m.type === 'act/map' && m.payload.id === 'search' && m.payload.value === 'Госпиталь')), true);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    assert.deepEqual(errors, []);
    console.log('Shuttle controls: left weapon dock, 100-item independent scrolling, pinned piloting/FTL controls, search bridge and 760/1060 layouts passed.');
  } finally { await browser?.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
