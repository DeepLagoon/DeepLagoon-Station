const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const root = path.resolve(__dirname, '../../Resources/Web/DeepLagoon');

(async () => {
  const server = http.createServer((request, response) => {
    const file = path.resolve(root, '.' + new URL(request.url, 'http://localhost').pathname);
    if (!file.startsWith(root + path.sep) || !fs.existsSync(file)) return response.writeHead(404).end();
    response.setHeader('Content-Type', ({ '.html': 'text/html', '.js': 'application/javascript', '.css': 'text/css' })[path.extname(file)] || 'application/octet-stream');
    response.end(fs.readFileSync(file));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch({ channel: 'msedge', headless: true });
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(String(error)));
    await page.addInitScript(() => {
      window.__sent = [];
      const NativeImage = window.Image;
      window.Image = class extends NativeImage {
        set src(value) {
          if (!value.startsWith('res://deeplagoon/Web/DeepLagoon/bridge?')) { super.src = value; return; }
          const [type, payload] = value.split('?')[1].split('&');
          window.__sent.push({ type: decodeURIComponent(type), payload: JSON.parse(decodeURIComponent(payload)) });
          queueMicrotask(() => this.onload?.(new Event('load')));
        }
      };
    });
    await page.goto(`http://127.0.0.1:${server.address().port}/interface.html`);
    await page.waitForFunction(() => window.__tguiAppBooted__);
    const state = {
      available: true, mode: 'appearance', dirty: true, name: 'Test character', age: 30,
      species: 'Human', customSpeciesName: '', maxCustomSpeciesNameLength: 64,
      sex: 0, gender: 0, height: 1, width: 1, minAge: 18, maxAge: 120,
      appearance: {}, previewSlots: [], previewHands: [], bodyFeatures: [], physiology: [],
      hairOptions: [], beardOptions: [], skinColor: '#ffffff', eyeColor: '#777777',
      tabs: [{ id: '0', mode: 'appearance', name: 'Основное' }],
      speciesOptions: [{ id: 'Human', name: 'Человек' }], sexOptions: [], genderOptions: [],
      erp: 0, noncon: 0, vore: 0,
      spawn: 0, spawnLabel: 'Место появления',
      spawnHint: 'При позднем входе можно появиться в своей квартире.',
      spawnOptions: [{ id: '0', name: 'Станция (возле крио)' }, { id: '3', name: 'Квартира' }],
    };
    const publish = patch => page.evaluate(data => window.update(JSON.stringify({ type: 'update', payload: {
      replaceData: true, replaceStaticData: true, resetPartialData: true,
      config: { interface: 'CharacterEditor', status: 2, window: { key: 'spawn-test', fancy: false } }, data,
    } })), { ...state, ...patch });
    await publish();
    const dropdown = page.locator('[aria-label="Место появления"]');
    await dropdown.waitFor();
    assert.match(await dropdown.innerText(), /Станция \(возле крио\)/);
    await dropdown.click();
    assert.equal(await page.locator('.Dropdown__menuentry').count(), 2);
    await page.getByText('Квартира', { exact: true }).click();
    await page.waitForFunction(() => window.__sent.some(m => m.type === 'act/spawn' && m.payload.value === '3'));
    await publish({ spawn: 3 });
    assert.match(await dropdown.innerText(), /Квартира/);
    await page.getByRole('button', { name: 'Сохранить', exact: true }).click();
    await page.waitForFunction(() => window.__sent.some(m => m.type === 'act/save'));
    await publish({ spawn: 3, dirty: false });
    assert.match(await dropdown.innerText(), /Квартира/, 'The saved selection must survive native acknowledgement');
    await publish({ name: 'Second character', spawn: 0, dirty: false });
    assert.match(await dropdown.innerText(), /Станция \(возле крио\)/, 'Switching characters must show that character\'s own preference');
    await publish({ spawn: 3 });
    await dropdown.click();
    await page.locator('.Dropdown__menuentry').getByText('Станция (возле крио)', { exact: true }).click();
    await page.waitForFunction(() => window.__sent.some(m => m.type === 'act/spawn' && m.payload.value === '0'));
    assert.deepEqual(errors, []);
    console.log('PASS: main-page spawn dropdown, both choices, save acknowledgement and character switching.');
  } finally {
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
