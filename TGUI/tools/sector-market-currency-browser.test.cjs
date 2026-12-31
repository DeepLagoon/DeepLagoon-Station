const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const root = path.resolve(__dirname, '../../Resources/Web/DeepLagoon');
(async () => {
  const server = http.createServer((req, res) => {
    const file = path.resolve(root, '.' + new URL(req.url, 'http://localhost').pathname);
    if (!file.startsWith(root + path.sep) || !fs.existsSync(file)) return res.writeHead(404).end();
    res.setHeader('Content-Type', ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css' })[path.extname(file)] || 'application/octet-stream');
    res.end(fs.readFileSync(file));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge', headless: true });
    const page = await browser.newPage({ viewport: { width: 1100, height: 760 } });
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
    const labels = { title: 'Объявления сектора', board: 'Рынок', create: 'Разместить', mine: 'Мои объявления', deliveries: 'Получение', basket: 'Корзина',
      currency: 'Валюта', wallet: 'Кошелёк', price: 'Цена', confirm: 'Подтвердить', buy: 'Купить', back: 'Назад', 'confirm-buy': 'Подтвердите покупку',
      'create-sale': 'Продать', 'create-buy': 'Заказать', description: 'Описание', pallet: 'Поддон', sell: 'Опубликовать',
      'balance-label': 'На счету', 'total-label': 'Итого', 'per-lot': 'За лот', cards: 'Карточки', list: 'Список' };
    const data = { labels, ready: true, statusKey: 'ready', section: 'catalog', currency: 'goida', wallet: 'ABC123', cryptoBalance: '12.345 GOI',
      bank: '$75000', currencies: [{ id: 'spessos', name: 'Спессо' }, { id: 'contrib', name: 'CTB' }, { id: 'ideas', name: 'IDEA' }, { id: 'goida', name: 'GOI' }],
      groupOpen: true, selected: 'lot', offers: [{ id: 'lot', name: 'Сталь', prototype: 'SheetSteel', money: '0.123 GOI', units: 3, condition: 100, character: 'Продавец' }],
      draft: { price: '0.001', valid: true, total: '0.001 GOI' } };
    const publish = () => page.evaluate(data => window.update(JSON.stringify({ type: 'update', payload: { replaceData: true, replaceStaticData: true,
      config: { interface: 'SectorMarket', title: 'Объявления сектора', status: 2, window: { key: 'deeplagoon', fancy: false } }, data } })), data);
    const actions = type => page.evaluate(type => window.__sent.filter(m => m.type === 'act/' + type).map(m => m.payload), type);
    await publish();
    assert.match(await page.locator('.SectorMarket__wallet').innerText(), /ABC123[\s\S]*12.345 GOI/);
    await page.locator('.SectorMarket__currency').getByRole('combobox').click();
    await page.getByRole('option', { name: 'IDEA', exact: true }).click();
    assert.equal((await actions('currency')).at(-1).value, 'ideas');
    await page.getByRole('button', { name: 'Купить', exact: true }).click();
    assert.equal((await actions('prepare')).at(-1).id, 'lot');
    assert.equal((await actions('confirm')).length, 0);
    data.confirm = 'lot'; await publish();
    assert.match(await page.locator('[role="dialog"]').innerText(), /0.123 GOI/);
    await page.getByRole('button', { name: 'Подтвердить', exact: true }).click();
    assert.equal((await actions('confirm')).length, 1);
    data.confirm = ''; data.section = 'create'; await publish();
    const price = page.getByLabel('Цена', { exact: true });
    await price.fill('0.007');
    assert.equal((await actions('price')).at(-1).value, '0.007');
    const locale = fs.readFileSync(path.resolve(root, '../../Locale/ru-RU/_DeepLagoon/economy.ftl'), 'utf8');
    for (const [, key, text] of locale.matchAll(/^dl-trade-(active-offers|limits-[\w-]+)\s*=\s*(.+)$/gm))
      labels[key] = text.trim().replace('{ $limit }', '8 000');
    labels.limits = [50, 100, 150, 300].map((limit, i) => ({ name: labels['limits-tier-' + i], limit }));
    labels.marketplace = 'Маркетплейс';
    const counter = page.locator('.SectorMarket__limit');
    for (const [width, readOnly, activeOffers, offerLimit] of [[1100, false, 47, 150], [440, true, 300, 300]]) {
      await page.setViewportSize({ width, height: 610 });
      Object.assign(data, { section: 'catalog', readOnly, activeOffers, offerLimit, total: 1 });
      await publish();
      await counter.waitFor();
      assert.ok((await counter.innerText()).includes(activeOffers + '/' + offerLimit));
      assert.equal(await counter.getAttribute('data-full'), String(activeOffers === offerLimit));
      assert.ok(await counter.evaluate(el => el.getBoundingClientRect().right <= innerWidth));
      const marketActions = () => page.evaluate(() => window.__sent.filter(message => message.type.startsWith('act/')).length);
      const before = await marketActions();
      await counter.click();
      const dialog = page.getByRole('dialog', { name: labels['limits-title'] });
      assert.equal(await dialog.locator('dd').count(), 4);
      assert.equal(await dialog.locator('[data-current=true] dd').innerText(), String(offerLimit));
      assert.ok((await dialog.innerText()).includes('8 000'));
      assert.ok(await dialog.evaluate(el => el.scrollWidth <= el.clientWidth));
      await dialog.getByRole('button', { name: labels['limits-close'] }).click();
      await dialog.waitFor({ state: 'hidden' });
      assert.equal(await marketActions(), before, 'Limit details are local and must not submit actions.');
    }
    assert.deepEqual(errors, []);
    console.log('SectorMarket currency, price confirmation, decimal input and listing limits on the console and PDA passed.');
  } finally { if (browser) await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; });
