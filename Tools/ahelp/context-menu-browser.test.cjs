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
      writable: false, historyMode: true, focusComposer: false, round: 'round-a', ticket: 'conversation-a',
      lines: [
        { id: 101, author: 'First author', color: '#ffffff', at: '12:00', text: 'First message' },
        { id: 102, author: 'Second author', color: '#ffffff', at: '12:01', text: 'Second message' },
      ],
    };
    const publish = patch => page.evaluate(data => window.update(JSON.stringify({ type: 'update', payload: {
      replaceData: true, replaceStaticData: true, resetPartialData: true,
      config: { interface: 'AhelpTicket', status: 2, window: { key: 'ahelp-context-test', fancy: false } }, data,
    } })), { ...state, ...patch });
    await publish();
    await page.getByText('First author', { exact: true }).click({ button: 'right' });
    await page.waitForFunction(() => window.__sent.some(m => m.type === 'act/context-menu' && m.payload.id === 101));
    await page.getByText('Second message', { exact: true }).click({ button: 'right' });
    await page.waitForFunction(() => window.__sent.some(m => m.type === 'act/context-menu' && m.payload.id === 102));
    let requests = await page.evaluate(() => window.__sent.filter(m => m.type === 'act/context-menu')
      .map(m => { const { _page, _sequence, ...payload } = m.payload; return payload; }));
    assert.deepEqual(requests, [
      { id: 101, round: 'round-a', conversation: 'conversation-a' },
      { id: 102, round: 'round-a', conversation: 'conversation-a' },
    ], 'The native client must resolve the author from the visible message ID, not an arbitrary supplied player GUID');
    await publish({ round: 'round-b', ticket: 'conversation-b' });
    await page.getByText('First message', { exact: true }).click({ button: 'right' });
    await page.waitForFunction(() => window.__sent.some(m => m.type === 'act/context-menu' && m.payload.round === 'round-b'));
    requests = await page.evaluate(() => window.__sent.filter(m => m.type === 'act/context-menu')
      .map(m => { const { _page, _sequence, ...payload } = m.payload; return payload; }));
    assert.deepEqual(requests.at(-1), { id: 101, round: 'round-b', conversation: 'conversation-b' });
    assert.deepEqual(errors, []);
    console.log('PASS: right-click on author and message, archived history and conversation-bound native menu requests.');
  } finally {
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
