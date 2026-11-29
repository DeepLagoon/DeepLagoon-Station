import { useBackend } from '../backend';

export const PersonalStorage = () => {
  const { data, act } = useBackend();
  const { labels = {}, items = [] } = data;
  const disabled = !data.available || data.busy;
  return (
    <div className="dl-personal-storage" style={{ padding: '16px', display: 'grid', gap: '12px' }}>
      <p>{labels.description}</p>
      <p>{labels['deposit-help']}</p>
      <strong>{labels.capacity}: {data.count} / {data.capacity}</strong>
      <div style={{ display: 'flex', gap: '8px' }}>
        <button disabled={disabled} onClick={() => act('expand', { token: data.expandToken })}>{labels.expand}</button>
        <button onClick={() => act('refresh', { page: data.page })}>{labels.refresh}</button>
      </div>
      {data.message && <p role="status">{data.message}</p>}
      {data.busy && <p>{labels.working}</p>}
      {!items.length && <p>{labels.empty}</p>}
      {items.map((item) => (
        <div key={item.id} style={{ display: 'flex', justifyContent: 'space-between', gap: '12px', alignItems: 'center' }}>
          <span style={{ minWidth: 0, overflowWrap: 'anywhere' }}>{item.name} × {item.quantity}</span>
          <button style={{ flexShrink: 0 }} disabled={disabled || item.busy} onClick={() => act('withdraw', { id: item.id })}>{labels.withdraw}</button>
        </div>
      ))}
      <div style={{ display: 'flex', gap: '12px', alignItems: 'center' }}>
        <button disabled={data.page <= 0} onClick={() => act('refresh', { page: data.page - 1 })}>{labels.previous}</button>
        <span>{(data.page || 0) + 1} / {data.pages || 1}</span>
        <button disabled={data.page + 1 >= data.pages} onClick={() => act('refresh', { page: data.page + 1 })}>{labels.next}</button>
      </div>
    </div>
  );
};
