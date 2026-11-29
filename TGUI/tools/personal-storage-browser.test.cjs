// Exercises the shipped interface and the actual signed-WebView bridge contract in a headless browser.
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
    res.setHeader('Content-Type', ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.woff2': 'font/woff2' })[path.extname(file)] || 'application/octet-stream');
    res.end(fs.readFileSync(file));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge', headless: true });
    const page = await browser.newPage({ viewport: { width: 720, height: 720 } });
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
    const labels = { description: 'Личный склад; содержимое очищается в конце раунда, ячейки постоянные.',
      'deposit-help': 'Один предмет с содержимым — одна ячейка.', capacity: 'Занято ячеек',
      expand: '+10 ячеек навсегда — 5 LC', withdraw: 'Забрать', refresh: 'Обновить',
      empty: 'Склад пуст.', previous: 'Назад', next: 'Далее', working: 'Перенос выполняется.' };
    const token = '018fa990-60e1-7baa-8b44-b3bcf1d85f5f';
    const data = { labels, available: true, busy: false, capacity: 60, count: 51, page: 0, pages: 2,
      expandToken: token, items: [{ id: 'saved-item', name: 'ДлинноеНазвание'.repeat(30), quantity: 100, busy: false }] };
    const publish = () => page.evaluate(data => window.update(JSON.stringify({ type: 'update', payload: {
      replaceData: true, replaceStaticData: true, resetPartialData: true,
      config: { interface: 'PersonalStorage', title: 'Личный склад', status: 2,
        window: { key: 'deeplagoon', fancy: false } }, static_data: {}, data,
    } })), data);
    const sent = type => page.evaluate(type => window.__sent.filter(m => m.type === 'act/' + type).map(m => {
      const { _sequence, _page, ...payload } = m.payload; return payload;
    }), type);
    await publish();
    await page.getByRole('button', { name: 'Забрать', exact: true }).click();
    assert.deepEqual((await sent('withdraw')).at(-1), { id: 'saved-item' });
    await page.getByRole('button', { name: labels.expand, exact: true }).click();
    assert.deepEqual((await sent('expand')).at(-1), { token });
    await page.getByRole('button', { name: 'Далее', exact: true }).click();
    assert.deepEqual((await sent('refresh')).at(-1), { page: 1 });
    for (const width of [720, 360]) {
      await page.setViewportSize({ width, height: 720 });
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'Long metadata must wrap on narrow screens.');
    }
    data.busy = true; await publish();
    assert.equal(await page.getByRole('button', { name: 'Забрать', exact: true }).isDisabled(), true);
    assert.equal(await page.getByRole('button', { name: labels.expand, exact: true }).isDisabled(), true);
    data.busy = false; data.items = []; data.count = 0; data.pages = 1; await publish();
    assert.equal(await page.getByText(labels.empty, { exact: true }).isVisible(), true);
    assert.deepEqual(errors, []);
    console.log('Personal storage: metadata wrapping, permanent-slot price, token/withdraw/page bridge, busy controls and empty state passed.');
  } finally { await browser?.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
