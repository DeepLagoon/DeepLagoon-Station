import { ColorSquare } from '../../components/PlayerColorPicker';
import './ChatNameColor.scss';

export const ChatNameColor = ({ settings, act }) => {
  const change = value => act('speech-name-color', { value });
  if (!settings.canCustomizeName) {
    return <small>{settings.nameLocked}</small>;
  }
  return <div className="CharacterChatName">
    <div className="CharacterChatName__controls">
      <ColorSquare label={settings.nameLabel} value={settings.pickerColor} onChange={change} />
      <button type="button" disabled={!settings.nameColor} onClick={() => change('')}>
        {settings.nameAuto}
      </button>
      {settings.nameColor && <code>{settings.nameColor}</code>}
    </div>
    <div className="CharacterChatName__sample">
      <strong style={{ color: settings.previewColor }}>{settings.previewName}</strong>{' '}
      {settings.previewPhrase}
    </div>
    <small>{settings.nameHint}</small>
  </div>;
};
