import { useEffect, useRef } from 'react';
import { ConsoleKey as Key, RadarScope } from '../components/ShipConsoleFrame';
import { spriteLayers, spriteBounds } from './gridEditorSprites.mjs';
import { tintSprite } from './gridEditorTint.mjs';
import './ShuttlePilotPanel.scss';

// Compose actual native sprite layers once per appearance change, then trim
// transparent margins. Large artillery and small guns use the same card size.
const WeaponSprite = ({ images = [] }) => {
  const ref = useRef(null);
  const signature = JSON.stringify(images);
  useEffect(() => {
    let cancelled = false;
    const item = { kind: 'entity', x: 0, y: 0, rotation: 0 };
    const visual = { images: JSON.parse(signature) };
    if (!visual.images.length) return;
    const layers = spriteLayers(item, visual), bounds = spriteBounds(item, visual);
    const scale = Math.min(64, 512 / Math.max(bounds.right - bounds.left, bounds.top - bounds.bottom, 1));
    const loaded = layers.map(layer => new Promise(resolve => {
      const image = new Image(); image.onload = () => resolve(image); image.onerror = () => resolve(null); image.src = layer.image.url;
    }));
    Promise.all(loaded).then(textures => {
      if (cancelled || !ref.current) return;
      const sheet = document.createElement('canvas');
      sheet.width = Math.max(1, Math.ceil((bounds.right - bounds.left) * scale));
      sheet.height = Math.max(1, Math.ceil((bounds.top - bounds.bottom) * scale));
      const ctx = sheet.getContext('2d'); ctx.imageSmoothingEnabled = false;
      layers.forEach((layer, index) => {
        let image = textures[index]; if (!image) return;
        if (layer.image.color && !['#ffffff', '#ffffffff'].includes(layer.image.color.toLowerCase())) image = tintSprite(image, layer.image.color);
        ctx.save();
        ctx.setTransform(scale * layer.a, -scale * layer.b, -scale * layer.c, scale * layer.d,
          (layer.x - bounds.left) * scale, (bounds.top - layer.y) * scale);
        ctx.drawImage(image, -layer.width / 2, -layer.height / 2, layer.width, layer.height); ctx.restore();
      });
      const pixels = ctx.getImageData(0, 0, sheet.width, sheet.height).data;
      let left = sheet.width, top = sheet.height, right = -1, bottom = -1;
      for (let y = 0; y < sheet.height; y++) for (let x = 0; x < sheet.width; x++) if (pixels[(y * sheet.width + x) * 4 + 3]) {
        left = Math.min(left, x); top = Math.min(top, y); right = Math.max(right, x); bottom = Math.max(bottom, y);
      }
      const canvas = ref.current; canvas.width = 96; canvas.height = 96;
      const out = canvas.getContext('2d'); out.imageSmoothingEnabled = false;
      if (right < left) return;
      const width = right - left + 1, height = bottom - top + 1, fit = 86 / Math.max(width, height);
      out.drawImage(sheet, left, top, width, height, (96 - width * fit) / 2, (96 - height * fit) / 2, width * fit, height * fit);
    });
    return () => { cancelled = true; };
  }, [signature]);
  return <canvas ref={ref} aria-hidden="true" />;
};

