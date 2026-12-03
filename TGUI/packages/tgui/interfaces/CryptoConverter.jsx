import { useBackend } from '../backend';

export const CryptoConverter = () => {
  const { data, act } = useBackend();
  const { labels = {} } = data;
  const control = !data.busy && (!data.bound || data.canControl);
  const seconds = data.remaining || 0;
  const metric = (label, value) => (
    <div style={{ display: 'flex', justifyContent: 'space-between', gap: '12px', padding: '9px 0', borderBottom: '1px solid #294048' }}>
      <span style={{ color: '#9fb4ba' }}>{label}</span><strong>{value}</strong>
    </div>
  );
  return (
    <div className="dl-crypto-converter" style={{ padding: '18px', color: '#e2ecee', borderTop: `3px solid ${data.accent}` }}>
      <header style={{ display: 'flex', justifyContent: 'space-between', gap: '10px', marginBottom: '20px' }}>
        <strong style={{ fontSize: '18px' }}>{labels.title}</strong>
        <span style={{ color: data.powered ? '#68d6af' : '#e8b67c' }}>{data.powered ? labels.online : labels.offline}</span>
      </header>
      {metric(labels.wallet, data.bound ? data.address : labels.unbound)}
      {data.bound && metric(labels.balance, `${data.balance} ${data.asset}`)}
      {metric(labels.spot, data.spot)}
      {metric(labels.average, data.average)}
      {metric(labels.rate, `${data.rate} ${data.reward}/${labels.hour}`)}
      {metric(labels.level, data.level)}
      {metric(labels.threshold, `${data.threshold} / ${data.asset}`)}
      {metric(labels.hold, `${Math.ceil((data.hold || 0) / 60)} ${labels.minutes}`)}
      {metric(labels.cost, `${data.coins} ${data.asset} → 1 ${data.reward}`)}
      {data.bound && metric(labels.remaining, `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`)}
      {metric(labels.produced, data.produced)}
      <p role="status" style={{ minHeight: '32px', color: '#87d8c0' }}>{data.status}</p>
      <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px' }}>
        <button disabled={!control || !data.powered} onClick={() => act('bind')}>{labels.bind}</button>
        <button disabled={!control || !data.bound} onClick={() => act('stop')}>{labels.stop}</button>
        <button disabled={data.busy} onClick={() => act('refresh')}>{labels.refresh}</button>
      </div>
    </div>
  );
};
