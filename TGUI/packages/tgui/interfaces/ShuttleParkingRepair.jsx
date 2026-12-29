import { useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useBackend } from '../backend';
import './ShuttleParkingRepair.scss';

const categories = [
  ['tiles', 'Палуба'],
  ['structures', 'Конструкции'],
  ['equipment', 'Оборудование'],
];
const duration = seconds => `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
const amount = value => String(value).replace(/\B(?=(\d{3})+(?!\d))/g, '\u00a0');
const coordinates = part => `${Math.floor(part.x)}, ${Math.floor(part.y)}`;
const serverSelection = repair => new Set((repair.selected || '').split('|').filter(Boolean));
const same = (left, right) => left.size === right.size && [...left].every(id => right.has(id));

function selectionPayload({ parts, selectionVersion }, selection) {
  // Indices always refer to the unfiltered snapshot, never to display order.
  const ranges = [];
  for (let i = 0; i < parts.length; i++) {
    if (!selection.has(parts[i].id)) continue;
    const first = i;
    while (i + 1 < parts.length && selection.has(parts[i + 1].id)) i++;
    ranges.push(first === i ? String(i) : `${first}-${i}`);
  }
  const compact = ranges.join(',');
  if (compact.length <= 6000) return { ranges: compact, selectionVersion };
  const bitmap = new Uint8Array(Math.ceil(parts.length / 8));
  parts.forEach((part, i) => { if (selection.has(part.id)) bitmap[i >> 3] |= 1 << (i & 7); });
  return { bits: btoa(String.fromCharCode(...bitmap)), selectionVersion };
}

function groupCells(parts) {
  const cells = new Map();
  for (const part of parts) {
    const key = coordinates(part);
    if (!cells.has(key)) cells.set(key, []);
    cells.get(key).push(part);
  }
  return cells;
}

function shipDrawing(current, parts) {
  let left = Infinity, bottom = Infinity, right = -Infinity, top = -Infinity;
  for (const p of [...current, ...parts]) {
    left = Math.min(left, p.x);
    bottom = Math.min(bottom, p.y);
    right = Math.max(right, p.x);
    top = Math.max(top, p.y);
  }
  if (!Number.isFinite(left)) left = bottom = right = top = 0;
  // Batch intact geometry into paths so moving over a large ship stays inexpensive.
  const paths = { floor: [], wall: [], door: [], equipment: [] };
  for (const p of current) {
    const kind = p.geometry || (p.tile ? 'floor' : 'equipment');
    const x = p.x, y = -p.y;
    if (kind === 'floor') paths.floor.push(`M${x - .5} ${y - .5}h1v1h-1Z`);
    else if (kind === 'wall') paths.wall.push(`M${x - .47} ${y - .47}h.94v.94h-.94ZM${x - .47} ${y - .47}l.94 .94`);
    else if (kind === 'door') paths.door.push(`M${x - .34} ${y - .34}h.68v.68h-.68ZM${x} ${y}`
      + (Math.abs(Math.sin(p.rotation || 0)) > .7 ? 'm-.34 0h.68' : 'm0 -.34v.68'));
    else paths.equipment.push(`M${x - .22} ${y - .22}h.44v.44h-.44Z`);
  }
  return {
    x: (left + right) / 2, y: -(top + bottom) / 2,
    w: right - left + 3, h: top - bottom + 3,
    shapes: Object.entries(paths).map(([kind, d]) => <path key={kind} className={kind} d={d.join('')} />),
  };
}

const overview = { x: 0, y: 0, zoom: 1 };

function RepairMap({ repair, cells, chosen, active, focus, hover, pick }) {
  const viewport = useRef(null);
  const drag = useRef(null);
  const [view, setView] = useState(overview);
  const drawing = useMemo(() => shipDrawing(repair.current || [], repair.parts), [repair.current, repair.parts]);
  const { w, h, x, y } = drawing;
  useEffect(() => {
    const svg = viewport.current;
    const wheel = event => {
      event.preventDefault();
      const bounds = svg.getBoundingClientRect();
      const scale = Math.max(w / bounds.width, h / bounds.height);
      setView(last => {
        const zoom = Math.max(1, Math.min(24, last.zoom * (event.deltaY < 0 ? 1.2 : 1 / 1.2)));
        if (zoom === 1) return overview;
        const shift = scale * (1 / last.zoom - 1 / zoom);
        return { zoom, x: last.x + (event.clientX - bounds.left - bounds.width / 2) * shift,
          y: last.y + (event.clientY - bounds.top - bounds.height / 2) * shift };
      });
    };
    svg.addEventListener('wheel', wheel, { passive: false });
    return () => svg.removeEventListener('wheel', wheel);
  }, [w, h]);
  const markers = useMemo(() => [...cells].map(([key, entries]) => {
    const count = entries.filter(p => chosen.has(p.id)).length;
    const state = count === 0 ? 'lost' : count === entries.length ? 'selected' : 'partial';
    const p = entries[0];
    return <g key={key} data-cell={key} className={`ghost ${state}`}
      transform={`translate(${Math.floor(p.x) + .5} ${-Math.floor(p.y) - .5})`}>
      <rect x={-.5} y={-.5} width="1" height="1" />
      <path d={state === 'lost' ? 'M-.22 -.22L.22 .22M-.22 .22L.22 -.22'
        : state === 'partial' ? 'M-.24 0H.24' : 'M-.28 0L-.06 .22L.29 -.23'} />
      {entries.length > 1 && <circle cx=".34" cy="-.34" r=".09" />}
    </g>;
  }), [cells, chosen]);
  const entry = cells.get(active || focus);
  const p = entry?.[0];
  const info = entry && `${entry.map(part => part.name).join(' · ')}  [${active || focus}]`;
  const cellAt = e => e.target.closest('[data-cell]')?.dataset.cell || '';
  const width = w / view.zoom, height = h / view.zoom;
  return <div className="ParkingRepair__map">
    <div className="ParkingRepair__viewport">
      <svg ref={viewport} role="img" aria-label="Схема шаттла"
        viewBox={`${x - width / 2 + view.x} ${y - height / 2 + view.y} ${width} ${height}`}
        onContextMenu={e => e.preventDefault()}
        onPointerDown={e => {
          if (e.button !== 2) return;
          e.currentTarget.setPointerCapture(e.pointerId);
          drag.current = { x: e.clientX, y: e.clientY };
          hover('');
        }}
        onPointerMove={e => {
          if (!drag.current) { hover(cellAt(e)); return; }
          const box = e.currentTarget.getBoundingClientRect();
          const scale = Math.max(width / box.width, height / box.height);
          const dx = (e.clientX - drag.current.x) * scale, dy = (e.clientY - drag.current.y) * scale;
          setView(last => ({ ...last, x: last.x - dx, y: last.y - dy }));
          drag.current = { x: e.clientX, y: e.clientY };
        }}
        onPointerUp={() => { drag.current = null; }} onLostPointerCapture={() => { drag.current = null; }}
        onPointerLeave={() => hover('')} onClick={e => { if (cellAt(e)) pick(cellAt(e)); }}>
        {drawing.shapes}
        {markers}
        {p && <rect className="ParkingRepair__highlight" x={Math.floor(p.x) - .06} y={-Math.floor(p.y) - 1.06} width="1.12" height="1.12" />}
      </svg>
      <button className="ParkingRepair__fit" onClick={() => setView(overview)} title="Вернуть исходный масштаб">Весь шаттл</button>
      <div className="ParkingRepair__readout" title={info}>{info || 'ЛКМ выбор · ПКМ сдвиг · Колесо ±'}</div>
    </div>
    <div className="ParkingRepair__legend"><span>× Утрачено</span><span>− Частично</span><span>✓ Выбрано</span></div>
  </div>;
}

function RepairGroup({ title, entries, chosen, automatic, active, hover, toggle, enabled, filtered }) {
  const [fold, setFold] = useState(null);
  const collapsed = fold ?? (!filtered && entries.length > 5);
  const [limit, setLimit] = useState(60);
  const count = entries.filter(p => chosen.has(p.id)).length;
  const highlight = active && entries.some(part => coordinates(part) === active);
  const all = count === entries.length;
  return <div className="ParkingRepair__group">
    <div className={`ParkingRepair__category ${highlight ? 'active' : ''}`}>
      <input type="checkbox" checked={all} disabled={!enabled} aria-label={title}
        ref={el => { if (el) el.indeterminate = count > 0 && !all; }}
        onChange={e => toggle(entries, e.target.checked)} />
      <button aria-expanded={!collapsed} onClick={() => setFold(!collapsed)}>
        {title}<span>{count}/{entries.length} {collapsed ? '▸' : '▾'}</span>
      </button>
    </div>
    {!collapsed && <>
      {entries.slice(0, limit).map(part => {
        const key = coordinates(part);
        const auto = automatic.has(part.id);
        return <label key={part.id} data-position={key} className={`ParkingRepair__item ${active === key ? 'active' : ''}`}
          onMouseEnter={() => hover(key)} onMouseLeave={() => hover('')}
          title={auto ? 'Палуба нужна для выбранных объектов' : `${part.name} · ${key}`}>
          <input type="checkbox" checked={chosen.has(part.id)} disabled={!enabled || auto}
            onChange={e => toggle([part], e.target.checked)} />
          <span>{part.name}{auto && <em>авто</em>}</span><small>{key}</small>
        </label>;
      })}
      {entries.length > limit && <button className="ParkingRepair__more" onClick={() => setLimit(limit + 60)}>Показать ещё</button>}
    </>}
  </div>;
}

function RunningRepair({ repair }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 500);
    return () => clearInterval(timer);
  }, []);
  const left = Math.ceil((repair.finishAtMs - now) / 1000);
  return <div className="ParkingRepair__working" role="status">{left > 0
    ? `Идёт ремонт · осталось ${duration(left)}` : 'Завершаем ремонт…'}</div>;
}

function Quote({ repair, chosen, added, cancel, confirm }) {
  const [currency, setCurrency] = useState('');
  useEffect(() => {
    const escape = e => { if (e.key === 'Escape') cancel(); };
    document.addEventListener('keydown', escape);
    return () => document.removeEventListener('keydown', escape);
  }, [cancel]);
  return createPortal(<div className="ParkingRepair__modalBackdrop" onClick={cancel}>
    <section role="dialog" aria-modal="true" aria-label="Подтверждение ремонта" className="ParkingRepair__modal" onClick={e => e.stopPropagation()}>
      <header><h2>Подтверждение ремонта</h2><button aria-label="Закрыть подтверждение" onClick={cancel}>×</button></header>
      <p>К восстановлению · <b>{chosen.size}</b></p>
      {added.length > 0 && <details><summary>Автоматически добавлена палуба · {added.length}</summary>
        <div>{added.map(coordinates).map(key => `[${key}]`).join(' ')}</div></details>}
      <p>Материалы · {amount(repair.materials)} кр.<br />Работы и комиссия верфи · {amount(repair.credits - repair.materials)} кр.</p>
      <strong>Способ оплаты</strong>
      <label><input type="radio" name="repair-payment" checked={currency === 'credits'} onChange={() => setCurrency('credits')} />
        <span><b>{amount(repair.credits)} кр.</b> с комиссией</span><span>{duration(repair.seconds)}</span></label>
      <label><input type="radio" name="repair-payment" checked={currency === 'coins'} onChange={() => setCurrency('coins')} />
        <b>{amount(repair.coins)} LC</b><span>Мгновенно</span></label>
      <small>Цена действует 2 минуты с момента расчёта.</small>
      <footer><button disabled={!currency} onClick={() => confirm(currency === 'coins')}>Подтвердить ремонт</button>
        <button onClick={cancel}>Отмена</button></footer>
    </section>
  </div>, document.body);
}

export const ShuttleParkingRepair = ({ repair, usable }) => {
  const { data } = useBackend();
  if (!repair?.ship) return <p>{!data.id ? 'Вставьте ID-карту для ремонта.' : data.recoveredParking
    ? 'Верните шаттл с парковки после восстановления.' : 'На ID-карте нет вашего шаттла.'}</p>;
  return <RepairPlanner key={repair.ship} repair={repair} usable={usable} shipName={data.shipName} />;
};

function RepairPlanner({ repair, usable, shipName }) {
  const { act } = useBackend();
  const { parts, working, token, selectionVersion } = repair;
  const [manual, setManual] = useState(() => serverSelection(repair));
  const [active, hover] = useState('');
  const [cell, setCell] = useState('');
  const [query, setQuery] = useState('');
  const [pending, setPending] = useState(null);
  const [dialog, setDialog] = useState('');
  const submitted = useRef('');
  const list = useRef(null);
  const cells = useMemo(() => groupCells(parts), [parts]);
  const quoted = useMemo(() => serverSelection(repair), [repair.selected]);
  const [chosen, automatic, added] = useMemo(() => {
    if (working) return [quoted, new Set(), []];
    const ids = new Set(), auto = new Set();
    for (const part of parts) {
      if (!manual.has(part.id)) continue;
      ids.add(part.id);
      if (part.floorId && !manual.has(part.floorId)) {
        auto.add(part.floorId);
        ids.add(part.floorId);
      }
    }
    return [ids, auto, parts.filter(p => auto.has(p.id))];
  }, [parts, manual, working, quoted]);
  const enabled = usable && repair.parked && !working;
  const exact = useMemo(() => !!token && same(chosen, quoted), [token, chosen, quoted]);
  const inspect = key => {
    if (key === active) return;
    hover(key);
    if (!key || !list.current) return;
    const row = list.current.querySelector(`[data-position="${key}"]`);
    if (!row) return;
    const area = list.current.getBoundingClientRect();
    const box = row.getBoundingClientRect();
    if (box.top < area.top + 30 || box.bottom > area.bottom)
      list.current.scrollTop += box.top - area.top - area.height / 2;
  };
  useEffect(() => {
    if (working) { setManual(new Set()); setCell(''); }
    if (!enabled || !exact || token !== dialog) setDialog('');
    if (!pending) return;
    if (pending.token !== token && exact && enabled && same(pending.ids, quoted)) {
      setDialog(token);
      setPending(null);
    } else if (pending.version !== selectionVersion || working) setPending(null);
  }, [working, selectionVersion, token, enabled, exact, pending, quoted, dialog]);
  useEffect(() => {
    setManual(previous => {
      const current = new Set(parts.filter(p => previous.has(p.id)).map(p => p.id));
      return current.size === previous.size ? previous : current;
    });
    if (!cells.has(cell)) setCell('');
  }, [cells]);
  const toggle = (entries, on) => {
    if (!enabled) return;
    setManual(prev => {
      const next = new Set(prev);
      for (const part of entries) on ? next.add(part.id) : next.delete(part.id);
      return next;
    });
    setPending(null);
    setDialog('');
  };
  const pick = key => {
    const entries = cells.get(key);
    if (!entries) return;
    if (entries.length > 1) { setCell(key); return; }
    setCell('');
    toggle(entries, !chosen.has(entries[0].id));
  };
  const request = ids => {
    setPending({ token, version: selectionVersion, ids });
    act('repairQuote', selectionPayload(repair, ids));
  };
  const confirm = coins => {
    if (!enabled || !exact || dialog !== token || submitted.current === token) return;
    submitted.current = token;
    setDialog('');
    act('repairConfirm', { token, coins });
  };
  const focused = cells.get(cell);
  const groups = useMemo(() => {
    const needle = query.trim().toLowerCase();
    const found = focused || parts.filter(p => !needle || p.name.toLowerCase().includes(needle)
      || coordinates(p).replace(' ', '').includes(needle.replace(' ', '')));
    return categories.map(([kind, title]) => ({ kind, title, entries: found.filter(p => p.kind === kind) }))
      .filter(group => group.entries.length);
  }, [query, focused, parts]);
  return <section className="ParkingRepair">
    <div className="ParkingRepair__heading">
      <h3>{shipName || 'Ремонт шаттла'}</h3>
      {parts.length > 0 && <strong>{working ? 'В работе' : 'Выбрано'} {chosen.size} из {parts.length}</strong>}
    </div>
    {!repair.parked && parts.length > 0 && <div className="ParkingRepair__parking">
      <p>Для ремонта нужна бесплатная парковка.</p>
      <button disabled={!usable} onClick={() => act('park')}>Поставить на парковку</button>
    </div>}
    {working && <RunningRepair repair={repair} />}
    {!working && !parts.length && <div className="ParkingRepair__working">Нет доступных для восстановления элементов.</div>}
    <div className="ParkingRepair__layout">
      <RepairMap repair={repair} cells={cells} chosen={chosen} active={active} focus={cell} hover={inspect} pick={pick} />
      {parts.length > 0 && <aside>
        {focused ? <div className="ParkingRepair__cell">
          <button onClick={() => setCell('')}>‹ Список</button><b>Клетка {cell}</b>
          <button disabled={!enabled} onClick={() => toggle(focused, true)}>Выбрать все</button>
        </div> : <input className="ParkingRepair__search" type="search" aria-label="Поиск повреждений"
          placeholder="Название или координаты" value={query} onChange={e => setQuery(e.target.value)} />}
        <div className="ParkingRepair__selection" key={cell} ref={list}>
          {groups.map(group => <RepairGroup key={group.kind + query} {...group} filtered={!!focused || !!query.trim()} chosen={chosen} automatic={automatic}
            active={active} hover={hover} toggle={toggle} enabled={enabled} />)}
          {!groups.length && <p>Ничего не найдено</p>}
        </div>
        {!working && <>
          <div className="ParkingRepair__summary">
            <span title="Палуба, добавленная для выбранных объектов">{added.length ? `Авто · палуба ×${added.length}` : ''}</span>
            <button disabled={!enabled || !chosen.size} onClick={() => { setManual(new Set()); setPending(null); }}>Сбросить</button>
          </div>
          <div className="ShuttleParking__actions">
            <button className="ShuttleParking__primary" disabled={!enabled || !chosen.size || !!pending}
              onClick={() => request(chosen)}>{pending ? 'Расчёт…' : 'Рассчитать'}</button>
            <button disabled={!enabled || !!pending} onClick={() => {
              const all = new Set(parts.map(p => p.id));
              setManual(all);
              request(all);
            }}>Починить всё</button>
          </div>
        </>}
      </aside>}
    </div>
    {dialog && dialog === token && enabled && exact && <Quote repair={repair} chosen={chosen} added={added}
      cancel={() => setDialog('')} confirm={confirm} />}
  </section>;
}