export const ShuttlePilotPanel = ({ nav, weapons, shield, act }) => {
  const entries = weapons.hasWeapons ? weapons.entries || [] : [];
  const cards = useRef(null), sendLayout = useRef(act);
  const cardIds = entries.map(weapon => weapon.id).join(';');
  sendLayout.current = act;
  useEffect(() => {
    const pane = cards.current;
    let frame = 0, last;
    const report = () => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => {
        const clip = pane?.getBoundingClientRect();
        const visible = [...(pane?.querySelectorAll('[data-weapon-id]') || [])].flatMap(button => {
          const box = button.getBoundingClientRect();
          const x = Math.max(0, box.left, clip.left), y = Math.max(0, box.top, clip.top);
          const right = Math.min(innerWidth, box.right, clip.right), bottom = Math.min(innerHeight, box.bottom, clip.bottom);
          return right > x && bottom > y ? [[button.dataset.weaponId,
            (x / innerWidth).toFixed(5), (y / innerHeight).toFixed(5),
            ((right - x) / innerWidth).toFixed(5), ((bottom - y) / innerHeight).toFixed(5)].join(',')] : [];
        }).slice(0, 256).join(';');
        if (visible !== last) { last = visible; sendLayout.current('weaponLayout', { cards: visible }); }
      });
    };
    const observer = new ResizeObserver(report);
    if (pane) observer.observe(pane);
    window.addEventListener('resize', report); window.addEventListener('scroll', report, true);
    report();
    return () => { observer.disconnect(); cancelAnimationFrame(frame); window.removeEventListener('resize', report); window.removeEventListener('scroll', report, true); };
  }, [cardIds]);
  const send = (id, value) => act('nav', { id, ...(value === undefined ? {} : { value: String(value) }) });
  const health = Math.max(0, Math.min(1, shield.health || 0));
  const shieldStatus = !shield.powered ? 'Нет питания' : shield.overload > 0 ? `Перегрузка: ${Math.ceil(shield.overload)} с`
    : shield.recharging && health < 1 ? 'Восстановление' : shield.active ? 'Щит активен' : 'Щит отключён';
  return <main className={`ShuttlePilot${entries.length ? ' ShuttlePilot--armed' : ''}`}>
    {entries.length > 0 && <aside ref={cards} className="ShuttlePilot__weapons" aria-label="Вооружение"><div className="ShuttlePilot__weapon-grid">
      {entries.map(weapon => <div className="ShuttlePilot__weapon-slot" key={weapon.id}>
        <Key className={`ShuttlePilot__card ${weapon.selected ? 'is-selected' : ''}`} data-type={weapon.type} data-weapon-id={weapon.id}
          aria-label={weapon.name} selected={weapon.selected} disabled={weapon.disabled}
          title={`${weapon.name}${weapon.reloadSeconds > 0 ? ` · Готовность через ${weapon.reloadSeconds.toFixed(1)} с` : ' · Готово'}\nСКМ: назначить клавишу`}
          onMouseDown={event => { if (event.button === 1) event.preventDefault(); }}
          onAuxClick={event => { if (event.button === 1) { event.preventDefault(); act('weaponBind', { id: weapon.id }); } }}
          onClick={event => act('weapon', { id: weapon.id, scope: event.shiftKey ? event.ctrlKey ? 'all' : 'category' : 'single' })}>
          <WeaponSprite images={weapon.images} />
          <span className="ShuttlePilot__reload" aria-label="Готовность орудия"><i style={{ width: `${(weapon.reload ?? 1) * 100}%` }} /></span>
        </Key><span className="ShuttlePilot__key" title={weapon.keyLabel}>{weapon.keyLabel || ''}</span>
      </div>)}
    </div></aside>}
    <div className="ShuttlePilot__flight">
      <div className={`ShuttlePilot__radar-row${shield.present ? ' ShuttlePilot__radar-row--shield' : ''}`}>
        {shield.present && <div className="ShuttlePilot__shield" style={{ '--shield-color': `hsl(${health * 120} 70% 55%)` }}
          title={`${shieldStatus} · ${Math.round(health * 100)}% · ${Math.round((shield.draw || 0) / 1000)} кВт`}>
          <span>ЩИТ</span><b>{Math.round(health * 100)}%</b>
          <div className="ShuttlePilot__shield-track" role="meter" aria-label="Прочность щита" aria-valuenow={Math.round(health * 100)} aria-valuemin="0" aria-valuemax="100">
            <i style={{ height: `${health * 100}%` }} />
          </div>
        </div>}
        <RadarScope bare />
      </div>
      <footer className="ShuttlePilot__controls">
        <div className="ShuttlePilot__drive">{!nav.station && ['Свободный ход', 'Торможение', 'Парковка'].map((label, index) =>
          <Key key={label} selected={nav.dampener === index} disabled={index === 2 && nav.ftl} onClick={() => send('dampener', index)}>{label}</Key>)}</div>
        <div className="ShuttlePilot__ports" aria-label="Сетевые порты">{(nav.ports || []).map(port => <Key key={port.id} disabled={port.disabled}
          title={port.name} onClick={() => send('port', port.id)}>{port.name || `Порт ${port.id}`}</Key>)}</div>
        <div className="ShuttlePilot__switches"><Key selected={nav.iff} onClick={() => send('iff')}>IFF</Key>
          <Key selected={nav.details} onClick={() => send('details')}>Подробно</Key><Key selected={nav.docks} onClick={() => send('docks')}>Доки</Key></div>
        <Key onClick={() => act('pilotSettings')}>Настройки</Key>
      </footer>
    </div>
  </main>;
};
