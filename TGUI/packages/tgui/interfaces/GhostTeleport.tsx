import { useLayoutEffect, useRef } from 'react';
import { useBackend } from '../backend';
import { EmbeddedSelect } from '../components/EmbeddedSelect';
import { Icon } from '../components';
import './GhostTeleport.scss';

type Choice = { id: string; text: string };
type Row = Choice & {
  kind: 'target' | 'point' | 'role' | 'group';
  count: number;
  expanded: boolean;
  nested: boolean;
  job?: string;
  state?: string;
  off?: boolean;
  icon?: string;
};
type Data = {
  labels: Record<string, string>;
  icons: Record<string, string>;
  tabs: (Choice & { count: number })[];
  companies: Choice[];
  company: string;
  filter: string;
  query: string;
  scrollReset: number;
  rows: Row[];
  loading: boolean;
  expand: boolean;
  canFold: boolean;
  map: boolean;
  points: number;
};

const symbols: Record<string, string> = {
  live: 'heartbeat', crit: 'exclamation-triangle', dead: 'skull',
  ghost: 'ghost', off: 'unlink', all: 'users', MMC: 'cube', TSF: 'shield-alt',
  Colonial: 'building', TheViperGroup: 'angle-double-down', None: 'compass',
};

// Both presentations consume the same ordered rows. Actions identify the actual
// entity or group, so a refresh cannot redirect a click to a different index.
export const GhostTeleport = () => {
  const { data, act } = useBackend<Data>();
  const list = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const t = (key: string) => data.labels?.[key] ?? '';
  const send = (action: string, id = '') => act(action, { id });
  useLayoutEffect(() => {
    if (list.current) list.current.scrollTop = 0;
  }, [data.scrollReset]);
  useLayoutEffect(() => {
    // Don't overwrite newer local keystrokes while the bridge is catching up.
    if (search.current && document.activeElement !== search.current)
      search.current.value = data.query ?? '';
  }, [data.query, data.map]);

  return (
    <div className="GhostTeleport">
      {!data.map && <>
        <div className="gt-tools">
          <div className="gt-search">
            <Icon name="search" />
            <input ref={search} type="text" maxLength={128} defaultValue={data.query}
              placeholder={t('search')} aria-label={t('search')}
              onChange={e => send('search', e.currentTarget.value)} />
            {!!data.query && <button aria-label={t('reset')} onClick={() => {
              if (search.current) search.current.value = '';
              send('search');
              search.current?.focus();
            }}><Icon name="times" /></button>}
          </div>
          <EmbeddedSelect value={data.company} aria-label={t('companies')}
            onChange={e => send('company', e.target.value)}>
            <option value="">{t('companies')}</option>
            {data.companies?.map(c => <option key={c.id} value={c.id}>{c.text}</option>)}
          </EmbeddedSelect>
          <button disabled={!data.canFold} onClick={() => send('fold')}>
            <Icon name={data.expand ? 'expand-alt' : 'compress-alt'} />
            {t(data.expand ? 'expand' : 'collapse')}
          </button>
        </div>
        <div className="gt-tabs">
          {data.tabs?.map(tab => (
            <button key={tab.id} data-accent={tab.id} aria-pressed={data.filter === tab.id}
              onClick={() => send('filter', tab.id)}>
              <Icon name={symbols[tab.id]} />{tab.text}<b>{tab.count}</b>
            </button>
          ))}
        </div>
      </>}
      <div className="gt-list" ref={list}>
        {!data.rows?.length && <div className="gt-empty" role="status">
          {t(data.loading ? 'loading' : 'empty')}
          {!data.loading && !data.map && <button onClick={() => send('reset')}>{t('reset')}</button>}
        </div>}
        {data.rows?.map(row => {
          if (row.kind === 'group' || row.kind === 'role') {
            return (
              <button key={row.kind + row.id} className={'gt-' + row.kind} data-accent={row.id}
                aria-expanded={row.expanded} onClick={() => send('toggle', row.id)}>
                <Icon name={row.expanded ? 'chevron-down' : 'chevron-right'} />
                {row.kind === 'group' && <Icon name={symbols[row.id] ?? 'flag'} />}
                {row.text}<b>{row.count}</b>
              </button>
            );
          }
          const icon = row.icon && data.icons?.[row.icon];
          return (
            <button key={'entity' + row.id} className={'gt-target' + (row.nested ? ' gt-child' : '')}
              title={[t('go'), row.text, row.job, row.state && t(row.state)].filter(Boolean).join(' · ')}
              onClick={() => send('warp', row.id)}>
              <span className="gt-who">
                {icon ? <img src={icon} alt="" /> : <Icon name={row.kind === 'point' ? 'map-marker-alt' : 'user'} />}
                <span>{row.text}</span>
              </span>
              {!row.nested && <span className="gt-job">{row.job}</span>}
              {row.off && <span className="gt-off"><Icon name="unlink" />{t('off')}</span>}
              {row.state && <span className="gt-state" data-accent={row.state}>
                <Icon name={symbols[row.state]} />{t(row.state)}
              </span>}
              <span className="gt-go" aria-label={t('go')}><Icon name="crosshairs" /></span>
            </button>
          );
        })}
      </div>
      <div className="gt-actions">
        <button onClick={() => send('most')}><Icon name="eye" />{t('most')}</button>
        <button disabled={!data.points && !data.map} onClick={() => send('map')}>
          <Icon name={data.map ? 'arrow-left' : 'map-marker-alt'} />
          {data.map ? t('back') : t('map')}{!data.map && <b>{data.points}</b>}
        </button>
      </div>
    </div>
  );
};
