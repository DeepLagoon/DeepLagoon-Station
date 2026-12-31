import './AriralSpriteChoice.scss';

export const AriralSpriteChoice = ({ data, act, head = false }) => {
  if (data.species !== 'Ariral') return null;
  const legacy = head ? data.legacyAriralHead : data.legacyAriralBody;
  const label = head ? 'Голова арирала' : 'Тело арирала';
  const action = head ? 'ariral-head' : 'ariral-body';
  return <div className="AriralSpriteChoice" role="group" aria-label={label}>
    <strong>{label}</strong>
    <div>
      <button type="button" aria-pressed={!!legacy} onClick={() => act(action, { value: 'old' })}>
        {head ? 'Старая' : 'Старое'}
      </button>
      <button type="button" aria-pressed={!legacy} onClick={() => act(action, { value: 'new' })}>
        {head ? 'Новая' : 'Новое'}
      </button>
    </div>
  </div>;
};
